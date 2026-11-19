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

    /// <summary>One entry per executed line, in order - the step trace a debugger would show.</summary>
    public List<ScriptStep> Steps { get; } = [];

    /// <summary>Compute and report, but do not write to the image. Numbers a dry run would change are real.</summary>
    public bool DryRun { get; init; }

    /// <summary>
    /// The image to compare against, for <c>select changed</c>. The app passes the comparison version (or the original when
    /// none is chosen), so a script can act on "what this tune touched" rather than on a name pattern.
    /// </summary>
    public BinaryImage? Comparison { get; init; }

    public CultureInfo Culture { get; init; } = CultureInfo.InvariantCulture;
}

/// <summary>
/// One executed line: what it was, how many maps it left selected and how many cells it changed. A script that edits the
/// wrong selection is the usual mistake, and this is the record that shows which line did it.
/// </summary>
public sealed record ScriptStep(int Line, string Command, int Selected, int Changed, string? Note = null);

/// <summary>What running a script produced.</summary>
public sealed record ScriptResult(
    bool Ok,
    int CommandsRun,
    int CellsChanged,
    IReadOnlyList<string> Log,
    IReadOnlyList<string> Errors,
    IReadOnlyList<ScriptStep>? Trace = null)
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
/// # plain commands act on the selection
/// select folder Injection*
/// add percent 5
/// clamp
///
/// # variables, conditions and loops
/// let gain = 5
/// foreach folder as F
///   select folder $F
///   if count > 10
///     add percent $gain
///   else
///     echo "$F has few maps, skipped"
///   endif
/// endforeach
/// checksums fix
/// </code>
///
/// Every command returns a line for the log. Errors carry the line number and stop the script unless it is run with
/// continueOnError; blocks are guarded by a nesting limit and a total-step limit so a mistake cannot hang the editor.
/// </summary>
public static class MapScript
{
    private const int MaxNesting = 8;
    private const int MaxSteps = 100_000;

    /// <summary>Runs a script. Errors stop it unless <paramref name="continueOnError"/> is set.</summary>
    public static ScriptResult Run(string script, ScriptContext ctx, bool continueOnError = false)
    {
        var state = new State(ctx);
        List<Node> nodes;
        try
        {
            nodes = Parse(script);
        }
        catch (ScriptException ex)
        {
            return new ScriptResult(false, 0, 0, ctx.Log, [ex.Message]);
        }

        Execute(nodes, state, continueOnError);
        if (state.Errors.Count == 0 && state.CommandsRun > 0)
            ctx.Log.Add($"{state.CommandsRun} command(s) ran, {state.CellsChanged} cell(s) " +
                        $"{(ctx.DryRun ? "would change" : "changed")}.");
        return new ScriptResult(state.Errors.Count == 0, state.CommandsRun, state.CellsChanged, ctx.Log, state.Errors, ctx.Steps);
    }

    private sealed class State(ScriptContext ctx)
    {
        public ScriptContext Context { get; } = ctx;
        public List<MapDefinition> Selection { get; } = [];
        public Dictionary<string, string> Vars { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Errors { get; } = [];
        public int CommandsRun { get; set; }
        public int CellsChanged { get; set; }
    }

    private sealed class ScriptException(string message) : Exception(message);

    // ---------------- parsing ----------------

    private abstract record Node(int Line);
    private sealed record Statement(int Line, string Text) : Node(Line);
    private sealed record If(int Line, string Condition, List<Node> Then, List<Node> Else, int ElseLine) : Node(Line);
    private sealed record Foreach(int Line, string[] Selector, string Variable, List<Node> Body) : Node(Line);

    /// <summary>Builds the block structure. One pass, no recursion limit tricks: blocks nest up to <see cref="MaxNesting"/>.</summary>
    private static List<Node> Parse(string script)
    {
        var lines = script.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int index = 0;
        var nodes = ParseBlock(lines, ref index, 0);
        if (index < lines.Length)
        {
            string leftover = First(lines[index]);
            throw new ScriptException(leftover.Length > 0
                ? $"line {index + 1}: '{leftover}' without a matching block"
                : $"line {index + 1}: unexpected end of script");
        }
        return nodes;
    }

    private static List<Node> ParseBlock(string[] lines, ref int index, int depth)
    {
        if (depth > MaxNesting) throw new ScriptException($"line {index + 1}: blocks are nested more than {MaxNesting} deep");
        var nodes = new List<Node>();
        while (index < lines.Length)
        {
            int lineNumber = index + 1;
            string line = Strip(lines[index]);
            if (line.Length == 0) { index++; continue; }
            var t = Split(line);
            string keyword = t[0].ToLowerInvariant();

            // a terminator belongs to the block that opened it: hand it back instead of consuming it here
            if (keyword is "endif" or "else" or "endforeach") return nodes;
            index++;

            switch (keyword)
            {
                case "if":
                {
                    if (t.Length < 2) throw new ScriptException($"line {lineNumber}: if needs a condition");
                    var then = ParseBlock(lines, ref index, depth + 1);
                    string condition = string.Join(" ", t.Skip(1));
                    var otherwise = new List<Node>();
                    int elseLine = 0;
                    if (index < lines.Length)
                    {
                        var next = Split(Strip(lines[index]));
                        if (next.Length > 0 && next[0].Equals("else", StringComparison.OrdinalIgnoreCase))
                        {
                            elseLine = index + 1;
                            index++;
                            otherwise = ParseBlock(lines, ref index, depth + 1);
                            if (index >= lines.Length || !Is(Strip(lines[index]), "endif"))
                                throw new ScriptException($"line {lineNumber}: if without endif");
                            index++;
                        }
                        else if (Is(Strip(lines[index]), "endif")) index++;
                        else throw new ScriptException($"line {lineNumber}: if without endif");
                    }
                    else throw new ScriptException($"line {lineNumber}: if without endif");
                    nodes.Add(new If(lineNumber, condition, then, otherwise, elseLine));
                    continue;
                }
                case "foreach":
                {
                    int asIndex = Array.FindIndex(t, a => a.Equals("as", StringComparison.OrdinalIgnoreCase));
                    if (asIndex < 2 || asIndex + 1 >= t.Length)
                        throw new ScriptException($"line {lineNumber}: use, for example, 'foreach folder as F'");
                    string variable = t[asIndex + 1];
                    var selector = t[1..asIndex];
                    var body = ParseBlock(lines, ref index, depth + 1);
                    if (index >= lines.Length || !Is(Strip(lines[index]), "endforeach"))
                        throw new ScriptException($"line {lineNumber}: foreach without endforeach");
                    index++;
                    nodes.Add(new Foreach(lineNumber, selector, variable, body));
                    continue;
                }
                default:
                    nodes.Add(new Statement(lineNumber, line));
                    continue;
            }
        }
        return nodes;
    }

    private static bool Is(string line, string keyword) =>
        line.Length > 0 && Split(line)[0].Equals(keyword, StringComparison.OrdinalIgnoreCase);

    private static string First(string line) => Split(Strip(line)).FirstOrDefault() ?? "";

    /// <summary>
    /// Splits on whitespace, respecting double quotes. Quoting is not a nicety here: a Bosch folder name is a sentence
    /// ("ABKVP: 1.50 Ansteuerung Bremskraftverstärker-Pumpe"), so <c>select folder "$F"</c> has to stay one argument.
    /// </summary>
    private static string[] Split(string line)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        foreach (char c in line)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (!quoted && char.IsWhiteSpace(c))
            {
                if (current.Length > 0) { parts.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return [.. parts];
    }

    private static string Strip(string line)
    {
        int hash = line.IndexOf('#');
        if (hash >= 0) line = line[..hash];
        int slashes = line.IndexOf("//", StringComparison.Ordinal);
        if (slashes >= 0) line = line[..slashes];
        return line.Trim();
    }

    // ---------------- execution ----------------

    private static void Execute(List<Node> nodes, State state, bool continueOnError, int steps = 0)
    {
        foreach (var node in nodes)
        {
            if (state.Errors.Count > 0 && !continueOnError) return;
            if (++steps > MaxSteps)
            {
                state.Errors.Add($"the script ran more than {MaxSteps} steps; stopped");
                return;
            }

            try
            {
                switch (node)
                {
                    case Statement statement:
                        RunStatement(statement, state);
                        break;

                    case If branch:
                        if (Evaluate(branch.Condition, state))
                            Execute(branch.Then, state, continueOnError, steps);
                        else if (branch.Else.Count > 0)
                            Execute(branch.Else, state, continueOnError, steps);
                        break;

                    case Foreach loop:
                        foreach (string value in Iterate(loop.Selector, state))
                        {
                            if (state.Errors.Count > 0 && !continueOnError) return;
                            if (++steps > MaxSteps)
                            {
                                state.Errors.Add($"the script ran more than {MaxSteps} steps; stopped");
                                return;
                            }
                            state.Vars[loop.Variable] = value;
                            Execute(loop.Body, state, continueOnError, steps);
                        }
                        break;
                }
            }
            catch (ScriptException ex)
            {
                state.Errors.Add($"line {node.Line}: {ex.Message}");
                if (!continueOnError) return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException
                                          or OverflowException or IndexOutOfRangeException)
            {
                state.Errors.Add($"line {node.Line}: {ex.Message}");
                if (!continueOnError) return;
            }
        }
    }

    private static void RunStatement(Statement statement, State state)
    {
        string line = Substitute(statement.Text, state);
        var t = Split(line);
        string cmd = t[0].ToLowerInvariant();

        // `let` is unambiguous; `set` is also the cell command, so it only assigns when an = is present
        if (cmd == "let" || (cmd == "set" && line.Contains('=')))
        {
            // `let gain = 5` — the `=` is optional for let, so `let gain 5` works too
            var parts = t.Skip(1).Where(p => p != "=").ToArray();
            if (parts.Length < 2) throw new ScriptException("let needs a name and a value: let gain = 5");
            state.Vars[parts[0]] = string.Join(" ", parts.Skip(1));
            state.Context.Steps.Add(new ScriptStep(statement.Line, line, state.Selection.Count, 0));
            return;
        }
        if (cmd == "echo" || cmd == "log")
        {
            string said = string.Join(" ", t.Skip(1));
            state.Context.Log.Add(said);
            state.CommandsRun++;
            state.Context.Steps.Add(new ScriptStep(statement.Line, line, state.Selection.Count, 0, said));
            return;
        }

        var (changed, note) = ExecuteCommand(line, state.Context, state.Selection);
        state.CommandsRun++;
        state.CellsChanged += changed;
        if (note != null) state.Context.Log.Add(note);
        state.Context.Steps.Add(new ScriptStep(statement.Line, line, state.Selection.Count, changed, note));
    }

    /// <summary>
    /// Replaces <c>$name</c> with its value. <c>$count</c> is always the size of the current selection, which is what a
    /// condition or an echo almost always wants. An unknown variable is left as it is, so the mistake is visible.
    /// </summary>
    private static string Substitute(string line, State state)
    {
        if (!line.Contains('$')) return line;
        var sb = new StringBuilder(line.Length);
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] != '$' || i + 1 >= line.Length) { sb.Append(line[i]); continue; }
            int start = i + 1, end = start;
            while (end < line.Length && (char.IsLetterOrDigit(line[end]) || line[end] == '_')) end++;
            string name = line[start..end];
            if (name.Equals("count", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(state.Selection.Count.ToString(CultureInfo.InvariantCulture));
                i = end - 1;
                continue;
            }
            if (name.Length > 0 && state.Vars.TryGetValue(name, out string? value))
            {
                sb.Append(value);
                i = end - 1;
            }
            else sb.Append(line[i]);
        }
        return sb.ToString();
    }

    /// <summary>Evaluates a condition: <c>count &gt; 10</c>, <c>count = 0</c>, <c>empty</c>, <c>exists KFMIOP</c>.</summary>
    private static bool Evaluate(string condition, State state)
    {
        var t = Split(Substitute(condition, state));
        if (t.Length == 0) throw new ScriptException("if needs a condition");
        string first = t[0].ToLowerInvariant();

        if (first is "empty" or "nothing") return state.Selection.Count == 0;
        if (first is "any") return state.Selection.Count > 0;
        if (first is "exists" or "has")
        {
            if (t.Length < 2) throw new ScriptException("exists needs a map name or pattern");
            return state.Context.Maps.Any(m => Glob(m.Name, t[1]));
        }
        if (first == "folder")
        {
            if (t.Length < 2) throw new ScriptException("folder needs a name or pattern");
            return state.Context.Maps.Any(m => Glob(m.Folder, t[1]));
        }

        // count <op> number, and the same shape with `maps`
        double left = first is "count" or "maps" ? state.Selection.Count : Number(t[0]);
        if (t.Length == 1) return left > 0;
        string op = t[1];
        double right = t.Length > 2 ? Number(t[2]) : 0;
        return op switch
        {
            ">" => left > right,
            ">=" => left >= right,
            "<" => left < right,
            "<=" => left <= right,
            "=" or "==" => Math.Abs(left - right) < 1e-9,
            "!=" or "<>" => Math.Abs(left - right) > 1e-9,
            _ => throw new ScriptException($"unknown comparison '{op}' (use > >= < <= = !=)"),
        };
    }

    /// <summary>What a foreach iterates: folders, names, units, kinds, or the maps themselves.</summary>
    private static IEnumerable<string> Iterate(string[] selector, State state)
    {
        if (selector.Length == 0) throw new ScriptException("foreach needs something to iterate: folder, name, unit, kind");
        string by = selector[0].ToLowerInvariant();
        var maps = state.Context.Maps;
        return by switch
        {
            "folder" or "folders" => maps.Select(m => m.Folder).Where(f => f.Length > 0).Distinct().Order().ToList(),
            "name" or "names" => (selector.Length > 1 ? maps.Where(m => Glob(m.Name, selector[1])) : maps)
                .Select(m => m.Name).Distinct().Order().ToList(),
            "unit" or "units" => maps.Select(m => m.Unit).Where(u => u.Length > 0).Distinct().Order().ToList(),
            "kind" or "kinds" => maps.Select(m => m.Kind.ToString()).Distinct().Order().ToList(),
            "map" or "maps" => (selector.Length > 1 ? maps.Where(m => Glob(m.Name, selector[1])) : maps)
                .Select(m => m.Name).ToList(),
            _ => throw new ScriptException($"foreach {by}: iterate over folder, name, unit, kind or maps"),
        };
    }

    // ---------------- commands ----------------

    private static (int Changed, string? Note) ExecuteCommand(string line, ScriptContext ctx, List<MapDefinition> selection)
    {
        var t = Split(line);
        string cmd = t[0].ToLowerInvariant();

        if (cmd is "select" or "filter" or "clear")
        {
            if (cmd == "clear")
            {
                selection.Clear();
                return (0, "selection cleared");
            }
            if (cmd == "filter")
            {
                // narrows the current selection: the way to say "these folders, but only the KF* maps"
                if (selection.Count == 0) throw new ScriptException("nothing is selected to filter");
                var keep = Select(t, ctx).ToHashSet();
                int before = selection.Count;
                selection.RemoveAll(m => !keep.Contains(m));
                return (0, $"filtered {before} → {selection.Count} map(s)");
            }
            bool add = t.Length > 1 && t[^1].Equals("and", StringComparison.OrdinalIgnoreCase);
            var matches = Select(t, ctx);
            if (!add) selection.Clear();
            selection.AddRange(matches.Where(m => !selection.Contains(m)));
            return (0, $"selected {selection.Count} map(s)");
        }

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
                return (0, bad == 0 ? $"checksums: all {results.Count} correct" : $"checksums: {bad} of {results.Count} wrong");
            }
            if (action == "fix")
            {
                int fixedBlocks = ctx.DryRun ? 0 : ChecksumEngine.FixAll(ctx.Image, ctx.Checksums);
                return (0, ctx.DryRun ? "checksums: fix skipped (dry run)" : $"checksums: {fixedBlocks} block(s) corrected");
            }
            throw new ScriptException($"unknown checksums action '{action}' (use verify or fix)");
        }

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

        throw new ScriptException($"unknown command '{cmd}'");
    }

    private static IEnumerable<MapDefinition> Select(string[] t, ScriptContext ctx)
    {
        if (t.Length < 2) return ctx.Maps;
        string by = t[1].ToLowerInvariant();
        if (by == "current") return ctx.Maps;
        if (by == "all") return ctx.Maps;
        if (by == "changed") return Changed(ctx);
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
            "changed" => Changed(ctx),
            _ => throw new ScriptException($"select {by}: unknown selector (all, name, folder, unit, kind, shape, address, changed)"),
        };
    }

    /// <summary>Maps whose cells differ from the comparison image; an error when there is nothing to compare with.</summary>
    private static IEnumerable<MapDefinition> Changed(ScriptContext ctx)
    {
        if (ctx.Comparison == null)
            throw new ScriptException("select changed needs a comparison image (the app passes the comparison version or the original)");
        var changed = Compare.BinaryDiff.ChangedMaps(ctx.Comparison, ctx.Image, ctx.Maps)
            .Select(c => c.Map)
            .ToHashSet();
        return ctx.Maps.Where(changed.Contains);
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

    private static int Clamp(MapAccessor acc)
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

    private static void WriteRaw(MapAccessor acc, int row, int col, double raw) =>
        acc.Image.WriteRaw(acc.Map.CellOffset(row, col), acc.Map.CellType, acc.Map.Endianness, raw);

    /// <summary>Writes one cell unless this is a dry run, and reports whether it really changed.</summary>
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
