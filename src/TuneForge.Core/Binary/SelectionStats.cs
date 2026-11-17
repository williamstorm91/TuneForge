using TuneForge.Core.Checksums;

namespace TuneForge.Core.Binary;

/// <summary>Figures for a selected byte range: element statistics plus the common checksums of those bytes.</summary>
public sealed record SelectionStats(int Bytes, int Elements, double Min, double Max, double Average, uint Sum8, uint Sum16, uint Crc32)
{
    public static SelectionStats? Compute(BinaryImage image, int start, int end, CellType type, Endianness endian)
    {
        if (end <= start || !image.Contains(start, end - start)) return null;
        int size = type.Size(), n = (end - start) / size;
        double min = double.MaxValue, max = double.MinValue, sum = 0;
        for (int i = 0; i < n; i++)
        {
            double v = image.ReadRaw(start + i * size, type, endian);
            min = Math.Min(min, v); max = Math.Max(max, v); sum += v;
        }
        var range = new[] { new ByteRange(start, end) };
        var data = image.Span;
        uint s8 = ChecksumMath.Compute(ChecksumAlgorithm.Sum8Wide, data, range, true, 0);
        uint s16 = (end - start) % 2 == 0 ? ChecksumMath.Compute(ChecksumAlgorithm.Sum16Wide, data, range, endian == Endianness.Big, 0) : 0;
        uint crc = ChecksumMath.Compute(ChecksumAlgorithm.Crc32, data, range, true, 0);
        return new SelectionStats(end - start, n, n > 0 ? min : 0, n > 0 ? max : 0, n > 0 ? sum / n : 0, s8, s16, crc);
    }
}
