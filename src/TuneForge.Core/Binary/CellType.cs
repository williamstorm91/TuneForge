namespace TuneForge.Core.Binary;

/// <summary>Storage type of a single value in the ECU image.</summary>
public enum CellType
{
    UInt8,
    Int8,
    UInt16,
    Int16,
    UInt32,
    Int32,
    Float32,
}

/// <summary>Byte order. "HiLo" in tuner jargon is big-endian, "LoHi" little-endian.</summary>
public enum Endianness
{
    Big,
    Little,
}

public static class CellTypeExtensions
{
    public static int Size(this CellType t) => t switch
    {
        CellType.UInt8 or CellType.Int8 => 1,
        CellType.UInt16 or CellType.Int16 => 2,
        CellType.UInt32 or CellType.Int32 or CellType.Float32 => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(t)),
    };

    public static bool IsSigned(this CellType t) =>
        t is CellType.Int8 or CellType.Int16 or CellType.Int32 or CellType.Float32;

    public static double MinRaw(this CellType t) => t switch
    {
        CellType.UInt8 or CellType.UInt16 or CellType.UInt32 => 0,
        CellType.Int8 => sbyte.MinValue,
        CellType.Int16 => short.MinValue,
        CellType.Int32 => int.MinValue,
        CellType.Float32 => float.MinValue,
        _ => throw new ArgumentOutOfRangeException(nameof(t)),
    };

    public static double MaxRaw(this CellType t) => t switch
    {
        CellType.UInt8 => byte.MaxValue,
        CellType.Int8 => sbyte.MaxValue,
        CellType.UInt16 => ushort.MaxValue,
        CellType.Int16 => short.MaxValue,
        CellType.UInt32 => uint.MaxValue,
        CellType.Int32 => int.MaxValue,
        CellType.Float32 => float.MaxValue,
        _ => throw new ArgumentOutOfRangeException(nameof(t)),
    };
}
