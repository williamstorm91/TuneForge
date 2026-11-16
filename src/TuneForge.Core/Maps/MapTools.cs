using System.Globalization;
using System.Text;

namespace TuneForge.Core.Maps;

/// <summary>Cell rectangle, inclusive bounds.</summary>
public readonly record struct CellRect(int Row0, int Col0, int Row1, int Col1)
{
    public IEnumerable<(int Row, int Col)> Cells()
    {
        for (int r = Row0; r <= Row1; r++)
            for (int c = Col0; c <= Col1; c++)
                yield return (r, c);
    }
}

/// <summary>Selection tools that tuners use on maps (each call is one undo step).</summary>
public static class MapTools
{
    /// <summary>
    /// Fills the rectangle by interpolating between its edges: linearly along a single row/column,
    /// bilinearly from the four corners otherwise.
    /// </summary>
    public static void Interpolate(MapAccessor acc, CellRect rect)
    {
        var (r0, c0, r1, c1) = rect;
        using var step = acc.Image.History?.Begin($"Interpolate {acc.Map.Name}");
        double tl = acc.Get(r0, c0), tr = acc.Get(r0, c1), bl = acc.Get(r1, c0), br = acc.Get(r1, c1);
        for (int r = r0; r <= r1; r++)
            for (int c = c0; c <= c1; c++)
            {
                double fy = r1 == r0 ? 0 : (double)(r - r0) / (r1 - r0);
                double fx = c1 == c0 ? 0 : (double)(c - c0) / (c1 - c0);
                double top = tl + (tr - tl) * fx, bottom = bl + (br - bl) * fx;
                acc.Set(r, c, top + (bottom - top) * fy);
            }
    }

    /// <summary>Replaces each selected cell with the mean of itself and its neighbours (3×3, clipped at the edges).</summary>
    public static void Smooth(MapAccessor acc, IEnumerable<(int Row, int Col)> cells)
    {
        var v = acc.ReadAll();
        int rows = acc.Map.Rows, cols = acc.Map.Columns;
        using var step = acc.Image.History?.Begin($"Smooth {acc.Map.Name}");
        foreach (var (r, c) in cells)
        {
            double sum = 0;
            int n = 0;
            for (int dr = -1; dr <= 1; dr++)
                for (int dc = -1; dc <= 1; dc++)
                {
                    int rr = r + dr, cc = c + dc;
                    if (rr < 0 || cc < 0 || rr >= rows || cc >= cols) continue;
                    sum += v[rr, cc];
                    n++;
                }
            acc.Set(r, c, sum / n);
        }
    }

    /// <summary>Copies cell values from another accessor of the same map (e.g. the original or comparison version).</summary>
    public static void CopyFrom(MapAccessor target, MapAccessor source, IEnumerable<(int Row, int Col)> cells)
    {
        using var step = target.Image.History?.Begin($"Copy from comparison into {target.Map.Name}");
        foreach (var (r, c) in cells) target.Set(r, c, source.Get(r, c));
    }

    // ---------- CSV ----------

    /// <summary>Semicolon-separated table: first row = X axis, first column = Y axis, top-left = unit.</summary>
    public static string ToCsv(MapAccessor acc)
    {
        var sb = new StringBuilder();
        var x = acc.XAxisValues();
        var y = acc.YAxisValues();
        sb.Append(acc.Map.Unit);
        foreach (var v in x) sb.Append(';').Append(v.ToString("R", CultureInfo.InvariantCulture));
        sb.AppendLine();
        for (int r = 0; r < acc.Map.Rows; r++)
        {
            sb.Append(y[r].ToString("R", CultureInfo.InvariantCulture));
            for (int c = 0; c < acc.Map.Columns; c++) sb.Append(';').Append(acc.Get(r, c).ToString("R", CultureInfo.InvariantCulture));
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>
    /// Imports values written by <see cref="ToCsv"/> (or any table with an axis row and axis column).
    /// Separators ; , or tab. Returns the number of cells written.
    /// </summary>
    public static int FromCsv(MapAccessor acc, string csv)
    {
        var lines = csv.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2) throw new FormatException("The file needs an axis row and at least one data row.");
        char sep = lines[0].Contains(';') ? ';' : lines[0].Contains('\t') ? '\t' : ',';
        var rows = lines.Skip(1).Select(l => l.Split(sep)).ToList();
        if (rows.Count != acc.Map.Rows || rows.Any(r => r.Length - 1 != acc.Map.Columns))
            throw new FormatException($"The table is {rows.Count}×{rows.Max(r => r.Length) - 1}, the map is {acc.Map.Rows}×{acc.Map.Columns} (rows × columns).");
        int written = 0;
        using var step = acc.Image.History?.Begin($"Import CSV into {acc.Map.Name}");
        for (int r = 0; r < rows.Count; r++)
            for (int c = 0; c < acc.Map.Columns; c++)
            {
                if (!double.TryParse(rows[r][c + 1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    throw new FormatException($"Row {r + 2}, column {c + 2}: '{rows[r][c + 1]}' is not a number.");
                acc.Set(r, c, v);
                written++;
            }
        return written;
    }
}
