using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Tests;

public class FormulaTests
{
    [Theory]
    [InlineData("X1*0.75-40", 100, 35)]
    [InlineData("2^3^2", 0, 512)]             // right-associative
    [InlineData("-2^2", 0, -4)]
    [InlineData("2**10", 0, 1024)]
    [InlineData("sqrt(x)*2 + pow(2, 3)", 16, 16)]
    [InlineData("0x10 * X", 2, 32)]
    [InlineData("1.5e2 + X", 1, 151)]
    [InlineData("max(X, 10) - min(X, 10)", 4, 6)]
    [InlineData("round(X / 3)", 5, 2)]
    [InlineData("exp(ln(X))", 7, 7)]
    public void Evaluates(string f, double x, double expected) =>
        Assert.Equal(expected, Formula.Evaluate(f, x), 9);

    [Theory]
    [InlineData("X*")]
    [InlineData("(X+1")]
    [InlineData("foo(X)")]
    [InlineData("pow(X)")]
    public void Rejects_bad_formulas(string f) => Assert.False(Formula.TryValidate(f, out _));

    [Fact]
    public void Formula_scaling_inverts_numerically_or_with_the_given_inverse()
    {
        var s = Scaling.Identity with { Formula = "X*X/100" };
        Assert.False(s.IsLinear);
        Assert.Equal(25, s.ToPhysical(50), 9);
        Assert.Equal(50, s.ToRaw(25), 6);
        var withInv = s with { FormulaInverse = "sqrt(X*100)" };
        Assert.Equal(50, withInv.ToRaw(25), 9);
        Assert.Equal("formula X*X/100", s.Describe());
    }

    [Fact]
    public void Xdf_non_linear_equation_becomes_a_formula()
    {
        const string xdf = """
            <XDFFORMAT version="1.60">
              <XDFHEADER><BASEOFFSET offset="0" subtract="0" /></XDFHEADER>
              <XDFCONSTANT uniqueid="0x1">
                <title>Lambda</title>
                <EMBEDDEDDATA mmedaddress="0x10" mmedelementsizebits="8" />
                <MATH equation="X*X/100"><VAR id="X" /></MATH>
              </XDFCONSTANT>
            </XDFFORMAT>
            """;
        var path = Path.Combine(Path.GetTempPath(), $"tf_{Guid.NewGuid():N}.xdf");
        File.WriteAllText(path, xdf);
        try
        {
            var r = XdfImporter.Load(path);
            var k = Assert.Single(r.Maps);
            Assert.Equal("X*X/100", k.Scaling.Formula);
            Assert.DoesNotContain(r.Warnings, w => w.Contains("Lambda"));
        }
        finally { File.Delete(path); }
    }

    private const string A2l = """
        /begin PROJECT P ""
          /begin MODULE M ""
            /begin COMPU_METHOD CM_FORM "" FORM "%6.2" "bar"
              /begin FORMULA "X1*X1/1000 + 1"
                FORMULA_INV "sqrt((X1-1)*1000)"
              /end FORMULA
            /end COMPU_METHOD
            /begin COMPU_METHOD CM_ONOFF "" TAB_VERB "%d" ""
              COMPU_TAB_REF VT_ONOFF
            /end COMPU_METHOD
            /begin COMPU_VTAB VT_ONOFF "" TAB_VERB 2
              0 "off" 1 "on"
            /end COMPU_VTAB
            /begin RECORD_LAYOUT RL_B FNC_VALUES 1 UBYTE ROW_DIR DIRECT /end RECORD_LAYOUT
            /begin CHARACTERISTIC BOOST "" VALUE 0x10 RL_B 0 CM_FORM 0 100 /end CHARACTERISTIC
            /begin CHARACTERISTIC SWITCH "" VALUE 0x11 RL_B 0 CM_ONOFF 0 1 /end CHARACTERISTIC
          /end MODULE
        /end PROJECT
        """;

    [Fact]
    public void A2l_form_and_verbal_tables()
    {
        var r = A2lImporter.Parse(A2l);
        Assert.DoesNotContain(r.Warnings, w => w.Contains("not supported"));
        var boost = r.Maps.Single(m => m.Name == "BOOST").Scaling;
        Assert.Equal(1.1, boost.ToPhysical(10), 9);
        Assert.Equal(10, boost.ToRaw(1.1), 9);
        Assert.Equal("sqrt((X1-1)*1000)", boost.FormulaInverse);

        var sw = r.Maps.Single(m => m.Name == "SWITCH").Scaling;
        Assert.Equal("on", sw.LabelFor(1));
        Assert.Equal("off", sw.LabelFor(0));
        Assert.Null(sw.LabelFor(2));
        Assert.Equal(1, sw.ToPhysical(1));

        var img = new BinaryImage(new byte[0x20]) { [0x11] = 1 };
        Assert.Equal(1, new MapAccessor(img, r.Maps.Single(m => m.Name == "SWITCH")).Get(0, 0));
    }

    [Fact]
    public void Formula_and_labels_survive_a_project_round_trip()
    {
        var p = TuneForge.Core.Projects.Project.FromBinary(new byte[16], "t");
        p.Maps.Add(new MapDefinition { Name = "F", Scaling = Scaling.Identity with { Formula = "X/2", Labels = [new(0, "off")] } });
        using var ms = new MemoryStream();
        TuneForge.Core.Projects.ProjectFile.Save(p, ms);
        ms.Position = 0;
        Assert.Equal(p.Maps[0].Scaling, TuneForge.Core.Projects.ProjectFile.Load(ms).Maps[0].Scaling);
    }
}
