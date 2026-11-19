using TuneForge.Core.Binary;

namespace TuneForge.Core.Maps;

public enum TrimAxis
{
    Row,
    Column,
}

/// <summary>What happened to the map's own axis value when the row or column was taken out.</summary>
public enum AxisTrim
{
    /// <summary>Nothing: an index axis, or an image axis with no address to move.</summary>
    None,

    /// <summary>The image cell that held the value was removed, and the axis moved with the rest.</summary>
    ImageCell,

    /// <summary>Another map reads the same image axis, so its cell is left in place.</summary>
    SharedImageCell,

    /// <summary>The axis keeps its values in the definition, and that one was dropped.</summary>
    FixedValue,
}

/// <summary>
/// Removing one row or column from a map: the cells are taken out of the image, every byte after them moves down, and
/// the definition shrinks to match. WinOLS calls this "Remove row / column".
///
/// This is a change to the file's size, so it belongs with <see cref="ImageStructure"/> rather than with the value
/// operations: the plan says which byte runs go, and every other definition is then classified with the same rules an
/// insert or delete of a byte range uses (before the change: unchanged, after it: moved, cut through: broken). A map
/// whose cells are laid out down a column takes one run per row, so the runs are a list, not a single range.
/// </summary>
public static class MapTrim
{
    /// <summary>Builds the plan for taking <paramref name="index"/> out of <paramref name="map"/>.</summary>
    public static TrimPlan Plan(MapDefinition map, TrimAxis axis, int index, IEnumerable<MapDefinition>? others = null) =>
        TrimPlan.For(map, axis, index, others);
}

public sealed class TrimPlan
{
    private TrimPlan(MapDefinition map, TrimAxis axis, int index, List<(int Offset, int Length)> runs, AxisTrim axisEffect)
    {
        Map = map;
        Axis = axis;
        Index = index;
        Runs = runs;
        AxisEffect = axisEffect;
    }

    public MapDefinition Map { get; }
    public TrimAxis Axis { get; }
    public int Index { get; }

    /// <summary>The byte runs that leave the image, sorted by offset and never overlapping.</summary>
    public IReadOnlyList<(int Offset, int Length)> Runs { get; }

    /// <summary>What happened to the axis value that belonged to the removed row or column.</summary>
    public AxisTrim AxisEffect { get; }

    /// <summary>True when the axis really lost that value (in the image, or from its fixed list).</summary>
    public bool DroppedAxisCell => AxisEffect is AxisTrim.ImageCell or AxisTrim.FixedValue;

    public int RemovedBytes => Runs.Sum(r => r.Length);

    /// <summary>
    /// Builds the plan for taking <paramref name="index"/> out of <paramref name="map"/>. Pass the project's other
    /// definitions as <paramref name="others"/> so a shared axis is left alone: dropping its cell would silently break
    /// every map that reads it.
    /// </summary>
    public static TrimPlan For(MapDefinition map, TrimAxis axis, int index, IEnumerable<MapDefinition>? others = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        int n = map.CellType.Size();
        var runs = new List<(int Offset, int Length)>();

        if (axis == TrimAxis.Row)
        {
            if (map.Rows <= 1)
                throw new InvalidOperationException($"'{map.Name}' has a single row; removing it would leave an empty map.");
            if ((uint)index >= (uint)map.Rows)
                throw new ArgumentOutOfRangeException(nameof(index), $"Row {index} is outside the {map.Rows} row(s) of '{map.Name}'.");
            if (!map.ColumnMajor) runs.Add((map.Address + index * map.Columns * n, map.Columns * n));
            else for (int c = 0; c < map.Columns; c++) runs.Add((map.Address + (c * map.Rows + index) * n, n));
        }
        else
        {
            if (map.Columns <= 1)
                throw new InvalidOperationException($"'{map.Name}' has a single column; removing it would leave an empty map.");
            if ((uint)index >= (uint)map.Columns)
                throw new ArgumentOutOfRangeException(nameof(index), $"Column {index} is outside the {map.Columns} column(s) of '{map.Name}'.");
            if (map.ColumnMajor) runs.Add((map.Address + index * map.Rows * n, map.Rows * n));
            else for (int r = 0; r < map.Rows; r++) runs.Add((map.Address + (r * map.Columns + index) * n, n));
        }

        // The axis value for a removed column (or row) goes with it, unless another map reads the same axis.
        var axisDef = axis == TrimAxis.Row ? map.YAxis : map.XAxis;
        var axisEffect = axisDef.Source switch
        {
            AxisSource.Fixed => AxisTrim.FixedValue,
            AxisSource.Image when axisDef.Address <= 0 => AxisTrim.None,
            AxisSource.Image => IsShared(axisDef, map, others) ? AxisTrim.SharedImageCell : AxisTrim.ImageCell,
            _ => AxisTrim.None,
        };
        if (axisEffect == AxisTrim.ImageCell)
        {
            int size = axisDef.CellType.Size();
            runs.Add((axisDef.Address + index * size, size));
        }

        runs.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        for (int i = 1; i < runs.Count; i++)
            if (runs[i].Offset < runs[i - 1].Offset + runs[i - 1].Length)
                throw new InvalidOperationException(
                    $"'{map.Name}': its axis at 0x{axisDef.Address:X} lies inside its own data, so the row/column cannot be removed cleanly.");

        return new TrimPlan(map, axis, index, runs, axisEffect);
    }

    private static bool IsShared(AxisDefinition axis, MapDefinition self, IEnumerable<MapDefinition>? others)
    {
        if (others == null) return false;
        foreach (var other in others)
        {
            if (ReferenceEquals(other, self)) continue;
            foreach (var candidate in new[] { other.XAxis, other.YAxis })
                if (candidate.Source == AxisSource.Image && candidate.Address == axis.Address) return true;
        }
        return false;
    }

    /// <summary>Returns the image with every planned run taken out, and the remaining bytes closed up.</summary>
    public byte[] Apply(ReadOnlySpan<byte> data)
    {
        foreach (var (offset, length) in Runs)
            if (offset < 0 || length <= 0 || offset + length > data.Length)
                throw new ArgumentOutOfRangeException(nameof(data),
                    $"'{Map.Name}' runs past the end of the {data.Length:N0}-byte image (0x{offset:X}+{length}).");

        var result = new byte[data.Length - RemovedBytes];
        int from = 0, to = 0;
        foreach (var (offset, length) in Runs)
        {
            int keep = offset - from;
            data.Slice(from, keep).CopyTo(result.AsSpan(to));
            from = offset + length;
            to += keep;
        }
        data[from..].CopyTo(result.AsSpan(to));
        return result;
    }

    /// <summary>Where a definition that is not the trimmed one ends up. Definitions before the change do not move.</summary>
    public Shifted Shift(MapDefinition other)
    {
        var shift = new Shifted(other.Address, ShiftOutcome.Unchanged);
        // back to front, so each run's offset is still valid in the partially compacted image
        for (int i = Runs.Count - 1; i >= 0; i--)
        {
            var (offset, length) = Runs[i];
            var step = ImageStructure.Shift(shift.Address, shift.Address + other.ByteLength, offset, -length);
            shift = new Shifted(step.Address, Worse(shift.Outcome, step.Outcome));
        }
        return shift;
    }

    private static ShiftOutcome Worse(ShiftOutcome a, ShiftOutcome b) =>
        (ShiftOutcome)Math.Max((int)a, (int)b);

    /// <summary>
    /// Applies the plan to the definition itself: one row or column fewer, its address and its axis moved with the
    /// bytes. A fixed axis loses the value that belonged to the removed column or row.
    /// </summary>
    public void ApplyTo(MapDefinition map)
    {
        map.Address = FirstSurviving(map.Address);
        if (Axis == TrimAxis.Row) map.Rows--; else map.Columns--;

        var axisDef = Axis == TrimAxis.Row ? map.YAxis : map.XAxis;
        if (AxisEffect == AxisTrim.ImageCell) axisDef.Address = FirstSurviving(axisDef.Address);
        if (AxisEffect == AxisTrim.FixedValue && Index < axisDef.FixedValues.Count)
            axisDef.FixedValues.RemoveAt(Index);
    }

    /// <summary>New offset of a byte that survives, or of the first surviving byte at or after <paramref name="offset"/>.</summary>
    public int FirstSurviving(int offset)
    {
        int start = offset;
        foreach (var (runOffset, length) in Runs)
            if (runOffset <= start && start < runOffset + length) start = runOffset + length;

        int removed = 0;
        foreach (var (runOffset, length) in Runs)
            if (runOffset + length <= start) removed += length;
        return start - removed;
    }
}
