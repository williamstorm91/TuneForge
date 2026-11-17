using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The WinOLS map list CSV. The fixture is a file WinOLS wrote (the sample in the external reference data), so the
/// column names, the enum spellings and the two address columns are checked against the real thing rather than
/// against our own writer.
/// </summary>
public class WinOlsCsvTests
{
    private const string Sample = """
        Name;IdName;FolderName;Type;ViewMode;RWin;DataOrg;bReciprocal;bSigned;bDelta;bPercent;bOriginal;bOriginalValues;Columns;Rows;Radix;Comment;Precision;SkipBytes;LineSkipBytes;ValueRangeMin;ValueRangeMax;ValueRangeLock;Marker;Fieldvalues.Name;Fieldvalues.Unit;Fieldvalues.Factor;Fieldvalues.Offset;Fieldvalues.StartAddr.Cpu;Fieldvalues.StartAddr;AxisX.Name;AxisX.IdName;AxisX.Unit;AxisX.Factor;AxisX.Offset;AxisX.Radix;AxisX.bBackwards;AxisX.bReciprocal;AxisX.bSigned;AxisX.Precision;AxisX.DataSrc;AxisX.DataHeader;AxisX.DataAddr.Cpu;AxisX.DataAddr;AxisX.DataOrg;AxisX.SignatureByte;AxisX.SkipBytes;AxisY.Name;AxisY.IdName;AxisY.Unit;AxisY.Factor;AxisY.Offset;AxisY.Radix;AxisY.bBackwards;AxisY.bReciprocal;AxisY.bSigned;AxisY.Precision;AxisY.DataSrc;AxisY.DataHeader;AxisY.DataAddr.Cpu;AxisY.DataAddr;AxisY.DataOrg;AxisY.SignatureByte;AxisY.SkipBytes
        Test map A;TSTA;Folder1;eEinzel;eViewText;eBars;eByte;0;0;0;0;0;0;1;1;10;;2;0;0;;;0;1;val;-;1;0;$801000;$1000;;;;1;0;;;;;;eDataSrcNone;;;$0;;;;;;;1;0;;;;;;eDataSrcNone;;;$0;;;
        Test curve;TSTB;Folder1;eEindim;eViewText;eBars;eHiLo;0;1;0;0;0;0;4;1;10;;2;0;0;;;0;0;;-;0.1;0;$802000;$2000;;;;1;0;;;;;;eRom;;$803000;$3000;eByte;;;;;;1;0;;;;;;eDataSrcNone;;;$0;;;
        """;

    [Fact]
    public void ReadsTheMapsOfAWinolsExport()
    {
        var r = WinOlsCsv.Parse(Sample);
        Assert.Equal(2, r.Maps.Count);
        Assert.Empty(r.Warnings);

        var value = r.Maps.Single(m => m.Name == "TSTA");
        Assert.Equal("Test map A", value.Description);
        Assert.Equal("Folder1", value.Folder);
        Assert.Equal(MapKind.Value, value.Kind);
        Assert.Equal(0x1000, value.Address);
        Assert.Equal(CellType.UInt8, value.CellType);
        Assert.Equal("-", value.Unit);                 // Fieldvalues.Unit
        Assert.Equal(1.0, value.Scaling.Factor);
        Assert.Equal(1, value.CellCount);

        var curve = r.Maps.Single(m => m.Name == "TSTB");
        Assert.Equal(MapKind.Curve, curve.Kind);
        Assert.Equal(4, curve.Columns);
        Assert.Equal(0x2000, curve.Address);
        Assert.Equal(CellType.Int16, curve.CellType);   // eHiLo with bSigned
        Assert.Equal(Endianness.Big, curve.Endianness);
        Assert.Equal(0.1, curve.Scaling.Factor, 9);
        Assert.Equal(AxisSource.Image, curve.XAxis.Source);
        Assert.Equal(0x3000, curve.XAxis.Address);
        Assert.Equal(CellType.UInt8, curve.XAxis.CellType);
        Assert.Equal(AxisSource.Index, curve.YAxis.Source);
    }

    [Fact]
    public void WritesTheColumnsWinolsReadsBack()
    {
        var maps = WinOlsCsv.Parse(Sample).Maps;
        string text = WinOlsCsv.Format(maps);
        var first = text.Split('\n')[0].TrimEnd('\r');
        var original = Sample.Split('\n')[0].TrimEnd('\r');
        Assert.Equal(original, first);

        var again = WinOlsCsv.Parse(text);
        Assert.Equal(maps.Count, again.Maps.Count);
        for (int i = 0; i < maps.Count; i++)
        {
            var a = maps[i];
            var b = again.Maps[i];
            Assert.Equal(a.Name, b.Name);
            Assert.Equal(a.Description, b.Description);
            Assert.Equal(a.Folder, b.Folder);
            Assert.Equal(a.Address, b.Address);
            Assert.Equal(a.Columns, b.Columns);
            Assert.Equal(a.Rows, b.Rows);
            Assert.Equal(a.CellType, b.CellType);
            Assert.Equal(a.Endianness, b.Endianness);
            Assert.Equal(a.Scaling, b.Scaling);
            Assert.Equal(a.XAxis.Source, b.XAxis.Source);
            Assert.Equal(a.XAxis.Address, b.XAxis.Address);
            Assert.Equal(a.YAxis.Source, b.YAxis.Source);
        }
    }

    [Fact]
    public void WritesAddressesAsOffsetAndCpuAddress()
    {
        var map = new MapDefinition { Name = "M", Address = 0x1C05C, Columns = 16, Rows = 16 };
        string row = WinOlsCsv.Format([map]).Split('\n')[1];
        Assert.Contains(";$81C05C;$1C05C;", row);
    }

    [Fact]
    public void KeepsADescriptionThatContainsTheSeparator()
    {
        var map = new MapDefinition { Name = "M", Description = "Kennfeld; mit Semikolon", Address = 0x10 };
        var again = WinOlsCsv.Parse(WinOlsCsv.Format([map])).Maps.Single();
        Assert.Equal("Kennfeld; mit Semikolon", again.Description);
    }

    [Fact]
    public void WritesA2dInverseMapAsInverse()
    {
        var map = new MapDefinition { Name = "I", Columns = 8, Rows = 16, ColumnMajor = true };
        var again = WinOlsCsv.Parse(WinOlsCsv.Format([map])).Maps.Single();
        Assert.True(again.ColumnMajor);
        var dataRow = WinOlsCsv.Format([map]).Split((char)10)[1];
        Assert.Equal("eZweidimInv", dataRow.Split(';')[3]);
    }

    [Fact]
    public void ReportsRowsItCannotUse()
    {
        const string text = """
            Name;IdName;Type;DataOrg;Columns;Rows;Fieldvalues.StartAddr
            A;OK;eEinzel;eByte;1;1;$10
            B;NOADDR;eEinzel;eByte;1;1;
            C;BIG;eEinzel;eByte;9000;9000;$20
            """;
        var r = WinOlsCsv.Parse(text);
        Assert.Single(r.Maps);
        Assert.Equal(2, r.Warnings.Count);
        Assert.Contains(r.Warnings, w => w.Contains("NOADDR"));
        Assert.Contains(r.Warnings, w => w.Contains("BIG"));
    }

    [Fact]
    public void RejectsAnotherFile()
    {
        Assert.Throws<FormatException>(() => WinOlsCsv.Parse("a;b;c\n1;2;3\n"));
    }

    /// <summary>The CSV that shipped with the external reference data, if it is there.</summary>
    [Fact]
    public void ReadsTheSampleFileFromTheReferenceData()
    {
        string path = Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", "testdata", "external", "winolscsv", "sample.csv"]);
        if (!File.Exists(path)) return;
        var r = WinOlsCsv.Load(path);
        Assert.Equal(2, r.Maps.Count);
        Assert.Equal(["TSTA", "TSTB"], r.Maps.Select(m => m.Name));
        Assert.Equal([0x1000, 0x2000], r.Maps.Select(m => m.Address));
    }
}
