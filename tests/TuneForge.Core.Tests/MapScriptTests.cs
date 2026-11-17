using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Maps;
using TuneForge.Core.Scripting;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The scripting language over maps. The image is built field by field so every expected value is arithmetic, and the
/// dry run is checked to report what it would do without touching a byte - a script is a batch tool and a wrong one
/// must be visible before it runs.
/// </summary>
public class MapScriptTests
{
    private static BinaryImage Rom(out MapDefinition[] maps)
    {
        var data = new byte[0x400];
        // KF1: 4x4 8-bit at 0x100, raw 10..25, factor 0.5 → physical 5..12.5
        for (int i = 0; i < 16; i++) data[0x100 + i] = (byte)(10 + i);
        // KF2: 4x4 8-bit at 0x200, raw 100..115, physical 100..115 (identity)
        for (int i = 0; i < 16; i++) data[0x200 + i] = (byte)(100 + i);
        maps =
        [
            new MapDefinition { Name = "KF1", Folder = "Injection", Address = 0x100, Columns = 4, Rows = 4,
                                CellType = CellType.UInt8, Scaling = new Scaling(0.5, 0), Min = 1, Max = 20 },
            new MapDefinition { Name = "KF2", Folder = "Ignition", Address = 0x200, Columns = 4, Rows = 4,
                                CellType = CellType.UInt8, Scaling = Scaling.Identity, Min = 0, Max = 255 },
        ];
        return new BinaryImage(data);
    }

    private static ScriptResult Run(string script, BinaryImage image, MapDefinition[] maps, out ScriptContext ctx,
        bool dryRun = false)
    {
        ctx = new ScriptContext(image, maps) { DryRun = dryRun };
        return MapScript.Run(script, ctx);
    }

    [Fact]
    public void SelectByNameAndAddPercentChangesExactlyThoseMaps()
    {
        var image = Rom(out var maps);
        var result = Run("select name KF1\nadd percent 10", image, maps, out _);

        Assert.True(result.Ok, result.Report());
        Assert.Equal(16, result.CellsChanged);

        // raw 10 → physical 5.0 → +10% = 5.5 → raw 11
        Assert.Equal(11, image.ReadRaw(0x100, CellType.UInt8, Endianness.Big));
        Assert.Equal(100, image.ReadRaw(0x200, CellType.UInt8, Endianness.Big)); // KF2 untouched
    }

    [Fact]
    public void SelectByFolderAndClampRespectsTheMapLimits()
    {
        var image = Rom(out var maps);
        var result = Run("select folder Ignition\nadd phys 1000\nclamp", image, maps, out _);

        Assert.True(result.Ok, result.Report());
        // every cell of KF2 is driven to the limit and clamped there
        Assert.Equal(255, image.ReadRaw(0x200, CellType.UInt8, Endianness.Big));
        Assert.Equal(255, image.ReadRaw(0x20F, CellType.UInt8, Endianness.Big));
    }

    [Fact]
    public void SelectByShapeAndNameWildcardsWork()
    {
        var image = Rom(out var maps);
        Assert.Equal(2, Run("select shape 4x4", image, maps, out _).Ok ? 2 : 0);
        var both = Run("select shape 4x4\nadd raw 1", image, maps, out var ctx);
        Assert.Contains("2 map(s)", both.Report());
        var one = Run("select name KF* and\nselect name KF2", image, maps, out _);
        Assert.Contains("1 map(s)", one.Report());
    }

    [Fact]
    public void ADryRunReportsTheWorkWithoutWritingAnything()
    {
        var image = Rom(out var maps);
        var before = image.ToArray();
        var result = Run("select all\nadd percent 50", image, maps, out var ctx, dryRun: true);

        Assert.True(result.Ok, result.Report());
        Assert.Equal(32, result.CellsChanged);
        Assert.Equal(before, image.ToArray());          // not one byte changed
        Assert.Contains("would change", result.Report());
    }

    [Fact]
    public void SetRawAndSetPhysAreDifferentUnits()
    {
        var image = Rom(out var maps);
        Run("select name KF1\nset raw 20", image, maps, out _);
        Assert.Equal(20, image.ReadRaw(0x100, CellType.UInt8, Endianness.Big));

        Run("select name KF1\nset phys 2", image, maps, out _);
        Assert.Equal(4, image.ReadRaw(0x100, CellType.UInt8, Endianness.Big));   // 2 / 0.5
    }

    [Fact]
    public void ChecksumsAreVerifiedAndFixedWordsInTheScript()
    {
        var image = Rom(out var maps);
        var checks = new ChecksumBlock
        {
            Name = "sum", Algorithm = ChecksumAlgorithm.Sum8, Ranges = [new ByteRange(0, 0x400)],
            StoreAddress = 0x3F0, StoreSize = 4, Endianness = Endianness.Big,
        };
        var ctx = new ScriptContext(image, maps);
        ctx.Checksums.Add(checks);

        var verify = MapScript.Run("checksums verify", ctx);
        Assert.Contains("wrong", verify.Report());

        var fix = MapScript.Run("select all\nadd raw 1\nchecksums fix", ctx);
        Assert.True(fix.Ok, fix.Report());
        Assert.True(ChecksumEngine.Verify(image, checks).IsValid);
    }

    [Fact]
    public void AnUnknownCommandIsReportedWithItsLineNumber()
    {
        var image = Rom(out var maps);
        var result = Run("select all\nfrobnicate the maps\nselect all", image, maps, out _);

        Assert.False(result.Ok);
        Assert.Contains("line 2", result.Errors[0]);
        Assert.Contains("unknown command", result.Errors[0]);
        Assert.Equal(1, result.CommandsRun);      // it stopped at the bad line
    }

    [Fact]
    public void ContinueOnErrorRunsTheRestOfTheScript()
    {
        var image = Rom(out var maps);
        var ctx = new ScriptContext(image, maps);
        var result = MapScript.Run("frobnicate\nselect name KF2\nadd raw 1", ctx, continueOnError: true);

        Assert.False(result.Ok);
        Assert.Equal(2, result.CommandsRun);
        Assert.Equal(101, image.ReadRaw(0x200, CellType.UInt8, Endianness.Big));
    }

    [Fact]
    public void EditingWithoutASelectionIsRefused()
    {
        var image = Rom(out var maps);
        var result = Run("add percent 5", image, maps, out _);
        Assert.False(result.Ok);
        Assert.Contains("nothing is selected", result.Errors[0]);
    }

    [Fact]
    public void CommentsAndBlankLinesAreIgnored()
    {
        var image = Rom(out var maps);

        var script = """
            # a comment
            // another one

            select name KF2   # trailing comment
            add raw 2
            """;
        var result = Run(script, image, maps, out _);
        Assert.True(result.Ok, result.Report());
        Assert.Equal(102, image.ReadRaw(0x200, CellType.UInt8, Endianness.Big));
    }

    [Fact]
    public void InterpolateAndSmoothRunOverTheWholeMap()
    {
        var image = Rom(out var maps);
        var result = Run("select name KF2\ninterpolate", image, maps, out _);
        Assert.True(result.Ok, result.Report());
        // after bilinear interpolation over the corners 100 and 115, the top-left stays and the values rise smoothly
        Assert.Equal(100, image.ReadRaw(0x200, CellType.UInt8, Endianness.Big));

        var smooth = Run("select name KF2\nsmooth", image, maps, out _);
        Assert.True(smooth.Ok, smooth.Report());
    }

    [Fact]
    public void ExportWritesAMapListAndARom()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf_script_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var image = Rom(out var maps);
            string csv = Path.Combine(dir, "maps.csv"), bin = Path.Combine(dir, "out.bin");
            var result = Run($"select all\nexport maps {csv}\nexport rom {bin}", image, maps, out _);

            Assert.True(result.Ok, result.Report());
            Assert.True(File.Exists(csv));
            Assert.True(File.Exists(bin));
            Assert.Contains("KF1", File.ReadAllText(csv));
            Assert.Equal(image.Length, new FileInfo(bin).Length);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
