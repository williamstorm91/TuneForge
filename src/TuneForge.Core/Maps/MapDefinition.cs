using System.Text.Json.Serialization;
using TuneForge.Core.Binary;

namespace TuneForge.Core.Maps;

public enum AxisSource
{
    /// <summary>Axis values are read from the image at <see cref="AxisDefinition.Address"/>.</summary>
    Image,

    /// <summary>Axis values are stored in the definition itself (<see cref="AxisDefinition.FixedValues"/>).</summary>
    Fixed,

    /// <summary>No axis data: 0, 1, 2 …</summary>
    Index,
}

public sealed class AxisDefinition
{
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public AxisSource Source { get; set; } = AxisSource.Index;
    public int Address { get; set; }
    public CellType CellType { get; set; } = CellType.UInt16;
    public Endianness Endianness { get; set; } = Endianness.Big;
    public Scaling Scaling { get; set; } = Scaling.Identity;
    public List<double> FixedValues { get; set; } = [];

    public AxisDefinition Clone()
    {
        var c = (AxisDefinition)MemberwiseClone();
        c.FixedValues = [.. FixedValues];
        return c;
    }
}

/// <summary>
/// Describes a calibration table (map, curve or single value) inside the image.
/// Rows run along the Y axis, columns along the X axis.
/// </summary>
public sealed class MapDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Unit { get; set; } = "";

    public int Address { get; set; }
    public int Columns { get; set; } = 1;
    public int Rows { get; set; } = 1;
    public CellType CellType { get; set; } = CellType.UInt16;
    public Endianness Endianness { get; set; } = Endianness.Big;
    public Scaling Scaling { get; set; } = Scaling.Identity;

    /// <summary>When true, consecutive values in memory run down a column instead of along a row.</summary>
    public bool ColumnMajor { get; set; }

    /// <summary>Optional limits on physical values (for edit validation and colour scaling).</summary>
    public double? Min { get; set; }
    public double? Max { get; set; }

    /// <summary>Set on a copy found by <see cref="MapCopies"/>: the id of the map it duplicates.</summary>
    public Guid? CopyOf { get; set; }

    public AxisDefinition XAxis { get; set; } = new();
    public AxisDefinition YAxis { get; set; } = new();

    [JsonIgnore] public int CellCount => Columns * Rows;
    [JsonIgnore] public int ByteLength => CellCount * CellType.Size();
    [JsonIgnore] public int EndAddress => Address + ByteLength; // exclusive

    [JsonIgnore]
    public MapKind Kind => (Rows, Columns) switch
    {
        (1, 1) => MapKind.Value,
        (1, _) or (_, 1) => MapKind.Curve,
        _ => MapKind.Map,
    };

    public int CellOffset(int row, int col)
    {
        if ((uint)row >= (uint)Rows || (uint)col >= (uint)Columns)
            throw new ArgumentOutOfRangeException($"Cell ({row},{col}) outside {Rows}x{Columns}.");
        int index = ColumnMajor ? col * Rows + row : row * Columns + col;
        return Address + index * CellType.Size();
    }

    public bool Overlaps(int start, int endExclusive) => Address < endExclusive && start < EndAddress;

    /// <summary>Copies every setting (including the id) from another definition into this object.</summary>
    public void CopyFrom(MapDefinition o)
    {
        Id = o.Id; Name = o.Name; Description = o.Description; Folder = o.Folder; Unit = o.Unit;
        Address = o.Address; Columns = o.Columns; Rows = o.Rows; CellType = o.CellType; Endianness = o.Endianness;
        Scaling = o.Scaling; ColumnMajor = o.ColumnMajor; Min = o.Min; Max = o.Max; CopyOf = o.CopyOf;
        XAxis = o.XAxis.Clone(); YAxis = o.YAxis.Clone();
    }

    public MapDefinition Clone()
    {
        var c = (MapDefinition)MemberwiseClone();
        c.Id = Guid.NewGuid();
        c.XAxis = XAxis.Clone();
        c.YAxis = YAxis.Clone();
        return c;
    }
}

public enum MapKind
{
    Value,
    Curve,
    Map,
}
