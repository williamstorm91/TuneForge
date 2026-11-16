using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Tests;

public class BinaryAndMapTests
{
    [Theory]
    [InlineData(CellType.UInt16, Endianness.Big, new byte[] { 0x12, 0x34 }, 0x1234)]
    [InlineData(CellType.UInt16, Endianness.Little, new byte[] { 0x12, 0x34 }, 0x3412)]
    [InlineData(CellType.Int16, Endianness.Big, new byte[] { 0xFF, 0xFE }, -2)]
    [InlineData(CellType.Int8, Endianness.Big, new byte[] { 0x80 }, -128)]
    [InlineData(CellType.UInt32, Endianness.Big, new byte[] { 0x80, 0, 0, 1 }, 2147483649.0)]
    public void ReadRaw_decodes_types_and_byte_order(CellType t, Endianness e, byte[] bytes, double expected)
    {
        var img = new BinaryImage(bytes);
        Assert.Equal(expected, img.ReadRaw(0, t, e));
    }

    [Fact]
    public void WriteRaw_rounds_and_clamps_integers()
    {
        var img = new BinaryImage(new byte[4]);
        img.WriteRaw(0, CellType.UInt8, Endianness.Big, 300);
        img.WriteRaw(1, CellType.Int8, Endianness.Big, -200);
        img.WriteRaw(2, CellType.UInt16, Endianness.Little, 2.5);
        Assert.Equal(255, img.ReadRaw(0, CellType.UInt8, Endianness.Big));
        Assert.Equal(-128, img.ReadRaw(1, CellType.Int8, Endianness.Big));
        Assert.Equal(3, img.ReadRaw(2, CellType.UInt16, Endianness.Little));
    }

    [Fact]
    public void Float32_round_trips()
    {
        var img = new BinaryImage(new byte[4]);
        img.WriteRaw(0, CellType.Float32, Endianness.Big, 13.25);
        Assert.Equal(13.25, img.ReadRaw(0, CellType.Float32, Endianness.Big));
    }

    [Fact]
    public void Writes_outside_image_throw()
    {
        var img = new BinaryImage(new byte[2]);
        Assert.Throws<ArgumentOutOfRangeException>(() => img.WriteRaw(1, CellType.UInt16, Endianness.Big, 1));
    }

    [Fact]
    public void MapAccessor_reads_known_map_and_axes()
    {
        var acc = new MapAccessor(new BinaryImage(TestData.Dump()), TestData.TestMap());
        Assert.Equal(1000, acc.Get(0, 0));
        Assert.Equal(1000 + 40 * 3 + 25 * 5, acc.Get(3, 5));
        Assert.Equal(1975, acc.Get(15, 15));
        Assert.Equal(Enumerable.Range(1, 16).Select(i => 10.0 * i), acc.XAxisValues());
        Assert.Equal(Enumerable.Range(1, 16).Select(i => 500.0 * i), acc.YAxisValues());
    }

    [Fact]
    public void Scaling_applies_both_ways()
    {
        var map = TestData.TestMap();
        map.Scaling = new Scaling(0.1, -40);
        var acc = new MapAccessor(new BinaryImage(TestData.Dump()), map);
        Assert.Equal(1000 * 0.1 - 40, acc.Get(0, 0), 9);
        double stored = acc.Set(0, 0, 75.04);
        Assert.Equal(75.0, stored, 9);                // quantised to the 0.1 raw step
        Assert.Equal(1150, acc.GetRaw(0, 0));
    }

    [Fact]
    public void Column_major_maps_index_down_columns()
    {
        var map = TestData.TestMap();
        map.ColumnMajor = true;
        var acc = new MapAccessor(new BinaryImage(TestData.Dump()), map);
        // Memory cell index 1 is now (row 1, col 0).
        Assert.Equal(1025, acc.Get(1, 0));
    }

    [Theory]
    [InlineData(CellOperation.Set, 1200, 1200)]
    [InlineData(CellOperation.Add, 10, 1010)]
    [InlineData(CellOperation.Percent, 10, 1100)]
    [InlineData(CellOperation.Multiply, 0.5, 500)]
    public void Apply_operations(CellOperation op, double operand, double expected)
    {
        var acc = new MapAccessor(new BinaryImage(TestData.Dump()), TestData.TestMap());
        acc.Apply([(0, 0)], op, operand);
        Assert.Equal(expected, acc.Get(0, 0));
        Assert.Equal(1025, acc.Get(0, 1)); // untouched neighbour
    }

    [Fact]
    public void Min_max_limits_are_enforced()
    {
        var map = TestData.TestMap();
        map.Max = 1500;
        var acc = new MapAccessor(new BinaryImage(TestData.Dump()), map);
        Assert.Equal(1500, acc.Set(0, 0, 9999));
    }
}
