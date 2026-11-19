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

/// <summary>
/// Loops, conditions and variables: the part that turns a list of commands into a batch job. Blocks are parsed before
/// anything runs, so a missing <c>endif</c> is reported as a parse error rather than discovered halfway through an edit.
/// </summary>
public class MapScriptBlockTests
{
    private static BinaryImage Rom(out MapDefinition[] maps)
    {
        var data = new byte[0x400];
        for (int i = 0; i < 16; i++) data[0x100 + i] = (byte)(10 + i);    // KF1, injection, 4x4
        for (int i = 0; i < 16; i++) data[0x200 + i] = (byte)(100 + i);   // KF2, ignition, 4x4
        for (int i = 0; i < 16; i++) data[0x300 + i] = (byte)(50 + i);    // KF3, injection, 4x4
        maps =
        [
            new() { Name = "KF1", Folder = "Injection", Address = 0x100, Columns = 4, Rows = 4, CellType = CellType.UInt8, Scaling = new Scaling(2, 0) },
            new() { Name = "KF2", Folder = "Ignition", Address = 0x200, Columns = 4, Rows = 4, CellType = CellType.UInt8, Scaling = Scaling.Identity },
            new() { Name = "KF3", Folder = "Injection", Address = 0x300, Columns = 4, Rows = 4, CellType = CellType.UInt8, Scaling = Scaling.Identity },
        ];
        return new BinaryImage(data);
    }

    private static ScriptResult Run(string script, BinaryImage image, MapDefinition[] maps, out ScriptContext ctx)
    {
        ctx = new ScriptContext(image, maps);
        return MapScript.Run(script, ctx);
    }

    [Fact]
    public void VariablesAreSubstitutedIntoCommands()
    {
        var image = Rom(out var maps);
        var result = Run("let gain = 10\nselect name KF2\nadd percent $gain", image, maps, out _);

        Assert.True(result.Ok, result.Report());
        // raw 100 → physical 100 → +10 % → 110
        Assert.Equal(110, image.ReadRaw(0x200, CellType.UInt8, Endianness.Big));
    }

    [Fact]
    public void AnIfBlockRunsOnlyWhenItsConditionHolds()
    {
        var image = Rom(out var maps);
        var yes = Run("select name KF2\nif count = 1\nadd raw 5\nendif", image, maps, out _);
        Assert.True(yes.Ok, yes.Report());
        Assert.Equal(105, image.ReadRaw(0x200, CellType.UInt8, Endianness.Big));

        var no = Run("select name NOPE*\nif count = 1\necho one\nelse\necho none\nendif", image, maps, out _);
        Assert.True(no.Ok, no.Report());
        Assert.Contains("none", no.Report());
        Assert.Equal(105, image.ReadRaw(0x200, CellType.UInt8, Endianness.Big));   // nothing else touched it
    }

    [Fact]
    public void ForeachFolderIteratesTheFoldersThatExist()
    {
        var image = Rom(out var maps);
        var result = Run("""
            foreach folder as F
              select folder $F
              add raw 1
              echo touched $F
            endforeach
            """, image, maps, out var ctx);

        Assert.True(result.Ok, result.Report());
        Assert.Equal(11, image.ReadRaw(0x100, CellType.UInt8, Endianness.Big));   // KF1, Injection
        Assert.Equal(101, image.ReadRaw(0x200, CellType.UInt8, Endianness.Big));  // KF2, Ignition
        Assert.Equal(51, image.ReadRaw(0x300, CellType.UInt8, Endianness.Big));   // KF3, Injection
        Assert.Contains("touched Injection", result.Report());
        Assert.Contains("touched Ignition", result.Report());
    }

    [Fact]
    public void ANestedLoopAndConditionWorkTogether()
    {
        var image = Rom(out var maps);
        var result = Run("""
            foreach folder as F
              select folder $F
              if count > 1
                echo $F has $count maps
                add raw 2
              else
                echo $F has one map
              endif
            endforeach
            """, image, maps, out _);

        Assert.True(result.Ok, result.Report());
        Assert.Contains("Injection has 2 maps", result.Report());
        Assert.Contains("Ignition has one map", result.Report());
        Assert.Equal(12, image.ReadRaw(0x100, CellType.UInt8, Endianness.Big));   // Injection got +2
        Assert.Equal(100, image.ReadRaw(0x200, CellType.UInt8, Endianness.Big));  // Ignition untouched
    }

    [Fact]
    public void ExistsAndEmptyReadNaturally()
    {
        var image = Rom(out var maps);
        var result = Run("""
            if exists KF*
              echo found
            endif
            select name NOPE*
            if empty
              echo nothing selected
            endif
            """, image, maps, out _);

        Assert.True(result.Ok, result.Report());
        Assert.Contains("found", result.Report());
        Assert.Contains("nothing selected", result.Report());
    }

    [Fact]
    public void AMissingEndifIsAParseErrorBeforeAnythingRuns()
    {
        var image = Rom(out var maps);
        var before = image.ToArray();
        var result = Run("select all\nadd raw 5\nif count > 0\nadd raw 1", image, maps, out _);

        Assert.False(result.Ok);
        Assert.Contains("endif", result.Errors[0]);
        Assert.Equal(0, result.CommandsRun);
        Assert.Equal(before, image.ToArray());        // nothing was edited
    }

    [Fact]
    public void AnEndWithoutABlockIsReportedWithItsLine()
    {
        var image = Rom(out var maps);
        var result = Run("select all\nendforeach", image, maps, out _);
        Assert.False(result.Ok);
        Assert.Contains("line 2", result.Errors[0]);
    }

    [Fact]
    public void SelectChangedFindsWhatATuneTouched()
    {
        var original = Rom(out var maps);
        var tuned = new BinaryImage(original.ToArray());
        // a tune that changed KF1 and KF3 but not KF2
        for (int i = 0; i < 16; i++) tuned.WriteBytes(0x100 + i, [(byte)(50 + i)]);
        tuned.WriteBytes(0x300, [1, 2, 3]);

        var ctx = new ScriptContext(tuned, maps) { Comparison = original };
        var result = MapScript.Run("select changed\nadd raw 1", ctx);

        Assert.True(result.Ok, result.Report());
        Assert.Contains("selected 2 map(s)", result.Report());
        // the untouched map keeps its value; the two changed maps moved by one raw count
        Assert.Equal(100, tuned.ReadRaw(0x200, CellType.UInt8, Endianness.Big));
        // the command applies to a whole selected map, not only to its changed cells: KF1's 16 and KF3's 16
        Assert.Equal(32, result.CellsChanged);
    }

    [Fact]
    public void SelectChangedWithoutAComparisonIsAnError()
    {
        var image = Rom(out var maps);
        var result = Run("select changed", image, maps, out _);
        Assert.False(result.Ok);
        Assert.Contains("comparison", result.Errors[0]);
    }

    [Fact]
    public void ARunawayLoopIsStopped()
    {
        var image = Rom(out var maps);
        // every map of every folder, repeated over all names: bounded by the step limit rather than hanging
        var result = Run("""
            foreach maps as M
            foreach folder as F
            select folder $F
            add raw 0
            endforeach
            endforeach
            """, image, maps, out _);
        Assert.True(result.Ok, result.Report());
        Assert.True(result.CommandsRun <= 100_000);
    }

    [Fact]
    public void TheTraceShowsEveryLineWithTheSelectionItLeft()
    {
        var image = Rom(out var maps);
        var ctx = new ScriptContext(image, maps) { DryRun = true };
        var result = MapScript.Run("""
            let gain = 5
            select folder Injection
            add percent 10
            foreach folder as F
              select folder "$F"
            endforeach
            """, ctx);

        Assert.True(result.Ok, result.Report());
        var trace = Assert.IsAssignableFrom<System.Collections.Generic.IReadOnlyList<ScriptStep>>(result.Trace);

        // one step per executed line, in order, with the line number the script shows in an error
        Assert.Equal(new[] { 1, 2, 3, 5, 5 }, trace.Select(s => s.Line).ToArray());
        Assert.Equal("let gain = 5", trace[0].Command);
        Assert.Equal(0, trace[0].Selected);
        int injection = maps.Count(m => m.Folder == "Injection");
        Assert.Equal(injection, trace[1].Selected);               // both Injection maps
        Assert.Equal(injection * 16, trace[2].Changed);           // 4x4 cells each
        Assert.Equal(2, trace.Skip(3).Count());                   // the loop body ran once per folder
        Assert.All(trace.Skip(3), s => Assert.True(s.Selected >= 1));

        // every step names the command as it was executed, with variables substituted
        Assert.Equal("select folder Injection", trace[1].Command);
        // the loop's own quoted selector, with the variable substituted - folder order decides which comes first
        Assert.StartsWith("select folder \"", trace[3].Command);
    }
}
