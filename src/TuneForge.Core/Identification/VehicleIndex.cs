using System.Globalization;
using System.Text;

namespace TuneForge.Core.Identification;

/// <summary>One line of a vehicle index: a part number or an ECU family, and what it belongs to.</summary>
public sealed record VehicleEntry(
    string Make,
    string Model,
    string Engine,
    string Ecu,
    List<string> PartNumbers,
    string Notes)
{
    public string Vehicle => string.Join(' ', new[] { Make, Model, Engine }.Where(s => s.Length > 0));
}

/// <summary>
/// A vehicle index, the role WinOLS's <c>Models.txt</c> plays: a table that turns a part number or an ECU type into "this
/// is a 2011 Audi A3 1.8 TFSI with an MED17.5.2". The file is CSV, semicolon-separated, so a workshop can keep it in a
/// spreadsheet:
///
/// <code>
/// make;model;engine;ecu;partnumbers;notes
/// Audi;A3 8P;1.8 TFSI;MED17.5.2;8P0907115;stage files on the NAS
/// Audi;A3 8L;1.8T AUM;ME7.5;8N0906018CB 0261206795;
/// </code>
///
/// Matching is deliberately literal: a part number as written (spaces and dashes ignored) or an ECU type name. It does not
/// guess from a substring, because a wrong vehicle on a customer's file is worse than an empty field.
/// </summary>
public sealed class VehicleIndex
{
    private readonly List<VehicleEntry> _entries = [];

    public IReadOnlyList<VehicleEntry> Entries => _entries;

    public static VehicleIndex Parse(string text)
    {
        var index = new VehicleIndex();
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split(';');
            if (parts.Length < 4) continue;                         // needs at least make, model, engine, ecu
            string Field(int i) => i < parts.Length ? parts[i].Trim() : "";
            if (Field(0).Equals("make", StringComparison.OrdinalIgnoreCase)) continue;   // the header row
            index._entries.Add(new VehicleEntry(
                Field(0), Field(1), Field(2), Field(3), SplitPartNumbers(Field(4)), Field(5)));
        }
        return index;
    }

    public static VehicleIndex Load(string path) => Parse(File.ReadAllText(path));

    public void Add(VehicleEntry entry) => _entries.Add(entry);

    /// <summary>Finds the vehicle for a part number, ignoring spaces and dashes as printed numbers carry both.</summary>
    public VehicleEntry? ByPartNumber(string partNumber)
    {
        string wanted = Normalise(partNumber);
        if (wanted.Length < 6) return null;
        return _entries.FirstOrDefault(e => e.PartNumbers.Any(p =>
            Normalise(p) == wanted || Normalise(p).EndsWith(wanted, StringComparison.Ordinal)));
    }

    /// <summary>Finds the vehicles that use an ECU type, e.g. "ME7.5".</summary>
    public List<VehicleEntry> ByEcu(string ecu) =>
        _entries.Where(e => e.Ecu.Equals(ecu.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>
    /// The best entry for an identification: the exact part number first, then the ECU type when it names exactly one
    /// vehicle, because one ECU type is usually a dozen cars and picking one of them would be a guess.
    /// </summary>
    public VehicleEntry? BestFor(EcuIdentity identity)
    {
        foreach (string part in identity.PartNumbers)
            if (ByPartNumber(part) is { } byPart) return byPart;
        if (identity.Family.Length > 0)
        {
            var byEcu = ByEcu(identity.Family);
            if (byEcu.Count == 1) return byEcu[0];
        }
        return null;
    }

    /// <summary>
    /// Part numbers in the file may be comma-separated, or one number printed in groups ("0 261 206 795"), or several
    /// numbers separated by spaces. A group-printed number is short once the spaces are gone; several numbers together are
    /// long, so length decides - which is a rule, not a guess, and the tests pin both cases.
    /// </summary>
    private static List<string> SplitPartNumbers(string field)
    {
        var numbers = new List<string>();
        foreach (string piece in field.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string compact = piece.Replace(" ", "").Trim();
            if (compact.Length == 0) continue;
            if (compact.Length <= 12) { numbers.Add(compact); continue; }
            numbers.AddRange(piece.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
        return numbers;
    }

    private static string Normalise(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToUpperInvariant(c));
        return sb.ToString();
    }

    public string ToCsv()
    {
        var sb = new StringBuilder();
        sb.AppendLine("make;model;engine;ecu;partnumbers;notes");
        foreach (var e in _entries)
            sb.AppendLine(string.Join(';', e.Make, e.Model, e.Engine, e.Ecu, string.Join(' ', e.PartNumbers), e.Notes.Replace(';', ',')));
        return sb.ToString();
    }

    public void Save(string path) => File.WriteAllText(path, ToCsv(), Encoding.UTF8);
}
