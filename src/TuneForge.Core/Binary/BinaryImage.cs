using System.Buffers.Binary;
using System.Security.Cryptography;

namespace TuneForge.Core.Binary;

/// <summary>A mutable ECU memory image (the contents of a .bin dump).</summary>
public sealed class BinaryImage
{
    private readonly byte[] _data;

    public BinaryImage(byte[] data) => _data = data ?? throw new ArgumentNullException(nameof(data));

    public static BinaryImage Load(string path) => new(File.ReadAllBytes(path));

    public int Length => _data.Length;

    /// <summary>Raised after any write, with the first offset and number of bytes changed.</summary>
    public event Action<int, int>? Changed;

    /// <summary>Undo history recording writes to this image (null = not recorded).</summary>
    public EditHistory? History { get; internal set; }

    public byte this[int offset]
    {
        get => _data[offset];
        set
        {
            byte[] old = [_data[offset]];
            _data[offset] = value;
            AfterWrite(offset, old);
        }
    }

    private void AfterWrite(int offset, byte[] old)
    {
        History?.Record(offset, old, _data.AsSpan(offset, old.Length).ToArray());
        Changed?.Invoke(offset, old.Length);
    }

    /// <summary>Writes without recording history (used by undo/redo itself).</summary>
    internal void WriteUnrecorded(int offset, ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(_data.AsSpan(offset));
        Changed?.Invoke(offset, bytes.Length);
    }

    public ReadOnlySpan<byte> Span => _data;

    public byte[] ToArray() => (byte[])_data.Clone();

    public BinaryImage Clone() => new(ToArray());

    public string Sha256() => Convert.ToHexString(SHA256.HashData(_data));

    public bool Contains(int offset, int length) => offset >= 0 && length >= 0 && offset + (long)length <= _data.Length;

    public void WriteBytes(int offset, ReadOnlySpan<byte> bytes)
    {
        EnsureRange(offset, bytes.Length);
        var old = _data.AsSpan(offset, bytes.Length).ToArray();
        bytes.CopyTo(_data.AsSpan(offset));
        AfterWrite(offset, old);
    }

    /// <summary>Reads one raw value (no scaling) as a double.</summary>
    public double ReadRaw(int offset, CellType type, Endianness endian)
    {
        EnsureRange(offset, type.Size());
        var s = _data.AsSpan(offset);
        bool big = endian == Endianness.Big;
        // Every arm is cast to double explicitly: otherwise the switch's common type would be float,
        // silently losing precision on 32-bit integers.
        return type switch
        {
            CellType.UInt8 => (double)s[0],
            CellType.Int8 => (double)(sbyte)s[0],
            CellType.UInt16 => (double)(big ? BinaryPrimitives.ReadUInt16BigEndian(s) : BinaryPrimitives.ReadUInt16LittleEndian(s)),
            CellType.Int16 => (double)(big ? BinaryPrimitives.ReadInt16BigEndian(s) : BinaryPrimitives.ReadInt16LittleEndian(s)),
            CellType.UInt32 => (double)(big ? BinaryPrimitives.ReadUInt32BigEndian(s) : BinaryPrimitives.ReadUInt32LittleEndian(s)),
            CellType.Int32 => (double)(big ? BinaryPrimitives.ReadInt32BigEndian(s) : BinaryPrimitives.ReadInt32LittleEndian(s)),
            CellType.Float32 => (double)(big ? BinaryPrimitives.ReadSingleBigEndian(s) : BinaryPrimitives.ReadSingleLittleEndian(s)),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
    }

    /// <summary>Writes one raw value. Integers are rounded and clamped to the type's range.</summary>
    public void WriteRaw(int offset, CellType type, Endianness endian, double value)
    {
        EnsureRange(offset, type.Size());
        var s = _data.AsSpan(offset);
        var old = s[..type.Size()].ToArray();
        bool big = endian == Endianness.Big;
        if (type != CellType.Float32)
            value = Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), type.MinRaw(), type.MaxRaw());

        switch (type)
        {
            case CellType.UInt8: s[0] = (byte)value; break;
            case CellType.Int8: s[0] = (byte)(sbyte)value; break;
            case CellType.UInt16:
                if (big) BinaryPrimitives.WriteUInt16BigEndian(s, (ushort)value); else BinaryPrimitives.WriteUInt16LittleEndian(s, (ushort)value);
                break;
            case CellType.Int16:
                if (big) BinaryPrimitives.WriteInt16BigEndian(s, (short)value); else BinaryPrimitives.WriteInt16LittleEndian(s, (short)value);
                break;
            case CellType.UInt32:
                if (big) BinaryPrimitives.WriteUInt32BigEndian(s, (uint)value); else BinaryPrimitives.WriteUInt32LittleEndian(s, (uint)value);
                break;
            case CellType.Int32:
                if (big) BinaryPrimitives.WriteInt32BigEndian(s, (int)value); else BinaryPrimitives.WriteInt32LittleEndian(s, (int)value);
                break;
            case CellType.Float32:
                if (big) BinaryPrimitives.WriteSingleBigEndian(s, (float)value); else BinaryPrimitives.WriteSingleLittleEndian(s, (float)value);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(type));
        }
        AfterWrite(offset, old);
    }

    private void EnsureRange(int offset, int length)
    {
        if (!Contains(offset, length))
            throw new ArgumentOutOfRangeException(nameof(offset), $"0x{offset:X} (+{length}) is outside the image (0x{_data.Length:X} bytes).");
    }
}
