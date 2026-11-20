using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The "is anything outside its own range" check: a tune that ran past a map's declared minimum or maximum is invisible to
/// the checksums - they only care that the bytes are intact - so it needs a check of its own.
/// </summary>
public class MapLimitsTests
{
    private static BinaryImage Rom()
    {
        var data = new byte[0x400];
        for (int i = 0; i < 16; i++) data[0x100 + i] = (byte)(i * 20);        // 0,20,...,300
        return new BinaryImage(data);
    }

    [Fact]
    public void MapsThatStayInsideTheirRangeAreNotReported()
    {
        var map = new MapDefinition { Name = "KF1", Address = 0x100, Columns = 4, Rows = 4, CellType = CellType.UInt8, Min = 0, Max = 255 };

        Assert.Empty(MapLimits.Outside(Rom(), [map]));
    }

    [Fact]
    public void TheCellsOutsideTheRangeAreCountedWithTheirExtremes()
    {
        var map = new MapDefinition { Name = "KF1", Address = 0x100, Columns = 4, Rows = 4, CellType = CellType.UInt8, Min = 100, Max = 200 };

        var breach = Assert.Single(MapLimits.Outside(Rom(), [map]));

        // the bytes are 0,20,…,240 and then 4,24,44 (an 8-bit cell wraps past 255): eight below 100, two above 200
        Assert.Equal(10, breach.Cells);
        Assert.Equal(0, breach.Lowest);
        Assert.Equal(240, breach.Highest);
        Assert.Contains("KF1", breach.Describe(""));
    }

    [Fact]
    public void AMapWithoutLimitsIsNeverReported()
    {
        var map = new MapDefinition { Name = "KF1", Address = 0x100, Columns = 4, Rows = 4, CellType = CellType.UInt8 };

        Assert.Empty(MapLimits.Outside(Rom(), [map]));
    }
}
