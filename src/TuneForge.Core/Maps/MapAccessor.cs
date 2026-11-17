using TuneForge.Core.Binary;

namespace TuneForge.Core.Maps;

/// <summary>Reads and writes physical map values in an image according to a definition.</summary>
public sealed class MapAccessor(BinaryImage image, MapDefinition map)
{
    public BinaryImage Image { get; } = image;
    public MapDefinition Map { get; } = map;

    public bool IsInImage => Image.Contains(Map.Address, Map.ByteLength);

    public double GetRaw(int row, int col) => Image.ReadRaw(Map.CellOffset(row, col), Map.CellType, Map.Endianness);

    public double Get(int row, int col) => Map.Scaling.ToPhysical(GetRaw(row, col));

    /// <summary>Writes a physical value; returns the value actually stored after rounding/clamping.</summary>
    public double Set(int row, int col, double physical)
    {
        if (Map.Min is { } min) physical = Math.Max(physical, min);
        if (Map.Max is { } max) physical = Math.Min(physical, max);
        int offset = Map.CellOffset(row, col);
        Image.WriteRaw(offset, Map.CellType, Map.Endianness, Map.Scaling.ToRaw(physical));
        return Get(row, col);
    }

    public double[,] ReadAll()
    {
        var v = new double[Map.Rows, Map.Columns];
        for (int r = 0; r < Map.Rows; r++)
            for (int c = 0; c < Map.Columns; c++)
                v[r, c] = Get(r, c);
        return v;
    }

    public double[] XAxisValues() => ReadAxis(Map.XAxis, Map.Columns);

    public double[] YAxisValues() => ReadAxis(Map.YAxis, Map.Rows);

    /// <summary>Applies an operation to a set of cells, e.g. "+5 %" or "= 1200".</summary>
    public void Apply(IEnumerable<(int Row, int Col)> cells, CellOperation op, double operand)
    {
        using var step = Image.History?.Begin($"{op} {operand} on {Map.Name}");
        foreach (var (r, c) in cells)
        {
            double v = Get(r, c);
            double n = op switch
            {
                CellOperation.Set => operand,
                CellOperation.Add => v + operand,
                CellOperation.Multiply => v * operand,
                CellOperation.Percent => v * (1 + operand / 100.0),
                _ => throw new ArgumentOutOfRangeException(nameof(op)),
            };
            Set(r, c, n);
        }
    }

    /// <summary>
    /// Moves each cell by whole raw steps (the +/− keys). Works for any scaling, including tables and rational functions.
    /// Cells that would leave the map's Min/Max are left alone.
    /// </summary>
    public void StepRaw(IEnumerable<(int Row, int Col)> cells, int delta)
    {
        using var step = Image.History?.Begin($"{(delta > 0 ? "+" : "")}{delta} step on {Map.Name}");
        foreach (var (r, c) in cells)
        {
            double raw = GetRaw(r, c);
            double next = Map.CellType == Binary.CellType.Float32 ? raw + delta * Math.Max(Math.Abs(raw) * 1e-3, 1e-3) : raw + delta;
            double phys = Map.Scaling.ToPhysical(next);
            if ((Map.Min is { } mn && phys < mn) || (Map.Max is { } mx && phys > mx)) continue;
            Image.WriteRaw(Map.CellOffset(r, c), Map.CellType, Map.Endianness, next);
        }
    }

    /// <summary>
    /// Writes one axis point (physical value) into the image. Only axes stored in the image can be edited this way;
    /// returns false for fixed or index axes. Returns the value actually stored otherwise.
    /// </summary>
    public double? SetAxisValue(bool xAxis, int index, double physical)
    {
        var axis = xAxis ? Map.XAxis : Map.YAxis;
        int count = xAxis ? Map.Columns : Map.Rows;
        if (axis.Source != AxisSource.Image || (uint)index >= (uint)count) return null;
        int addr = axis.Address + index * axis.CellType.Size();
        if (!Image.Contains(addr, axis.CellType.Size())) return null;
        using var step = Image.History?.Begin($"{(xAxis ? "X" : "Y")} axis point {index + 1} of {Map.Name}");
        Image.WriteRaw(addr, axis.CellType, axis.Endianness, axis.Scaling.ToRaw(physical));
        return axis.Scaling.ToPhysical(Image.ReadRaw(addr, axis.CellType, axis.Endianness));
    }

    private double[] ReadAxis(AxisDefinition axis, int count)
    {
        var values = new double[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = axis.Source switch
            {
                AxisSource.Image when Image.Contains(axis.Address + i * axis.CellType.Size(), axis.CellType.Size())
                    => axis.Scaling.ToPhysical(Image.ReadRaw(axis.Address + i * axis.CellType.Size(), axis.CellType, axis.Endianness)),
                AxisSource.Fixed when i < axis.FixedValues.Count => axis.FixedValues[i],
                _ => i,
            };
        }
        return values;
    }
}

public enum CellOperation
{
    Set,
    Add,
    Multiply,
    Percent,
}
