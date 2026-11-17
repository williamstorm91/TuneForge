using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Export;
using TuneForge.Core.Projects;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// Exporting every version at once. The point of the feature is that a hand-over cannot contain a file with stale
/// checksums or a version somebody forgot, so both are asserted here.
/// </summary>
public class MassExportTests
{
    /// <summary>A project with an original, two tunes and a checksum that covers the whole image.</summary>
    private static Project Build()
    {
        var data = new byte[0x400];
        for (int i = 0; i < data.Length - 4; i++) data[i] = (byte)(i * 7 + 3);
        var project = Project.FromBinary(data, "Test ECU");
        project.Checksums.Add(new ChecksumBlock
        {
            Name = "sum", Algorithm = ChecksumAlgorithm.Sum8, Ranges = [new ByteRange(0, 0x400)],
            StoreAddress = 0x3FC, StoreSize = 4, Endianness = Endianness.Big,
        });
        ChecksumEngine.FixAll(project.Original.Image, project.Checksums);   // the original is consistent

        var stage1 = new ProjectVersion { Name = "Stage 1", Image = project.Original.Image.Clone() };
        for (int i = 0; i < 16; i++) stage1.Image.WriteRaw(0x100 + i, CellType.UInt8, Endianness.Big, 200);
        var stage2 = new ProjectVersion { Name = "Stage 2", Image = project.Original.Image.Clone() };
        for (int i = 0; i < 32; i++) stage2.Image.WriteRaw(0x100 + i, CellType.UInt8, Endianness.Big, 220);
        // the two tunes change the same area, and a definition covers it: "cells changed" counts cells inside maps, so
        // without a definition there is nothing to count even though the bytes differ
        project.Maps.Add(new TuneForge.Core.Maps.MapDefinition
        {
            Name = "KF", Address = 0x100, Columns = 16, Rows = 2, CellType = CellType.UInt8, Endianness = Endianness.Big,
        });
        project.Versions.Add(stage1);
        project.Versions.Add(stage2);
        return project;
    }

    [Fact]
    public void EveryVersionIsWrittenWithItsChecksumsCorrected()
    {
        var project = Build();
        string dir = Path.Combine(Path.GetTempPath(), "tf_export_" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = MassExport.Run(project, dir);

            Assert.Equal(0, result.Warnings.Count);
            // Project.FromBinary creates the original and one empty version; the test adds two tunes
            Assert.Equal(4, result.Versions.Count);
            Assert.Equal(4, result.Written);
            Assert.All(result.Versions, v => Assert.True(File.Exists(v.Path), v.Path));

            // every written file verifies against the project's checksums
            foreach (var v in result.Versions)
            {
                var image = new BinaryImage(File.ReadAllBytes(v.Path));
                Assert.All(ChecksumEngine.VerifyAll(image, project.Checksums), r => Assert.True(r.IsValid, v.Version));
            }
            Assert.True(File.Exists(result.IndexPath));
            Assert.Contains("Stage 1", File.ReadAllText(result.IndexPath));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void TheProjectItselfIsNotChangedByExporting()
    {
        var project = Build();
        var before = project.Versions.Select(v => v.Image.Sha256()).ToList();
        string dir = Path.Combine(Path.GetTempPath(), "tf_export_" + Guid.NewGuid().ToString("N"));
        try
        {
            MassExport.Run(project, dir);
            Assert.Equal(before, project.Versions.Select(v => v.Image.Sha256()));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void TheChangesCountIsWhatTheTunesActuallyChanged()
    {
        var project = Build();
        string dir = Path.Combine(Path.GetTempPath(), "tf_export_" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = MassExport.Run(project, dir);
            var stage1 = result.Versions.Single(v => v.Version == "Stage 1");
            var stage2 = result.Versions.Single(v => v.Version == "Stage 2");
            Assert.Equal(16, stage1.ChangedCells);
            // 32 bytes are written but one of them already held 220: (0x11F * 7 + 3) & 0xFF is 220, so 31 cells change
            Assert.Equal(31, stage2.ChangedCells);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void TheOriginalCanBeLeftOut()
    {
        var project = Build();
        string dir = Path.Combine(Path.GetTempPath(), "tf_export_" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = MassExport.Run(project, dir, new MassExport.Options { IncludeOriginal = false });
            Assert.Equal(3, result.Versions.Count);
            Assert.DoesNotContain("Original", result.Versions.Select(v => v.Version));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void AVersionWhoseChecksumsCannotBeFixedIsWrittenAndSaysSo()
    {
        var project = Build();
        project.Checksums.Clear();
        string dir = Path.Combine(Path.GetTempPath(), "tf_export_" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = MassExport.Run(project, dir);
            var stage = result.Versions.Single(v => v.Version == "Stage 1");
            Assert.Contains("no checksums defined", stage.Note);      // honest: written, but uncorrected
            Assert.True(File.Exists(stage.Path));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void SkipExistingLeavesFilesAlone()
    {
        var project = Build();
        string dir = Path.Combine(Path.GetTempPath(), "tf_export_" + Guid.NewGuid().ToString("N"));
        try
        {
            var first = MassExport.Run(project, dir);
            var stamp = File.GetLastWriteTimeUtc(first.Versions[0].Path);
            var second = MassExport.Run(project, dir, new MassExport.Options { SkipExisting = true });
            Assert.All(second.Versions, v => Assert.Contains("skipped", v.Note));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(second.Versions[0].Path));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
