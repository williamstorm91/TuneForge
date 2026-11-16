using System.Globalization;
using System.Net;
using System.Text;
using TuneForge.Core.Checksums;
using TuneForge.Core.Maps;
using TuneForge.Core.Projects;

namespace TuneForge.Core.Compare;

/// <summary>
/// Human-readable summary of what changed between two versions: per map the changed cells and the
/// value range before/after, unmapped byte ranges, and checksum status. Rendered as HTML for customers
/// and as plain text for notes.
/// </summary>
public sealed class CompareReport
{
    public sealed record MapLine(string Name, string Folder, string Unit, int ChangedCells, int TotalCells,
        double MinBefore, double MaxBefore, double MinAfter, double MaxAfter, double MaxDelta, double MaxDeltaPercent);

    public string ProjectName { get; private init; } = "";
    public string From { get; private init; } = "";
    public string To { get; private init; } = "";
    public DateTimeOffset Created { get; private init; } = DateTimeOffset.Now;
    public ProjectInfo Info { get; private init; } = new();
    public int BytesChanged { get; private init; }
    public List<MapLine> Maps { get; } = [];
    public List<DiffRange> Unmapped { get; } = [];
    public List<ChecksumResult> Checksums { get; } = [];

    public static CompareReport Build(Project project, ProjectVersion from, ProjectVersion to)
    {
        var r = new CompareReport
        {
            ProjectName = project.Name,
            From = from.Name,
            To = to.Name,
            Info = project.Info,
            BytesChanged = BinaryDiff.CountDifferentBytes(from.Image.Span, to.Image.Span),
        };
        foreach (var c in BinaryDiff.ChangedMaps(from.Image, to.Image, project.Maps).OrderBy(c => c.Map.Folder).ThenBy(c => c.Map.Address))
        {
            var a = new MapAccessor(from.Image, c.Map).ReadAll().Cast<double>().ToList();
            var b = new MapAccessor(to.Image, c.Map).ReadAll().Cast<double>().ToList();
            double maxPct = a.Zip(b).Where(p => p.First != 0).Select(p => Math.Abs((p.Second - p.First) / p.First * 100)).DefaultIfEmpty(0).Max();
            r.Maps.Add(new MapLine(c.Map.Name, c.Map.Folder, c.Map.Unit, c.ChangedCells, c.Map.CellCount,
                a.Min(), a.Max(), b.Min(), b.Max(), c.MaxAbsDelta, maxPct));
        }
        r.Unmapped.AddRange(BinaryDiff.UnmappedChanges(from.Image, to.Image, project.Maps));
        try { r.Checksums.AddRange(ChecksumEngine.VerifyAll(to.Image, project.Checksums)); }
        catch (InvalidOperationException) { /* broken checksum setup: report shows none */ }
        return r;
    }

    private static string N(double v) => v.ToString(Math.Abs(v) >= 100 ? "0.#" : "0.###", CultureInfo.InvariantCulture);

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Change report — {ProjectName}");
        sb.AppendLine($"{From} → {To}   ({Created:yyyy-MM-dd HH:mm})");
        if (Info.EcuName.Length > 0 || Info.SoftwareNumber.Length > 0) sb.AppendLine($"ECU {Info.EcuName}  SW {Info.SoftwareNumber}  HW {Info.HardwareNumber}".Trim());
        sb.AppendLine($"{BytesChanged:N0} bytes changed, {Maps.Count} map(s).");
        sb.AppendLine();
        foreach (var m in Maps)
            sb.AppendLine($"  {m.Name,-36} {m.ChangedCells,4}/{m.TotalCells,-4} cells   {N(m.MinBefore)}–{N(m.MaxBefore)} → {N(m.MinAfter)}–{N(m.MaxAfter)} {m.Unit}   max Δ {N(m.MaxDelta)} ({m.MaxDeltaPercent:0.#}%)");
        if (Unmapped.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"  Changes outside defined maps: {Unmapped.Count} range(s), {Unmapped.Sum(u => u.Length):N0} bytes");
            foreach (var u in Unmapped.Take(50)) sb.AppendLine($"    0x{u.Start:X6}  {u.Length} bytes");
        }
        if (Checksums.Count > 0)
        {
            sb.AppendLine();
            foreach (var c in Checksums) sb.AppendLine($"  Checksum {c.Block.Name}: {(c.IsValid ? "OK" : "WRONG")}");
        }
        return sb.ToString();
    }

    public string ToHtml()
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var sb = new StringBuilder();
        sb.Append("""
            <!doctype html><html><head><meta charset="utf-8"><title>Change report</title>
            <style>
            body{font-family:Segoe UI,Arial,sans-serif;margin:32px;color:#1f2937}
            h1{font-size:22px;margin:0 0 4px} .sub{color:#6b7280;margin-bottom:18px}
            table{border-collapse:collapse;width:100%;margin:10px 0 22px;font-size:13px}
            th,td{border-bottom:1px solid #e5e7eb;padding:6px 8px;text-align:left} th{background:#f3f4f6}
            td.n{text-align:right;font-variant-numeric:tabular-nums} .ok{color:#15803d;font-weight:600} .bad{color:#b91c1c;font-weight:600}
            .pill{display:inline-block;background:#eef2ff;color:#3730a3;border-radius:10px;padding:1px 8px;margin-right:6px}
            </style></head><body>
            """);
        sb.Append($"<h1>Change report — {E(ProjectName)}</h1><div class=\"sub\">{E(From)} → {E(To)} · {Created:yyyy-MM-dd HH:mm}</div>");
        sb.Append("<div>");
        foreach (var (k, v) in new[] { ("Vehicle", $"{Info.Make} {Info.Model} {Info.Engine}".Trim()), ("ECU", Info.EcuName), ("SW", Info.SoftwareNumber), ("HW", Info.HardwareNumber), ("Customer", Info.Customer) })
            if (v.Length > 0) sb.Append($"<span class=\"pill\">{k}: {E(v)}</span>");
        sb.Append($"</div><p>{BytesChanged:N0} bytes changed in {Maps.Count} map(s).</p>");
        sb.Append("<table><tr><th>Map</th><th>Folder</th><th>Cells changed</th><th>Before</th><th>After</th><th>Max Δ</th><th>Max Δ %</th></tr>");
        foreach (var m in Maps)
            sb.Append($"<tr><td>{E(m.Name)}</td><td>{E(m.Folder)}</td><td class=\"n\">{m.ChangedCells} / {m.TotalCells}</td>" +
                      $"<td class=\"n\">{N(m.MinBefore)} – {N(m.MaxBefore)} {E(m.Unit)}</td><td class=\"n\">{N(m.MinAfter)} – {N(m.MaxAfter)} {E(m.Unit)}</td>" +
                      $"<td class=\"n\">{N(m.MaxDelta)}</td><td class=\"n\">{m.MaxDeltaPercent:0.#} %</td></tr>");
        sb.Append("</table>");
        if (Unmapped.Count > 0)
            sb.Append($"<p>Changes outside defined maps: {Unmapped.Count} range(s), {Unmapped.Sum(u => u.Length):N0} bytes.</p>");
        if (Checksums.Count > 0)
        {
            sb.Append("<table><tr><th>Checksum</th><th>Status</th></tr>");
            foreach (var c in Checksums) sb.Append($"<tr><td>{E(c.Block.Name)}</td><td class=\"{(c.IsValid ? "ok" : "bad")}\">{(c.IsValid ? "OK" : "Wrong")}</td></tr>");
            sb.Append("</table>");
        }
        sb.Append("</body></html>");
        return sb.ToString();
    }
}
