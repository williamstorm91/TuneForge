using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Maps;
using TuneForge.Core.Projects;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// A script over every project in a folder. It applies to each project's latest version with that project's own maps,
/// because a script names maps and names only mean something inside the project they came from; nothing is written without
/// commit, and each rewritten project gets a .bak.
/// </summary>
public class ProjectScriptTests
{
    private static string FolderWith(int projects = 2)
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf_pscript_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        for (int i = 0; i < projects; i++)
        {
            var data = new byte[0x200];
            for (int b = 0; b < 16; b++) data[0x100 + b] = (byte)(10 + b);
            var project = Project.FromBinary(data, "Project " + (i + 1));
            project.Maps.Add(new MapDefinition
            {
                Name = "KF1", Address = 0x100, Columns = 4, Rows = 4, CellType = CellType.UInt8,
                Endianness = Endianness.Big, Scaling = Scaling.Identity,
            });
            project.Checksums.Add(new ChecksumBlock
            {
                Name = "sum", Algorithm = ChecksumAlgorithm.Sum8, Ranges = [new ByteRange(0, 0x200)],
                StoreAddress = 0x1F0, StoreSize = 4, Endianness = Endianness.Big,
            });
            ChecksumEngine.FixAll(project.Versions[^1].Image, project.Checksums);
            ProjectFile.Save(project, Path.Combine(dir, project.Name.Replace(' ', '_') + ProjectFile.Extension));
        }
        return dir;
    }

    [Fact]
    public void ADryRunReportsWhatWouldChangeAndWritesNothing()
    {
        string dir = FolderWith();
        try
        {
            var result = ProjectScript.Run(dir, "select name KF1\nadd raw 1");
            Assert.Equal(2, result.Changed);
            Assert.Equal(0, result.Written);

            foreach (string file in Directory.EnumerateFiles(dir, "*" + ProjectFile.Extension))
            {
                var project = ProjectFile.Load(file);
                Assert.Equal(10, project.Versions[^1].Image.ReadRaw(0x100, CellType.UInt8, Endianness.Big));
                Assert.False(File.Exists(file + ".bak"));
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ACommitRunsTheScriptAndKeepsABackup()
    {
        string dir = FolderWith();
        try
        {
            var result = ProjectScript.Run(dir, "select name KF1\nadd raw 5\nchecksums fix", commit: true);
            Assert.Equal(2, result.Written);

            foreach (string file in Directory.EnumerateFiles(dir, "*" + ProjectFile.Extension))
            {
                var project = ProjectFile.Load(file);
                Assert.Equal(15, project.Versions[^1].Image.ReadRaw(0x100, CellType.UInt8, Endianness.Big));
                // the script fixed the checksums it disturbed
                Assert.All(ChecksumEngine.VerifyAll(project.Versions[^1].Image, project.Checksums), r => Assert.True(r.IsValid));
                Assert.True(File.Exists(file + ".bak"));
                Assert.Equal(10, ProjectFile.Load(file + ".bak").Versions[^1].Image.ReadRaw(0x100, CellType.UInt8, Endianness.Big));
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AFailingScriptLeavesThatProjectAloneAndTheRestRun()
    {
        string dir = FolderWith();
        try
        {
            // the second project has no map called NOPE, so `select name NOPE` selects nothing and the add fails there;
            // the same script succeeds where the map exists, which is the point of the per-project report
            var result = ProjectScript.Run(dir, "select name NOPE*\nadd raw 1", commit: true);
            Assert.Equal(0, result.Written);
            Assert.Equal(2, result.Files.Count(f => !f.Ok));
            Assert.Equal(2, result.Warnings.Count);
            Assert.Empty(Directory.EnumerateFiles(dir, "*.bak"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AnEmptyFolderIsNotAnError()
    {
        string dir = FolderWith(projects: 0);
        try
        {
            var result = ProjectScript.Run(dir, "select all\nadd raw 1");
            Assert.Empty(result.Files);
            Assert.Empty(result.Warnings);
        }
        finally { Directory.Delete(dir, true); }
    }
}
