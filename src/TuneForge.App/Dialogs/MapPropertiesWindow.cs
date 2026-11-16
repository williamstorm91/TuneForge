using System.Windows.Controls;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.App.Dialogs;

/// <summary>Create or edit a map definition, including both axes.</summary>
public sealed class MapPropertiesWindow : FormWindow
{
    private readonly MapDefinition _map;
    private readonly int _imageLength;
    private readonly TextBox _name, _folder, _desc, _unit, _addr, _cols, _rows, _factor, _offset, _min, _max;
    private readonly ComboBox _type, _endian;
    private readonly CheckBox _colMajor;
    private readonly AxisFields _x, _y;

    private sealed record AxisFields(TextBox Name, ComboBox Source, TextBox Address, ComboBox Type, TextBox Factor, TextBox Offset, TextBox Unit, TextBox Fixed);

    public MapPropertiesWindow(MapDefinition map, int imageLength, string title = "Map properties") : base(title, 480)
    {
        _map = map;
        _imageLength = imageLength;
        Section("Map");
        _name = Field("Name", map.Name);
        _folder = Field("Folder", map.Folder);
        _desc = Field("Description", map.Description);
        _addr = Field("Start address", Hex(map.Address));
        _cols = Field("Columns (X)", map.Columns.ToString());
        _rows = Field("Rows (Y)", map.Rows.ToString());
        _type = Choice("Data type", map.CellType);
        _endian = Choice("Byte order", map.Endianness);
        _colMajor = Check("Column-major order", map.ColumnMajor);
        _factor = Field("Factor", Num(map.Scaling.Factor));
        _offset = Field("Offset", Num(map.Scaling.Offset));
        _unit = Field("Unit", map.Unit);
        _min = Field("Minimum (optional)", map.Min is { } mn ? Num(mn) : "");
        _max = Field("Maximum (optional)", map.Max is { } mx ? Num(mx) : "");
        _x = AxisSection("X axis (columns)", map.XAxis);
        _y = AxisSection("Y axis (rows)", map.YAxis);
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }

    private AxisFields AxisSection(string title, AxisDefinition a)
    {
        Section(title);
        return new AxisFields(
            Field("Name", a.Name),
            Choice("Source", a.Source),
            Field("Address", Hex(a.Address)),
            Choice("Data type", a.CellType),
            Field("Factor", Num(a.Scaling.Factor)),
            Field("Offset", Num(a.Scaling.Offset)),
            Field("Unit", a.Unit),
            Field("Fixed values (a; b; c)", string.Join("; ", a.FixedValues.Select(Num))));
    }

    protected override string? Validate()
    {
        if (string.IsNullOrWhiteSpace(_name.Text)) return "Enter a name.";
        if (!TryParseInt(_addr.Text, out int addr) || addr < 0) return "Start address is not a valid number (use 0x… for hex).";
        if (!int.TryParse(_cols.Text, out int cols) || cols < 1 || cols > 4096) return "Columns must be 1–4096.";
        if (!int.TryParse(_rows.Text, out int rows) || rows < 1 || rows > 4096) return "Rows must be 1–4096.";
        if (!TryParseDouble(_factor.Text, out double f) || f == 0) return "Factor must be a non-zero number.";
        if (!TryParseDouble(_offset.Text, out _)) return "Offset must be a number.";
        var type = (CellType)_type.SelectedItem;
        if ((long)addr + (long)cols * rows * type.Size() > _imageLength)
            return $"The map would run past the end of the binary (0x{_imageLength:X} bytes).";
        foreach (var (ax, n) in new[] { (_x, "X"), (_y, "Y") })
        {
            if ((AxisSource)ax.Source.SelectedItem == AxisSource.Image && (!TryParseInt(ax.Address.Text, out int aa) || aa < 0 || aa >= _imageLength))
                return $"{n} axis address is not inside the binary.";
            if (!TryParseDouble(ax.Factor.Text, out double af) || af == 0) return $"{n} axis factor must be a non-zero number.";
        }
        Apply(addr, cols, rows, type);
        return null;
    }

    private void Apply(int addr, int cols, int rows, CellType type)
    {
        _map.Name = _name.Text.Trim();
        _map.Folder = _folder.Text.Trim();
        _map.Description = _desc.Text.Trim();
        _map.Address = addr;
        _map.Columns = cols;
        _map.Rows = rows;
        _map.CellType = type;
        _map.Endianness = (Endianness)_endian.SelectedItem;
        _map.ColumnMajor = _colMajor.IsChecked == true;
        TryParseDouble(_factor.Text, out double f);
        TryParseDouble(_offset.Text, out double o);
        _map.Scaling = new Scaling(f, o);
        _map.Unit = _unit.Text.Trim();
        _map.Min = TryParseDouble(_min.Text, out double mn) ? mn : null;
        _map.Max = TryParseDouble(_max.Text, out double mx) ? mx : null;
        ApplyAxis(_x, _map.XAxis);
        ApplyAxis(_y, _map.YAxis);
    }

    private void ApplyAxis(AxisFields f, AxisDefinition a)
    {
        a.Name = f.Name.Text.Trim();
        a.Source = (AxisSource)f.Source.SelectedItem;
        a.Address = TryParseInt(f.Address.Text, out int addr) ? addr : 0;
        a.CellType = (CellType)f.Type.SelectedItem;
        a.Endianness = _map.Endianness;
        TryParseDouble(f.Factor.Text, out double fa);
        TryParseDouble(f.Offset.Text, out double fo);
        a.Scaling = new Scaling(fa, fo);
        a.Unit = f.Unit.Text.Trim();
        a.FixedValues = f.Fixed.Text.Split([';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => TryParseDouble(s, out double d) ? d : double.NaN).Where(double.IsFinite).ToList();
    }
}
