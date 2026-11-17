using System.Text.Json.Serialization;
using TuneForge.Core.Binary;

namespace TuneForge.Core.Checksums;

/// <summary>Byte range, end exclusive.</summary>
public readonly record struct ByteRange(int Start, int End)
{
    [JsonIgnore] public int Length => End - Start;
}

/// <summary>
/// One checksum in the image: which bytes it covers, how it is computed and where it is stored.
/// The stored value's own bytes (and its complement copy) are skipped automatically if a range covers them.
/// </summary>
public sealed class ChecksumBlock
{
    public string Name { get; set; } = "";
    public ChecksumAlgorithm Algorithm { get; set; } = ChecksumAlgorithm.Sum16;
    public List<ByteRange> Ranges { get; set; } = [];
    public int StoreAddress { get; set; }
    public Endianness Endianness { get; set; } = Endianness.Big;
    public ChecksumComplement Complement { get; set; } = ChecksumComplement.None;
    public uint InitialValue { get; set; }

    /// <summary>Bytes the stored value occupies (1, 2 or 4). 0 = the algorithm's natural size.</summary>
    public int StoreSize { get; set; }

    /// <summary>Name of the checksum module when <see cref="Algorithm"/> is <see cref="ChecksumAlgorithm.Module"/>.</summary>
    public string? Module { get; set; }

    /// <summary>Optional address of a second copy holding the bitwise NOT of the value (checksum + inverse pairs).</summary>
    public int? ComplementAddress { get; set; }

    /// <summary>
    /// Count the stored value's own bytes instead of cutting them out of the range. Off by default, because a block
    /// that covers its own result would otherwise depend on itself. ME7 needs it on for the two blocks whose
    /// value/~value pair sits inside their own range: a value and its complement add up to 0xFFFFFFFF whatever the
    /// value is, so the sum does not depend on itself and the ECU - like me7sum - simply adds every word.
    /// </summary>
    public bool IncludeStoredBytes { get; set; }

    [JsonIgnore]
    public int ResultSize => StoreSize is 1 or 2 or 4 ? StoreSize
        : Algorithm == ChecksumAlgorithm.Module ? ChecksumModules.Get(Module ?? "")?.ResultSize ?? 4
        : ChecksumMath.ResultSize(Algorithm);

    /// <summary>Algorithm name for display: the module name for module checksums.</summary>
    [JsonIgnore] public string AlgorithmName => Algorithm == ChecksumAlgorithm.Module ? Module ?? "(module)" : Algorithm.ToString();

    [JsonIgnore] public uint Mask => ResultSize switch { 1 => 0xFFu, 2 => 0xFFFFu, _ => 0xFFFFFFFFu };

    public ChecksumBlock Clone() => new()
    {
        Name = Name, Algorithm = Algorithm, Ranges = [.. Ranges], StoreAddress = StoreAddress, Endianness = Endianness,
        Complement = Complement, InitialValue = InitialValue, StoreSize = StoreSize, ComplementAddress = ComplementAddress,
        Module = Module, IncludeStoredBytes = IncludeStoredBytes,
    };
}

public sealed record ChecksumResult(ChecksumBlock Block, uint Stored, uint Calculated, bool ComplementOk = true)
{
    public bool IsValid => Stored == Calculated && ComplementOk;
}

public static class ChecksumEngine
{
    public static uint Calculate(BinaryImage image, ChecksumBlock block)
    {
        var ranges = EffectiveRanges(block);
        foreach (var r in ranges)
            if (!image.Contains(r.Start, r.Length))
                throw new InvalidOperationException($"Checksum '{block.Name}': range 0x{r.Start:X}-0x{r.End:X} is outside the image.");

        bool be = block.Endianness == Endianness.Big;
        uint v;
        if (block.Algorithm == ChecksumAlgorithm.Module)
        {
            var module = ChecksumModules.Get(block.Module ?? "")
                ?? throw new InvalidOperationException($"Checksum '{block.Name}': module '{block.Module}' is not installed.");
            v = module.Compute(image.Span, ranges, be, block.InitialValue);
        }
        else v = ChecksumMath.Compute(block.Algorithm, image.Span, ranges, be, block.InitialValue);
        v = block.Complement switch
        {
            ChecksumComplement.Ones => ~v,
            ChecksumComplement.Twos => (uint)-(int)v,
            _ => v,
        };
        return v & block.Mask;
    }

    private static uint ReadAt(BinaryImage image, int address, int size, bool be)
    {
        if (!image.Contains(address, size))
            throw new InvalidOperationException($"Stored checksum at 0x{address:X} is outside the image.");
        var span = image.Span;
        return size switch
        {
            1 => span[address],
            2 => ChecksumMath.ReadU16(span, address, be),
            _ => ChecksumMath.ReadU32(span, address, be),
        };
    }

    public static uint ReadStored(BinaryImage image, ChecksumBlock block) =>
        ReadAt(image, block.StoreAddress, block.ResultSize, block.Endianness == Endianness.Big);

    public static ChecksumResult Verify(BinaryImage image, ChecksumBlock block)
    {
        uint calc = Calculate(image, block);
        uint stored = ReadStored(image, block);
        bool compOk = block.ComplementAddress is not { } ca
            || ReadAt(image, ca, block.ResultSize, block.Endianness == Endianness.Big) == (~calc & block.Mask);
        return new ChecksumResult(block, stored, calc, compOk);
    }

    public static List<ChecksumResult> VerifyAll(BinaryImage image, IEnumerable<ChecksumBlock> blocks) =>
        blocks.Select(b => Verify(image, b)).ToList();

    /// <summary>
    /// Recalculates and writes every block. Returns how many blocks had to be corrected.
    ///
    /// Repeats until a whole pass changes nothing, because checksums nest: a block of a ME7 multipoint table covers the
    /// stored values of the other blocks in that table, so writing them changes its own sum. Each pass settles one
    /// level of that nesting, and the value/~value pairs make a block that covers its own result independent of it.
    /// </summary>
    public static int FixAll(BinaryImage image, IEnumerable<ChecksumBlock> blocks)
    {
        var list = blocks as IList<ChecksumBlock> ?? [.. blocks];
        var corrected = new HashSet<ChecksumBlock>();
        for (int pass = 0; pass < list.Count + 2; pass++)
        {
            int changedThisPass = 0;
            foreach (var b in list)
            {
                var res = Verify(image, b);
                if (res.IsValid) continue;
                CellType t = b.ResultSize switch { 1 => CellType.UInt8, 2 => CellType.UInt16, _ => CellType.UInt32 };
                image.WriteRaw(b.StoreAddress, t, b.Endianness, res.Calculated);
                if (b.ComplementAddress is { } ca) image.WriteRaw(ca, t, b.Endianness, ~res.Calculated & b.Mask);
                corrected.Add(b);
                changedThisPass++;
            }
            if (changedThisPass == 0) break;
        }
        return corrected.Count;
    }

    /// <summary>The block's ranges with the bytes of its own stored value (and complement copy) cut out.</summary>
    public static List<ByteRange> EffectiveRanges(ChecksumBlock block)
    {
        if (block.IncludeStoredBytes) return [.. block.Ranges];
        var holes = new List<ByteRange> { new(block.StoreAddress, block.StoreAddress + block.ResultSize) };
        if (block.ComplementAddress is { } ca) holes.Add(new(ca, ca + block.ResultSize));
        var result = new List<ByteRange>(block.Ranges);
        foreach (var hole in holes)
        {
            var next = new List<ByteRange>();
            foreach (var r in result)
            {
                if (hole.End <= r.Start || hole.Start >= r.End) { next.Add(r); continue; }
                if (r.Start < hole.Start) next.Add(new ByteRange(r.Start, hole.Start));
                if (hole.End < r.End) next.Add(new ByteRange(hole.End, r.End));
            }
            result = next;
        }
        return result;
    }
}
