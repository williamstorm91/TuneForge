using System.Globalization;
using System.Text;
using TuneForge.Core.Maps;
using TuneForge.Core.Projects;

namespace TuneForge.Core.Compare;

/// <summary>
/// The map list as a page made for paper: every definition with address, shape, cell type, unit, scaling, limits, folder
/// and axes, plus the project's properties in the header and a change column when a comparison version is given.
///
/// Printing is done by the browser (<c>Ctrl+P</c>, or "save as PDF"), which is a better print pipeline than anything hand
/// written here would be - and it makes the output checkable, because the page is a file the tests can read.
/// </summary>
public static class MapListPage
{
    /// <summary>How the page is laid out when it is printed: paper, orientation, margins and type size.</summary>
    public sealed class Options
    {
        /// <summary>A4, A5, Letter or Legal - whatever the CSS <c>@page size</c> understands.</summary>
        public string Paper { get; set; } = "A4";
        public bool Landscape { get; set; }
        public double MarginMm { get; set; } = 14;
        /// <summary>Body type in points; the table shrinks or grows with it.</summary>
        public double FontPt { get; set; } = 11;

        public string Css() =>
            $"@page{{size:{Paper}{(Landscape ? " landscape" : "")};margin:{MarginMm.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}mm}}";

        public string Summary() =>
            $"{Paper}{(Landscape ? " landscape" : " portrait")}, {MarginMm.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} mm margins, {FontPt.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} pt";
    }

    public static string Build(Project project, ProjectVersion? against = null, Options? options = null)
    {
        options ??= new Options();
        var sb = new StringBuilder();
        static string E(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

        sb.Append("<!doctype html><meta charset=\"utf-8\"><title>").Append(E(project.Name)).Append(" — map list</title>");
        sb.Append("<style>")
          .Append($"body{{font:{options.FontPt.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}pt/1.45 -apple-system,Segoe UI,Roboto,sans-serif;margin:18px;color:#111}}")
          .Append("h1{font-size:18px;margin:0 0 4px}h2{font-size:12px;margin:16px 0 4px;page-break-after:avoid}")
          .Append(".meta{color:#555;margin-bottom:10px}")
          .Append("table{border-collapse:collapse;width:100%}")
          .Append("th,td{padding:3px 6px;border-bottom:1px solid #e3e6ea;text-align:left;vertical-align:top}")
          .Append("th{font-size:10px;text-transform:uppercase;letter-spacing:.04em;color:#666;border-bottom:1px solid #bbb}")
          .Append("td.n{text-align:right;font-variant-numeric:tabular-nums}")
          .Append(".m{font-family:ui-monospace,Consolas,monospace;font-size:10px}")
          .Append(".changed{font-weight:600}")
          .Append("tr{page-break-inside:avoid}")
          .Append("@media print{").Append(options.Css()).Append("}")
          .Append("</style>");

        sb.Append("<h1>").Append(E(project.Name)).Append("</h1>");
        var parts = new List<string>();
        void Add(string label, string value) { if (value.Length > 0) parts.Add(label + " " + value); }
        Add("", project.Info.VehicleType);
        Add("ECU", (project.Info.EcuName + " " + project.Info.SoftwareNumber).Trim());
        Add("HW", project.Info.HardwareNumber);
        Add("customer", project.Info.Customer);
        sb.Append("<div class=\"meta\">").Append(E(string.Join(" · ", parts))).Append("</div>");
        if (against != null) sb.Append("<div class=\"meta\">Changes against ").Append(E(against.Name)).Append("</div>");
        sb.Append("<div class=\"meta\">").Append(project.Maps.Count.ToString("N0", CultureInfo.InvariantCulture))
          .Append(" definition(s) · ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append("</div>");

        var changes = against != null && !ReferenceEquals(against, project.Original)
            ? BinaryDiff.ChangedMaps(project.Original.Image, against.Image, project.Maps).ToDictionary(c => c.Map.Id)
            : [];

        foreach (var folder in project.Maps.GroupBy(m => m.Folder.Length > 0 ? m.Folder : "(no folder)").OrderBy(g => g.Key))
        {
            sb.Append("<h2>").Append(E(folder.Key)).Append(" <span class=\"meta\">(").Append(folder.Count()).Append(")</span></h2>");
            sb.Append("<table><tr><th>Name</th><th class=\"m\">Address</th><th class=\"n\">Shape</th><th>Type</th>")
              .Append("<th>Unit</th><th>Scaling</th><th class=\"n\">Min</th><th class=\"n\">Max</th>")
              .Append("<th>Axes</th><th class=\"n\">Changed</th></tr>");
            foreach (var map in folder.OrderBy(m => m.Address))
            {
                bool changed = changes.TryGetValue(map.Id, out var change);
                sb.Append("<tr").Append(changed ? " class=\"changed\"" : "").Append('>');
                sb.Append("<td>").Append(E(map.Name)).Append(map.Description.Length > 0 ? "<br><span class=\"meta\">" + E(map.Description) + "</span>" : "").Append("</td>");
                sb.Append("<td class=\"m\">0x").Append(map.Address.ToString("X", CultureInfo.InvariantCulture)).Append("</td>");
                sb.Append("<td class=\"n\">").Append(map.Columns).Append('×').Append(map.Rows).Append("</td>");
                sb.Append("<td>").Append(E(map.CellType.ToString())).Append(map.ColumnMajor ? " <span class=\"meta\">inv</span>" : "").Append("</td>");
                sb.Append("<td>").Append(E(map.Unit)).Append("</td>");
                sb.Append("<td class=\"m\">").Append(E(map.Scaling.Describe())).Append("</td>");
                sb.Append("<td class=\"n\">").Append(map.Min?.ToString("0.###", CultureInfo.InvariantCulture) ?? "").Append("</td>");
                sb.Append("<td class=\"n\">").Append(map.Max?.ToString("0.###", CultureInfo.InvariantCulture) ?? "").Append("</td>");
                sb.Append("<td class=\"m\">").Append(E(Axes(map))).Append("</td>");
                sb.Append("<td class=\"n\">").Append(changed ? change!.ChangedCells.ToString(CultureInfo.InvariantCulture) : "").Append("</td>");
                sb.Append("</tr>");
            }
            sb.Append("</table>");
        }
        return sb.ToString();

        static string Axes(MapDefinition map)
        {
            // the name and where the points come from: a printed list has to be checkable against the file
            static string One(AxisDefinition axis)
            {
                string where = axis.Source switch
                {
                    AxisSource.Image => "0x" + axis.Address.ToString("X", CultureInfo.InvariantCulture),
                    AxisSource.Fixed => axis.FixedValues.Count + " fixed",
                    _ => "index",
                };
                return axis.Name.Length > 0 ? axis.Name + " " + where : where;
            }
            return map.Rows > 1 ? One(map.XAxis) + " / " + One(map.YAxis) : One(map.XAxis);
        }
    }
}
