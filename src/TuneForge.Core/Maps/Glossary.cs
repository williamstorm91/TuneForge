using System.Globalization;
using System.Text;

namespace TuneForge.Core.Maps;

/// <summary>
/// A translation glossary for map texts: Bosch's files are German ("Einspritzmenge", "Grad KW", "Kennfeld"), and a tuner
/// who does not read German spends the first hour translating by hand.
///
/// The file is CSV, one entry per line, <c>from;to</c>, because a translator can work in a spreadsheet. Entries are
/// matched longest first and only at word boundaries, so "Kennfeld" does not fire inside "Kennfeldgrenze" unless that
/// longer phrase has its own entry - which is how a glossary should behave.
/// </summary>
public sealed class Glossary
{
    public sealed record Entry(string From, string To);

    private readonly List<Entry> _entries = [];

    public IReadOnlyList<Entry> Entries => _entries;

    /// <summary>Matched longest first, so a specific phrase wins over a word it contains.</summary>
    private void Sort() => _entries.Sort((a, b) => b.From.Length.CompareTo(a.From.Length));

    public Glossary Add(string from, string to)
    {
        if (from.Trim().Length == 0) return this;
        _entries.RemoveAll(e => string.Equals(e.From, from.Trim(), StringComparison.OrdinalIgnoreCase));
        _entries.Add(new Entry(from.Trim(), to.Trim()));
        Sort();
        return this;
    }

    /// <summary>Translates one piece of text; text with no matching entry is returned unchanged.</summary>
    public string Translate(string text)
    {
        if (text.Length == 0 || _entries.Count == 0) return text;
        string result = text;
        foreach (var entry in _entries)
            result = ReplaceWord(result, entry.From, entry.To);
        return result;
    }

    /// <summary>
    /// Replaces whole words and phrases only. A German compound is one word, so "Einspritz" inside "Einspritzmenge" is
    /// not replaced - a glossary that did that would corrupt every compound in the file.
    /// </summary>
    private static string ReplaceWord(string text, string from, string to)
    {
        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            int found = text.IndexOf(from, i, StringComparison.OrdinalIgnoreCase);
            if (found < 0) { sb.Append(text, i, text.Length - i); break; }
            bool startOk = found == 0 || !IsWord(text[found - 1]);
            int end = found + from.Length;
            bool endOk = end >= text.Length || !IsWord(text[end]);
            sb.Append(text, i, found - i);
            if (startOk && endOk) sb.Append(to);
            else sb.Append(text, found, from.Length);
            i = end;
        }
        return sb.ToString();

        static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';
    }

    /// <summary>
    /// Applies the glossary to a set of definitions. Names, descriptions and folders are separate switches because a
    /// translated name is a guess at what the tuner wants, while a translated description is usually safe.
    /// </summary>
    public int ApplyTo(IEnumerable<MapDefinition> maps, bool names = true, bool descriptions = true, bool folders = true,
        bool units = true)
    {
        int changed = 0;
        foreach (var map in maps)
        {
            string before = map.Name + "\u0000" + map.Description + "\u0000" + map.Folder + "\u0000" + map.Unit;
            if (names) map.Name = Translate(map.Name);
            if (descriptions) map.Description = Translate(map.Description);
            if (folders) map.Folder = Translate(map.Folder);
            if (units) map.Unit = Translate(map.Unit);
            if (before != map.Name + "\u0000" + map.Description + "\u0000" + map.Folder + "\u0000" + map.Unit) changed++;
        }
        return changed;
    }

    // ---------------- files ----------------

    /// <summary>Reads <c>from;to</c> lines. <c>#</c> starts a comment; a missing arrow leaves the text alone.</summary>
    public static Glossary Parse(string text)
    {
        var glossary = new Glossary();
        foreach (string raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int split = line.IndexOf(';');
            if (split <= 0) continue;
            glossary.Add(line[..split], line[(split + 1)..]);
        }
        return glossary;
    }

    public static Glossary Load(string path) => Parse(File.ReadAllText(path));

    public string ToCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# TuneForge glossary: from;to  — longest entry wins, whole words only");
        foreach (var entry in _entries) sb.AppendLine(entry.From + ";" + entry.To);
        return sb.ToString();
    }

    public void Save(string path) => File.WriteAllText(path, ToCsv(), Encoding.UTF8);

    /// <summary>
    /// The starting glossary: the German terms Bosch uses for the parts of a calibration, and the units its files write
    /// as words ("Grad KW", "Upm"). Deliberately short and literal - it is a starting point a tuner extends, not a claim
    /// to translate every comment in a DAMOS file.
    /// </summary>
    public static Glossary BoschGerman()
    {
        var g = new Glossary();
        foreach (var (from, to) in new[]
                 {
                     ("Einspritzmenge", "Injection quantity"), ("Einspritzzeit", "Injection time"),
                     ("Einspritzung", "Injection"), ("Einspritz", "Injection"),
                     ("Zündwinkel", "Ignition angle"), ("Zündung", "Ignition"), ("Zünd", "Ignition"),
                     ("Kennfelder", "Maps"), ("Kennfeld", "Map"), ("Kennlinien", "Curves"),
                     ("Kennlinie", "Curve"), ("Kennwerte", "Values"), ("Kennwert", "Value"),
                     ("Leerlauf", "Idle"), ("Leerlaufdrehzahl", "Idle speed"),
                     ("Füllung", "Load"), ("Drehzahl", "Speed"), ("Temperatur", "Temperature"),
                     ("Kühlmittel", "Coolant"), ("Ansaugluft", "Intake air"), ("Luftmasse", "Air mass"),
                     ("Kraftstoff", "Fuel"), ("Druck", "Pressure"), ("Ladedruck", "Boost pressure"),
                     ("Begrenzung", "Limitation"), ("Moment", "Torque"), ("Drehmoment", "Torque"),
                     ("Abgas", "Exhaust"), ("Sonde", "Sensor"), ("Gemisch", "Mixture"),
                     ("Regelung", "Control"), ("Steuerung", "Control"), ("Schalter", "Switch"),
                     ("Faktor", "Factor"), ("Korrektur", "Correction"), ("Offset", "Offset"),
                     ("Wert", "Value"), ("Grenze", "Limit"), ("Schwelle", "Threshold"),
                     ("Start", "Start"), ("Warmlauf", "Warm-up"), ("Sicherheit", "Safety"),
                     ("Diagnose", "Diagnosis"), ("Fehler", "Error"), ("Erkennung", "Detection"),
                     ("Fahrzeug", "Vehicle"), ("Getriebe", "Transmission"), ("Automatik", "Automatic"),
                     ("Grad KW", "°CA"), ("Grad C", "°C"), ("Upm", "rpm"), ("U/min", "rpm"),
                     ("Sekunden", "seconds"), ("Sekunde", "second"),
                 })
            g.Add(from, to);
        return g;
    }
}
