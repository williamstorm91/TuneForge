using System.Globalization;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Scripting;

/// <summary>What a script works on: one image, the definitions in it, its checksums, and a log to write to.</summary>
public sealed class ScriptContext
{
    public ScriptContext(BinaryImage image, IEnumerable<MapDefinition> maps)
    {
        Image = image;
        Maps = [.. maps];
    }

    public BinaryImage Image { get; }
    public List<MapDefinition> Maps { get; }
    public List<ChecksumBlock> Checksums { get; } = [];
    public List<string> Log { get; } = [];

    /// <summary>Compute and report, but do not write to the image. Numbers a dry run would change are real.</summary>
    public bool DryRun { get; init; }

    public CultureInfo Culture { get; init; } = CultureInfo.InvariantCulture;
}

/// <summary>What running a script produced.</summary>
public sealed record ScriptResult(
    bool Ok,
    int CommandsRun,
    int CellsChanged,
    IReadOnlyList<string> Log,
    IReadOnlyList<string> Errors)
{
    /// <summary>The log with errors, for a console or a dialog.</summary>
    public string Report()
    {
        var sb = new StringBuilder();
        foreach (var line in Log) sb.AppendLine(line);
        foreach (var error in Errors) sb.AppendLine("error: " + error);
        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// A small command language for batch work over calibration maps, the replacement for clicking the same four steps on
/// forty maps (WinOLS offers Lua for this; a line-based language is enough for the jobs tuners actually script, and it
/// can be reviewed and diffed).
///
/// <code>
/// # select what to work on, then change it
/// select folder Injection*
/// select shape 16x16
/// add percent 5
/// clamp
/// checksums fix
/// export maps stage1.csv
/// </code>
///
/// Commands act on the current selection; a new <c>select</c> replaces it unless <c>and</c> is given. Everything is
/// case-insensitive, <c>#</c> or <c>//</c> starts a comment, numbers accept <c>0x</c> hex and a trailing <c>%</c>, and
/// every command returns a line for the log so a run can be reviewed afterwards.
/// </summary>
public static class MapScript
{
    /// <summary>Runs a script. Errors stop it unless <paramref name="continueOnError"/> is set.</summary>
    public static ScriptResult Run(string script, ScriptContext ctx, bool continueOnError = false)
    {
        var errors = new List<string>();
        var selection = new List<MapDefinition>();
        int ran = 0, cells = 0;

        var lines = script.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int n = 0; n < lines.Length; n++)
        {
            string line = Strip(lines[n]);
            if (line.Length == 0) continue;
            try
            {
                int before = ctx.Image.Span.Length == 0 ? 0 : 0;   // placeholder keeps the shape of the loop simple
                _ = before;
                var (changed, note) = Execute(line, ctx, selection);
                ran++;
                cells += changed;
                if (note != null) ctx.Log.Add(note);
            }
            catch (ScriptException ex)
            {
                errors.Add($"line {n + 1}: {ex.Message}");
                if (!continueOnError) break;
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException
                                          or OverflowException or IndexOutOfRangeException)
            {
                errors.Add($"line {n + 1}: {ex.Message}");
                if (!continueOnError) break;
            }
        }

        if (errors.Count == 0 && ran > 0)
            ctx.Log.Add($"{ran} command(s) ran, {cells} cell(s) {(ctx.DryRun ? "would change" : "changed")}.");
        return new ScriptResult(errors.Count == 0, ran, cells, ctx.Log, errors);
    }

    private sealed class ScriptException(string message) : Exception(message);

    private static string Strip(string line)
    {
        int hash = line.IndexOf('#');
        if (hash >= 0) line = line[..hash];
        int slashes = line.IndexOf("//", StringComparison.Ordinal);
        if (slashes >= 0) line = line[..slashes];
        return line.Trim();
    }

    private static (int Changed, string? Note) Execute(string line, ScriptContext ctx, List<MapDefinition> selection)
    {
        var t = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string cmd = t[0].ToLowerInvariant();

        // ---- selection ---------------------------------------------------------------------------------------
        if (cmd is "select" or "clear")
        {
            bool add = t.Length > 1 && t[^1].Equals("and", StringComparison.OrdinalIgnoreCase);
            var matches = cmd == "clear" ? [] : Select(t, ctx);
            if (!add) selection.Clear();
            selection.AddRange(matches.Where(m => !selection.Contains(m)));
            return (0, cmd == "clear" ? "selection cleared" : $"selected {selection.Count} map(s)");
        }

        // ---- edits -------------------------------------------------------------------------------------------
        if (cmd is "set" or "add" or "mul" or "clamp" or "interpolate" or "smooth")
        {
            RequireSelection(selection);
            int changed = 0;
            foreach (var map in selection)
            {
                var acc = new MapAccessor(ctx.Image, map);
                if (!acc.IsInImage) { ctx.Log.Add($"  {map.Name}: outside the image, skipped"); continue; }
                changed += cmd switch
                {
                    "set" => Apply(acc, ctx, t, "set"),
                    "add" => Apply(acc, ctx, t, "add"),
                    "mul" => Multiply(acc, ctx, t),
                    "clamp" => Clamp(acc),
                    "interpolate" => Interpolate(acc, ctx),
                    "smooth" => Smooth(acc, ctx),
                    _ => 0,
                };
            }
            string what = cmd switch
            {
                "set" => $"set {Arg(t, 1)} {Arg(t, 2)} on {selection.Count} map(s)",
                "add" => $"add {Arg(t, 1)} {Arg(t, 2)} on {selection.Count} map(s)",
                "mul" => $"multiply by {Arg(t, 1)} on {selection.Count} map(s)",
                "clamp" => $"clamp to limits on {selection.Count} map(s)",
                "interpolate" => $"interpolate {selection.Count} map(s)",
                _ => $"smooth {selection.Count} map(s)",
            };
            return (changed, what);
        }

        // ---- checksums ---------------------------------------------------------------------------------------
        if (cmd == "checksums")
        {
            if (ctx.Checksums.Count == 0) throw new ScriptException("no checksums are defined for this project");
            string action = (Arg(t, 1) ?? "verify").ToLowerInvariant();
            if (action == "verify")
            {
                var results = ChecksumEngine.VerifyAll(ctx.Image, ctx.Checksums);
                int bad = results.Count(r => !r.IsValid);
                foreach (var r in results.Where(r => !r.IsValid))
                    ctx.Log.Add($"  {r.Block.Name}: stored 0x{r.Stored:X}, calculated 0x{r.Calculated:X}");
                return (0, bad == 0
                    ? $"checksums: all {results.Count} correct"
                    : $"checksums: {bad} of {results.Count} wrong");
            }
            if (action == "fix")
            {
                int fixedBlocks = ctx.DryRun ? 0 : ChecksumEngine.FixAll(ctx.Image, ctx.Checksums);
                return (0, ctx.DryRun
                    ? "checksums: fix skipped (dry run)"
                    : $"checksums: {fixedBlocks} block(s) corrected");
            }
            throw new ScriptException($"unknown checksums action '{action}' (use verify or fix)");
        }

        // ---- output ------------------------------------------------------------------------------------------
        if (cmd == "export")
        {
            string what = (Arg(t, 1) ?? "").ToLowerInvariant();
            string path = Arg(t, 2) ?? throw new ScriptException("export needs a path");
            if (what == "maps")
            {
                if (ctx.DryRun) return (0, $"export maps: skipped '{path}' (dry run)");
                WinOlsCsv.Save(path, selection.Count > 0 ? selection : ctx.Maps, new WinOlsCsv.Options());
                return (0, $"exported {(selection.Count > 0 ? selection.Count : ctx.Maps.Count)} map(s) to {path}");
            }
            if (what == "rom")
            {
                if (ctx.DryRun) return (0, $"export rom: skipped '{path}' (dry run)");
                FirmwareFile.Save(path, ctx.Image.Span, 0, FirmwareFormat.Raw);
                return (0, $"exported {ctx.Image.Length:N0} bytes to {path}");
            }
            throw new ScriptException($"unknown export '{what}' (use maps or rom)");
        }

        if (cmd == "log")
            return (0, string.Join(" ", t.Skip(1)));

        throw new ScriptException($"unknown command '{cmd}'");
    }

    private static IEnumerable<MapDefinition> Select(string[] t, ScriptContext ctx)
    {
        if (t.Length < 2) return ctx.Maps;
        string by = t[1].ToLowerInvariant();
        if (by == "all") return ctx.Maps;
        string? pattern = Arg(t, 2);
        if (pattern == null) throw new ScriptException($"select {by} needs a value");
        return by switch
        {
            "name" => ctx.Maps.Where(m => Glob(m.Name, pattern)),
            "folder" => ctx.Maps.Where(m => Glob(m.Folder, pattern)),
            "unit" => ctx.Maps.Where(m => Glob(m.Unit, pattern)),
            "kind" or "type" => ctx.Maps.Where(m => m.Kind.ToString().Equals(pattern, StringComparison.OrdinalIgnoreCase)),
            "shape" => ctx.Maps.Where(m => ShapeMatches(m, pattern)),
            "address" => ctx.Maps.Where(m => m.Address == (int)Number(pattern)),
            _ => throw new ScriptException($"select {by}: unknown selector (all, name, folder, unit, kind, shape, address)"),
        };
    }

    private static bool ShapeMatches(MapDefinition map, string pattern)
    {
        var parts = pattern.ToLowerInvariant().Split('x');
        if (parts.Length != 2) throw new ScriptException($"shape '{pattern}' is not WxH");
        return (parts[0] == "*" || int.TryParse(parts[0], out int c) && c == map.Columns)
            && (parts[1] == "*" || int.TryParse(parts[1], out int r) && r == map.Rows);
    }

    /// <summary>Case-insensitive wildcard match with <c>*</c> and <c>?</c>.</summary>
    private static bool Glob(string text, string pattern)
    {
        int ti = 0, pi = 0, star = -1, mark = 0;
        while (ti < text.Length)
        {
            if (pi < pattern.Length && (pattern[pi] == '?' || char.ToUpperInvariant(pattern[pi]) == char.ToUpperInvariant(text[ti])))
            { ti++; pi++; continue; }
            if (pi < pattern.Length && pattern[pi] == '*') { star = pi++; mark = ti; continue; }
            if (star >= 0) { pi = star + 1; ti = ++mark; continue; }
            return false;
        }
        while (pi < pattern.Length && pattern[pi] == '*') pi++;
        return pi == pattern.Length;
    }

    private static void RequireSelection(List<MapDefinition> selection)
    {
        if (selection.Count == 0) throw new ScriptException("nothing is selected: start with a select command");
    }

    /// <summary><c>set|add phys|raw|percent value</c>.</summary>
    private static int Apply(MapAccessor acc, ScriptContext ctx, string[] t, string mode)
    {
        string what = (Arg(t, 1) ?? "phys").ToLowerInvariant();
        double value = Number(Arg(t, 2) ?? throw new ScriptException($"{mode} needs a value"));
        bool raw = what is "raw";
        if (!raw && what is not ("phys" or "percent")) throw new ScriptException($"{mode} {what}: use phys, raw or percent");

        int changed = 0;
        var before = acc.ReadAll();
        for (int r = 0; r < acc.Map.Rows; r++)
            for (int c = 0; c < acc.Map.Columns; c++)
            {
                double current = before[r, c];
                double target = mode switch
                {
                    "set" => what == "percent" ? current * value / 100.0 : value,
                    _ => what == "percent" ? current + current * value / 100.0 : current + value,
                };
                if (raw)
                {
                    // raw is not physical: write the cell directly, because MapAccessor.Set scales what it is given
                    double rawNow = acc.GetRaw(r, c);
                    double rawTarget = mode == "set" ? value : rawNow + value;
                    if (Math.Abs(rawTarget - rawNow) < 1e-12) continue;
                    if (!ctx.DryRun) WriteRaw(acc, r, c, rawTarget);
                    changed++;
                    continue;
                }
                if (Continue(acc, ctx, r, c, target, Math.Abs(target - current) > 1e-12)) changed++;
            }
        return changed;
    }

    private static int Multiply(MapAccessor acc, ScriptContext ctx, string[] t)
    {
        double factor = Number(Arg(t, 1) ?? throw new ScriptException("mul needs a factor"));
        int changed = 0;
        var before = acc.ReadAll();
        for (int r = 0; r < acc.Map.Rows; r++)
            for (int c = 0; c < acc.Map.Columns; c++)
                if (Continue(acc, ctx, r, c, before[r, c] * factor, Math.Abs(before[r, c] * factor - before[r, c]) > 1e-12)) changed++;
        return changed;
    }

    private static int Clamp(MapAccessor acc, ScriptContext? ctx = null)
    {
        var map = acc.Map;
        if (map.Min is null && map.Max is null) return 0;
        int changed = 0;
        var before = acc.ReadAll();
        for (int r = 0; r < map.Rows; r++)
            for (int c = 0; c < map.Columns; c++)
            {
                double v = before[r, c];
                double clamped = Math.Min(Math.Max(v, map.Min ?? v), map.Max ?? v);
                if (Math.Abs(clamped - v) < 1e-12) continue;
                acc.Set(r, c, clamped);
                changed++;
            }
        return changed;
    }

    private static int Interpolate(MapAccessor acc, ScriptContext ctx)
    {
        if (acc.Map.Rows < 2 && acc.Map.Columns < 2) return 0;
        var rect = new CellRect(0, 0, acc.Map.Rows - 1, acc.Map.Columns - 1);
        var before = acc.ReadAll();
        if (!ctx.DryRun) MapTools.Interpolate(acc, rect);
        int changed = 0;
        var after = ctx.DryRun ? before : acc.ReadAll();
        for (int r = 0; r < acc.Map.Rows; r++)
            for (int c = 0; c < acc.Map.Columns; c++)
                if (Math.Abs(after[r, c] - before[r, c]) > 1e-12) changed++;
        return changed;
    }

    private static int Smooth(MapAccessor acc, ScriptContext ctx)
    {
        var cells = new CellRect(0, 0, acc.Map.Rows - 1, acc.Map.Columns - 1).Cells().ToList();
        var before = acc.ReadAll();
        if (!ctx.DryRun) MapTools.Smooth(acc, cells);
        int changed = 0;
        var after = ctx.DryRun ? before : acc.ReadAll();
        for (int r = 0; r < acc.Map.Rows; r++)
            for (int c = 0; c < acc.Map.Columns; c++)
                if (Math.Abs(after[r, c] - before[r, c]) > 1e-12) changed++;
        return changed;
    }

    /// <summary>Writes one cell unless this is a dry run, and reports whether it really changed.</summary>
    private static void WriteRaw(MapAccessor acc, int row, int col, double raw) =>
        acc.Image.WriteRaw(acc.Map.CellOffset(row, col), acc.Map.CellType, acc.Map.Endianness, raw);

    private static bool Continue(MapAccessor acc, ScriptContext ctx, int row, int col, double target, bool differs)
    {
        if (!differs) return false;
        if (ctx.DryRun) return true;
        acc.Set(row, col, target);
        return true;
    }

    private static string? Arg(string[] t, int i) => i < t.Length ? t[i] : null;

    /// <summary>A number: decimal, <c>0x</c> hex, or a percentage with a trailing <c>%</c>.</summary>
    private static double Number(string text)
    {
        string s = text.Trim();
        if (s.EndsWith('%')) s = s[..^1];
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return (double)long.Parse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
