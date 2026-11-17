using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TuneForge.Core.Checksums;

/// <summary>
/// A checksum algorithm that can be plugged in by name (WinOLS calls these checksum modules).
/// Third-party plugins implement this interface in a .NET assembly that references TuneForge.Core and drop
/// the DLL into the plugin folder; the class needs a public parameterless constructor.
/// </summary>
public interface IChecksumModule
{
    /// <summary>Unique name, e.g. "CRC-16/MODBUS". Checksum blocks refer to the module by this name.</summary>
    string Name { get; }

    string Description { get; }

    /// <summary>Size of the result in bytes (1, 2 or 4).</summary>
    int ResultSize { get; }

    /// <summary>
    /// Computes the checksum over the ranges in order. <paramref name="bigEndian"/> is the block's byte order, for
    /// algorithms that read words. <paramref name="initialValue"/> is the block's initial value (0 = module default).
    /// </summary>
    uint Compute(ReadOnlySpan<byte> data, IReadOnlyList<ByteRange> ranges, bool bigEndian, uint initialValue);

    /// <summary>
    /// ECU or firmware family the module is written for, e.g. "Bosch ME7.1/ME7.5". Shown in the module list so a
    /// tuner can see which plugin to try; empty for generic algorithms.
    /// </summary>
    string Family => "";

    /// <summary>
    /// Finds the checksums this module covers in an <b>unmodified original</b>: the blocks' ranges, where each value is
    /// stored and how it is computed. Return only blocks whose stored value equals the computed value — a module that
    /// guesses would otherwise report checksums that do not exist.
    /// <see cref="ChecksumModules.Probe"/> verifies every block again and rejects the rest, so a plugin is only ever
    /// trusted for a ROM it actually reproduces.
    /// </summary>
    IReadOnlyList<ChecksumBlock> Locate(ReadOnlySpan<byte> rom) => [];
}

/// <summary>Where a module came from (shown in the module list).</summary>
public enum ModuleSource
{
    BuiltIn,
    DefinitionFile,
    Plugin,
}

/// <summary>
/// Parameterised CRC in the Rocksoft/Williams model (width, poly, init, refin, refout, xorout) — the form used by the
/// CRC catalogue, so any catalogued CRC can be described without code.
/// </summary>
public sealed class CrcModule : IChecksumModule
{
    private readonly uint[] _table = new uint[256];
    private readonly uint _mask;

    public CrcModule(string name, int width, uint poly, uint init, bool refIn, bool refOut, uint xorOut, string description = "", string family = "")
    {
        if (width is not (8 or 16 or 24 or 32)) throw new ArgumentException("CRC width must be 8, 16, 24 or 32 bits.");
        Name = name; Width = width; Poly = poly; Init = init; RefIn = refIn; RefOut = refOut; XorOut = xorOut; Family = family;
        _mask = width == 32 ? 0xFFFFFFFF : (1u << width) - 1;
        Description = description.Length > 0 ? description
            : $"CRC-{width}, poly 0x{poly:X}, init 0x{init:X}, {(refIn ? "reflected" : "not reflected")}, xorout 0x{xorOut:X}";
        for (uint i = 0; i < 256; i++)
        {
            if (refIn)
            {
                uint rpoly = Reflect(poly, width), c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ rpoly : c >> 1;
                _table[i] = c & _mask;
            }
            else
            {
                uint top = 1u << (width - 1), c = width >= 8 ? i << (width - 8) : i;
                for (int k = 0; k < 8; k++) c = (c & top) != 0 ? (c << 1) ^ poly : c << 1;
                _table[i] = c & _mask;
            }
        }
    }

    public string Name { get; }
    public string Description { get; }
    public string Family { get; }
    public int Width { get; }
    public uint Poly { get; }
    public uint Init { get; }
    public bool RefIn { get; }
    public bool RefOut { get; }
    public uint XorOut { get; }
    public int ResultSize => Width == 8 ? 1 : Width == 16 ? 2 : 4;

    public uint Compute(ReadOnlySpan<byte> data, IReadOnlyList<ByteRange> ranges, bool bigEndian, uint initialValue)
    {
        uint crc = (initialValue != 0 ? initialValue : Init) & _mask;
        if (RefIn) crc = Reflect(crc, Width);
        foreach (var r in ranges)
        {
            var span = data[r.Start..r.End];
            if (RefIn)
                foreach (byte b in span) crc = (crc >> 8) ^ _table[(crc ^ b) & 0xFF];
            else
                foreach (byte b in span) crc = ((crc << 8) ^ _table[((crc >> (Width - 8)) ^ b) & 0xFF]) & _mask;
        }
        if (RefIn != RefOut) crc = Reflect(crc, Width);
        return (crc ^ XorOut) & _mask;
    }

    /// <summary>Checksum of the ASCII string "123456789", the catalogue's check value.</summary>
    public uint Check()
    {
        var bytes = "123456789"u8.ToArray();
        return Compute(bytes, [new ByteRange(0, bytes.Length)], true, 0);
    }

    private static uint Reflect(uint v, int width)
    {
        uint r = 0;
        for (int i = 0; i < width; i++) if ((v & (1u << i)) != 0) r |= 1u << (width - 1 - i);
        return r;
    }
}

/// <summary>Configurable additive checksum: sum or XOR of 1/2/4-byte words, optional end-around carry.</summary>
public sealed class SumModule(string name, int wordSize, int resultSize, bool xor = false, bool endAroundCarry = false, string description = "", string family = "") : IChecksumModule
{
    public string Name { get; } = name;
    public string Family { get; } = family;
    public string Description { get; } = description.Length > 0 ? description
        : $"{(xor ? "XOR" : "sum")} of {wordSize * 8}-bit words{(endAroundCarry ? " with end-around carry" : "")}, {resultSize * 8}-bit result";
    public int WordSize { get; } = wordSize is 1 or 2 or 4 ? wordSize : throw new ArgumentException("Word size must be 1, 2 or 4.");
    public int ResultSize { get; } = resultSize is 1 or 2 or 4 ? resultSize : throw new ArgumentException("Result size must be 1, 2 or 4.");
    public bool Xor { get; } = xor;
    public bool EndAroundCarry { get; } = endAroundCarry;

    public uint Compute(ReadOnlySpan<byte> data, IReadOnlyList<ByteRange> ranges, bool bigEndian, uint initialValue)
    {
        ulong s = initialValue;
        ulong mask = ResultSize == 4 ? 0xFFFFFFFFUL : (1UL << (ResultSize * 8)) - 1;
        foreach (var r in ranges)
        {
            if (r.Length % WordSize != 0) throw new InvalidOperationException($"Range 0x{r.Start:X}-0x{r.End:X} is not a multiple of {WordSize} bytes.");
            for (int i = r.Start; i < r.End; i += WordSize)
            {
                uint v = WordSize switch { 1 => data[i], 2 => ChecksumMath.ReadU16(data, i, bigEndian), _ => ChecksumMath.ReadU32(data, i, bigEndian) };
                if (Xor) s ^= v;
                else
                {
                    s += v;
                    if (EndAroundCarry) while (s > mask) s = (s & mask) + (s >> (ResultSize * 8));
                }
            }
        }
        return (uint)(s & mask);
    }
}

/// <summary>JSON form of a module (one entry of a module definition file).</summary>
public sealed class ChecksumModuleDefinition
{
    /// <summary>"crc" or "sum".</summary>
    public string Type { get; set; } = "crc";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>ECU family this definition is intended for; descriptive metadata, not evidence of compatibility.</summary>
    public string Family { get; set; } = "";

    // CRC
    public int Width { get; set; } = 16;
    public string Poly { get; set; } = "0x1021";
    public string Init { get; set; } = "0x0";
    public bool RefIn { get; set; }
    public bool RefOut { get; set; }
    public string XorOut { get; set; } = "0x0";

    // sum
    public int WordSize { get; set; } = 2;
    public int ResultSize { get; set; } = 2;
    public bool Xor { get; set; }
    public bool EndAroundCarry { get; set; }

    public IChecksumModule Build() => Type.ToLowerInvariant() switch
    {
        "crc" => new CrcModule(Name, Width, Num(Poly), Num(Init), RefIn, RefOut, Num(XorOut), Description, Family),
        "sum" => new SumModule(Name, WordSize, ResultSize, Xor, EndAroundCarry, Description, Family),
        _ => throw new FormatException($"Unknown module type '{Type}' (use \"crc\" or \"sum\")."),
    };

    public static ChecksumModuleDefinition From(CrcModule m) => new()
    {
        Type = "crc", Name = m.Name, Description = m.Description, Family = m.Family, Width = m.Width, Poly = $"0x{m.Poly:X}", Init = $"0x{m.Init:X}",
        RefIn = m.RefIn, RefOut = m.RefOut, XorOut = $"0x{m.XorOut:X}",
    };

    public static ChecksumModuleDefinition From(SumModule m) => new()
    {
        Type = "sum", Name = m.Name, Description = m.Description, Family = m.Family, WordSize = m.WordSize, ResultSize = m.ResultSize, Xor = m.Xor, EndAroundCarry = m.EndAroundCarry,
    };

    private static uint Num(string s)
    {
        s = s.Trim();
        return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.Parse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : uint.Parse(s, CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// The registry of checksum modules: a built-in CRC catalogue, modules defined in JSON files
/// (<c>*.json</c> with a <c>modules</c> array) and plugin assemblies (<c>*.dll</c> with <see cref="IChecksumModule"/> classes).
/// </summary>
public static class ChecksumModules
{
    public sealed record Entry(IChecksumModule Module, ModuleSource Source, string Origin);

    private sealed record DefinitionFile(List<ChecksumModuleDefinition> Modules);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    private static readonly object Gate = new();
    private static Dictionary<string, Entry> _entries = BuiltIns();

    /// <summary>Messages from the last <see cref="Load"/> (bad files, plugins that failed to load …).</summary>
    public static List<string> LoadMessages { get; private set; } = [];

    public static IReadOnlyList<Entry> All
    {
        get { lock (Gate) return _entries.Values.OrderBy(e => e.Source).ThenBy(e => e.Module.Name).ToList(); }
    }

    public static IChecksumModule? Get(string name)
    {
        lock (Gate) return _entries.TryGetValue(name, out var e) ? e.Module : null;
    }

    public static void Register(IChecksumModule module, ModuleSource source = ModuleSource.Plugin, string origin = "")
    {
        lock (Gate) _entries[module.Name] = new Entry(module, source, origin);
    }

    /// <summary>
    /// Resets to the built-ins and loads every definition file and plugin in <paramref name="folder"/>. A module with a
    /// name already claimed by a built-in or earlier file is reported and skipped: a plugin must not silently change
    /// what an existing project checksum name means.
    /// </summary>
    public static void Load(string folder)
    {
        var messages = new List<string>();
        var entries = BuiltIns();

        bool AddModule(IChecksumModule? module, ModuleSource source, string origin)
        {
            if (module == null) return false;
            if (string.IsNullOrWhiteSpace(module.Name))
            {
                messages.Add($"{origin}: a checksum module has no name; skipped.");
                return false;
            }
            if (module.ResultSize is not (1 or 2 or 4))
            {
                messages.Add($"{origin}: module '{module.Name}' has unsupported result size {module.ResultSize}; skipped.");
                return false;
            }
            if (entries.ContainsKey(module.Name))
            {
                messages.Add($"{origin}: module '{module.Name}' duplicates an existing module; the earlier module was kept.");
                return false;
            }
            entries.Add(module.Name, new Entry(module, source, origin));
            return true;
        }

        if (Directory.Exists(folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order())
            {
                string origin = Path.GetFileName(file);
                DefinitionFile? definition;
                try { definition = JsonSerializer.Deserialize<DefinitionFile>(File.ReadAllText(file), Json); }
                catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                {
                    messages.Add($"{origin}: {ex.Message}");
                    continue;
                }

                foreach (var item in definition?.Modules ?? [])
                {
                    try { AddModule(item.Build(), ModuleSource.DefinitionFile, origin); }
                    catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
                    {
                        messages.Add($"{origin}: module '{item.Name}': {ex.Message}");
                    }
                }
            }
            foreach (var dll in Directory.EnumerateFiles(folder, "*.dll").Order())
            {
                string origin = Path.GetFileName(dll);
                int loaded = 0;
                Type[] types;
                try
                {
                    var assembly = Assembly.LoadFrom(dll);
                    types = assembly.GetExportedTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types.OfType<Type>().ToArray();
                    messages.Add($"{origin}: some types could not load: {string.Join("; ", ex.LoaderExceptions.Where(e => e != null).Select(e => e!.Message).Take(3))}");
                }
                catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or IOException or TypeLoadException or UnauthorizedAccessException)
                {
                    messages.Add($"{origin}: {ex.Message}");
                    continue;
                }

                foreach (var type in types)
                {
                    if (type.IsAbstract || type.IsInterface || !typeof(IChecksumModule).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) == null)
                        continue;
                    try
                    {
                        var module = (IChecksumModule)Activator.CreateInstance(type)!;
                        if (AddModule(module, ModuleSource.Plugin, origin)) loaded++;
                    }
                    catch (Exception ex) when (ex is TargetInvocationException or MemberAccessException or ArgumentException or TypeLoadException)
                    {
                        messages.Add($"{origin}: could not construct {type.FullName}: {ex.GetBaseException().Message}");
                    }
                }
                if (loaded == 0 && !messages.Any(m => m.StartsWith(origin + ":", StringComparison.Ordinal)))
                    messages.Add($"{origin}: no usable checksum modules found in the assembly.");
            }
        }
        lock (Gate) { _entries = entries; LoadMessages = messages; }
    }

    /// <summary>Adds or replaces a module definition in a JSON file, without replacing built-ins or DLL plugins.</summary>
    public static void SaveDefinition(string folder, ChecksumModuleDefinition def, string fileName = "my-modules.json")
    {
        ArgumentNullException.ThrowIfNull(def);
        if (string.IsNullOrWhiteSpace(def.Name)) throw new ArgumentException("A checksum module needs a name.", nameof(def));
        var built = def.Build();
        if (built.ResultSize is not (1 or 2 or 4)) throw new ArgumentException($"Unsupported module result size {built.ResultSize}.", nameof(def));

        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, fileName);
        var file = File.Exists(path) ? JsonSerializer.Deserialize<DefinitionFile>(File.ReadAllText(path), Json) ?? new([]) : new DefinitionFile([]);
        lock (Gate)
        {
            if (_entries.TryGetValue(def.Name, out var current) && current.Source != ModuleSource.DefinitionFile)
                throw new InvalidOperationException($"Module '{def.Name}' is already provided by {current.Source} and will not be replaced.");
            file.Modules.RemoveAll(m => string.Equals(m.Name, def.Name, StringComparison.OrdinalIgnoreCase));
            file.Modules.Add(def);
            File.WriteAllText(path, JsonSerializer.Serialize(file, Json));
            _entries[def.Name] = new Entry(built, ModuleSource.DefinitionFile, fileName);
        }
    }

    /// <summary>The built-in CRC catalogue (check values for "123456789" in the comments).</summary>
    private static Dictionary<string, Entry> BuiltIns()
    {
        IChecksumModule[] list =
        [
            new CrcModule("CRC-8", 8, 0x07, 0x00, false, false, 0x00),                         // F4
            new CrcModule("CRC-8/SAE-J1850", 8, 0x1D, 0xFF, false, false, 0xFF),               // 4B
            new CrcModule("CRC-8/AUTOSAR", 8, 0x2F, 0xFF, false, false, 0xFF),                 // DF
            new CrcModule("CRC-8/MAXIM", 8, 0x31, 0x00, true, true, 0x00),                     // A1
            new CrcModule("CRC-16/ARC", 16, 0x8005, 0x0000, true, true, 0x0000),               // BB3D
            new CrcModule("CRC-16/MODBUS", 16, 0x8005, 0xFFFF, true, true, 0x0000),            // 4B37
            new CrcModule("CRC-16/CCITT-FALSE", 16, 0x1021, 0xFFFF, false, false, 0x0000),     // 29B1
            new CrcModule("CRC-16/XMODEM", 16, 0x1021, 0x0000, false, false, 0x0000),          // 31C3
            new CrcModule("CRC-16/KERMIT", 16, 0x1021, 0x0000, true, true, 0x0000),            // 2189
            new CrcModule("CRC-16/X-25", 16, 0x1021, 0xFFFF, true, true, 0xFFFF),              // 906E
            new CrcModule("CRC-16/BUYPASS", 16, 0x8005, 0x0000, false, false, 0x0000),         // FEE8
            new CrcModule("CRC-32", 32, 0x04C11DB7, 0xFFFFFFFF, true, true, 0xFFFFFFFF),      // CBF43926
            new CrcModule("CRC-32/BZIP2", 32, 0x04C11DB7, 0xFFFFFFFF, false, false, 0xFFFFFFFF), // FC891918
            new CrcModule("CRC-32/MPEG-2", 32, 0x04C11DB7, 0xFFFFFFFF, false, false, 0x0),    // 0376E6E7
            new CrcModule("CRC-32/POSIX", 32, 0x04C11DB7, 0x0, false, false, 0xFFFFFFFF),     // 765E7680
            new CrcModule("CRC-32/JAMCRC", 32, 0x04C11DB7, 0xFFFFFFFF, true, true, 0x0),      // 340BC6D9
            new CrcModule("CRC-32C", 32, 0x1EDC6F41, 0xFFFFFFFF, true, true, 0xFFFFFFFF),     // E3069283
            new SumModule("Sum16 end-around carry", 2, 2, endAroundCarry: true, description: "16-bit one's complement sum (Internet checksum style)"),
            new SumModule("XOR8", 1, 1, xor: true),
            new SumModule("XOR16", 2, 2, xor: true),
        ];
        return list.ToDictionary(m => m.Name, m => new Entry(m, ModuleSource.BuiltIn, "built in"));
    }
}
