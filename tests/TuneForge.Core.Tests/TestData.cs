using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Tests;

/// <summary>
/// Mirrors the synthetic dump used in the WinOLS experiments (D:\Winols\testdata\base.bin):
/// 16x16 16-bit big-endian map at 0x10000 = 1000 + 40*row + 25*col, X axis at 0xFFE0 = 10..160, Y axis at 0xFFC0 = 500..8000.
/// </summary>
internal static class TestData
{
    public static byte[] Dump()
    {
        var b = new byte[0x80000];
        uint x = 12345;
        for (int i = 0; i < b.Length; i++)
        {
            x = (uint)(((ulong)x * 1103515245 + 12345) % 4294967296);
            b[i] = (byte)((x >> 16) & 0xFF);
        }
        var img = new BinaryImage(b);
        for (int i = 0; i < 16; i++)
        {
            img.WriteRaw(0xFFC0 + 2 * i, CellType.UInt16, Endianness.Big, 500 * (i + 1));
            img.WriteRaw(0xFFE0 + 2 * i, CellType.UInt16, Endianness.Big, 10 * (i + 1));
        }
        for (int r = 0; r < 16; r++)
            for (int c = 0; c < 16; c++)
                img.WriteRaw(0x10000 + 2 * (r * 16 + c), CellType.UInt16, Endianness.Big, 1000 + r * 40 + c * 25);
        return img.ToArray();
    }

    public static MapDefinition TestMap() => new()
    {
        Name = "TestMap16x16",
        Address = 0x10000,
        Columns = 16,
        Rows = 16,
        CellType = CellType.UInt16,
        Endianness = Endianness.Big,
        XAxis = new AxisDefinition { Source = AxisSource.Image, Address = 0xFFE0, CellType = CellType.UInt16 },
        YAxis = new AxisDefinition { Source = AxisSource.Image, Address = 0xFFC0, CellType = CellType.UInt16 },
    };
}
