using TuneForge.Core.Binary;

namespace TuneForge.Core.Maps;

/// <summary>
/// ECUs often store a map more than once (redundant copies, one per bank or per driving mode). A tune that changes
/// only one copy may do nothing, so tuners look for the others and change them together.
/// </summary>
public static class MapCopies
{
    /// <summary>
    /// Addresses where the map's data occurs again, byte for byte, in <paramref name="image"/> (normally the original).
    /// Copies are aligned to the cell size and don't overlap the map or each other. Near-constant maps (fewer than
    /// three distinct values) are skipped: their bytes appear all over a binary and mean nothing.
    /// </summary>
    public static List<int> Find(BinaryImage image, MapDefinition map, int maxResults = 64)
    {
        var result = new List<int>();
        if (!image.Contains(map.Address, map.ByteLength) || map.ByteLength < 4) return result;
        var acc = new MapAccessor(image, map);
        if (acc.ReadAll().Cast<double>().Distinct().Take(3).Count() < 3) return result;

        var data = image.Span;
        var pattern = data.Slice(map.Address, map.ByteLength);
        int size = map.CellType.Size();
        int pos = 0;
        while (pos <= data.Length - pattern.Length && result.Count < maxResults)
        {
            int hit = data[pos..].IndexOf(pattern);
            if (hit < 0) break;
            int at = pos + hit;
            bool overlapsSelf = at < map.EndAddress && map.Address < at + map.ByteLength;
            if (!overlapsSelf && at % size == map.Address % size)
            {
                result.Add(at);
                pos = at + pattern.Length;
                continue;
            }
            pos = at + 1;
        }
        return result;
    }

    /// <summary>
    /// A definition for the copy at <paramref name="address"/>. Axes stored in the image move with it when the same
    /// axis bytes sit at the same distance from the copy; otherwise the copy shares the original's axes.
    /// </summary>
    public static MapDefinition DefinitionFor(BinaryImage image, MapDefinition map, int address)
    {
        var copy = map.Clone();
        copy.Address = address;
        copy.Name = $"{map.Name} (copy at 0x{address:X})";
        copy.CopyOf = map.CopyOf ?? map.Id;
        int delta = address - map.Address;
        ShiftAxis(image, copy.XAxis, map.Columns, delta);
        ShiftAxis(image, copy.YAxis, map.Rows, delta);
        return copy;
    }

    /// <summary>The other members of the map's copy group (the map it copies, and every copy of the same map).</summary>
    public static List<MapDefinition> Group(IEnumerable<MapDefinition> maps, MapDefinition map)
    {
        var root = map.CopyOf ?? map.Id;
        return maps.Where(m => m != map && (m.Id == root || m.CopyOf == root) && m.ByteLength == map.ByteLength).ToList();
    }

    /// <summary>Writes the map's bytes into each copy as one undo step. Returns how many copies changed.</summary>
    public static int WriteToCopies(BinaryImage image, MapDefinition map, IEnumerable<MapDefinition> copies)
    {
        var bytes = image.Span.Slice(map.Address, map.ByteLength).ToArray();
        int n = 0;
        using var step = image.History?.Begin($"Copy {map.Name} to its copies");
        foreach (var c in copies)
        {
            if (!image.Contains(c.Address, bytes.Length) || image.Span.Slice(c.Address, bytes.Length).SequenceEqual(bytes)) continue;
            image.WriteBytes(c.Address, bytes);
            n++;
        }
        return n;
    }

    private static void ShiftAxis(BinaryImage image, AxisDefinition axis, int count, int delta)
    {
        if (axis.Source != AxisSource.Image) return;
        int len = count * axis.CellType.Size(), moved = axis.Address + delta;
        if (!image.Contains(axis.Address, len) || !image.Contains(moved, len)) return;
        if (image.Span.Slice(axis.Address, len).SequenceEqual(image.Span.Slice(moved, len))) axis.Address = moved;
    }
}
