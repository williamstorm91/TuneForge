using TuneForge.Core.Binary;

namespace TuneForge.Core.Maps;

/// <summary>One map that holds values outside the range its own definition declares.</summary>
public sealed record LimitBreach(MapDefinition Map, int Cells, double? Lowest, double? Highest)
{
    public string Describe(string unit) =>
        $"{Map.Name}: {Cells} cell(s) outside {Map.Min?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "-"}" +
        $"..{Map.Max?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) ?? "-"}" +
        (unit.Length > 0 ? " " + unit : "") +
        $" (lowest {Lowest?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}, highest {Highest?.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)})";
}

/// <summary>
/// Finds the maps whose values sit outside the minimum and maximum their definition declares. WinOLS offers this from the
/// map list ("select maps where the values exceed the defined range"); it is the check that catches a tune that ran past
/// a sensor's usable range, which no checksum can see.
/// </summary>
public static class MapLimits
{
    public static List<LimitBreach> Outside(BinaryImage image, IEnumerable<MapDefinition> maps)
    {
        var found = new List<LimitBreach>();
        foreach (var map in maps)
        {
            if (map.Min is null && map.Max is null) continue;
            var accessor = new MapAccessor(image, map);
            if (!accessor.IsInImage) continue;

            int cells = 0;
            double? lowest = null, highest = null;
            for (int r = 0; r < map.Rows; r++)
                for (int c = 0; c < map.Columns; c++)
                {
                    double v = accessor.Get(r, c);
                    bool low = map.Min is { } min && v < min;
                    bool high = map.Max is { } max && v > max;
                    if (!low && !high) continue;
                    cells++;
                    lowest = lowest is { } l ? Math.Min(l, v) : v;
                    highest = highest is { } h ? Math.Max(h, v) : v;
                }
            if (cells > 0) found.Add(new LimitBreach(map, cells, lowest, highest));
        }
        return found;
    }
}
