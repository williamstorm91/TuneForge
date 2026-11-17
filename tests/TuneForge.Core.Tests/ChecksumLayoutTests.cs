using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;

namespace TuneForge.Core.Tests;

/// <summary>
/// Checksum layouts, verified against a ROM built to the numbers in a real ME7Sum configuration file
/// (its 8D0907551M.ini). The ROM here is synthetic, but every offset, range and algorithm is the one that file
/// prescribes, so the test pins the ME7 semantics down: 16-bit little-endian word sums with an inclusive end
/// address, stored as a value/~value pair, plus three plain CRC-32s.
/// </summary>
public class ChecksumLayoutTests
{
    private const uint Base = 0x800000;  // ME7 maps its 1 MB flash at 0x800000, as rom_firmware_start says
    private const int Size = 0x100000;  // 1 MB: rom_checksum_final is 0x0FFFE0, and the ini demands at least 512 KB

    // straight from 8D0907551M.ini
    private const int MainTable = 0x01E75A;
    private const int MainFinal = 0x0FFFE0;
    private const int BlockStart = 0x1FBD2;
    private const string Ini = """
        [ignition]
        rom_firmware_start=0x800000
        rom_checksum_offset=0x01e75a
        rom_checksum_final=0x0fffe0
        rom_checksum_block_start=0x1fbd2
        rom_crc1_start=0x10002
        rom_crc1_end=0x13FFE
        rom_crc1=0x7A866
        rom_crc2_start=0x14252
        rom_crc2_end=0x17F4E
        rom_crc2=0x7A86C
        rom_crc3_start=0x18192
        rom_crc3_end=0x1FBB0
        rom_crc3=0x7A872
        """;

    private static readonly (int Start, int End) MainRange1 = (0x00000, 0x1FBB0);
    private static readonly (int Start, int End) MainRange2 = (0x20000, 0x3F000);
    private static readonly (int Start, int End) Block1 = (0x40000, 0x4FFFF);
    private static readonly (int Start, int End) Block2 = (0x50000, 0x5FFFF);
    private static readonly (int Start, int End)[] CrcRanges =
        [(0x10002, 0x13FFE), (0x14252, 0x17F4E), (0x18192, 0x1FBB0)];
    private static readonly int[] CrcStores = [0x7A866, 0x7A86C, 0x7A872];

    /// <summary>ME7 block checksum: sum of 16-bit little-endian words, indices start/2 .. end/2 inclusive.</summary>
    private static uint Me7Sum(byte[] d, int start, int end)
    {
        uint sum = 0;
        for (int i = start / 2; i <= end / 2; i++)
            sum += (uint)(d[2 * i] | d[2 * i + 1] << 8);
        return sum;
    }

    /// <summary>A bit-at-a-time CRC-32, deliberately not the engine's table implementation.</summary>
    private static uint Crc32Bitwise(byte[] d, int start, int endInclusive)
    {
        uint crc = 0xFFFFFFFF;
        for (int i = start; i <= endInclusive; i++)
        {
            crc ^= d[i];
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    private static void PutU32(byte[] d, int offset, uint value)
    {
        d[offset] = (byte)value; d[offset + 1] = (byte)(value >> 8);
        d[offset + 2] = (byte)(value >> 16); d[offset + 3] = (byte)(value >> 24);
    }

    private static BinaryImage Rom()
    {
        var d = new byte[Size];
        new Random(20261117).NextBytes(d); // real-looking data everywhere, so sums are not trivially zero

        // the two main-check moment ranges live in the ROM itself, as ECU addresses
        PutU32(d, MainTable + 0, Base + (uint)MainRange1.Start); PutU32(d, MainTable + 4, Base + (uint)MainRange1.End);
        PutU32(d, MainTable + 8, Base + (uint)MainRange2.Start); PutU32(d, MainTable + 12, Base + (uint)MainRange2.End);

        // multipoint descriptors: start, end, value, ~value … terminated by 0xFFFFFFFF
        int at = BlockStart;
        foreach (var (s, e) in new[] { Block1, Block2 })
        {
            PutU32(d, at, Base + (uint)s);
            PutU32(d, at + 4, Base + (uint)e);
            at += 0x10;
        }
        PutU32(d, at, 0xFFFFFFFF);

        // now the values the ROM stores
        uint main = Me7Sum(d, MainRange1.Start, MainRange1.End) + Me7Sum(d, MainRange2.Start, MainRange2.End);
        PutU32(d, MainFinal, main);
        PutU32(d, MainFinal + 4, ~main);
        at = BlockStart;
        foreach (var (s, e) in new[] { Block1, Block2 })
        {
            uint v = Me7Sum(d, s, e);
            PutU32(d, at + 8, v);
            PutU32(d, at + 12, ~v);
            at += 0x10;
        }
        for (int i = 0; i < CrcRanges.Length; i++)
            PutU32(d, CrcStores[i], Crc32Bitwise(d, CrcRanges[i].Start, CrcRanges[i].End));

        return new BinaryImage(d);
    }

    private static ChecksumLayout Layout()
    {
        string path = Path.Combine(Path.GetTempPath(), $"me7sum-{Guid.NewGuid():N}.ini");
        File.WriteAllText(path, Ini);
        try { return ChecksumLayout.FromMe7SumIni(path, Rom().Span); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void An_me7sum_ini_becomes_blocks_that_verify_against_the_rom()
    {
        var img = Rom();
        var layout = Layout();

        // one main checksum + two multipoint blocks + three CRCs
        Assert.Equal(6, layout.Blocks.Count);
        Assert.Equal("Bosch ME7.x", layout.Family);
        Assert.Equal(Base, layout.BaseAddress);
        Assert.Equal(Size, layout.ImageSize);
        Assert.True(layout.Fits(img));

        var main = layout.Blocks[0];
        Assert.Equal(ChecksumAlgorithm.Sum16Wide, main.Algorithm);
        Assert.Equal(Endianness.Little, main.Endianness);
        Assert.Equal(ChecksumComplement.None, main.Complement); // the stored value is the sum, not its inverse
        Assert.Equal(MainFinal, main.StoreAddress);
        Assert.Equal(MainFinal + 4, main.ComplementAddress);
        Assert.Equal(2, main.Ranges.Count);
        // the second half of the descriptor table is range two, in ROM offsets
        // ME7 sums whole 16-bit words, so the range ends one byte past an even end address
        Assert.Equal(new ByteRange(MainRange1.Start, MainRange1.End + 2), main.Ranges[0]);
        Assert.Equal(new ByteRange(MainRange2.Start, MainRange2.End + 2), main.Ranges[1]);

        // multipoint descriptors point at their own value/~value pair inside the table
        Assert.Equal(BlockStart + 8, layout.Blocks[1].StoreAddress);
        Assert.Equal(BlockStart + 0x10 + 12, layout.Blocks[2].ComplementAddress);

        // CRCs cover the end address too
        Assert.Equal(new ByteRange(0x10002, 0x13FFE + 1), layout.Blocks[3].Ranges[0]);
        Assert.Equal(0x7A866, layout.Blocks[3].StoreAddress);

        var results = layout.Verify(img);
        Assert.All(results, r => Assert.True(r.IsValid, $"{r.Block.Name}: stored 0x{r.Stored:X}, calculated 0x{r.Calculated:X}"));

        // correcting works too, including the inverse copies ME7 keeps next to each value
        var broken = new BinaryImage(img.ToArray());
        broken[MainRange2.Start + 0x20] ^= 0x5A;
        Assert.False(layout.Verify(broken)[0].IsValid);
        Assert.True(ChecksumEngine.FixAll(broken, layout.Blocks) >= 1);
        Assert.All(layout.Verify(broken), r => Assert.True(r.IsValid, $"{r.Block.Name} after correction"));
        uint stored = ChecksumEngine.ReadStored(broken, main);
        var inverse = new BinaryImage(broken.Span.ToArray()).ReadRaw(MainFinal + 4, CellType.UInt32, Endianness.Little);
        Assert.Equal(~stored & 0xFFFFFFFF, (uint)inverse);
    }

    [Fact]
    public void Each_block_fails_on_its_own_data_and_ignores_bytes_between_ranges()
    {
        var img = Rom();
        var layout = Layout();

        // inside the first main range and inside every CRC range
        var a = new BinaryImage(img.ToArray());
        a[0x10010] ^= 0xFF;
        var ra = layout.Verify(a);
        Assert.False(ra[0].IsValid);  // main
        Assert.False(ra[3].IsValid);  // CRC 1 covers 0x10002-0x13FFE

        // only the second main range: the CRCs must still pass
        var b = new BinaryImage(img.ToArray());
        b[MainRange2.Start + 0x10] ^= 0xFF;
        var rb = layout.Verify(b);
        Assert.False(rb[0].IsValid);
        Assert.True(rb[3].IsValid);
        Assert.True(rb[4].IsValid);
        Assert.True(rb[5].IsValid);

        // a multipoint block only
        var c = new BinaryImage(img.ToArray());
        c[Block2.Start + 0x100] ^= 0xFF;
        var rc = layout.Verify(c);
        Assert.True(rc[0].IsValid);
        Assert.True(rc[1].IsValid);
        Assert.False(rc[2].IsValid);  // block 2

        // outside every range: nothing changes, even though the bytes differ
        var e = new BinaryImage(img.ToArray());
        e[0x60000] ^= 0xFF;
        Assert.All(layout.Verify(e), r => Assert.True(r.IsValid));
    }

    [Fact]
    public void An_odd_end_address_pulls_in_the_following_byte_like_me7_does()
    {
        // range 0x00000-0x00103: ME7 sums words 0 .. 0x103/2 = 0x81, i.e. bytes 0x000-0x104
        var d = new byte[0x1000];
        new Random(5).NextBytes(d);
        PutU32(d, 0x0F00, Base); PutU32(d, 0x0F04, Base + 0x103);
        PutU32(d, 0x0F08, 0); PutU32(d, 0x0F0C, 0);
        uint v = Me7Sum(d, 0, 0x103);
        PutU32(d, 0x0F10, v);
        PutU32(d, 0x0F14, ~v);

        string ini = "[x]\nrom_firmware_start=0x800000\nrom_checksum_offset=0xF00\nrom_checksum_final=0xF10\n";
        string path = Path.Combine(Path.GetTempPath(), $"odd-{Guid.NewGuid():N}.ini");
        File.WriteAllText(path, ini);
        ChecksumLayout layout;
        try { layout = ChecksumLayout.FromMe7SumIni(path, d); }
        finally { File.Delete(path); }

        var block = Assert.Single(layout.Blocks);
        Assert.Equal(new ByteRange(0x000, 0x104), block.Ranges[0]); // words 0..0x81 cover bytes 0x000-0x103
        Assert.True(ChecksumEngine.Verify(new BinaryImage(d), block).IsValid);
    }

    [Fact]
    public void Layouts_round_trip_through_json_and_reject_foreign_files()
    {
        var layout = Layout();
        var back = ChecksumLayout.Parse(layout.ToJson());
        Assert.Equal(layout.Blocks.Count, back.Blocks.Count);
        for (int i = 0; i < layout.Blocks.Count; i++)
        {
            Assert.Equal(layout.Blocks[i].Algorithm, back.Blocks[i].Algorithm);
            Assert.Equal(layout.Blocks[i].Ranges, back.Blocks[i].Ranges);
            Assert.Equal(layout.Blocks[i].StoreAddress, back.Blocks[i].StoreAddress);
            Assert.Equal(layout.Blocks[i].ComplementAddress, back.Blocks[i].ComplementAddress);
            Assert.Equal(layout.Blocks[i].Module, back.Blocks[i].Module);
        }

        var ex = Assert.Throws<InvalidDataException>(() => ChecksumLayout.Parse("""{"format":"something-else"}"""));
        Assert.Contains("Not a TuneForge checksum layout", ex.Message);
        var newer = Assert.Throws<InvalidDataException>(() => ChecksumLayout.Parse("""{"format":"tuneforge-checksum-layout","version":99}"""));
        Assert.Contains("newer", newer.Message);
    }

    [Fact]
    public void A_layout_for_another_image_is_reported_as_not_fitting()
    {
        var layout = Layout();
        Assert.False(layout.Fits(new BinaryImage(new byte[Size * 2])));
        Assert.True(layout.Fits(new BinaryImage(new byte[Size])));

        // and an ini that points outside the file says so instead of inventing a block
        string ini = "[x]\nrom_firmware_start=0x800000\nrom_checksum_offset=0x700000\nrom_checksum_final=0x0FFFE0\n";
        string path = Path.Combine(Path.GetTempPath(), $"bad-{Guid.NewGuid():N}.ini");
        File.WriteAllText(path, ini);
        try
        {
            var ex = Assert.Throws<FormatException>(() => ChecksumLayout.FromMe7SumIni(path, new byte[0x1000]));
            Assert.Contains("outside", ex.Message);
        }
        finally { File.Delete(path); }
    }
}
