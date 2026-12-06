using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Extensions;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The seam family checksum readers plug into: a registered reader answers before ME7 and the generic detector, its
/// correction is what Fix runs, and the coverage sweep and add-on loader behave without any add-on present.
/// </summary>
public class ChecksumReaderSeamTests
{
    /// <summary>Recognises images whose first byte is 0xA5; "corrects" by setting the last byte to 0x5A.</summary>
    private sealed class MarkerReader : IChecksumReader
    {
        public string Id => "test-marker";

        public ChecksumVerdict? Inspect(BinaryImage image, BinaryImage? original) =>
            image[0] != 0xA5 ? null
                : new(Id, "Test marker", 1, image[image.Length - 1] == 0x5A ? 0 : 1, ["last byte"], UnitOne: "marker", UnitMany: "markers");

        public void Fix(BinaryImage image, BinaryImage? original) => image.WriteBytes(image.Length - 1, [0x5A]);
    }

    [Fact]
    public void ARegisteredReaderAnswersAndCorrects()
    {
        ChecksumReaders.Register(new MarkerReader());
        var data = new byte[0x8000];
        data[0] = 0xA5;
        var image = new BinaryImage(data);

        var before = ChecksumAuto.Inspect(image, includeGeneric: false);
        Assert.Equal("test-marker", before.Engine);
        Assert.Equal(1, before.Invalid);
        Assert.Equal("marker", before.Unit);

        var (corrected, after) = ChecksumAuto.Fix(image, includeGeneric: false);
        Assert.Equal(1, corrected);
        Assert.True(after.AllValid);
        Assert.Equal(0x5A, image[image.Length - 1]);
    }

    [Fact]
    public void AnImageNoReaderKnowsIsSaidPlainly()
    {
        var verdict = ChecksumAuto.Inspect(new BinaryImage(new byte[0x8000]), includeGeneric: false);

        Assert.False(verdict.HasReader);
        Assert.Equal(0, verdict.Structures);
    }

    [Fact]
    public void TheLoaderIgnoresAFolderWithoutAddOns()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf-addons-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Other.dll"), "not an add-on");
            TuneForgeExtensions.LoadFrom(dir);
            Assert.Empty(TuneForgeExtensions.Errors);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AllExtensionsReadsOddNamesButNotDocumentsOrArchives()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf-coverage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var name in new[] { "eayc429b.044", "read.std", "NOEXT", "notes.txt", "pack.zip", "photo.jpg", "dump.bin" })
                File.WriteAllBytes(Path.Combine(dir, name), new byte[0x8000]);

            var all = ChecksumCoverage.Sweep(dir, ChecksumCoverage.Options.AllExtensions());
            var classic = ChecksumCoverage.Sweep(dir);

            Assert.Equal(new[] { "NOEXT", "dump.bin", "eayc429b.044", "read.std" },
                all.Rows.Select(r => Path.GetFileName(r.Path)).OrderBy(n => n, StringComparer.Ordinal).ToArray());
            Assert.Equal("dump.bin", Path.GetFileName(Assert.Single(classic.Rows).Path));
            Assert.StartsWith("path,", all.ToCsv());
        }
        finally { Directory.Delete(dir, true); }
    }
}
