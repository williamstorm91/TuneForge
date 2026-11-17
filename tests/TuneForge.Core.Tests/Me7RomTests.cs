using System;
using System.IO;
using System.Linq;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The ME7 checksum model against a real ROM: the 8N0 906 018 CB image from the external reference data.
///
/// This file is a <b>modified</b> ROM — its calibration data was edited and its checksums were never corrected — which
/// makes it a better test than a stock one, because a correct engine has to report exactly which blocks are stale and
/// repair them. What makes the expected numbers trustworthy:
///
///  * every multipoint descriptor is 16 bytes of <c>start, end, value, ~value</c>, so 64 of them in a row at a fixed
///    stride is not chance;
///  * the main checksum's two ranges are the only window in the file that starts at the firmware base and ends at the
///    last byte, and the 896 KB they cover contain exactly one complementary pair, at 0x0FFFE0 — the stored one;
///  * after the six stale blocks inside those ranges are repaired, the main checksum's own difference from the stored
///    value is <b>exactly</b> the sum of their differences and nothing else, which is what proves the ranges are right.
/// </summary>
public class Me7RomTests
{
    private const uint Base = 0x00800000;

    private static BinaryImage? RealRom()
    {
        string? path = ReferenceData.File("roms", "8N0906018CB.bin");
        return path == null ? null : new BinaryImage(File.ReadAllBytes(path));
    }

    [Fact]
    public void ReadsTheChecksumLayoutOutOfTheRomItself()
    {
        var image = RealRom();
        if (image == null) return;

        var layout = ChecksumLayout.FromMe7Rom(image.Span, Base, "8N0906018CB", out var found);

        Assert.Equal(0x01FBFE, found.MultipointTable);
        Assert.Equal(64, found.MultipointBlocks);
        Assert.Equal(0x0FFFE0, found.MainStore);
        Assert.Equal(2, found.MainRanges.Count);
        Assert.Equal(new ByteRange(0x00000, 0x0FC00), found.MainRanges[0]);   // 0x800000-0x80FBFF
        Assert.Equal(new ByteRange(0x20000, 0x100000), found.MainRanges[1]); // 0x820000-0x8FFFFF
        Assert.Equal(65, layout.Blocks.Count);                              // 64 multipoint blocks + the main one
        Assert.Equal("Bosch ME7.x", layout.Family);

        // ME7 sums every word of a range, including a value/~value pair that sits inside it: the pair adds up to
        // 0xFFFFFFFF whatever the value is, so the sum cannot depend on itself.
        Assert.All(layout.Blocks, b => Assert.True(b.IncludeStoredBytes, b.Name));
        Assert.Equal(Endianness.Little, layout.Blocks[0].Endianness);
        Assert.Equal(ChecksumAlgorithm.Sum16Wide, layout.Blocks[0].Algorithm);
    }

    [Fact]
    public void ReportsTheModifiedMapBlocksAndTheStaleMainChecksumOfThisRom()
    {
        var image = RealRom();
        if (image == null) return;

        var layout = ChecksumLayout.FromMe7Rom(image.Span, Base, "8N0906018CB");
        var results = layout.Verify(image);
        var bad = results.Where(r => !r.IsValid).ToList();

        // Six multipoint blocks: the four map-region blocks and the two blocks inside the main range that were edited.
        Assert.Equal(7, bad.Count);
        Assert.Equal(
            ["0x810000", "0x814000", "0x818190", "0x81C000", "0x824000", "0x830000"],
            bad.Where(r => r.Block.Name.StartsWith("Block")).Select(r => r.Block.Name.Split(' ')[2].Split('-')[0]).ToArray());
        Assert.Equal("Main checksum", bad[^1].Block.Name);
        Assert.Equal(0x44FE6A85u, bad[^1].Stored);
        Assert.Equal(0x45008D98u, bad[^1].Calculated);

        // The main checksum covers everything except the map window 0x80FC00-0x81FFFF, so of the six stale blocks only
        // the two in range 2 can move it. Their differences must account for the main checksum's difference exactly.
        uint deltas = 0;
        foreach (var r in bad.Where(r => r.Block.Name.StartsWith("Block")))
        {
            if (r.Block.Ranges[0].Start < 0x20000) continue;      // inside the skipped map window
            deltas += r.Stored - r.Calculated;
        }
        var main = bad[^1];
        Assert.Equal(unchecked(main.Stored - main.Calculated), deltas);
    }

    [Fact]
    public void FixingTheRomMakesEveryChecksumVerifyAndTouchesNothingElse()
    {
        var image = RealRom();
        if (image == null) return;

        var layout = ChecksumLayout.FromMe7Rom(image.Span, Base, "8N0906018CB");
        byte[] before = image.ToArray();
        var stale = layout.Verify(image).Where(r => !r.IsValid).Select(r => r.Block).ToList();
        Assert.Equal(7, stale.Count);

        int corrected = ChecksumEngine.FixAll(image, layout.Blocks);
        Assert.Equal(7, corrected);

        var after = layout.Verify(image);
        Assert.All(after, r => Assert.True(r.IsValid, $"{r.Block.Name}: stored 0x{r.Stored:X} calculated 0x{r.Calculated:X}"));

        // Only the seven stale checksum fields may change - a value and its complement, eight bytes each. Not all of
        // those bytes have to differ: two sums a few units apart share their high bytes.
        var fields = stale.SelectMany(b => Enumerable.Range(b.StoreAddress, 8)).ToHashSet();
        Assert.Equal(7 * 8, fields.Count);
        var changed = Enumerable.Range(0, before.Length).Where(i => before[i] != image.Span[i]).ToList();
        Assert.NotEmpty(changed);
        Assert.All(changed, i => Assert.Contains(i, fields));

        // Fixing is idempotent: a second pass has nothing left to do.
        Assert.Equal(0, ChecksumEngine.FixAll(image, layout.Blocks));
    }

    [Fact]
    public void AutoDetectionReadsTheTablesInsteadOfGuessing()
    {
        var image = RealRom();
        if (image == null) return;

        // On a stock ME7 file, autodetect has an exact answer and does not fall back to the generic passes.
        var layout = ChecksumLayout.FromMe7Rom(image.Span, Base, "8N0906018CB");
        ChecksumEngine.FixAll(image, layout.Blocks);

        var found = ChecksumDetector.Detect(image);
        Assert.Equal(65, found.Count);
        Assert.All(found, f => Assert.Equal(DetectionConfidence.High, f.Confidence));
        Assert.All(found, f => Assert.Equal("ME7 table", f.Method));
        Assert.Equal("ME7 table 65 0x800000-0x80FBFF", found.Single(f => f.Block.Ranges.Count == 2).Block.Name);
    }

    [Fact]
    public void AModifiedRomYieldsNoAdoptedLayout()
    {
        var image = RealRom();
        if (image == null) return;

        // The reference ROM's map blocks are stale, so the layout must not be adopted on the strength of looking right:
        // the app would otherwise report a correctly exported file as broken.
        Assert.False(ChecksumLayout.TryAdoptFromMe7Rom(image, Base, out _, out string reason));
        Assert.Contains("do not reproduce this file", reason);

        // Repairing the file makes it adoptable, which is the same rule from the other side.
        var layout = ChecksumLayout.FromMe7Rom(image.Span, Base, "8N0906018CB");
        ChecksumEngine.FixAll(image, layout.Blocks);
        Assert.True(ChecksumLayout.TryAdoptFromMe7Rom(image, Base, out var adopted, out reason));
        Assert.Equal(65, adopted.Blocks.Count);
    }

    [Fact]
    public void AStaleLayoutWrittenToDiskLoadsBackAndStillVerifies()
    {
        var image = RealRom();
        if (image == null) return;

        var layout = ChecksumLayout.FromMe7Rom(image.Span, Base, "8N0906018CB");
        string json = layout.ToJson();
        var again = ChecksumLayout.Parse(json);

        Assert.Equal(layout.Blocks.Count, again.Blocks.Count);
        Assert.Equal(layout.Verify(image).Count(r => !r.IsValid), again.Verify(image).Count(r => !r.IsValid));
        // The flag that makes ME7 differ from the generic engine has to survive the round trip.
        Assert.All(again.Blocks, b => Assert.True(b.IncludeStoredBytes, b.Name));
        Assert.Equal(0x0FFFE0, again.Blocks[^1].StoreAddress);
    }
}
