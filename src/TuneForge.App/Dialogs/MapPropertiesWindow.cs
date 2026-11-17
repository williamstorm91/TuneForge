using System.Windows.Controls;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.App.Dialogs;

/// <summary>Create or edit a map definition, including both axes.</summary>
public sealed class MapPropertiesWindow : FormWindow
{
    private readonly MapDefinition _map;
    private readonly int _imageLength;
    private readonly TextBox _name, _folder, _desc, _unit, _addr, _cols, _rows, _factor, _offset, _min, _max, _formula;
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
        _factor = Field(map.Scaling.IsLinear ? "Factor" : $"Factor ({map.Scaling.Describe()}: unchanged keeps it)", Num(map.Scaling.Factor));
        _offset = Field("Offset", Num(map.Scaling.Offset));
        _formula = Field("Formula (optional)", map.Scaling.Formula ?? "");
        _formula.ToolTip = "physical = f(X), e.g. X*0.75-40 or sqrt(X)*2. Overrides factor and offset.";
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
            Field(a.Scaling.IsLinear ? "Factor" : $"Factor ({a.Scaling.Describe()}: unchanged keeps it)", Num(a.Scaling.Factor)),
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
        if (_formula.Text.Trim() is { Length: > 0 } fx && !Formula.TryValidate(fx, out string? ferr)) return $"Formula: {ferr}";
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
        string formula = _formula.Text.Trim();
        if (formula.Length > 0)
            _map.Scaling = formula == _map.Scaling.Formula ? _map.Scaling : Scaling.Identity with { Formula = formula, Labels = _map.Scaling.Labels };
        else
            _map.Scaling = KeepOrLinear(_map.Scaling.Formula != null ? Scaling.Identity : _map.Scaling, _factor.Text, _offset.Text);
        _map.Unit = _unit.Text.Trim();
        _map.Min = TryParseDouble(_min.Text, out double mn) ? mn : null;
        _map.Max = TryParseDouble(_max.Text, out double mx) ? mx : null;
        ApplyAxis(_x, _map.XAxis);
        ApplyAxis(_y, _map.YAxis);
    }

    /// <summary>A table or rational scaling (from A2L) is kept unless the user typed a new factor or offset.</summary>
    private static Scaling KeepOrLinear(Scaling old, string factorText, string offsetText)
    {
        TryParseDouble(factorText, out double f);
        TryParseDouble(offsetText, out double o);
        if (!old.IsLinear && factorText.Trim() == Num(old.Factor) && offsetText.Trim() == Num(old.Offset)) return old;
        return new Scaling(f, o) { Labels = old.Labels };
    }

    private void ApplyAxis(AxisFields f, AxisDefinition a)
    {
        a.Name = f.Name.Text.Trim();
        a.Source = (AxisSource)f.Source.SelectedItem;
        a.Address = TryParseInt(f.Address.Text, out int addr) ? addr : 0;
        a.CellType = (CellType)f.Type.SelectedItem;
        a.Endianness = _map.Endianness;
        a.Scaling = KeepOrLinear(a.Scaling, f.Factor.Text, f.Offset.Text);
        a.Unit = f.Unit.Text.Trim();
        a.FixedValues = f.Fixed.Text.Split([';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => TryParseDouble(s, out double d) ? d : double.NaN).Where(double.IsFinite).ToList();
    }
}
