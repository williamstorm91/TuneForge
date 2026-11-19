using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;

namespace TuneForge.Core.Tests;

public class ChecksumTests
{
    private static BinaryImage CheckImage(int extra = 8)
    {
        var data = new byte[9 + extra];
        Encoding.ASCII.GetBytes("123456789").CopyTo(data, 0);
        return new BinaryImage(data);
    }

    [Theory]
    [InlineData(ChecksumAlgorithm.Crc32, 0xCBF43926u)]     // standard check value
    [InlineData(ChecksumAlgorithm.Crc16Ccitt, 0x29B1u)]    // CRC-16/CCITT-FALSE check value
    [InlineData(ChecksumAlgorithm.Sum8, 0xDDu)]            // 0x31+..+0x39 = 477 = 0x1DD
    public void Algorithms_match_reference_check_values(ChecksumAlgorithm a, uint expected)
    {
        var block = new ChecksumBlock { Algorithm = a, Ranges = [new(0, 9)], StoreAddress = 12 };
        Assert.Equal(expected, ChecksumEngine.Calculate(CheckImage(), block));
    }

    [Fact]
    public void Sum16_respects_word_byte_order()
    {
        var img = new BinaryImage([0x01, 0x02, 0x03, 0x04, 0, 0]);
        var be = new ChecksumBlock { Algorithm = ChecksumAlgorithm.Sum16, Ranges = [new(0, 4)], StoreAddress = 4 };
        var le = new ChecksumBlock { Algorithm = ChecksumAlgorithm.Sum16, Ranges = [new(0, 4)], StoreAddress = 4, Endianness = Endianness.Little };
        Assert.Equal(0x0102u + 0x0304u, ChecksumEngine.Calculate(img, be));
        Assert.Equal(0x0201u + 0x0403u, ChecksumEngine.Calculate(img, le));
    }

    [Fact]
    public void Twos_complement_makes_block_sum_to_zero()
    {
        var img = new BinaryImage(TestData.Dump());
        var block = new ChecksumBlock
        {
            Algorithm = ChecksumAlgorithm.Sum16,
            Ranges = [new(0, 0x80000)],
            StoreAddress = 0x7FFFE,
            Complement = ChecksumComplement.Twos,
        };
        ChecksumEngine.FixAll(img, [block]);
        // With the stored value included, the 16-bit word sum is now zero.
        uint sum = 0;
        for (int i = 0; i < img.Length; i += 2) sum += (uint)img.ReadRaw(i, CellType.UInt16, Endianness.Big);
        Assert.Equal(0u, sum & 0xFFFF);
    }

    [Fact]
    public void Fix_then_verify_after_edit()
    {
        var img = new BinaryImage(TestData.Dump());
        var blocks = new List<ChecksumBlock>
        {
            new() { Name = "CRC", Algorithm = ChecksumAlgorithm.Crc32, Ranges = [new(0, 0x40000)], StoreAddress = 0x40000 },
            new() { Name = "Sum", Algorithm = ChecksumAlgorithm.Sum32, Ranges = [new(0x40000, 0x7FFF0)], StoreAddress = 0x7FFF0 },
        };
        ChecksumEngine.FixAll(img, blocks);
        Assert.All(ChecksumEngine.VerifyAll(img, blocks), r => Assert.True(r.IsValid));

        img[0x10000] ^= 0x01;                     // tune edit inside the CRC block only
        var res = ChecksumEngine.VerifyAll(img, blocks);
        Assert.False(res[0].IsValid);
        Assert.True(res[1].IsValid);

        // Fixing rewrites the CRC, which sits inside the Sum block's range, so blocks are fixed in order.
        Assert.Equal(2, ChecksumEngine.FixAll(img, blocks));
        Assert.All(ChecksumEngine.VerifyAll(img, blocks), r => Assert.True(r.IsValid));
    }

    [Fact]
    public void Stored_value_is_excluded_from_its_own_range()
    {
        var block = new ChecksumBlock { Algorithm = ChecksumAlgorithm.Sum32, Ranges = [new(0, 16)], StoreAddress = 4 };
        Assert.Equal([new ByteRange(0, 4), new ByteRange(8, 16)], ChecksumEngine.EffectiveRanges(block));

        var img = new BinaryImage(new byte[16]);
        img[0] = 1;
        ChecksumEngine.FixAll(img, [block]);
        Assert.True(ChecksumEngine.Verify(img, block).IsValid); // stable: writing the sum didn't invalidate it
    }

    [Fact]
    public void AFillRegionIsNotReportedAsChecksums()
    {
        // an unprogrammed 0xC3 region whose "stored value" is 0xC3C3: every fill block XORs/sums to the pad, so before
        // this check an EDC15 read produced ten "verified" checksums that were all empty bytes
        var data = new byte[0x40000];
        Array.Fill(data, (byte)0xC3);
        var image = new BinaryImage(data);

        var found = ChecksumDetector.Detect(image);

        Assert.Empty(found);
    }

    [Fact]
    public void ARealFileIsStillDetectedAfterTheFillFilter()
    {
        // MED9.1: 63 blocks found by structure, most of them value/~value pairs over 16 KB regions - High confidence, and
        // the fill filter must not touch them
        string? rom = ReferenceData.File("roms", "med9", "MED9_STOCK.bin");
        if (rom == null) return;

        var found = ChecksumDetector.Detect(new BinaryImage(File.ReadAllBytes(rom)));

        Assert.True(found.Count >= 30, $"{found.Count} block(s) found");
        Assert.Contains(found, f => f.Confidence == DetectionConfidence.High);
    }

}
