namespace TuneForge.Core.Checksums;

/// <summary>Generic checksum algorithms that ECU checksum blocks are configured from.</summary>
public enum ChecksumAlgorithm
{
    /// <summary>Sum of all bytes.</summary>
    Sum8,

    /// <summary>Sum of 16-bit words (word byte order = block endianness).</summary>
    Sum16,

    /// <summary>Sum of 32-bit words (word byte order = block endianness).</summary>
    Sum32,

    /// <summary>XOR of 32-bit words.</summary>
    Xor32,

    /// <summary>CRC-16/CCITT-FALSE (poly 0x1021, init 0xFFFF).</summary>
    Crc16Ccitt,

    /// <summary>CRC-32 (IEEE 802.3, reflected, poly 0xEDB88320).</summary>
    Crc32,

    /// <summary>Sum of all bytes in a 32-bit accumulator (no truncation).</summary>
    Sum8Wide,

    /// <summary>Sum of 16-bit words in a 32-bit accumulator (no truncation) — common in Bosch-style checksum tables.</summary>
    Sum16Wide,

    /// <summary>Adler-32 (zlib).</summary>
    Adler32,

    /// <summary>Fletcher-16 over bytes.</summary>
    Fletcher16,

    /// <summary>Fletcher-32 over 16-bit words (word byte order = block endianness).</summary>
    Fletcher32,

    /// <summary>A checksum module by name (<see cref="ChecksumBlock.Module"/>): CRC catalogue, definition file or plugin.</summary>
    Module,
}

public enum ChecksumComplement
{
    None,

    /// <summary>Store the bitwise NOT of the result.</summary>
    Ones,

    /// <summary>Store the two's complement (negation), so data + checksum sums to zero.</summary>
    Twos,
}

internal static class ChecksumMath
{
    private static readonly uint[] Crc32Table = BuildCrc32Table();
    private static readonly uint[] Crc16Table = BuildCrc16Table();

    private static uint[] BuildCrc16Table()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i << 8;
            for (int k = 0; k < 8; k++) c = (c & 0x8000) != 0 ? (c << 1) ^ 0x1021 : c << 1;
            t[i] = c & 0xFFFF;
        }
        return t;
    }

    public static int ResultSize(ChecksumAlgorithm a) => a switch
    {
        ChecksumAlgorithm.Sum8 => 1,
        ChecksumAlgorithm.Sum16 or ChecksumAlgorithm.Crc16Ccitt or ChecksumAlgorithm.Fletcher16 => 2,
        _ => 4,
    };

    /// <summary>Computes the raw algorithm result over the concatenation of all ranges.</summary>
    public static uint Compute(ChecksumAlgorithm a, ReadOnlySpan<byte> data, IReadOnlyList<ByteRange> ranges, bool bigEndian, uint init)
    {
        switch (a)
        {
            case ChecksumAlgorithm.Sum8:
            case ChecksumAlgorithm.Sum8Wide:
            {
                uint s = init;
                foreach (var r in ranges)
                    foreach (byte b in data[r.Start..r.End]) s += b;
                return a == ChecksumAlgorithm.Sum8 ? s & 0xFF : s;
            }
            case ChecksumAlgorithm.Sum16:
            case ChecksumAlgorithm.Sum16Wide:
            case ChecksumAlgorithm.Sum32:
            case ChecksumAlgorithm.Xor32:
            {
                int w = a is ChecksumAlgorithm.Sum16 or ChecksumAlgorithm.Sum16Wide ? 2 : 4;
                uint s = init;
                foreach (var r in ranges)
                {
                    if (r.Length % w != 0)
                        throw new InvalidOperationException($"Range 0x{r.Start:X}-0x{r.End:X} is not a multiple of {w} bytes.");
                    for (int i = r.Start; i < r.End; i += w)
                    {
                        uint v = w == 2 ? ReadU16(data, i, bigEndian) : ReadU32(data, i, bigEndian);
                        s = a == ChecksumAlgorithm.Xor32 ? s ^ v : s + v;
                    }
                }
                return a == ChecksumAlgorithm.Sum16 ? s & 0xFFFF : s;
            }
            case ChecksumAlgorithm.Crc16Ccitt:
            {
                uint crc = init == 0 ? 0xFFFF : init & 0xFFFF;
                foreach (var r in ranges)
                    foreach (byte b in data[r.Start..r.End])
                        crc = ((crc << 8) ^ Crc16Table[((crc >> 8) ^ b) & 0xFF]) & 0xFFFF;
                return crc;
            }
            case ChecksumAlgorithm.Crc32:
            {
                uint crc = init == 0 ? 0xFFFFFFFF : init;
                foreach (var r in ranges)
                    foreach (byte b in data[r.Start..r.End])
                        crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
                return ~crc;
            }
            case ChecksumAlgorithm.Adler32:
            {
                uint s1 = init == 0 ? 1 : init & 0xFFFF, s2 = init == 0 ? 0 : init >> 16;
                foreach (var r in ranges)
                    foreach (byte b in data[r.Start..r.End]) { s1 = (s1 + b) % 65521; s2 = (s2 + s1) % 65521; }
                return (s2 << 16) | s1;
            }
            case ChecksumAlgorithm.Fletcher16:
            {
                uint s1 = init & 0xFF, s2 = (init >> 8) & 0xFF;
                foreach (var r in ranges)
                    foreach (byte b in data[r.Start..r.End]) { s1 = (s1 + b) % 255; s2 = (s2 + s1) % 255; }
                return (s2 << 8) | s1;
            }
            case ChecksumAlgorithm.Fletcher32:
            {
                uint s1 = init & 0xFFFF, s2 = init >> 16;
                foreach (var r in ranges)
                {
                    if (r.Length % 2 != 0) throw new InvalidOperationException($"Range 0x{r.Start:X}-0x{r.End:X} is not a multiple of 2 bytes.");
                    for (int i = r.Start; i < r.End; i += 2) { s1 = (s1 + ReadU16(data, i, bigEndian)) % 65535; s2 = (s2 + s1) % 65535; }
                }
                return (s2 << 16) | s1;
            }
            case ChecksumAlgorithm.Module:
                throw new InvalidOperationException("Module checksums are computed through ChecksumEngine.");
            default:
                throw new ArgumentOutOfRangeException(nameof(a));
        }
    }

    public static uint ReadU16(ReadOnlySpan<byte> d, int o, bool be) =>
        be ? (uint)(d[o] << 8 | d[o + 1]) : (uint)(d[o + 1] << 8 | d[o]);

    public static uint ReadU32(ReadOnlySpan<byte> d, int o, bool be) =>
        be ? (uint)(d[o] << 24 | d[o + 1] << 16 | d[o + 2] << 8 | d[o + 3])
           : (uint)(d[o + 3] << 24 | d[o + 2] << 16 | d[o + 1] << 8 | d[o]);

    private static uint[] BuildCrc32Table()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }
}
