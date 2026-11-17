using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Tests;

public class ImportTests
{
    [Theory]
    [InlineData("X", 1, 0)]
    [InlineData("X*0.75-40", 0.75, -40)]
    [InlineData("(X/2)+1", 0.5, 1)]
    [InlineData("0.1 * X + 3e1", 0.1, 30)]
    [InlineData("-X", -1, 0)]
    public void Linear_formulas_become_scaling(string expr, double factor, double offset)
    {
        var s = LinearExpression.ToScaling(expr);
        Assert.NotNull(s);
        Assert.Equal(factor, s.Factor, 9);
        Assert.Equal(offset, s.Offset, 9);
    }

    [Fact]
    public void Non_linear_formula_is_rejected()
    {
        Assert.Null(LinearExpression.ToScaling("X*X"));
    }

    private const string Xdf = """
        <?xml version="1.0" encoding="UTF-8"?>
        <XDFFORMAT version="1.60">
          <XDFHEADER>
            <BASEOFFSET offset="0" subtract="0" />
            <CATEGORY index="0x0" name="Torque" />
          </XDFHEADER>
          <XDFTABLE uniqueid="0x10" flags="0x0">
            <title>Driver wish</title>
            <description>Pedal to torque</description>
            <CATEGORYMEM index="0" category="1" />
            <XDFAXIS id="x" uniqueid="0x0">
              <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="0xFFE0" mmedelementsizebits="16" />
              <indexcount>16</indexcount>
              <MATH equation="X"><VAR id="X" /></MATH>
            </XDFAXIS>
            <XDFAXIS id="y" uniqueid="0x0">
              <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="0xFFC0" mmedelementsizebits="16" />
              <indexcount>16</indexcount>
              <MATH equation="X"><VAR id="X" /></MATH>
            </XDFAXIS>
            <XDFAXIS id="z">
              <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="0x10000" mmedelementsizebits="16" mmedrowcount="16" mmedcolcount="16" />
              <units>Nm</units>
              <MATH equation="X*0.1"><VAR id="X" /></MATH>
            </XDFAXIS>
          </XDFTABLE>
          <XDFTABLE uniqueid="0x11" flags="0x0">
            <title>Limiter curve</title>
            <XDFAXIS id="x" uniqueid="0x0"><indexcount>1</indexcount></XDFAXIS>
            <XDFAXIS id="y" uniqueid="0x0">
              <indexcount>4</indexcount>
              <LABEL index="0" value="1000" /><LABEL index="1" value="2000" /><LABEL index="2" value="3000" /><LABEL index="3" value="4000" />
            </XDFAXIS>
            <XDFAXIS id="z">
              <EMBEDDEDDATA mmedtypeflags="0x03" mmedaddress="0x20" mmedelementsizebits="16" mmedrowcount="4" mmedcolcount="1" />
              <MATH equation="X"><VAR id="X" /></MATH>
            </XDFAXIS>
          </XDFTABLE>
          <XDFCONSTANT uniqueid="0x20">
            <title>Vmax</title>
            <EMBEDDEDDATA mmedtypeflags="0x00" mmedaddress="0x40" mmedelementsizebits="8" />
            <MATH equation="X*2"><VAR id="X" /></MATH>
          </XDFCONSTANT>
        </XDFFORMAT>
        """;

    [Fact]
    public void Xdf_tables_constants_axes_and_categories()
    {
        var r = XdfImporter.Parse(Xdf);
        Assert.Empty(r.Warnings);
        Assert.Equal(3, r.Maps.Count);

        var map = r.Maps[0];
        Assert.Equal("Driver wish", map.Name);
        Assert.Equal("Torque", map.Folder);
        Assert.Equal((0x10000, 16, 16, CellType.UInt16, Endianness.Big), (map.Address, map.Rows, map.Columns, map.CellType, map.Endianness));
        Assert.Equal(0.1, map.Scaling.Factor, 9);
        var acc = new MapAccessor(new BinaryImage(TestData.Dump()), map);
        Assert.Equal(100.0, acc.Get(0, 0), 9);
        Assert.Equal(160, acc.XAxisValues()[15]);
        Assert.Equal(8000, acc.YAxisValues()[15]);

        var curve = r.Maps[1];
        Assert.Equal((1, 4), (curve.Rows, curve.Columns));      // N x 1 becomes a curve along X
        Assert.Equal((CellType.Int16, Endianness.Little), (curve.CellType, curve.Endianness));
        Assert.Equal(AxisSource.Fixed, curve.XAxis.Source);
        Assert.Equal([1000.0, 2000, 3000, 4000], curve.XAxis.FixedValues);

        var k = r.Maps[2];
        Assert.Equal((MapKind.Value, CellType.UInt8, 2.0), (k.Kind, k.CellType, k.Scaling.Factor));
    }

    private const string A2l = """
        ASAP2_VERSION 1 71
        /begin PROJECT P "test"
          /begin MODULE M ""
            /begin MOD_COMMON "" BYTE_ORDER MSB_FIRST /end MOD_COMMON
            /begin COMPU_METHOD CM_TORQUE "torque" RAT_FUNC "%6.1" "Nm"
              COEFFS 0 10 0 0 0 1
            /end COMPU_METHOD
            /begin COMPU_METHOD CM_RPM "rpm" LINEAR "%6.0" "1/min"
              COEFFS_LINEAR 1 0
            /end COMPU_METHOD
            /begin RECORD_LAYOUT RL_MAP_UW
              FNC_VALUES 1 UWORD ROW_DIR DIRECT
            /end RECORD_LAYOUT
            /begin RECORD_LAYOUT RL_AXIS_UW
              AXIS_PTS_X 1 UWORD INDEX_INCR DIRECT
            /end RECORD_LAYOUT
            /begin RECORD_LAYOUT RL_STD_CURVE
              NO_AXIS_PTS_X 1 UBYTE
              AXIS_PTS_X 2 UBYTE INDEX_INCR DIRECT
              FNC_VALUES 3 UBYTE ROW_DIR DIRECT
            /end RECORD_LAYOUT
            /begin AXIS_PTS AX_RPM "rpm axis" 0x8000FFE0 NO_INPUT_QUANTITY RL_AXIS_UW 0 CM_RPM 16 0 10000
            /end AXIS_PTS
            /begin AXIS_PTS AX_LOAD "load axis" 0x8000FFC0 NO_INPUT_QUANTITY RL_AXIS_UW 0 CM_RPM 16 0 10000
            /end AXIS_PTS
            /begin CHARACTERISTIC KFMIRL "torque map" MAP 0x80010000 RL_MAP_UW 0 CM_TORQUE 0 6553.5
              /begin AXIS_DESCR COM_AXIS NO_INPUT_QUANTITY CM_RPM 16 0 10000
                AXIS_PTS_REF AX_RPM
              /end AXIS_DESCR
              /begin AXIS_DESCR COM_AXIS NO_INPUT_QUANTITY CM_RPM 16 0 10000
                AXIS_PTS_REF AX_LOAD
              /end AXIS_DESCR
            /end CHARACTERISTIC
            /begin CHARACTERISTIC CURVE_STD "inline axis curve" CURVE 0x80000100 RL_STD_CURVE 0 NO_COMPU_METHOD 0 255
              /begin AXIS_DESCR STD_AXIS NO_INPUT_QUANTITY NO_COMPU_METHOD 4 0 255
              /end AXIS_DESCR
            /end CHARACTERISTIC
            /begin CHARACTERISTIC FIXCURVE "fixed axis" CURVE 0x80000200 RL_MAP_UW 0 NO_COMPU_METHOD 0 65535
              /begin AXIS_DESCR FIX_AXIS NO_INPUT_QUANTITY NO_COMPU_METHOD 3 0 100
                FIX_AXIS_PAR_DIST 10 5 3
              /end AXIS_DESCR
            /end CHARACTERISTIC
            /begin CHARACTERISTIC KONST "a value" VALUE 0x80000300 RL_MAP_UW 0 CM_TORQUE 0 100
            /end CHARACTERISTIC
            /begin GROUP Torque "torque functions"
              /begin REF_CHARACTERISTIC KFMIRL KONST /end REF_CHARACTERISTIC
            /end GROUP
          /end MODULE
        /end PROJECT
        """;

    [Fact]
    public void A2l_maps_axes_scaling_and_rebasing()
    {
        var r = A2lImporter.Parse(A2l, new A2lImporter.Options { ImageLength = 0x80000 });
        Assert.Equal(4, r.Maps.Count);
        Assert.Contains(r.Warnings, w => w.Contains("rebased"));

        var map = r.Maps.Single(m => m.Name == "KFMIRL");
        Assert.Equal("Torque", map.Folder);
        Assert.Equal((0x10000, 16, 16), (map.Address, map.Rows, map.Columns));
        Assert.Equal(0.1, map.Scaling.Factor, 9);                    // RAT_FUNC internal = 10*phys
        var acc = new MapAccessor(new BinaryImage(TestData.Dump()), map);
        Assert.Equal(100.0, acc.Get(0, 0), 9);
        Assert.Equal(160, acc.XAxisValues()[15]);
        Assert.Equal(8000, acc.YAxisValues()[15]);

        var std = r.Maps.Single(m => m.Name == "CURVE_STD");
        Assert.Equal(0x100 + 1 + 4, std.Address);                    // count byte + 4 axis points precede the values
        Assert.Equal((AxisSource.Image, 0x101, CellType.UInt8), (std.XAxis.Source, std.XAxis.Address, std.XAxis.CellType));

        var fix = r.Maps.Single(m => m.Name == "FIXCURVE");
        Assert.Equal([10.0, 15, 20], fix.XAxis.FixedValues);

        Assert.Equal(MapKind.Value, r.Maps.Single(m => m.Name == "KONST").Kind);
    }

    private const string A2lNonLinear = """
        /begin PROJECT P ""
          /begin MODULE M ""
            /begin MOD_COMMON "" BYTE_ORDER MSB_FIRST /end MOD_COMMON
            /begin COMPU_METHOD CM_TAB "temp" TAB_INTP "%6.1" "degC"
              COMPU_TAB_REF TAB_TEMP
            /end COMPU_METHOD
            /begin COMPU_TAB TAB_TEMP "" TAB_INTP 3
              0 -40  100 0  200 80
            /end COMPU_TAB
            /begin COMPU_METHOD CM_NOINTP "" TAB_NOINTP "%6.1" ""
              COMPU_TAB_REF TAB_TEMP
            /end COMPU_METHOD
            /begin COMPU_METHOD CM_INV "1/x" RAT_FUNC "%6.1" "ms"
              COEFFS 0 0 1000 0 1 0
            /end COMPU_METHOD
            /begin RECORD_LAYOUT RL_STD_CURVE
              NO_AXIS_PTS_X 1 UBYTE
              AXIS_PTS_X 2 UBYTE INDEX_INCR DIRECT
              FNC_VALUES 3 UBYTE ROW_DIR DIRECT
            /end RECORD_LAYOUT
            /begin RECORD_LAYOUT RL_STD_MAP
              NO_AXIS_PTS_X 1 UBYTE
              NO_AXIS_PTS_Y 2 UBYTE
              AXIS_PTS_X 3 UBYTE INDEX_INCR DIRECT
              AXIS_PTS_Y 4 UBYTE INDEX_INCR DIRECT
              FNC_VALUES 5 UBYTE COLUMN_DIR DIRECT
            /end RECORD_LAYOUT
            /begin CHARACTERISTIC TEMPCURVE "" CURVE 0x100 RL_STD_CURVE 0 CM_TAB -40 80
              /begin AXIS_DESCR STD_AXIS NO_INPUT_QUANTITY CM_INV 8 0 255
              /end AXIS_DESCR
            /end CHARACTERISTIC
            /begin CHARACTERISTIC SHORTMAP "" MAP 0x200 RL_STD_MAP 0 CM_NOINTP 0 255
              /begin AXIS_DESCR STD_AXIS NO_INPUT_QUANTITY NO_COMPU_METHOD 8 0 255
              /end AXIS_DESCR
              /begin AXIS_DESCR STD_AXIS NO_INPUT_QUANTITY NO_COMPU_METHOD 6 0 255
              /end AXIS_DESCR
            /end CHARACTERISTIC
          /end MODULE
        /end PROJECT
        """;

    [Fact]
    public void A2l_table_and_rational_conversions()
    {
        var r = A2lImporter.Parse(A2lNonLinear);
        Assert.DoesNotContain(r.Warnings, w => w.Contains("not supported"));
        var curve = r.Maps.Single(m => m.Name == "TEMPCURVE");
        Assert.Equal(-40, curve.Scaling.ToPhysical(0), 9);
        Assert.Equal(-20, curve.Scaling.ToPhysical(50), 9);   // interpolated
        Assert.Equal(40, curve.Scaling.ToPhysical(150), 9);
        Assert.Equal(80, curve.Scaling.ToPhysical(255), 9);    // clamped
        Assert.Equal(150, curve.Scaling.ToRaw(40), 9);
        Assert.Equal("degC", curve.Unit);

        // RAT_FUNC raw = 1000 / p  ->  p = 1000 / raw
        Assert.Equal(20, curve.XAxis.Scaling.ToPhysical(50), 9);
        Assert.Equal(50, curve.XAxis.Scaling.ToRaw(20), 9);

        var map = r.Maps.Single(m => m.Name == "SHORTMAP");
        Assert.Equal(-40, map.Scaling.ToPhysical(99), 9);      // no interpolation: nearest lower point
        Assert.Equal(0, map.Scaling.ToPhysical(100), 9);
        Assert.Equal(100, map.Scaling.ToRaw(10));              // snaps to a table point
    }

    [Fact]
    public void A2l_reads_axis_counts_from_the_image()
    {
        var img = new BinaryImage(new byte[0x400]);
        // curve: 3 of max 8 points, values directly after the 3 axis points
        img[0x100] = 3; img[0x101] = 10; img[0x102] = 20; img[0x103] = 30; img[0x104] = 7;
        // map: 4 x 2 of max 8 x 6
        img[0x200] = 4; img[0x201] = 2;

        var r = A2lImporter.Parse(A2lNonLinear, new A2lImporter.Options { ImageLength = img.Length, Image = img });
        var curve = r.Maps.Single(m => m.Name == "TEMPCURVE");
        Assert.Equal(3, curve.Columns);
        Assert.Equal(0x104, curve.Address);

        // The record layout is column-major, so the map is presented turned: rows are the slow-varying A2L X axis and
        // columns the fast-varying Y axis. The bytes touched are the same either way - only the presentation changes.
        var map = r.Maps.Single(m => m.Name == "SHORTMAP");
        Assert.Equal((2, 4), (map.Columns, map.Rows));
        Assert.Equal(0x206, map.XAxis.Address);
        Assert.Equal(0x202, map.YAxis.Address);
        Assert.Equal(0x208, map.Address);
        Assert.False(map.ColumnMajor);
        for (int row = 0; row < map.Rows; row++)
            for (int col = 0; col < map.Columns; col++)
                Assert.Equal(0x208 + row * map.Columns + col, map.CellOffset(row, col));

        // The standard reading, with the A2L's own X axis as the columns, is one option away and addresses the same bytes.
        var asWritten = A2lImporter.Parse(A2lNonLinear, new A2lImporter.Options
        {
            ImageLength = img.Length, Image = img, AxisOrder = A2lImporter.AxisOrder.XFirst,
        }).Maps.Single(m => m.Name == "SHORTMAP");
        Assert.Equal((4, 2), (asWritten.Columns, asWritten.Rows));
        Assert.True(asWritten.ColumnMajor);
        for (int row = 0; row < asWritten.Rows; row++)
            for (int col = 0; col < asWritten.Columns; col++)
                Assert.Equal(map.CellOffset(col, row), asWritten.CellOffset(row, col));

        // without the image the maximum sizes are used
        var noImg = A2lImporter.Parse(A2lNonLinear).Maps.Single(m => m.Name == "SHORTMAP");
        Assert.Equal((6, 8, 0x200 + 2 + 8 + 6), (noImg.Columns, noImg.Rows, noImg.Address));
    }

    [Fact]
    public void Non_linear_scaling_survives_a_project_round_trip()
    {
        var p = TuneForge.Core.Projects.Project.FromBinary(new byte[16], "t");
        p.Maps.Add(new MapDefinition { Name = "T", Scaling = Scaling.Identity with { TableRaw = [0, 10], TablePhysical = [5, 25], TableInterpolate = false } });
        using var ms = new MemoryStream();
        TuneForge.Core.Projects.ProjectFile.Save(p, ms);
        ms.Position = 0;
        var back = TuneForge.Core.Projects.ProjectFile.Load(ms);
        Assert.Equal(p.Maps[0].Scaling, back.Maps[0].Scaling);
        Assert.False(back.Maps[0].Scaling.IsLinear);
    }

    [Fact]
    public void Raw_steps_work_with_table_scaling_and_respect_limits()
    {
        var img = new BinaryImage(new byte[4]);
        img[0] = 100; img[1] = 199;
        var map = new MapDefinition { Columns = 2, CellType = CellType.UInt8, Max = 80,
            Scaling = Scaling.Identity with { TableRaw = [0, 100, 200], TablePhysical = [-40, 0, 80] } };
        var acc = new MapAccessor(img, map);
        acc.StepRaw([(0, 0), (0, 1)], 1);
        Assert.Equal(101, img[0]);
        Assert.Equal(200, img[1]);
        acc.StepRaw([(0, 1)], 1);   // past the table end the value stays 80, still within Max
        Assert.Equal(0.8, acc.Get(0, 0), 9);  // one raw step between 100 (0) and 200 (80)
    }
}
