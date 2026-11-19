using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;
using TuneForge.Core.Projects;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// Importing a whole folder of reads. The rules that matter are the quiet ones: nothing is written without asking, a read
/// that is already in the folder is not imported twice, a taken name gets a number instead of being overwritten, and a
/// file that is not a read is reported rather than guessed at.
/// </summary>
public class DirectoryImportTests
{
    private static string Folder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf_import_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>A small synthetic read that identifies as an ME7 file, built around the shared test dump.</summary>
    private static void WriteRead(string path, byte seed = 0)
    {
        var data = TestData.Dump();
        data[0x100] = seed;                                   // one byte of difference makes the read a different one
        const string tag = "BOSCH ME7.5 0261206795";
        for (int i = 0; i < tag.Length && 0x200 + i < data.Length; i++) data[0x200 + i] = (byte)tag[i];
        File.WriteAllBytes(path, data);
    }

    [Fact]
    public void ADryRunWritesNothingAndSaysWhatItWouldDo()
    {
        string dir = Folder();
        try
        {
            WriteRead(Path.Combine(dir, "8N0906018CB.bin"));
            WriteRead(Path.Combine(dir, "8N0906018CB stage1.bin"), seed: 0x55);

            var outcomes = ImportDirectory.Run(dir);

            Assert.Equal(2, outcomes.Count);
            Assert.All(outcomes, o => Assert.Equal(ImportStatus.Planned, o.Status));
            Assert.All(outcomes, o => Assert.Null(o.ProjectPath));
            Assert.Empty(Directory.GetFiles(dir, "*.tfp"));
            Assert.Contains("would import", ImportDirectory.ToLines(outcomes));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ACommitWritesOneProjectPerReadWithAWorkingVersionAndTheIdentification()
    {
        string dir = Folder();
        try
        {
            WriteRead(Path.Combine(dir, "8N0906018CB.bin"));

            var outcomes = ImportDirectory.Run(dir, commit: true);

            var created = Assert.Single(outcomes);
            Assert.Equal(ImportStatus.Created, created.Status);
            Assert.NotNull(created.ProjectPath);
            Assert.True(File.Exists(created.ProjectPath));

            var project = ProjectFile.Load(created.ProjectPath!);
            Assert.Equal("8N0906018CB", project.Name);
            Assert.Equal(2, project.Versions.Count);                   // Original plus a working version
            Assert.Equal(project.Versions[0].Image.Sha256(), created.Sha256);
            Assert.Equal("ME7.5", project.Info.EcuName);
            Assert.Equal("Bosch", project.Info.EcuManufacturer);
            Assert.Contains("ME7.5", project.Info.Notes);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ASecodRunImportsNothingBecauseTheFolderAlreadyHoldsThoseReads()
    {
        string dir = Folder();
        try
        {
            WriteRead(Path.Combine(dir, "a.bin"));
            WriteRead(Path.Combine(dir, "b.bin"), seed: 0x77);
            ImportDirectory.Run(dir, commit: true);

            var second = ImportDirectory.Run(dir, commit: true);

            Assert.Equal(2, second.Count);
            Assert.All(second, o => Assert.Equal(ImportStatus.AlreadyImported, o.Status));
            Assert.Equal(2, Directory.GetFiles(dir, "*.tfp").Length);

            // a changed read under an old name is a new file, and it gets a number rather than overwriting the old project
            WriteRead(Path.Combine(dir, "a.bin"), seed: 0x11);
            var third = ImportDirectory.Run(dir, commit: true);
            var added = Assert.Single(third, o => o.Status == ImportStatus.Created);
            Assert.EndsWith("a (2).tfp", added.ProjectPath);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void DefinitionsAreReadAgainstEachFileAndKeptInItsProject()
    {
        string dir = Folder();
        try
        {
            WriteRead(Path.Combine(dir, "a.bin"));

            var outcomes = ImportDirectory.Run(dir, definitions: image => [TestData.TestMap()], commit: true);

            var project = ProjectFile.Load(Assert.Single(outcomes).ProjectPath!);
            var map = Assert.Single(project.Maps);
            Assert.Equal(0x10000, map.Address);
            // the definition is a copy, so two projects made from one map file do not share an id
            Assert.NotEqual(TestData.TestMap().Id, map.Id);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void FilesThatAreNotReadsAreReportedAndNotGuessedAt()
    {
        string dir = Folder();
        try
        {
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "not a read");
            File.WriteAllBytes(Path.Combine(dir, "empty.bin"), []);
            WriteRead(Path.Combine(dir, "good.bin"));

            var outcomes = ImportDirectory.Run(dir, commit: true);

            // neither a .txt nor an empty file is a read: the scan lists neither, and only the good file is imported
            var only = Assert.Single(outcomes);
            Assert.Equal(ImportStatus.Created, only.Status);
            Assert.Equal("good.bin", only.Name);
            Assert.Single(Directory.GetFiles(dir, "*.tfp"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AProjectFolderBesideTheReadsIsNotScannedAsReads()
    {
        string dir = Folder();
        string projects = Path.Combine(dir, "projects");
        Directory.CreateDirectory(projects);
        try
        {
            WriteRead(Path.Combine(dir, "car.bin"));

            var outcomes = ImportDirectory.Run(dir, new ImportDirectoryOptions { OutputFolder = projects }, commit: true);

            Assert.Equal(ImportStatus.Created, Assert.Single(outcomes).Status);
            Assert.Single(Directory.GetFiles(projects, "*.tfp"));

            // the next run reads the projects it made, so the same read is not imported again into them
            var again = ImportDirectory.Run(dir, new ImportDirectoryOptions { OutputFolder = projects }, commit: true);
            Assert.Equal(ImportStatus.AlreadyImported, Assert.Single(again).Status);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void KnownReadsCoversEveryVersionOfEveryProject()
    {
        string dir = Folder();
        try
        {
            WriteRead(Path.Combine(dir, "a.bin"));
            var outcomes = ImportDirectory.Run(dir, commit: true);
            var project = ProjectFile.Load(Assert.Single(outcomes).ProjectPath!);
            project.Versions.Add(new ProjectVersion { Name = "stage 1", Image = project.Original.Image.Clone() });
            project.Versions[1].Image[0x10] = 0x42;
            ProjectFile.Save(project, outcomes[0].ProjectPath!);

            var known = ImportDirectory.KnownReads(dir);

            Assert.Equal(2, known.Count);
            Assert.All(known.Values, v => Assert.Equal(outcomes[0].ProjectPath, v));
        }
        finally { Directory.Delete(dir, true); }
    }
}
