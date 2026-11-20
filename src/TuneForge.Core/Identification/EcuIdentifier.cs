using System.Text;
using TuneForge.Core.Binary;

namespace TuneForge.Core.Identification;

/// <summary>What a binary says about itself.</summary>
public sealed record EcuIdentity
{
    /// <summary>Bosch, Siemens/Continental, Delphi, Magneti Marelli, Denso, Delco … empty when unknown.</summary>
    public string Manufacturer { get; init; } = "";

    /// <summary>ECU family, e.g. "ME7.5", "EDC17CP46", "MS43".</summary>
    public string Family { get; init; } = "";

    /// <summary>Part numbers found in the image, in the order they appeared.</summary>
    public List<string> PartNumbers { get; init; } = [];

    /// <summary>Software or version strings found next to the identification, e.g. "0261206795 8N0906018CB …".</summary>
    public List<string> Software { get; init; } = [];

    /// <summary>Printable strings in the image, longest first, capped.</summary>
    public List<string> Strings { get; init; } = [];

    /// <summary>0-100: how much of the identification rests on a specific token rather than a guess.</summary>
    public int Confidence { get; init; }

    /// <summary>Why it says what it says, for a user who wants to check.</summary>
    public List<string> Evidence { get; init; } = [];

    public string Summary => (Manufacturer.Length > 0 ? Manufacturer + " " : "") + (Family.Length > 0 ? Family : "(unknown type)");
}

/// <summary>
/// Identifies an ECU binary from what it says about itself: printable strings, part numbers and the type tokens every
/// manufacturer embeds (ME7.5, EDC17CP46, MS43 …). Nothing here is reverse engineered from anyone's product: the family
/// list is the naming convention the trade uses, and every claim carries the string it came from so it can be checked.
/// </summary>
public static class EcuIdentifier
{
    /// <summary>Type token → (manufacturer, family). Longer tokens are tried first, so MED17.8 wins over MED17.</summary>
    private static readonly (string Token, string Manufacturer, string Family)[] Families =
    [
        ("MEDC17", "Bosch", "MEDC17"), ("MED17", "Bosch", "MED17"), ("MED9", "Bosch", "MED9"), ("MED17.8", "Bosch", "MED17.8"),
        ("ME7.8", "Bosch", "ME7.8"), ("ME7.5", "Bosch", "ME7.5"), ("ME7.1", "Bosch", "ME7.1"), ("ME7", "Bosch", "ME7"),
        ("ME9", "Bosch", "ME9"), ("MG1", "Bosch", "MG1"), ("MD1", "Bosch", "MD1"), ("MEVD17", "Bosch", "MEVD17"),
        ("EDC17", "Bosch", "EDC17"), ("EDC16", "Bosch", "EDC16"), ("EDC15", "Bosch", "EDC15"),
        ("MSV70", "Siemens/Continental", "MSV70"), ("MSD80", "Siemens/Continental", "MSD80"),
        ("MSS70", "Siemens/Continental", "MSS70"), ("MSS60", "Siemens/Continental", "MSS60"),
        ("MSS54", "Siemens/Continental", "MSS54"), ("MSS52", "Siemens/Continental", "MSS52"),
        ("MS45", "Siemens/Continental", "MS45"), ("MS43", "Siemens/Continental", "MS43"),
        ("MS42", "Siemens/Continental", "MS42"), ("MS41", "Siemens/Continental", "MS41"),
        ("SIMOS", "Siemens/Continental", "SIMOS"), ("SID", "Siemens/Continental", "SID"),
        ("PCR2.1", "Siemens/Continental", "PCR2.1"),
        ("DCM3", "Delphi", "DCM3"), ("DCM6", "Delphi", "DCM6"), ("DCU17", "Delphi", "DCU17"),
        ("MT62", "Delphi", "MT62"),
        ("GS20", "Siemens/Continental", "GS20"), ("GS19", "Siemens/Continental", "GS19"),
        ("GS16", "Siemens/Continental", "GS16"), ("EGS", "ZF", "EGS"),
        ("MJD", "Magneti Marelli", "MJD"), ("IAW", "Magneti Marelli", "IAW"), ("MM8", "Magneti Marelli", "MM8"),
        ("89663", "Denso", "Denso"), ("Denso", "Denso", "Denso"),
    ];

    /// <summary>
    /// Three-letter Marelli tokens occur by chance in dense map data ("XXURMJD@", "TZpWMM8"), which tagged hundreds of
    /// unrelated 32 KB EPROMs in the reference corpus as Marelli. They only count where they start a word and are
    /// followed by a variant code: MJD6F3, MJD 6JF, IAW 16F, iaw1af, IAW59F - a digit after MJD/IAW, a letter after MM8.
    /// </summary>
    private static readonly HashSet<string> ShortMarelliTokens = ["MJD", "IAW", "MM8"];

    private static bool VariantShaped(string s, string token)
    {
        for (int at = s.IndexOf(token, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = s.IndexOf(token, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (at > 0 && char.IsLetter(s[at - 1])) continue;
            int next = at + token.Length;
            if (next < s.Length && s[next] == ' ') next++;
            if (next >= s.Length) continue;
            if (token == "MM8" ? char.IsLetter(s[next]) : char.IsDigit(s[next])) return true;
        }
        return false;
    }

    /// <summary>Offset of a Marelli software header (AA 55 CC 33 followed by 0x50 0x9n), or -1.</summary>
    private static int FindMarelliHeader(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> marker = [0xAA, 0x55, 0xCC, 0x33];
        int from = 0;
        while (from < data.Length)
        {
            int i = data[from..].IndexOf(marker);
            if (i < 0) return -1;
            int at = from + i;
            if (at + 6 <= data.Length && data[at + 4] == 0x50 && (data[at + 5] & 0xF0) == 0x90) return at;
            from = at + 1;
        }
        return -1;
    }

    /// <summary>
    /// Finds part numbers in a string. A regex with word boundaries cannot do this job: the reference ROM stores
    /// "0261206795" glued to ten zeros ("02612067950000000000"), and there is no boundary between two digits, so the
    /// number would be missed. This scans maximal alphanumeric runs and tests ten-character windows against the shapes
    /// part numbers actually have.
    /// </summary>
    public static List<string> FindPartNumbers(string text, int limit = 6)
    {
        var found = new List<string>();
        void Add(string w)
        {
            if (found.Count >= limit || found.Contains(w) || !LooksLikePartNumber(w)) return;
            found.Add(w);
        }

        // Tokens are separated by anything that is not a letter or a digit. A part number is either one token
        // ("8N0906018CB"), a window inside a longer digit run ("0261206795" glued to zeros in the reference ROM), or
        // several digit groups printed with spaces ("0 261 206 795").
        var tokens = text.Split(text.Where(c => !char.IsLetterOrDigit(c)).Distinct().ToArray(),
            StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length && found.Count < limit; i++)
        {
            string token = tokens[i];
            if (token.Length is >= 10 and <= 12) Add(token);
            else if (token.Length > 12)
                for (int at = 0; at + 10 <= token.Length && found.Count < limit; at++)
                    for (int len = Math.Min(12, token.Length - at); len >= 10; len--)
                        if (AddCandidate(token.Substring(at, len))) break;

            // printed form: consecutive all-digit groups belong together
            if (!token.All(char.IsDigit)) continue;
            string joined = token;
            for (int j = i + 1; j < tokens.Length && tokens[j].All(char.IsDigit) && joined.Length < 12; j++)
            {
                joined += tokens[j];
                if (joined.Length is >= 10 and <= 12) Add(joined);
            }
        }
        return found;

        bool AddCandidate(string w)
        {
            if (!LooksLikePartNumber(w)) return false;
            Add(w);
            return true;
        }

        static bool LooksLikePartNumber(string w)
        {
            // Bosch: exactly ten digits, and only the ranges Bosch uses for engine ECUs.
            if (w.All(char.IsDigit))
                return w.Length == 10 && (w.StartsWith("0261", StringComparison.Ordinal) || w.StartsWith("0281", StringComparison.Ordinal)
                       || w.StartsWith("0260", StringComparison.Ordinal) || w.StartsWith("0280", StringComparison.Ordinal));

            // VAG / BMW form: a three-character platform prefix, a three-digit function group, three digits, a suffix.
            // The function group is what makes it a part number rather than a counter: 906 (engine), 907 (engine ECU),
            // 910, 997, 145. "8N0906018CB", "03L906018CG", "06A906032HF" all carry one; "61330037MS" does not.
            if (w.Length is < 10 or > 11) return false;
            string group = w.Substring(3, 3);
            bool knownGroup = group is "906" or "907" or "910" or "997" or "145" or "998";
            if (!knownGroup) return false;
            bool prefixOk = w[..3].All(char.IsLetterOrDigit) && w[..3].Any(char.IsDigit) && w[..3].Any(char.IsLetter);
            bool middleOk = w.Substring(6, 3).All(char.IsDigit);
            bool suffixOk = w[9..].Length is >= 1 and <= 2 && w[9..].All(char.IsLetter);
            return prefixOk && middleOk && suffixOk;
        }
    }

    /// <summary>Identifies a binary. Cheap enough to run over a folder: it reads the strings once.</summary>
    public static EcuIdentity Identify(BinaryImage image) => Identify(image.Span);

    public static EcuIdentity Identify(ReadOnlySpan<byte> data)
    {
        var strings = ExtractStrings(data, minLength: 6, limit: 4000);
        return Identify(data, strings);
    }

    public static EcuIdentity Identify(ReadOnlySpan<byte> data, IReadOnlyList<string> strings)
    {
        var evidence = new List<string>();
        string manufacturer = "", family = "";
        int confidence = 0;

        // Type tokens: the most specific match wins, and a token found in a *string* is stronger evidence than one that
        // merely appears in the bytes (which can happen by chance in dense data).
        foreach (var (token, maker, fam) in Families.OrderByDescending(f => f.Token.Length))
        {
            bool strict = ShortMarelliTokens.Contains(token);
            bool inString = strict
                ? strings.Any(s => VariantShaped(s, token))
                : strings.Any(s => s.Contains(token, StringComparison.OrdinalIgnoreCase));
            bool inBytes = !strict && !inString && FindAscii(data, token) >= 0;
            if (!inString && !inBytes) continue;
            manufacturer = maker;
            family = fam;
            confidence = inString ? 80 + Math.Min(15, token.Length * 2) : 55;
            evidence.Add(inString
                ? $"type token \"{token}\" in a printable string"
                : $"type token \"{token}\" in the raw bytes only");
            break;
        }

        // Magneti Marelli software header: AA 55 CC 33 then "509x" BCD identification. Present on IAW and MJD images
        // whether or not a readable type string survives, so it names the manufacturer on its own.
        if (manufacturer.Length == 0 && FindMarelliHeader(data) is int header and >= 0)
        {
            manufacturer = "Magneti Marelli";
            confidence = 60;
            evidence.Add($"Marelli software header (AA55CC33 509x) at 0x{header:X}");
        }

        // Part numbers: report every distinct shape, longest first, and keep the count out of the confidence.
        // Only readable strings are trusted for part numbers. MS43's image is full of scrambled text whose digit runs
        // pass any shape test - "37MS43060414" is not a part number, it is four letters and a counter - while a real
        // part number sits in a header string a human could read.
        var parts = new List<string>();
        foreach (var s in strings.Where(s => Readability(s) >= 0.9))
        {
            foreach (string part in FindPartNumbers(s))
                if (!parts.Contains(part) && parts.Count < 12) parts.Add(part);
            if (parts.Count >= 12) break;
        }
        // sliding windows of one digit run produce overlapping candidates; keep the longest of each group
        parts = [.. parts
            .Where(p => !parts.Any(other => other.Length > p.Length && other.Contains(p, StringComparison.Ordinal)))
            .Distinct()];
        if (parts.Count > 0)
        {
            evidence.Add($"{parts.Count} part number(s): " + string.Join(", ", parts.Take(4)));
            if (family.Length > 0) confidence = Math.Min(100, confidence + 5);
        }

        // Software/version strings: printable runs that look like a version — dates, slashes, "SW:".
        var software = strings
            .Where(s => s.Length >= 8 && Readability(s) >= 0.95)
            .Where(s => s.Contains('/') || s.Contains("SW:", StringComparison.OrdinalIgnoreCase) ||
                        s.Contains("VERSION", StringComparison.OrdinalIgnoreCase) || s.Contains("HEX", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.Length).Take(8).ToList();

        return new EcuIdentity
        {
            Manufacturer = manufacturer,
            Family = family,
            PartNumbers = parts,
            Software = software,
            Strings = [.. strings.OrderByDescending(s => s.Length).Take(80)],
            Confidence = confidence,
            Evidence = evidence,
        };
    }

    /// <summary>
    /// Printable ASCII runs of at least <paramref name="minLength"/> characters. Control bytes and anything above 0x7E
    /// end a run, which is what makes a part number or a version string stand out from the calibration data around it.
    /// </summary>
    public static List<string> ExtractStrings(ReadOnlySpan<byte> data, int minLength = 6, int limit = 4000)
    {
        var found = new List<string>();
        int i = 0;
        while (i < data.Length && found.Count < limit)
        {
            if (!IsPrintable(data[i])) { i++; continue; }
            int start = i;
            while (i < data.Length && IsPrintable(data[i])) i++;
            if (i - start < minLength) continue;
            int trimStart = start, trimEnd = i;
            while (trimStart < trimEnd && !char.IsLetterOrDigit((char)data[trimStart])) trimStart++;
            while (trimEnd > trimStart && !char.IsLetterOrDigit((char)data[trimEnd - 1])) trimEnd--;
            var text = Encoding.Latin1.GetString(data[trimStart..trimEnd]);
            if (text.Length < minLength) continue;
            if (!text.Any(char.IsLetterOrDigit)) continue;
            found.Add(text);
        }
        return found;

        static bool IsPrintable(byte b) => b is >= 0x20 and < 0x7F;
    }

    /// <summary>Share of characters that look like an identifier rather than scrambled text or symbol noise.</summary>
    public static double Readability(string text)
    {
        if (text.Length == 0) return 0;
        int good = text.Count(c => char.IsLetterOrDigit(c) || c is ' ' or '/' or '.' or '-' or '_' or ':');
        return (double)good / text.Length;
    }

    private static int FindAscii(ReadOnlySpan<byte> data, string token)
    {
        var needle = Encoding.ASCII.GetBytes(token);
        // both cases, because ROMs are inconsistent about which they store
        foreach (var candidate in new[] { needle, Encoding.ASCII.GetBytes(token.ToLowerInvariant()) })
        {
            int at = data.IndexOf(candidate);
            if (at >= 0) return at;
        }
        return -1;
    }
}
