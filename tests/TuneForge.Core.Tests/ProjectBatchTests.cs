using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Projects;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// Bulk properties over a folder of projects. The behaviour that matters is restraint: a dry run writes nothing, a commit
/// leaves a .bak behind, and a project that already matches is not touched at all.
/// </summary>
public class ProjectBatchTests
{
    private static string FolderWith(params string[] names)
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf_batch_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (string name in names)
        {
            var project = Project.FromBinary(new byte[0x100], name);
            ProjectFile.Save(project, Path.Combine(dir, name + ProjectFile.Extension));
        }
        return dir;
    }

    [Fact]
    public void ADryRunReportsTheChangesAndWritesNothing()
    {
        string dir = FolderWith("Audi", "Golf");
        try
        {
            string audi = Path.Combine(dir, "Audi" + ProjectFile.Extension);
            var before = File.GetLastWriteTimeUtc(audi);
            var properties = new ProjectPropertiesFile { Customer = "Muster GmbH", EcuName = "ME7.5" };

            var result = ProjectBatch.ApplyProperties(dir, properties);
            Assert.Equal(2, result.Changed);
            Assert.Equal(0, result.Written);
            Assert.All(result.Files, f => Assert.Contains(f.Changes, c => c.StartsWith("Customer:")));
            Assert.Equal(before, File.GetLastWriteTimeUtc(audi));               // untouched
            Assert.Equal("", ProjectFile.Load(audi).Info.Customer);             // and unchanged in content
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ACommitWritesEveryProjectAndLeavesABackup()
    {
        string dir = FolderWith("Audi", "Golf");
        try
        {
            var properties = new ProjectPropertiesFile { Customer = "Muster GmbH", SoftwareNumber = "8N0906018CB" };
            var result = ProjectBatch.ApplyProperties(dir, properties, commit: true);

            Assert.Equal(2, result.Written);
            foreach (string name in new[] { "Audi", "Golf" })
            {
                string path = Path.Combine(dir, name + ProjectFile.Extension);
                var reloaded = ProjectFile.Load(path);
                Assert.Equal("Muster GmbH", reloaded.Info.Customer);
                Assert.Equal("8N0906018CB", reloaded.Info.SoftwareNumber);
                Assert.True(File.Exists(path + ".bak"), "a backup beside each rewritten project");
                Assert.Equal("", ProjectFile.Load(path + ".bak").Info.Customer);   // the backup really is the old file
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AProjectThatAlreadyMatchesIsNotRewritten()
    {
        string dir = FolderWith("Audi");
        try
        {
            var properties = new ProjectPropertiesFile { Customer = "Muster GmbH" };
            ProjectBatch.ApplyProperties(dir, properties, commit: true);

            var again = ProjectBatch.ApplyProperties(dir, properties, commit: true);
            var file = Assert.Single(again.Files);
            Assert.Empty(file.Changes);
            Assert.False(file.Written);
            Assert.Equal("no change", file.Note);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AnEmptyFieldInThePropertiesNeverErasesAProjectValue()
    {
        string dir = FolderWith("Audi");
        try
        {
            string path = Path.Combine(dir, "Audi" + ProjectFile.Extension);
            var project = ProjectFile.Load(path);
            project.Info.Customer = "Keep me";
            ProjectFile.Save(project, path);

            ProjectBatch.ApplyProperties(dir, new ProjectPropertiesFile { EcuName = "ME7.5" }, commit: true);
            var reloaded = ProjectFile.Load(path);
            Assert.Equal("Keep me", reloaded.Info.Customer);
            Assert.Equal("ME7.5", reloaded.Info.EcuName);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void CloningTakesTheSourcePropertiesAndLeavesTheSourceAlone()
    {
        string dir = FolderWith("Source", "Copy1", "Copy2");
        try
        {
            string source = Path.Combine(dir, "Source" + ProjectFile.Extension);
            var project = ProjectFile.Load(source);
            project.Info.Make = "Audi";
            project.Info.Model = "A3";
            project.Info.EcuName = "ME7.5";
            project.Info.Customer = "Muster GmbH";
            ProjectFile.Save(project, source);
            var sourceBefore = File.ReadAllText(source);

            var result = ProjectBatch.CloneProperties(source, dir, commit: true);
            Assert.Equal(2, result.Written);
            foreach (string name in new[] { "Copy1", "Copy2" })
            {
                var copy = ProjectFile.Load(Path.Combine(dir, name + ProjectFile.Extension));
                Assert.Equal("A3", copy.Info.Model);
                Assert.Equal("ME7.5", copy.Info.EcuName);
                Assert.Equal("Muster GmbH", copy.Info.Customer);
            }
            Assert.Equal(sourceBefore, File.ReadAllText(source));      // the source is not rewritten
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ABrokenProjectIsReportedAndTheRestStillUpdate()
    {
        string dir = FolderWith("Good");
        try
        {
            File.WriteAllText(Path.Combine(dir, "Broken" + ProjectFile.Extension), "{ not a project");
            var result = ProjectBatch.ApplyProperties(dir, new ProjectPropertiesFile { Customer = "X" }, commit: true);
            Assert.Single(result.Warnings);
            Assert.Contains("Broken", result.Warnings[0]);
            Assert.Equal(1, result.Written);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void OnlyMatchingSelectsByEcuOrSoftware()
    {
        string dir = FolderWith("A", "B");
        try
        {
            string a = Path.Combine(dir, "A" + ProjectFile.Extension);
            var projectA = ProjectFile.Load(a);
            projectA.Info.EcuName = "ME7.5";
            ProjectFile.Save(projectA, a);

            var result = ProjectBatch.ApplyProperties(dir, new ProjectPropertiesFile { Customer = "X" },
                commit: true, new ProjectBatch.Options { OnlyMatching = "ME7" });
            Assert.Equal(1, result.Written);
            Assert.Equal("", ProjectFile.Load(Path.Combine(dir, "B" + ProjectFile.Extension)).Info.Customer);
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>
/// Renaming maps across a folder of projects: the naming convention that changed, applied everywhere. A wildcard keeps the
/// text it matched, so "KF*" to "KF_*" turns KFMIOP into KF_MIOP, and a dry run stays the default.
/// </summary>
public class ProjectRenameTests
{
    private static string FolderWith(params string[] names)
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf_rename_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        foreach (string name in names)
        {
            var project = Project.FromBinary(new byte[0x100], name);
            project.Maps.Add(new TuneForge.Core.Maps.MapDefinition { Name = "KFMIOP", Address = 0x10 });
            project.Maps.Add(new TuneForge.Core.Maps.MapDefinition { Name = "CWESWEZ", Address = 0x20 });
            ProjectFile.Save(project, Path.Combine(dir, name + ProjectFile.Extension));
        }
        return dir;
    }

    [Fact]
    public void ADryRunReportsTheRenamesAndChangesNothing()
    {
        string dir = FolderWith("A", "B");
        try
        {
            var result = ProjectBatch.RenameMaps(dir, "KF", "KF_");
            Assert.Equal(2, result.Changed);
            Assert.Equal(0, result.Written);
            var names = ProjectFile.Load(Path.Combine(dir, "A" + ProjectFile.Extension)).Maps.Select(m => m.Name).ToList();
            Assert.Equal(["KFMIOP", "CWESWEZ"], names);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ACommitRenamesAndKeepsABackup()
    {
        string dir = FolderWith("A");
        try
        {
            var result = ProjectBatch.RenameMaps(dir, "KF", "KF_", commit: true);
            Assert.Equal(1, result.Written);
            var project = ProjectFile.Load(Path.Combine(dir, "A" + ProjectFile.Extension));
            Assert.Equal(["KF_MIOP", "CWESWEZ"], project.Maps.Select(m => m.Name).ToList());
            // the addresses are untouched: renaming is not a re-definition
            Assert.Equal(0x10, project.Maps[0].Address);
            Assert.True(File.Exists(Path.Combine(dir, "A" + ProjectFile.Extension + ".bak")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AWildcardKeepsTheTextItMatched()
    {
        string dir = FolderWith("A");
        try
        {
            ProjectBatch.RenameMaps(dir, "KF*", "KF_*_old", commit: true);
            var project = ProjectFile.Load(Path.Combine(dir, "A" + ProjectFile.Extension));
            Assert.Equal("KF_MIOP_old", project.Maps[0].Name);
            Assert.Equal("CWESWEZ", project.Maps[1].Name);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RenamingIsCaseInsensitiveAndReportsNoChangeWhenNothingMatches()
    {
        string dir = FolderWith("A");
        try
        {
            var none = ProjectBatch.RenameMaps(dir, "NOPE", "X");
            Assert.Equal(0, none.Changed);
            Assert.All(none.Files, f => Assert.Equal("no change", f.Note));

            ProjectBatch.RenameMaps(dir, "kfm", "KFM", commit: true);
            var project = ProjectFile.Load(Path.Combine(dir, "A" + ProjectFile.Extension));
            Assert.Equal("KFMIOP", project.Maps[0].Name);
        }
        finally { Directory.Delete(dir, true); }
    }
}
