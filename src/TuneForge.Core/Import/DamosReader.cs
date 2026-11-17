using System.Globalization;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>
/// Imports the text form of DAMOS that ASAP2DAM writes ("*** Created by ASAP2DAM ***"), which is what Bosch calibration
/// data packs and WinOLS DAMOS exports contain: a header, conversion registers with their coefficients, one record per
/// value / curve / map, the axis signals, the lookup tables and the function catalogue that groups the records.
/// <para>
/// Record types: 1 value, 2 curve with inline axis, 3 map with inline axes, 4 curve with fixed axis, 5 map with fixed
/// axes, 6 axis-point series (the shared axis a type 7 or 8 refers to), 7 curve on a shared axis, 8 map on shared axes,
/// 13 value block without an axis. Type 12 (fixed-width text) is skipped, as are unknown types.
/// </para>
/// <para>
/// DAMOS stores no byte order, so one has to be chosen (<see cref="Options.ByteOrder"/>). Bosch Motronic data of this
/// generation is big-endian ("HiLo"), which is what the Bosch A2L files for the same ECUs declare; the reference reader
/// in xdfkit assumes little-endian and says so as unconfirmed.
/// </para>
/// </summary>
public static class DamosReader
{
    public sealed class Options
    {
        /// <summary>ECU address of the first byte of the image; addresses below it are taken as plain offsets.</summary>
        public uint EcuBase { get; set; } = 0x00800000;

        /// <summary>Byte order for 16- and 32-bit values and axis points.</summary>
        public Endianness ByteOrder { get; set; } = Endianness.Big;

        /// <summary>Image length; when set, records beyond it are reported and skipped instead of imported.</summary>
        public int ImageLength { get; set; }

        /// <summary>Project name from the file's /EPR line; filled in while parsing.</summary>
        public string Project { get; internal set; } = "";

        /// <summary>Project version from the file's /EPR line; filled in while parsing.</summary>
        public string Version { get; internal set; } = "";

        /// <summary>ECU family from the /SGB line, e.g. "ME7.1".</summary>
        public string Ecu { get; internal set; } = "";

        /// <summary>Software part number from the /UP line, e.g. "S80166".</summary>
        public string PartNumber { get; internal set; } = "";

        /// <summary>The /EPK identification string, e.g. "41/1/ME7.1/5/6025.02//X22MB/Dst5F/221100/".</summary>
        public string SoftwareVersion { get; internal set; } = "";
    }

    private sealed class Reg
    {
        public int Kind;
        public string Unit = "";
        public string Warning = "";
        public double[]? Coef;               // A, B, C, D of internal = (A·phys + B) / (C·phys + D)
        public int TableIndex;
    }

    private sealed class Record
    {
        public int Index, Type;
        public string Name = "", Desc = "";
        public uint Address;
        public List<string>? W, X, Y, Fkx, Fky;
    }

    private readonly record struct Vec(int Id, int Width, string Min, string Max, int Ref, bool Present);

    public static ImportResult Load(string path, Options? options = null) =>
        Parse(File.ReadAllBytes(path), options);

    public static ImportResult Parse(byte[] bytes, Options? options = null) =>
        Parse(Cp850.Decode(bytes), options);

    public static ImportResult Parse(string text, Options? options = null)
    {
        options ??= new Options();
        var result = new ImportResult();
        if (!text[..Math.Min(text.Length, 4096)].Contains("ASAP2DAM"))
            throw new FormatException("Not an ASAP2DAM file: the header line 'A S A P 2 D A M' is missing.");

        var regs = new Dictionary<int, Reg>();
        var tables = new Dictionary<int, List<(double Raw, double Physical)>>();  // /TAB by id
        var verbal = new Dictionary<int, List<(double Raw, string Text)>>();      // /VTB by id
        var signals = new Dictionary<int, string>();   // /SRC index → signal name
        var folders = new Dictionary<string, string>(StringComparer.Ordinal);
        var records = new List<Record>();
        Reg? current = null;
        Record? open = null;
        int pendingTable = 0;
        string pendingKind = "";
        bool inWp = false, inVwp = false;
        var wp = new List<string>();
        var vwp = new List<string>();
        var fkt = new FktBlock();

        foreach (var rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            var f = Fields(line);

            // Continuation lines of a value-pair list carry no keyword; they belong to the /WP or /VWP before them.
            if ((inWp || inVwp) && (f.Count == 0 || !f[0].StartsWith('/')))
            {
                (inWp ? wp : vwp).AddRange(f);
                if (EndsList(f)) { FlushWp(inWp ? wp : vwp, inWp, pendingTable, tables, verbal); wp.Clear(); vwp.Clear(); inWp = inVwp = false; }
                continue;
            }
            if ((inWp || inVwp) && f.Count > 0 && f[0].StartsWith('/'))
            {
                // The line that opens the list itself is not a new section; anything else ends the list.
                string next = f.Count > 1 && f[1].StartsWith('/') ? f[1] : f[0];
                if (!((inWp && next == "/WP") || (inVwp && next == "/VWP")))
                {
                    FlushWp(inWp ? wp : vwp, inWp, pendingTable, tables, verbal);
                    wp.Clear(); vwp.Clear(); inWp = inVwp = false;
                }
            }

            if (fkt.Active && (f.Count == 0 || !f[0].StartsWith('/')))
            {
                if (fkt.Feed(line, folders)) { fkt = new FktBlock(); }
                continue;
            }

            if (f.Count == 0) continue;
            string keyword = f[0];
            if (f.Count > 1 && f[1].StartsWith('/')) keyword = f[1];

            switch (keyword)
            {
                case "/EPR":
                    if (f.Count > 1) options.Project = Brace(f[1]);
                    if (f.Count > 2) options.Version = Brace(f[2]);
                    break;
                case "/SGB": options.Ecu = Brace(Field(f, 1)); break;
                case "/UP": options.PartNumber = Brace(Field(f, 1)); break;
                case "/EPK": options.SoftwareVersion = Brace(Field(f, 1)); break;

                case "/REG":
                {
                    int id = Int(f, 0);
                    var reg = new Reg { Kind = Int(f, 4), TableIndex = Int(f, 5), Unit = f.Count > 6 ? Brace(f[6]) : "" };
                    // Older exports have fewer fields and no kind; /REP then decides how the register converts.
                    if (f.Count > 6 && reg.Unit.Length == 0)
                        for (int i = 3; i < f.Count; i++)
                            if (f[i].StartsWith('{') && f[i] != "{}") { reg.Unit = Brace(f[i]); break; }
                    current = reg;
                    regs[id] = reg;
                    break;
                }

                case "/REP":
                    if (current != null && f.Count >= 5)
                        current.Coef = [Num(f[1]), Num(f[2]), Num(f[3]), Num(f[4])];
                    break;

                case "/TAB":
                case "/VTB":
                {
                    int id = Int(f, 0);
                    bool verbalTable = keyword == "/VTB";
                    if (verbalTable) verbal[id] = [];
                    else tables[id] = [];
                    pendingTable = id;
                    pendingKind = keyword;
                    inWp = !verbalTable;
                    inVwp = verbalTable;
                    wp.Clear(); vwp.Clear();
                    break;
                }

                case "/WP":
                    if (pendingKind == "/TAB") { inWp = true; wp.AddRange(f.Skip(1)); if (EndsList(f)) { FlushWp(wp, true, pendingTable, tables, verbal); wp.Clear(); inWp = false; } }
                    break;

                case "/VWP":
                    if (pendingKind == "/VTB") { inVwp = true; vwp.AddRange(f.Skip(1)); if (EndsList(f)) { FlushWp(vwp, false, pendingTable, tables, verbal); vwp.Clear(); inVwp = false; } }
                    break;

                case "/SRC":
                    if (f.Count > 2) signals[Int(f, 0)] = f[2];
                    break;

                case "/FKT":
                    fkt = new FktBlock { Active = true, Title = Clean(Brace(Field(f, 2))) };
                    break;

                case "/SPZ":
                {
                    // Always rebind: an unreadable record must not leave the previous one collecting its lines.
                    open = ParseSpz(f);
                    if (open != null) records.Add(open);
                    break;
                }

                case "/SPW": open?.W = f; break;
                case "/SPX": open?.X = f; break;
                case "/SPY": open?.Y = f; break;
                case "/FKX": open?.Fkx = f; break;
                case "/FKY": open?.Fky = f; break;
            }
        }

        result.Warnings.Add(options.ByteOrder == Endianness.Big
            ? "DAMOS does not store a byte order; 16- and 32-bit values were read big-endian (HiLo), as Bosch Motronic data is. Change the option for a little-endian ECU."
            : "DAMOS does not store a byte order; 16- and 32-bit values were read little-endian (LoHi).");

        var shared = new Dictionary<int, Record>();
        foreach (var r in records)
            if (r.Type == 6 && r.Index != 0) shared[r.Index] = r;

        var skipped = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var rec in records)
        {
            var map = Emit(rec, regs, shared, signals, folders, tables, verbal, options, result.Warnings, out string? skip);
            if (map == null)
            {
                if (skip != null) skipped[skip] = skipped.GetValueOrDefault(skip) + 1;
                continue;
            }
            result.Maps.Add(map);
        }
        foreach (var (kind, count) in skipped) result.Warnings.Add($"{count} {kind} skipped");
        return result;
    }

    // ---------------------------------------------------------------- multi-line /WP and /VWP lists

    private static bool EndsList(List<string> parts) =>
        parts.Count > 0 && parts[^1].TrimEnd().EndsWith(';');

    private static void FlushWp(List<string> parts, bool isTable, int id,
        Dictionary<int, List<(double Raw, double Physical)>> tables, Dictionary<int, List<(double Raw, string Text)>> verbal)
    {
        var values = parts.Select(p => p.Trim().TrimEnd(';')).Where(p => p.Length > 0).ToList();
        if (isTable)
        {
            if (!tables.TryGetValue(id, out var pairs)) return;
            for (int i = 0; i + 1 < values.Count; i += 2)
                pairs.Add((Num(values[i]), Num(values[i + 1])));
        }
        else
        {
            if (!verbal.TryGetValue(id, out var labels)) return;
            for (int i = 0; i + 1 < values.Count; i += 2)
                labels.Add((Num(values[i]), Brace(values[i + 1])));
        }
    }

    /// <summary>
    /// A /FKT block is a name, a braced "number title", then groups of "count line, count name lines". The first group
    /// lists the calibration records of the function and is a complete partition of them, so it gives every record its
    /// folder; the second group is the function's signals and is not needed here.
    /// </summary>
    private sealed class FktBlock
    {
        public bool Active;
        public string Title = "";
        private int _remaining, _group;

        /// <returns>true when the block has ended.</returns>
        public bool Feed(string line, Dictionary<string, string> folders)
        {
            string s = line.Trim();
            if (s.Length == 0) return false;
            bool last = s.EndsWith(';');
            s = s.TrimEnd(';').Trim();
            if (_remaining == 0)
            {
                if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) || count < 0 || count > 5000)
                    return true; // not a count line: the block is over
                _remaining = count;
                _group++;
                return false;
            }
            if (_group == 1 && s.Length > 0 && Title.Length > 0) folders[s] = Title;
            _remaining--;
            return last && _remaining == 0 && _group >= 2;
        }
    }

    // ---------------------------------------------------------------- records

    private static MapDefinition? Emit(Record rec, Dictionary<int, Reg> regs, Dictionary<int, Record> shared,
        Dictionary<int, string> signals, Dictionary<string, string> folders,
        Dictionary<int, List<(double Raw, double Physical)>> tables, Dictionary<int, List<(double Raw, string Text)>> verbal,
        Options options, List<string> warnings, out string? skip)
    {
        skip = null;
        if (!TryOffset(rec.Address, options.EcuBase, out int address))
        {
            warnings.Add($"{rec.Name}: address 0x{rec.Address:X} is not inside the 0x{options.EcuBase:X} window and is not an offset");
            return null;
        }
        if (rec.Type is not (1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 13))
        {
            skip = rec.Type == 12 ? "fixed-width text record (type 12)" : $"record type {rec.Type}";
            return null;
        }

        var w = VecOf("/SPW", rec.W);
        var x = VecOf("/SPX", rec.X);
        var y = VecOf("/SPY", rec.Y);
        var fkX = VecOf("/FKX", rec.Fkx);
        var fkY = VecOf("/FKY", rec.Fky);

        var (bits, signed) = WidthBits(w.Width);
        var (xBits, xSigned) = WidthBits(x.Width);
        var (yBits, ySigned) = WidthBits(y.Width);
        if (rec.Type == 6) (bits, signed) = (xBits, xSigned);
        if (bits == 0)
        {
            warnings.Add($"{rec.Name}: value width {w.Width} is not 1, 2 or 4 bytes; skipped");
            return null;
        }

        var valueReg = regs.GetValueOrDefault(rec.Type == 6 ? x.Id : w.Id);
        var value = Measure(valueReg, rec.Type == 6 ? x.Min : w.Min, rec.Type == 6 ? x.Max : w.Max, tables, verbal);
        if (valueReg is { Warning.Length: > 0 }) warnings.Add($"{rec.Name}: {valueReg.Warning}");

        var map = new MapDefinition
        {
            Name = rec.Name,
            Description = Clean(rec.Desc),
            Folder = folders.GetValueOrDefault(rec.Name, ""),
            Address = address,
            CellType = CellTypeOf(bits, signed),
            Endianness = options.ByteOrder,
            Scaling = value.Scaling,
            Unit = value.Unit,
            Min = value.Min,
            Max = value.Max,
            XAxis = new AxisDefinition { Name = "X" },
            YAxis = new AxisDefinition { Name = "Y" },
        };

        switch (rec.Type)
        {
            case 1:
                break;

            case 13:
                map.Columns = Points(rec.Name, fkX.Ref, warnings);
                break;

            case 2 or 4 or 6:
            {
                map.Columns = Points(rec.Name, fkX.Ref, warnings);
                map.XAxis = rec.Type == 2
                    ? AxisOf(address, xBits, xSigned, regs.GetValueOrDefault(x.Id), x, signals, tables, verbal, options, ordinal: false)
                    : OrdinalAxis(Measure(regs.GetValueOrDefault(x.Id), x.Min, x.Max, tables, verbal), signals.GetValueOrDefault(x.Ref, ""));
                if (rec.Type != 4) PlaceCurve(map, address, xBits, bits, axisHoldsValues: rec.Type == 6);
                break;
            }

            case 7:
            {
                if (TrySharedAxis(shared, x.Ref, regs, signals, tables, verbal, options, out var axis, out int n))
                {
                    map.Columns = n;
                    map.XAxis = axis;
                }
                else
                {
                    map.XAxis = OrdinalAxis(value, "");
                    warnings.Add($"{rec.Name}: shared axis {x.Ref} not found");
                }
                break;
            }

            case 5:
                map.Rows = Points(rec.Name, fkX.Ref, warnings);
                map.Columns = Points(rec.Name, fkY.Ref, warnings);
                map.YAxis = OrdinalAxis(Measure(regs.GetValueOrDefault(x.Id), x.Min, x.Max, tables, verbal), signals.GetValueOrDefault(x.Ref, ""));
                map.XAxis = OrdinalAxis(Measure(regs.GetValueOrDefault(y.Id), y.Min, y.Max, tables, verbal), signals.GetValueOrDefault(y.Ref, ""));
                break;

            case 3:
            {
                // /SPX and /FKX describe the rows (Y axis), /SPY and /FKY the columns (X axis).
                map.Rows = Points(rec.Name, fkX.Ref, warnings);
                map.Columns = Points(rec.Name, fkY.Ref, warnings);
                map.YAxis = AxisOf(address, xBits, xSigned, regs.GetValueOrDefault(x.Id), x, signals, tables, verbal, options, ordinal: false);
                map.XAxis = AxisOf(address, yBits, ySigned, regs.GetValueOrDefault(y.Id), y, signals, tables, verbal, options, ordinal: false);
                PlaceMap(map, address, xBits, yBits, bits);
                break;
            }

            case 8:
            {
                int rows = 1, cols = 1;
                if (TrySharedAxis(shared, x.Ref, regs, signals, tables, verbal, options, out var rowAxis, out rows)) map.YAxis = rowAxis;
                else warnings.Add($"{rec.Name}: shared row axis {x.Ref} not found");
                if (TrySharedAxis(shared, y.Ref, regs, signals, tables, verbal, options, out var colAxis, out cols)) map.XAxis = colAxis;
                else warnings.Add($"{rec.Name}: shared column axis {y.Ref} not found");
                map.Rows = Math.Max(1, rows);
                map.Columns = Math.Max(1, cols);
                break;
            }
        }

        if (options.ImageLength > 0 && map.EndAddress > options.ImageLength)
        {
            warnings.Add($"{rec.Name}: ends at 0x{map.EndAddress:X}, beyond the {options.ImageLength:N0}-byte image; skipped");
            return null;
        }
        if (map.Columns < 1 || map.Rows < 1)
        {
            warnings.Add($"{rec.Name}: no points; skipped");
            return null;
        }
        return map;
    }

    /// <summary>A dimension count; anything outside what the format can hold is a corrupt record, not a big map.</summary>
    private static int Points(string name, int count, List<string> warnings)
    {
        if (count is >= 1 and <= 512) return count;
        if (count != 0) warnings.Add($"{name}: {count} points is outside 1…512; the record is read as a single point.");
        return 1;
    }

    private static void PlaceCurve(MapDefinition map, int baseAddress, int axisBits, int valueBits, bool axisHoldsValues)
    {
        int p = baseAddress + 1;
        if (axisBits >= 16 && p % 2 != 0) p++;
        if (map.XAxis.Source == AxisSource.Image) map.XAxis.Address = p;
        if (axisHoldsValues)
        {
            map.Address = p;
            return;
        }
        p += map.Columns * Math.Max(axisBits, 8) / 8;
        if (valueBits >= 16 && p % 2 != 0) p++;
        map.Address = p;
    }

    /// <summary>
    /// Inline map layout: a point count per axis, the row axis, the column axis, then the values. Both counts are
    /// 16 bits when both axes are, otherwise one byte each; a field of 16 bits or more starts on an even address.
    /// </summary>
    private static void PlaceMap(MapDefinition map, int baseAddress, int rowBits, int colBits, int valueBits)
    {
        int countBytes = rowBits >= 16 && colBits >= 16 ? 2 : 1;
        int p = baseAddress;
        for (int i = 0; i < 2; i++)
        {
            if (countBytes == 2 && p % 2 != 0) p++;
            p += countBytes;
        }
        if (rowBits >= 16 && p % 2 != 0) p++;
        if (map.YAxis.Source == AxisSource.Image) map.YAxis.Address = p;
        p += map.Rows * Math.Max(rowBits, 8) / 8;
        if (colBits >= 16 && p % 2 != 0) p++;
        if (map.XAxis.Source == AxisSource.Image) map.XAxis.Address = p;
        p += map.Columns * Math.Max(colBits, 8) / 8;
        if (valueBits >= 16 && p % 2 != 0) p++;
        map.Address = p;
    }

    /// <summary>The axis-point series of a type 6 record, shared by the type 7 curves and type 8 maps that refer to it.</summary>
    private static bool TrySharedAxis(Dictionary<int, Record> shared, int index, Dictionary<int, Reg> regs,
        Dictionary<int, string> signals, Dictionary<int, List<(double Raw, double Physical)>> tables,
        Dictionary<int, List<(double Raw, string Text)>> verbal, Options options, out AxisDefinition axis, out int count)
    {
        axis = new AxisDefinition();
        count = 1;
        if (!shared.TryGetValue(index, out var rec)) return false;
        var x = VecOf("/SPX", rec.X);
        var (bits, signed) = WidthBits(x.Width);
        count = VecOf("/FKX", rec.Fkx).Ref;
        if (bits == 0 || count < 1 || !TryOffset(rec.Address, options.EcuBase, out int address)) return false;

        int p = address + 1;
        if (bits >= 16 && p % 2 != 0) p++;
        var value = Measure(regs.GetValueOrDefault(x.Id), x.Min, x.Max, tables, verbal);
        axis = new AxisDefinition
        {
            Name = signals.GetValueOrDefault(x.Ref) ?? rec.Name,
            Source = AxisSource.Image,
            Address = p,
            CellType = CellTypeOf(bits, signed),
            Endianness = options.ByteOrder,
            Scaling = value.Scaling,
            Unit = value.Unit,
        };
        return true;
    }

    private static AxisDefinition AxisOf(int baseAddress, int bits, bool signed, Reg? reg, Vec v,
        Dictionary<int, string> signals, Dictionary<int, List<(double Raw, double Physical)>> tables,
        Dictionary<int, List<(double Raw, string Text)>> verbal, Options options, bool ordinal)
    {
        var value = Measure(reg, v.Min, v.Max, tables, verbal);
        string name = signals.GetValueOrDefault(v.Ref, "");
        if (ordinal) return OrdinalAxis(value, name);
        return new AxisDefinition
        {
            Name = name.Length > 0 ? name : "X",
            Source = AxisSource.Image,
            Address = baseAddress,
            CellType = CellTypeOf(bits == 0 ? 8 : bits, signed),
            Endianness = options.ByteOrder,
            Scaling = value.Scaling,
            Unit = value.Unit,
        };
    }

    private static AxisDefinition OrdinalAxis(Measurement value, string name) => new()
    {
        Name = name.Length > 0 ? name : "Index",
        Source = AxisSource.Index,
        Scaling = value.Scaling,
        Unit = value.Unit,
    };

    // ---------------------------------------------------------------- conversions

    private readonly record struct Measurement(Scaling Scaling, string Unit, double? Min, double? Max);

    /// <summary>
    /// Builds the conversion of a /REG register: a coefficient pair of a /REP line when it has one, else the /TAB value
    /// table (kind 1), else the /VTB labels (kind 10), else identity.
    /// </summary>
    private static Measurement Measure(Reg? reg, string minText, string maxText,
        Dictionary<int, List<(double Raw, double Physical)>>? tables = null,
        Dictionary<int, List<(double Raw, string Text)>>? verbal = null)
    {
        double? min = double.TryParse(minText, NumberStyles.Float, CultureInfo.InvariantCulture, out double lo) ? lo : null;
        double? max = double.TryParse(maxText, NumberStyles.Float, CultureInfo.InvariantCulture, out double hi) ? hi : null;
        if (reg == null) return new Measurement(Scaling.Identity, "", min, max);

        Scaling scaling = Scaling.Identity;
        if (reg.Coef is { Length: 4 } c)
        {
            double a = c[0], b = c[1], cc = c[2], d = c[3];
            bool Zero(double v) => Math.Abs(v) < 1e-12;
            if (Zero(a) && Zero(d) && !Zero(cc))
                scaling = new Scaling
                {
                    // internal = B / (C · physical), so physical = (B/C) / raw and back again by the same expression.
                    Formula = $"{NumText(b / cc)}/X",
                    FormulaInverse = $"{NumText(b / cc)}/X",
                };
            else if (Zero(cc) && !Zero(d) && !Zero(a))
                scaling = new Scaling(d / a, -b / a);
            else
                reg.Warning = "conversion is neither linear nor reciprocal; shown as raw";
        }
        // Kind 1 is a value-pair table, kind 10 a verbal one; both are numbered from 1 in their own namespace.
        else if (reg.Kind == 1 && tables?.GetValueOrDefault(reg.TableIndex) is { Count: > 1 } pairs)
        {
            scaling = new Scaling
            {
                TableRaw = [.. pairs.Select(p => p.Raw)],
                TablePhysical = [.. pairs.Select(p => p.Physical)],
                TableInterpolate = true,
            };
        }
        else if (reg.Kind == 10 && verbal?.GetValueOrDefault(reg.TableIndex) is { Count: > 0 } labels)
        {
            scaling = new Scaling { Labels = [.. labels.Select(l => new ValueLabel(l.Raw, l.Text))] };
        }
        return new Measurement(scaling, reg.Unit, min, max);
    }

    private static string NumText(double v) => v.ToString("G9", CultureInfo.InvariantCulture);

    private static CellType CellTypeOf(int bits, bool signed) => (bits, signed) switch
    {
        (8, true) => CellType.Int8,
        (8, false) => CellType.UInt8,
        (16, true) => CellType.Int16,
        (16, false) => CellType.UInt16,
        (32, true) => CellType.Int32,
        _ => CellType.UInt32,
    };

    /// <summary>Width in bytes; negative means signed. 0 bits for anything but 1, 2 or 4 bytes.</summary>
    private static (int Bits, bool Signed) WidthBits(int width)
    {
        if (width == 0) return (0, false);
        bool signed = width < 0;
        int bits = Math.Abs(width) * 8;
        return bits is 8 or 16 or 32 ? (bits, signed) : (0, signed);
    }

    /// <summary>DAMOS addresses are absolute in the ECU window (0x800000 for Motronic); plain offsets are accepted too.</summary>
    private static bool TryOffset(uint address, uint ecuBase, out int offset)
    {
        long o = address >= ecuBase && address < 0x1000000 ? address - ecuBase : address;
        offset = (int)Math.Clamp(o, 0, int.MaxValue);
        return o >= 0 && o <= int.MaxValue;
    }

    // ---------------------------------------------------------------- lexing

    private static Record? ParseSpz(List<string> f)
    {
        int i = f.IndexOf("/SPZ");
        if (i < 0 || i + 4 >= f.Count) return null;
        if (!int.TryParse(f[i + 3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int type)) return null;
        if (!ParseHex(f[i + 4], out uint address)) return null;
        // A second address is the record base when the two differ; the first is the variant/overlay slot.
        if (i + 5 < f.Count && ParseHex(f[i + 5], out uint alt) && alt != address) address = alt;
        return new Record
        {
            Index = i > 0 ? Int(f, 0) : 0,
            Name = f[i + 1],
            Desc = Brace(f[i + 2]),
            Type = type,
            Address = address,
        };
    }

    /// <summary>
    /// Reads /SPW and /SPX (id, width, min, max[, reference]) or /FKX and /FKY (count, …). <see cref="Vec.Ref"/> is the
    /// point count for /FK, the signal or table reference otherwise.
    /// </summary>
    private static Vec VecOf(string keyword, List<string>? stored)
    {
        List<string> f;
        if (stored == null) f = [keyword];
        else if (stored.Count > 0 && stored[0] == keyword) f = stored;
        else { f = [keyword]; f.AddRange(stored); }

        int id = Int(f, 1), width = Int(f, 2);
        string min = Field(f, 3), max = Field(f, 4);
        int reference = f.Count > 5 ? Int(f, 5) : 0;
        if (f[0].StartsWith("/FK")) reference = id; // /FKX 16, 0, 0 → count 16
        return new Vec(id, width, min, max, reference, f.Count > 1);
    }

    private static string Field(List<string> f, int i) => i < f.Count ? f[i].Trim().TrimEnd(';') : "";

    private static int Int(List<string> f, int i) =>
        int.TryParse(Field(f, i), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

    private static double Num(string s) =>
        double.TryParse(s.Trim().TrimEnd(';'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

    private static bool ParseHex(string s, out uint value)
    {
        s = s.Trim().TrimEnd(';');
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        else if (s.StartsWith('$')) s = s[1..];
        value = 0;
        return s.Length > 0 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    private static string Brace(string s)
    {
        s = s.Trim();
        if (s.StartsWith('{')) s = s[1..];
        if (s.EndsWith('}')) s = s[..^1];
        return s.Trim();
    }

    /// <summary>DAMOS display text carries tabs and runs of spaces after a colon; collapse them.</summary>
    private static string Clean(string s)
    {
        if (s.Length == 0) return s;
        var sb = new StringBuilder(s.Length);
        bool space = false;
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c))
            {
                space = sb.Length > 0;
                continue;
            }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Splits on commas outside braces and drops the trailing semicolon of a continued record.</summary>
    private static List<string> Fields(string line)
    {
        var parts = new List<string>();
        var buf = new StringBuilder();
        int depth = 0;
        foreach (char c in line)
        {
            if (c == '{') depth++;
            else if (c == '}' && depth > 0) depth--;
            else if (c == ',' && depth == 0)
            {
                parts.Add(buf.ToString().Trim());
                buf.Clear();
                continue;
            }
            buf.Append(c);
        }
        string last = buf.ToString().Trim();
        if (last.Length > 0) parts.Add(last);
        return parts;
    }
}
