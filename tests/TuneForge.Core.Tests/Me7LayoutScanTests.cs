using System;
using System.Collections.Generic;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The ME7 layout scanner on ROMs built here field by field. The sums are computed by a separate little implementation
/// in the test - sum of little-endian 16-bit words, inclusive, 32-bit accumulator - so the scanner is checked against
/// the format and not against its own arithmetic. <see cref="Me7RomTests"/> covers the same code on a real ROM.
///
/// The shape of the synthetic image copies the real one: the main checksum covers a range before the calibration
/// window and a range after it, the multipoint table sits inside the window (so it is not part of the main sum), and
/// one of the multipoint blocks covers the table - which is what makes writing the blocks an ordered job.
/// </summary>
public class Me7LayoutScanTests
{
    private const uint Base = 0x800000;
    private const int Size = 0x20000;      // 128 KB: two main ranges, a gap and room for the table
    private const int TableAt = 0x5000;    // inside the gap
    private const int MainPairAt = 0x9000; // inside main range 2, outside every block

    private static readonly (uint Start, uint End)[] Blocks =
    [
        (0x800000, 0x800FFE),   // 1: before the window
        (0x801000, 0x801FFE),   // 2: before the window
        (0x804000, 0x805FFE),   // 3: the window, and it covers the table itself
        (0x806000, 0x806FFE),   // 4: after the window
        (0x807000, 0x807FFE),   // 5: after the window
    ];

    /// <summary>Sum of LE 16-bit words from start to end inclusive, independently of the engine.</summary>
    private static uint Sum(byte[] rom, int start, int end)
    {
        uint total = 0;
        for (int at = start; at <= end; at += 2)
            total = unchecked(total + (uint)(rom[at] | (rom[at + 1] << 8)));
        return total;
    }

    private static void Put(byte[] rom, int at, uint value) => BitConverter.GetBytes(value).CopyTo(rom, at);

    /// <summary>
    /// A ROM whose checksums are all correct, with the data of the blocks named in <paramref name="corruptDataIn"/>
    /// changed afterwards — which is what a tune does to a file, and what makes its checksums stale.
    ///
    /// The order the values are written in is the order that makes them correct: placeholders first, then the blocks
    /// whose ranges do not cover the table, then the block that does (it covers every other block's stored value), and
    /// the main checksum last. A value/~value placeholder adds up to 0xFFFFFFFF, the same as the finished pair, so the
    /// sums do not move while the real values are written over it.
    /// </summary>
    private static byte[] Rom(bool mainTable = true, bool writeTableTerminator = true, params int[] corruptDataIn)
    {
        var rom = new byte[Size];
        for (int i = 0; i < rom.Length; i++) rom[i] = (byte)(i * 7 + 3);

        if (mainTable)
        {
            Put(rom, 0x4000, Base);
            Put(rom, 0x4004, Base + 0x3FFE);
            Put(rom, 0x4008, Base + 0x6000);
            Put(rom, 0x400C, Base + Size - 2);
            Put(rom, MainPairAt, 0);
            Put(rom, MainPairAt + 4, 0xFFFFFFFF);
        }

        for (int i = 0; i < Blocks.Length; i++)
        {
            int at = TableAt + i * 16;
            Put(rom, at, Blocks[i].Start);
            Put(rom, at + 4, Blocks[i].End);
            Put(rom, at + 8, 0);
            Put(rom, at + 12, 0xFFFFFFFF);
        }
        if (writeTableTerminator) Put(rom, TableAt + Blocks.Length * 16, 0xFFFFFFFF);

        void Fill(int i)
        {
            int at = TableAt + i * 16;
            uint value = Sum(rom, (int)(Blocks[i].Start - Base), (int)(Blocks[i].End - Base));
            Put(rom, at + 8, value);
            Put(rom, at + 12, ~value);
        }

        int enclosing = Array.FindIndex(Blocks, b => b.Start <= Base + TableAt && Base + TableAt <= b.End);
        for (int i = 0; i < Blocks.Length; i++) if (i != enclosing) Fill(i);
        if (enclosing >= 0) Fill(enclosing);

        if (mainTable)
        {
            uint total = unchecked(Sum(rom, 0, 0x3FFE) + Sum(rom, 0x6000, Size - 2));
            Put(rom, MainPairAt, total);
            Put(rom, MainPairAt + 4, ~total);
        }

        for (int i = 0; i < Blocks.Length; i++)
            if (corruptDataIn.Contains(i + 1))
                rom[(int)(Blocks[i].Start - Base)] ^= 0x55;
        return rom;
    }

    [Fact]
    public void FindsTheTablesAndVerifiesACorrectRom()
    {
        var rom = Rom();
        var layout = ChecksumLayout.FromMe7Rom(rom, Base, "test", out var found);

        Assert.Equal(TableAt, found.MultipointTable);
        Assert.Equal(Blocks.Length, found.MultipointBlocks);
        Assert.Equal(0x4000, found.MainTable);
        Assert.Equal(MainPairAt, found.MainStore);
        Assert.Equal([new ByteRange(0, 0x4000), new ByteRange(0x6000, Size)], found.MainRanges);
        Assert.Equal(Blocks.Length + 1, layout.Blocks.Count);
        Assert.All(layout.Verify(new BinaryImage(rom)), r => Assert.True(r.IsValid, r.Block.Name));
    }

    [Fact]
    public void EditedDataMakesItsBlockAndTheMainChecksumStale()
    {
        var rom = Rom(corruptDataIn: [4]);
        var image = new BinaryImage(rom);
        var layout = ChecksumLayout.FromMe7Rom(rom, Base, "test");

        var bad = layout.Verify(image).Where(r => !r.IsValid).Select(r => r.Block.Name).ToList();

        // Block 4 is in main range 2, so editing its data leaves block 4's own checksum and the main checksum stale.
        // Block 3, which covers the table, does not care: the stored values are still the ones it summed.
        Assert.Equal(["Block 4 0x806000-0x806FFE", "Main checksum"], bad);
    }

    [Fact]
    public void CorrectingRepairsBlocksAndTheMainChecksum()
    {
        var rom = Rom(corruptDataIn: [4, 5]);
        var image = new BinaryImage(rom);
        var layout = ChecksumLayout.FromMe7Rom(rom, Base, "test");

        Assert.Equal(3, ChecksumEngine.FixAll(image, layout.Blocks));   // blocks 4, 5 and the main checksum
        Assert.All(layout.Verify(image), r => Assert.True(r.IsValid, $"{r.Block.Name}: stored 0x{r.Stored:X} calculated 0x{r.Calculated:X}"));
        Assert.Equal(0, ChecksumEngine.FixAll(image, layout.Blocks));
    }

    /// <summary>
    /// ME7's nested checksums repair themselves in one pass, and this is why: block 3 covers the whole descriptor
    /// table, yet rewriting another block's value/~value pair inside it cannot move block 3's sum, because a pair adds
    /// up to 0xFFFFFFFF whatever the value is. A checksum with no complement copy is a different matter - writing it
    /// does change the block that covers it - so correcting has to repeat until nothing moves.
    /// </summary>
    [Fact]
    public void ANestedChecksumWithoutAComplementNeedsMoreThanOnePass()
    {
        var rom = new byte[0x1000];
        for (int i = 0; i < rom.Length; i++) rom[i] = (byte)(i * 31 + 7);
        var image = new BinaryImage(rom);

        // inner: a CRC-32 over 0x000-0x0FF stored at 0x800; outer: a 16-bit word sum over 0x000-0x9FF that contains it
        var inner = new ChecksumBlock
        {
            Name = "inner", Algorithm = ChecksumAlgorithm.Crc32, Ranges = [new ByteRange(0, 0x100)],
            StoreAddress = 0x800, StoreSize = 4, Endianness = Endianness.Little,
        };
        var outer = new ChecksumBlock
        {
            Name = "outer", Algorithm = ChecksumAlgorithm.Sum16Wide, Ranges = [new ByteRange(0, 0xA00)],
            StoreAddress = 0xA00, StoreSize = 4, Endianness = Endianness.Little,
        };
        var blocks = new[] { outer, inner };          // outer first: one pass would compute it from a stale inner

        int corrected = ChecksumEngine.FixAll(image, blocks);
        Assert.Equal(2, corrected);
        Assert.All(ChecksumEngine.VerifyAll(image, blocks), r => Assert.True(r.IsValid, r.Block.Name));
        Assert.Equal(0, ChecksumEngine.FixAll(image, blocks));
    }

    [Fact]
    public void ATableWithoutATerminatorIsStillFound()
    {
        var rom = Rom(writeTableTerminator: false);
        var layout = ChecksumLayout.FromMe7Rom(rom, Base, "test", out var found);
        Assert.Equal(Blocks.Length, found.MultipointBlocks);
        Assert.All(layout.Verify(new BinaryImage(rom)), r => Assert.True(r.IsValid, r.Block.Name));
    }

    [Fact]
    public void ARomWithoutChecksumTablesIsRefused()
    {
        var rom = new byte[Size];
        for (int i = 0; i < rom.Length; i++) rom[i] = (byte)(i * 13 + 5);
        var ex = Assert.Throws<FormatException>(() => ChecksumLayout.FromMe7Rom(rom, Base, "test"));
        Assert.Contains("No ME7 checksum tables", ex.Message);
    }

    [Fact]
    public void AShortRunOfDescriptorsIsNotTakenForATable()
    {
        // two descriptors in a row are not a table: the scanner needs four before it believes the stride
        var rom = new byte[Size];
        for (int i = 0; i < rom.Length; i++) rom[i] = (byte)(i * 11 + 1);
        for (int i = 0; i < 2; i++)
        {
            int at = TableAt + i * 16;
            uint start = 0x800000u + (uint)i * 0x1000, end = start + 0xFFE;
            Put(rom, at, start);
            Put(rom, at + 4, end);
            Put(rom, at + 8, Sum(rom, (int)(start - Base), (int)(end - Base)));
            Put(rom, at + 12, ~Sum(rom, (int)(start - Base), (int)(end - Base)));
        }
        Put(rom, TableAt + 32, 0xFFFFFFFF);

        var ex = Assert.Throws<FormatException>(() => ChecksumLayout.FromMe7Rom(rom, Base, "test"));
        Assert.Contains("no multipoint descriptor table", ex.Message);
    }

    [Fact]
    public void TheScanSurvivesAMissingMainTable()
    {
        var rom = Rom(mainTable: false);
        var layout = ChecksumLayout.FromMe7Rom(rom, Base, "test", out var found);
        Assert.Equal(-1, found.MainStore);
        Assert.Equal(Blocks.Length, layout.Blocks.Count);
        Assert.All(layout.Verify(new BinaryImage(rom)), r => Assert.True(r.IsValid, r.Block.Name));
    }
}
