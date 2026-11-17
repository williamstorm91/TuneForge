using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// Inserting and removing bytes. The arithmetic decides whether every definition after the change survives, so it is
/// pinned here field by field: before the change stays, after the change moves, inside removed bytes is gone, and a
/// definition the change cuts through is reported broken instead of being quietly relocated.
/// </summary>
public class ImageStructureTests
{
    [Fact]
    public void InsertingAndRemovingTheSameBytesRestoresTheImage()
    {
        var data = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        var inserted = ImageStructure.Insert(data, 0x40, [0xAA, 0xBB, 0xCC, 0xDD]);
        Assert.Equal(260, inserted.Length);
        Assert.Equal(0xAA, inserted[0x40]);
        Assert.Equal(0x40, inserted[0x44]);          // the old byte 0x40 follows the four new ones

        var restored = ImageStructure.Remove(inserted, 0x40, 4);
        Assert.Equal(data, restored);
    }

    [Fact]
    public void RemovingAtTheEndsWorks()
    {
        var data = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        Assert.Equal(28, ImageStructure.Remove(data, 0, 4).Length);
        Assert.Equal(28, ImageStructure.Remove(data, 28, 4).Length);
        Assert.Equal(0, ImageStructure.Remove(data, 4, 4)[0]);       // first kept byte
        Assert.Equal(data.Skip(4).ToArray(), ImageStructure.Remove(data, 0, 4));
    }

    [Theory]
    // before the change: unchanged
    [InlineData(0x10, 0x20, 0x40, 4, 0x10, ShiftOutcome.Unchanged)]
    // after an insert: moves forward by the inserted length
    [InlineData(0x50, 0x60, 0x40, 4, 0x54, ShiftOutcome.Moved)]
    // an insert inside a definition splits it
    [InlineData(0x30, 0x50, 0x40, 4, 0x30, ShiftOutcome.Broken)]
    // after a removal: moves back
    [InlineData(0x50, 0x60, 0x40, -4, 0x4C, ShiftOutcome.Moved)]
    // inside the removed range: gone
    [InlineData(0x40, 0x44, 0x40, -4, 0x40, ShiftOutcome.Removed)]
    // overlapping the removed range but not inside it: broken
    [InlineData(0x3E, 0x42, 0x40, -4, 0x3E, ShiftOutcome.Broken)]
    public void ShiftDecidesWhatHappensToADefinition(int address, int end, int at, int count, int expected, ShiftOutcome outcome)
    {
        var shifted = ImageStructure.Shift(address, end, at, count);
        Assert.Equal(expected, shifted.Address);
        Assert.Equal(outcome, shifted.Outcome);
    }

    [Fact]
    public void BadRangesAreRefusedRatherThanClamped()
    {
        var data = new byte[16];
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageStructure.Insert(data, 17, [1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageStructure.Remove(data, 8, 16));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImageStructure.Remove(data, -1, 2));
    }

    [Fact]
    public void ARealRomSurvivesAnInsertAndItsDefinitionsMoveWithTheData()
    {
        string? rom = ReferenceData.File("roms", "8N0906018CB.bin");
        string? kp = ReferenceData.File("kp", "8N0906018CB.kp");
        if (rom == null || kp == null) return;

        var image = new BinaryImage(File.ReadAllBytes(rom));
        var maps = Import.KpReader.Load(kp, new Import.KpReader.Options { ImageLength = image.Length }).Maps;

        // insert 16 bytes just before the calibration area: every map there must move by exactly 16
        const int at = 0x10000, growth = 16;
        var grown = ImageStructure.Insert(image.Span, at, new byte[growth]);
        Assert.Equal(image.Length + growth, grown.Length);

        var moved = maps.Select(m => (Map: m, Shift: ImageStructure.Shift(m.Address, m.EndAddress, at, growth))).ToList();
        Assert.All(moved.Where(x => x.Map.Address >= at), x => Assert.Equal(x.Map.Address + growth, x.Shift.Address));
        Assert.All(moved.Where(x => x.Map.EndAddress <= at), x => Assert.Equal(x.Map.Address, x.Shift.Address));
        Assert.DoesNotContain(moved, x => x.Shift.Outcome == ShiftOutcome.Removed);

        // the data the definitions point at is the same data, at the new addresses
        int checkedMaps = 0;
        foreach (var (map, shift) in moved.Where(x => x.Shift.Outcome is ShiftOutcome.Moved or ShiftOutcome.Unchanged).Take(200))
        {
            var before = image.Span.Slice(map.Address, map.ByteLength);
            var after = grown.AsSpan(shift.Address, map.ByteLength);
            Assert.True(before.SequenceEqual(after), $"{map.Name} does not read the same bytes after the shift");
            checkedMaps++;
        }
        Assert.True(checkedMaps > 100, $"{checkedMaps} maps checked");

        // and the ME7 checksums no longer hold, which is exactly why a structural edit needs fixing afterwards
        var layout = ChecksumLayout.FromMe7Rom(grown, 0x00800000, "grown");
        Assert.Contains(layout.Verify(new BinaryImage(grown)), r => !r.IsValid);
    }
}
