using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TuneForge.Core.Binary;

namespace TuneForge.Core.Maps;

/// <summary>Where an anchor text has to be relative to the map it identifies.</summary>
public enum AnchorRelation
{
    /// <summary>Anywhere in the image: this is what gates a database to one software version.</summary>
    Anywhere,

    /// <summary>Between the map and <c>Within</c> bytes before it.</summary>
    Before,

    /// <summary>Between the map's end and <c>Within</c> bytes after it.</summary>
    After,
}

/// <summary>A piece of text the image has to contain for a rule to apply.</summary>
public sealed class RuleAnchor
{
    public string Text { get; set; } = "";
    public AnchorRelation Relation { get; set; } = AnchorRelation.Anywhere;

    /// <summary>Distance limit for <see cref="AnchorRelation.Before"/> and <see cref="AnchorRelation.After"/>.</summary>
    public int Within { get; set; } = 0x10000;

    public RuleAnchor Clone() => new() { Text = Text, Relation = Relation, Within = Within };
}

/// <summary>
/// One rule of a <see cref="MapDatabase"/>: identify a map called <see cref="MapName"/> in an unknown image and give it
/// the scaling, shape and folder recorded here.
///
/// Two ways to match, in order of strength:
/// <list type="number">
/// <item><b>by position</b> - the rule records <see cref="AddressDelta"/>, the distance from the end of
/// <see cref="PrimaryAnchor"/> to the map. This is exact for a software version and is how a learned database works.</item>
/// <item><b>by shape and values</b> - no position, so the image is searched for a block of <see cref="Columns"/> x
/// <see cref="Rows"/> cells of <see cref="CellType"/> whose raw values lie within <see cref="MinRaw"/> … <see cref="MaxRaw"/>.
/// Weaker, but it survives a version change.</item>
/// </list>
/// </summary>
public sealed class MapRule
{
    public string MapName { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Description { get; set; } = "";
    public string Unit { get; set; } = "";

    public CellType CellType { get; set; } = CellType.UInt16;
    public Endianness Endianness { get; set; } = Endianness.Big;
    public int Columns { get; set; } = 1;
    public int Rows { get; set; } = 1;

    /// <summary>Linear scaling of the physical value: physical = raw · Factor + Offset.</summary>
    public double Factor { get; set; } = 1;
    public double Offset { get; set; }

    /// <summary>Raw bounds the block must stay inside; null = no bound. Learned with a margin, not as the exact extremes.</summary>
    public int? MinRaw { get; set; }
    public int? MaxRaw { get; set; }

    /// <summary>Text that must exist in the image before the rule may fire. Empty = the rule applies to any image.</summary>
    public List<RuleAnchor> Anchors { get; set; } = [];

    /// <summary>Offset of the map from the end of the first anchor; null = match by shape and values instead.</summary>
    public int? AddressDelta { get; set; }

    [JsonIgnore]
    public string PrimaryAnchor => Anchors.FirstOrDefault(a => a.Relation == AnchorRelation.Anywhere)?.Text ?? "";

    public MapRule Clone() => new()
    {
        MapName = MapName, Folder = Folder, Description = Description, Unit = Unit,
        CellType = CellType, Endianness = Endianness, Columns = Columns, Rows = Rows,
        Factor = Factor, Offset = Offset, MinRaw = MinRaw, MaxRaw = MaxRaw,
        Anchors = [.. Anchors.Select(a => a.Clone())], AddressDelta = AddressDelta,
    };
}

/// <summary>How a rule matched, kept so a user can judge a match instead of trusting it.</summary>
public enum RuleMatchKind
{
    /// <summary>The anchor was found and the recorded distance landed on data of the recorded shape.</summary>
    Position,
    /// <summary>Found by shape and value range with the anchor present somewhere in the image.</summary>
    Shape,
}

public sealed record RuleMatch(MapDefinition Map, MapRule Rule, RuleMatchKind Kind, int Score, string Reason);

/// <summary>What applying a database to an image produced.</summary>
public sealed record MapDatabaseResult(List<RuleMatch> Matches, List<string> Warnings)
{
    public int PositionMatches => Matches.Count(m => m.Kind == RuleMatchKind.Position);
    public int ShapeMatches => Matches.Count(m => m.Kind == RuleMatchKind.Shape);

    public IEnumerable<MapDefinition> Maps => Matches.Select(m => m.Map);
}

/// <summary>
/// A rule database: what WinOLS calls its map database. Rules are learned from a definition set that already fits a
/// ROM (a WinOLS pack, an A2L or a DAMOS file) and then applied to images that have none.
///
/// The learned position is stored relative to an anchor text rather than as an absolute address, so a database can also
/// be applied to a copy of the same software at a different base address.
/// </summary>
public sealed class MapDatabase
{
    public const string FormatId = "tuneforge-mapdb";
    public const int FormatVersion = 1;

    public string Format { get; set; } = FormatId;
    public int Version { get; set; } = FormatVersion;
    public string Name { get; set; } = "";
    public string Software { get; set; } = "";
    public string Source { get; set; } = "";
    public List<RuleAnchor> Anchors { get; set; } = [];
    public List<MapRule> Rules { get; set; } = [];
    public List<string> Notes { get; set; } = [];

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // ---------------- learning ----------------

    /// <summary>
    /// Builds a database from definitions that already fit <paramref name="image"/>. Every map becomes one rule with its
    /// position recorded relative to <paramref name="anchorText"/>.
    ///
    /// The anchor should be text that identifies the software version (a Bosch ID string, a part number). When it is
    /// empty, <see cref="BestAnchor"/> picks the longest printable run in the image that occurs exactly once, which is
    /// almost always a version string; if nothing qualifies, the rules are learned without positions and match by shape.
    /// </summary>
    public static MapDatabase Learn(IEnumerable<MapDefinition> maps, BinaryImage image, string anchorText = "",
        string name = "", string software = "", double boundMargin = 0.1)
    {
        byte[] rom = image.ToArray();
        if (anchorText.Length == 0) anchorText = BestAnchor(rom) ?? "";

        var db = new MapDatabase
        {
            Name = name.Length > 0 ? name : "Learned database",
            Software = software,
            Source = $"learned from {maps.Count()} definition(s)",
        };
        if (anchorText.Length > 0)
        {
            db.Anchors.Add(new RuleAnchor { Text = anchorText, Relation = AnchorRelation.Anywhere });
            int anchorEnd = LastIndexOf(rom, Encoding.Latin1.GetBytes(anchorText)) + Encoding.Latin1.GetByteCount(anchorText);
            if (anchorEnd <= 0) db.Notes.Add($"The anchor text '{anchorText}' does not occur in this image; rules were learned without positions.");
            else db.Notes.Add($"Positions are recorded relative to '{Shorten(anchorText)}' at 0x{anchorEnd - Encoding.Latin1.GetByteCount(anchorText):X}.");
        }
        else db.Notes.Add("No usable anchor text was found; rules match by shape and value range only.");

        bool positioned = db.Anchors.Count > 0 && LastIndexOf(rom, Encoding.Latin1.GetBytes(anchorText)) >= 0;
        int anchorEnd2 = positioned
            ? LastIndexOf(rom, Encoding.Latin1.GetBytes(anchorText)) + Encoding.Latin1.GetByteCount(anchorText)
            : 0;

        var anchor = db.Anchors.FirstOrDefault();
        foreach (var map in maps)
            if (map.Address >= 0 && map.EndAddress <= image.Length && map.Columns > 0 && map.Rows > 0)
                db.Rules.Add(db.RuleFrom(map, image, anchor, anchorEnd2, boundMargin));

        return db;
    }

    /// <summary>
    /// One rule for one map: "create a rule from this selection". The map can come from anywhere - a description file, the
    /// map finder, or cells the tuner drew in the hex dump and turned into a map - because a rule only records a shape, a
    /// value range and a distance from an anchor, all of which are already known.
    ///
    /// The rule is positioned against the database's own anchors when they occur in this image, and against a freshly
    /// found anchor otherwise, so a database can be grown from one file and then identify the next. Returns null when the
    /// map does not fit inside the image.
    /// </summary>
    public MapRule? AddRule(MapDefinition map, BinaryImage image, string anchorText = "", double boundMargin = 0.1)
    {
        if (map.Address < 0 || map.EndAddress > image.Length || map.Columns <= 0 || map.Rows <= 0) return null;

        byte[] rom = image.ToArray();
        var anchor = AnchorForLearning(rom, anchorText);
        int anchorEnd = AnchorEnd(rom, anchor);

        var rule = RuleFrom(map, image, anchor, anchorEnd, boundMargin);
        // one rule per map name: re-learning a map replaces what was there, rather than listing it twice with two different
        // positions and leaving the user to work out which one fires
        Rules.RemoveAll(r => string.Equals(r.MapName, rule.MapName, StringComparison.OrdinalIgnoreCase)
                             && string.Equals(r.Folder, rule.Folder, StringComparison.OrdinalIgnoreCase));
        Rules.Add(rule);
        if (anchor != null && Anchors.All(a => !string.Equals(a.Text, anchor.Text, StringComparison.Ordinal)))
            Anchors.Add(anchor.Clone());
        return rule;
    }

    /// <summary>The anchor a learn run should use: the one asked for, else the database's first, else the best in the image.</summary>
    private RuleAnchor? AnchorForLearning(byte[] rom, string anchorText)
    {
        if (anchorText.Length > 0) return new RuleAnchor { Text = anchorText, Relation = AnchorRelation.Anywhere };
        var known = Anchors.FirstOrDefault(a => LastIndexOf(rom, Encoding.Latin1.GetBytes(a.Text)) >= 0);
        if (known != null) return known.Clone();
        string? found = BestAnchor(rom);
        return found == null ? null : new RuleAnchor { Text = found, Relation = AnchorRelation.Anywhere };
    }

    /// <summary>End offset of an anchor's last occurrence in the image, or 0 when it does not occur.</summary>
    private static int AnchorEnd(byte[] rom, RuleAnchor? anchor)
    {
        if (anchor == null || anchor.Text.Length == 0) return 0;
        int at = LastIndexOf(rom, Encoding.Latin1.GetBytes(anchor.Text));
        return at < 0 ? 0 : at + Encoding.Latin1.GetByteCount(anchor.Text);
    }

    /// <summary>A rule for one map, with its position relative to <paramref name="anchorEnd"/> (0 = match by shape).</summary>
    private MapRule RuleFrom(MapDefinition map, BinaryImage image, RuleAnchor? anchor, int anchorEnd, double boundMargin)
    {
        var rule = new MapRule
        {
            MapName = map.Name,
            Folder = map.Folder,
            Description = map.Description,
            Unit = map.Unit,
            CellType = map.CellType,
            Endianness = map.Endianness,
            Columns = map.Columns,
            Rows = map.Rows,
            Factor = map.Scaling.IsLinear ? map.Scaling.Factor : 1,
            Offset = map.Scaling.IsLinear ? map.Scaling.Offset : 0,
            AddressDelta = anchorEnd > 0 ? map.Address - anchorEnd : null,
            Anchors = anchor == null ? [] : [anchor.Clone()],
        };
        if (!map.Scaling.IsLinear)
            rule.Description = (rule.Description + " (scaling not linear: imported from the description file)").Trim();

        var (min, max) = RawRange(image, map);
        if (max > min)
        {
            double margin = Math.Max(1, (max - min) * boundMargin);
            rule.MinRaw = (int)Math.Floor(min - margin);
            rule.MaxRaw = (int)Math.Ceiling(max + margin);
        }
        return rule;
    }

    /// <summary>
    /// The longest printable ASCII run that occurs exactly once in the image - in practice a version or part number
    /// string. Runs shorter than 12 characters are ignored: they would be too common to identify anything.
    /// </summary>
    public static string? BestAnchor(ReadOnlySpan<byte> image, int minLength = 12, int maxLength = 64)
    {
        string? best = null;
        int bestLength = minLength - 1;
        bool bestStartsWithDigit = false;
        bool bestReadable = false;
        int i = 0;
        while (i < image.Length)
        {
            if (!IsPrintable(image[i])) { i++; continue; }
            int start = i;
            while (i < image.Length && IsPrintable(image[i])) i++;
            // A printable run can begin in whatever bytes happen to precede a string, so every sub-run that starts and
            // ends with a letter or digit is a candidate and the longest unique one wins.
            for (int s = start; s < i - minLength; s++)
            {
                if (!IsLetterOrDigit(image[s])) continue;
                int e = i;
                while (e > s && !IsLetterOrDigit(image[e - 1])) e--;
                int length = e - s;
                if (length < minLength || length > maxLength) continue;
                // Bytes that happen to be printable can sit in front of an ID string, so a candidate that starts with a
                // digit wins: part numbers and software versions start that way, glued-on noise rarely does.
                bool startsWithDigit = image[s] is >= (byte)'0' and <= (byte)'9';
                bool better = startsWithDigit != bestStartsWithDigit
                    ? startsWithDigit
                    : length > bestLength;
                if (!better) continue;
                var text = Encoding.Latin1.GetString(image[s..e]);
                // A readable ID beats a longer run of printable noise: ME7 stores its part-number text scrambled, so the
                // longest printable run in such a ROM is often cipher rather than something a user would recognise.
                bool readable = Readability(text) >= 0.9;
                if (readable != bestReadable ? !readable : false) continue;
                if (CountOccurrences(image, Encoding.Latin1.GetBytes(text)) != 1) continue;
                best = text;
                bestLength = length;
                bestStartsWithDigit = startsWithDigit;
                bestReadable = readable;
            }
        }
        return best;

        static bool IsPrintable(byte b) => b is >= 0x20 and < 0x7F;

        /// <summary>Share of characters that look like an identifier: letters, digits, space, dot, dash, underscore, slash.</summary>
        static double Readability(string text)
        {
            int good = text.Count(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' or '/');
            return (double)good / text.Length;
        }
        static bool IsLetterOrDigit(byte b) => b is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z';
    }

    // ---------------- applying ----------------

    /// <summary>
    /// Applies every rule to an image. Rules whose anchors are absent are skipped, which is what keeps a database for
    /// one software version out of another's way. A rule with a position is checked first; if its data does not look
    /// right the rule falls back to a shape search, unless <paramref name="positionOnly"/> is set.
    /// </summary>
    /// <param name="candidates">
    /// Blocks to try shape matches against. Defaults to what <see cref="MapFinder"/> proposes for the image: naming the
    /// blocks the finder already found is both far faster than scanning a megabyte per rule and more honest, since a rule
    /// is not a map finder and should not pretend to be one.
    /// </param>
    public MapDatabaseResult Apply(BinaryImage image, bool positionOnly = false, double shapeMinScore = 0.5,
        IReadOnlyList<MapDefinition>? candidates = null)
    {
        var matches = new List<RuleMatch>();
        var warnings = new List<string>();
        var taken = new HashSet<int>();
        var pool = candidates ?? (positionOnly ? [] : [.. MapFinder.Find(image).Select(f => f.Map)]);
        var byShape = pool
            .GroupBy(c => (c.CellType, c.Endianness, c.Columns, c.Rows))
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.Address).ToList());

        foreach (var rule in Rules)
        {
            var hit = ApplyRule(rule, image, positionOnly, shapeMinScore, byShape);
            if (hit == null) continue;
            if (!taken.Add(hit.Map.Address))
            {
                warnings.Add($"{rule.MapName}: 0x{hit.Map.Address:X} is already claimed by another rule; this one was dropped.");
                continue;
            }
            if (hit.Kind == RuleMatchKind.Shape)
                warnings.Add($"{rule.MapName}: matched by shape at 0x{hit.Map.Address:X}, not by position - check it before editing.");
            matches.Add(hit);
        }
        return new MapDatabaseResult(matches, warnings);
    }

    /// <summary>
    /// Applies one rule, which is what the editor previews: the same code decides whether the rule fires, so what the
    /// preview shows is what a run over the whole file will do.
    /// </summary>
    public RuleMatch? ApplyRule(MapRule rule, BinaryImage image, bool positionOnly = false, double shapeMinScore = 0.5,
        IReadOnlyDictionary<(CellType, Endianness, int, int), List<MapDefinition>>? shapePool = null)
    {
        byte[] rom = image.ToArray();
        if (rule.Anchors.Count > 0 && !AnchorsPresent(rule, rom, null, null, out _)) return null;

        if (rule.AddressDelta is { } delta && rule.PrimaryAnchor.Length > 0)
        {
            foreach (int at in Occurrences(rom, Encoding.Latin1.GetBytes(rule.PrimaryAnchor)))
            {
                int address = at + Encoding.Latin1.GetByteCount(rule.PrimaryAnchor) + delta;
                if (!Fits(image, rule, address)) continue;
                // A position match is already strong evidence - the software string is present and the recorded distance
                // lands on data of the right shape - so the value range only has to be plausible, not within a narrow
                // margin: a tuned image must still be recognised.
                if (!ValuesPlausible(image, rule, address, slackFactor: 1.0)) continue;
                return new RuleMatch(Def(rule, address), rule, RuleMatchKind.Position, 100,
                    $"anchor '{Shorten(rule.PrimaryAnchor)}' {delta:+#;-#;0} bytes, data matches shape and range");
            }
        }

        if (positionOnly) return null;
        var pool = shapePool ?? MapFinder.Find(image)
            .Select(f => f.Map)
            .GroupBy(c => (c.CellType, c.Endianness, c.Columns, c.Rows))
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.Address).ToList());
        return SearchByShape(image, rule, new HashSet<int>(), shapeMinScore, pool);
    }

    private RuleMatch? SearchByShape(BinaryImage image, MapRule rule, IReadOnlySet<int> taken, double minScore,
        IReadOnlyDictionary<(CellType, Endianness, int, int), List<MapDefinition>> byShape)
    {
        if (rule.Columns * rule.Rows <= 0) return null;
        if (!byShape.TryGetValue((rule.CellType, rule.Endianness, rule.Columns, rule.Rows), out var candidates)) return null;
        RuleMatch? best = null;
        foreach (var candidate in candidates)
        {
            int address = candidate.Address;
            if (taken.Contains(address) || !Fits(image, rule, address)) continue;
            if (!ValuesPlausible(image, rule, address)) continue;
            double score = ScoreByShape(image, rule, address);
            if (score < minScore) continue;
            if (best == null || score > best.Score)
                best = new RuleMatch(Def(rule, address), rule, RuleMatchKind.Shape, (int)Math.Round(score * 100),
                    $"shape {rule.Columns}x{rule.Rows} matched at 0x{address:X}");
        }
        return best;
    }

    private static double ScoreByShape(BinaryImage image, MapRule rule, int address)
    {
        // closer to the learned range centre is better; a block that uses most of the range scores highest
        var (min, max) = RawRange(image, rule, address);
        if (rule.MinRaw is not { } lo || rule.MaxRaw is not { } hi || hi <= lo) return 0.5;
        double overlap = Math.Max(0, Math.Min(max, hi) - Math.Max(min, lo));
        double span = Math.Max(1, hi - lo);
        return Math.Clamp(overlap / span, 0, 1);
    }

    private static bool Fits(BinaryImage image, MapRule rule, int address)
    {
        int cells = rule.Columns * rule.Rows;
        return address >= 0 && image.Contains(address, cells * rule.CellType.Size());
    }

    private static bool ValuesPlausible(BinaryImage image, MapRule rule, int address, double slackFactor = 0.25)
    {
        if (!Fits(image, rule, address)) return false;
        if (rule.MinRaw is null && rule.MaxRaw is null) return true;
        var (min, max) = RawRange(image, rule, address);
        int lo = rule.MinRaw ?? int.MinValue, hi = rule.MaxRaw ?? int.MaxValue;
        // the learned bounds already carry a margin; allow more for a shape match and much more for a position match
        double slack = Math.Max(1, (hi - lo) * slackFactor);
        return min >= lo - slack && max <= hi + slack;
    }

    private static (double Min, double Max) RawRange(BinaryImage image, MapRule rule, int address)
    {
        int cells = rule.Columns * rule.Rows, size = rule.CellType.Size();
        double min = double.MaxValue, max = double.MinValue;
        for (int i = 0; i < cells; i++)
        {
            double v = image.ReadRaw(address + i * size, rule.CellType, rule.Endianness);
            if (v < min) min = v;
            if (v > max) max = v;
        }
        return (min, max);
    }

    private static (double Min, double Max) RawRange(BinaryImage image, MapDefinition map)
    {
        int cells = map.Columns * map.Rows, size = map.CellType.Size();
        double min = double.MaxValue, max = double.MinValue;
        for (int i = 0; i < cells; i++)
        {
            double v = image.ReadRaw(map.Address + i * size, map.CellType, map.Endianness);
            if (v < min) min = v;
            if (v > max) max = v;
        }
        return (min, max);
    }

    private static bool AnchorsPresent(MapRule rule, byte[] rom, int? mapStart, int? mapEnd, out int firstAt)
    {
        firstAt = -1;
        foreach (var anchor in rule.Anchors)
        {
            if (anchor.Text.Length == 0) continue;
            byte[] needle = Encoding.Latin1.GetBytes(anchor.Text);
            int at = -1;
            foreach (int occurrence in Occurrences(rom, needle))
            {
                bool ok = anchor.Relation switch
                {
                    AnchorRelation.Before => mapStart is { } s && occurrence + needle.Length <= s && s - (occurrence + needle.Length) <= anchor.Within,
                    AnchorRelation.After => mapEnd is { } e && occurrence >= e && occurrence - e <= anchor.Within,
                    _ => true,
                };
                if (ok) { at = occurrence; break; }
            }
            if (at < 0) return false;
            if (firstAt < 0) firstAt = at;
        }
        return true;
    }

    private static MapDefinition Def(MapRule rule, int address) => new()
    {
        Name = rule.MapName,
        Folder = rule.Folder,
        Description = rule.Description,
        Unit = rule.Unit,
        Address = address,
        Columns = rule.Columns,
        Rows = rule.Rows,
        CellType = rule.CellType,
        Endianness = rule.Endianness,
        Scaling = new Scaling(rule.Factor, rule.Offset),
    };

    private static IEnumerable<int> Occurrences(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0) yield break;
        int at = 0;
        while (true)
        {
            int i = haystack.AsSpan(at).IndexOf(needle);
            if (i < 0) yield break;
            at += i;
            yield return at;
            at += 1;
        }
    }

    private static int LastIndexOf(byte[] haystack, byte[] needle)
    {
        int last = -1;
        foreach (int at in Occurrences(haystack, needle)) last = at;
        return last;
    }

    private static int CountOccurrences(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        if (needle.Length == 0) return 0;
        int count = 0, at = 0;
        while (at <= haystack.Length - needle.Length)
        {
            int i = haystack[at..].IndexOf(needle);
            if (i < 0) break;
            count++;
            at += i + 1;
        }
        return count;
    }

    private static string Shorten(string s) => s.Length <= 24 ? s : s[..24] + "…";

    // ---------------- file I/O ----------------

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static MapDatabase Parse(string json)
    {
        MapDatabase? db;
        try { db = JsonSerializer.Deserialize<MapDatabase>(json, Json); }
        catch (JsonException ex) { throw new FormatException($"The file is not a map database: {ex.Message}", ex); }
        if (db == null) throw new FormatException("The file is not a map database.");
        if (!string.Equals(db.Format, FormatId, StringComparison.Ordinal))
            throw new FormatException($"Not a TuneForge map database (format \"{db.Format}\").");
        if (db.Version > FormatVersion)
            throw new FormatException($"Database format version {db.Version} is newer than this build understands ({FormatVersion}).");
        return db;
    }

    public void Save(string path) => File.WriteAllText(path, ToJson());

    public static MapDatabase Load(string path) => Parse(File.ReadAllText(path));
}
