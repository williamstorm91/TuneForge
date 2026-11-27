using System.Diagnostics;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using TuneForge.Core.Projects;

// Command line inspection of a firmware file with the TuneForge engine, for checking imports and
// checksum detection against real files:
//   tf-inspect info <file>
//   tf-inspect checksums <file> [--no-modules]
//   tf-inspect a2l <file.a2l> [rom] [--limit N]
//   tf-inspect maps <rom> [--limit N]
// Exit code 1 means something did not verify.

if (args.Length < 2) { Usage(); return 2; }
// map names and folders are German more often than not; without this the console mangles them
try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch (IOException) { /* a redirected console may refuse */ }
string command = args[0].ToLowerInvariant();
string path = args[1];

// Options are `--name value` or a bare `--name`; a positional argument must never be an option's value, or
// `a2l file.a2l --limit 0` would look for a ROM called "0".
var valueOptions = new[]
{
    "--limit", "--a2l", "--kp", "--rom", "--write", "--write-rom",
    "--map", "--row", "--column", "--out", "--write-defs", "--maps", "--ext",
};
var positionals = new List<string>();
var flags = new HashSet<string>();
for (int i = 2; i < args.Length; i++)
{
    string a = args[i];
    if (!a.StartsWith("--", StringComparison.Ordinal)) { positionals.Add(a); continue; }
    flags.Add(a);
    if (valueOptions.Contains(a) && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) i++;
}
var rest = positionals;
int limit = int.TryParse(ValueOf("--limit"), out int l) ? l : 10;

switch (command)
{
    case "info": return Info(path);
    case "checksums": return Checksums(path, includeModules: !flags.Contains("--no-modules"));
    case "a2l": return A2l(path, rest.FirstOrDefault(), limit);
    case "maps": return FindMaps(path, limit, ValueOf("--a2l"), ValueOf("--kp"));
    case "layout": return LayoutCommand(path, rest.FirstOrDefault(), ValueOf("--write"), Has("--scan"), ValueOf("--write-rom"));
    case "dam": return DamosCommand(path, ValueOf("--rom"), Has("--little"), limit);
    case "kp": return KpCommand(path, ValueOf("--rom"), limit);
    case "csv": return CsvCommand(path, limit);
    case "mapdb": return MapDbCommand(path, rest, ValueOf("--out"), ValueOf("--anchor"), ValueOf("--against"), ValueOf("--name"), limit, ValueOf("--map"));
    case "script":
        return ScriptCommand(path, rest.FirstOrDefault(), ValueOf("--write-rom"), Has("--dry-run"), Has("--continue"),
            Has("--trace"), Has("--force-write"));
    case "xdf": return XdfCommand(rest, path, ValueOf("--out"));
    case "a2lexport": return A2lExportCommand(path, ValueOf("--out"), ValueOf("--rom"));
    case "structure": return StructureCommand(path, ValueOf("--insert"), ValueOf("--delete"), ValueOf("--fill"), ValueOf("--out"));
    case "trim":
        return TrimCommand(path, rest.FirstOrDefault(), ValueOf("--map"), ValueOf("--row"), ValueOf("--column"),
            ValueOf("--out"), ValueOf("--write-defs"));
    case "translate": return TranslateCommand(path, rest, ValueOf("--glossary"), ValueOf("--out"), ValueOf("--write-glossary"), limit);
    case "search": return SearchProjectsCommand(path, rest.FirstOrDefault() ?? "", Has("--flat"), limit);
    case "autoimport": return AutoImportCommand(path, ValueOf("--db"), ValueOf("--state"), Has("--commit"), limit);
    case "projects":
    {
        if (path.Equals("script", StringComparison.OrdinalIgnoreCase))
            return ProjectsScriptCommand(rest.FirstOrDefault(), rest.Skip(1).FirstOrDefault(), Has("--commit"), Has("--no-backup"), ValueOf("--only"), limit);
        if (path.Equals("import", StringComparison.OrdinalIgnoreCase))
            return ProjectsImportCommand(rest.FirstOrDefault() ?? "", ValueOf("--out"), ValueOf("--maps"), Has("--commit"), limit);
        return ProjectsCommand(path, rest, ValueOf("--properties"), Has("--commit"), Has("--no-backup"), ValueOf("--only"), limit);
    }
    case "identify": return IdentifyCommand(path);
    case "medc17": return Medc17Command(path, limit, Has("--fix"), ValueOf("--write-rom"));
    case "edc16": return Edc16Command(path, limit, Has("--fix"), ValueOf("--write-rom"));
    case "coverage": return CoverageCommand(path, ValueOf("--out"), limit, ValueOf("--ext"));
    case "edc15": return Edc15Command(path, limit, Has("--fix"), ValueOf("--write-rom"));
    case "mjd": return MjdCommand(path, limit, Has("--fix"), ValueOf("--write-rom"), ValueOf("--original"));
    case "sync": return SyncCommand(path, rest.FirstOrDefault(), limit);
    case "limits": return LimitsCommand(path, rest.FirstOrDefault(), limit);
    case "diff": return DiffCommand(path, rest.FirstOrDefault(), ValueOf("--maps"), limit);
    case "scan": return ScanCommand(path, ValueOf("--db"), ValueOf("--out"), Has("--flat"), Has("--all"));
    default: Usage(); return 2;
}

string? ValueOf(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
bool Has(string flag) => args.Contains(flag);

void Usage()
{
    Console.Error.WriteLine("""
        tf-inspect — check a firmware file with the TuneForge engine

          info <file>                    format (raw/Intel HEX/S-record), size, base address, SHA-256
          checksums <file> [--no-modules] find checksum blocks and verify them against the file
          a2l <file.a2l> [rom] [--limit N] import an A2L (optionally against the ROM) and report
          maps <rom> [--limit N] [--a2l F] [--kp F]
                                         map finder; with --a2l or --kp, score the hits against known maps
          csv <file.csv> [--limit N]     read a WinOLS map list and report its maps
          mapdb learn <rom> <defs> --out db.mapdb [--anchor TEXT] [--name N]
                                         learn a rule database from .kp/.a2l/.dam/.csv definitions that fit the rom
          mapdb apply <rom> db.mapdb [--against <defs>] [--limit N]
          mapdb addrule <rom> db.mapdb --maps defs --map NAME --out db.mapdb [--anchor TEXT]
                                         add one rule for one map of this rom - from a description file, the map finder, or
                                         a selection turned into a map - positioned from the database's anchor
          mapdb bulk <folder> db.mapdb --out <dir> [--combined]
                                         apply a database to every read in a folder, writing a map list per file
          projects update <folder> --properties file.json [--commit] [--no-backup] [--only TEXT]
          projects clone <source.tfp> <folder> [--commit] [--no-backup]
          projects script <folder> <file.tfs> [--commit] [--no-backup] [--only TEXT]
                                         run a script over every project's latest version
                                         apply project properties to every .tfp in a folder (nothing is written
                                         without --commit, and each rewritten project gets a .bak)
          projects import <folder> [--out dir] [--maps defs] [--commit] [--limit N]
                                         make a project out of every ECU read in a folder; nothing is written
                                         without --commit, a read the folder already holds is reported rather
                                         than imported twice, and --maps gives each new project definitions
          autoimport <folder> [--db x.mapdb] [--state file.json] [--commit] [--limit N]
                                         what arrived in a drop folder since last time; --commit records it
          search <folder> [query] [--flat] [--limit N]
                                         find map definitions across .tfp projects in a folder
          translate <defs> [--glossary file.csv] [--out translated.csv] [--write-glossary builtin.csv]
                                         translate map texts; without --glossary the built-in German one is used
          structure <rom> (--insert 0xOFF:0xLEN | --delete 0xOFF:0xLEN) [--fill 0xFF] --out new.bin
                                         insert or remove bytes, shifting every address after them
          trim <rom> <defs> --map NAME (--row N | --column N) --out new.bin [--write-defs out.csv]
                                         take one row or column out of a map: the cells go, the file gets smaller,
                                         the map shrinks and every definition that followed it moves
          a2lexport <defs> --out file.a2l [--rom rom.bin]
                                         write definitions as an ASAM MCD-2 MC (A2L) file
          xdf <defs> --out file.xdf [--rom rom.bin]
                                         write definitions (.kp/.a2l/.dam/.csv) as a TunerPro XDF
          diff <a.bin> <b.bin> [--maps <defs>] [--limit N]
                                         what changed between two files, and which definitions the changes fall in
          sync <rom> <defs> [--limit N]  what a definition file would change against the definitions the rom implies
          limits <rom> <defs> [--limit N]
                                         every map whose values sit outside the minimum and maximum its own definition
                                         declares - the check no checksum can make; exits 1 when one does
          edc15 <file> [--limit N] [--fix [--write-rom out.bin]]
                                         read and check the v4.1 regions of a Bosch EDC15P (VAG TDI) file
          mjd <file> [--original ori.bin] [--fix [--write-rom out.bin]]
                                         read and check the CODE/C1-C4 fields of a Magneti Marelli MJD (1.3 Multijet);
                                         --original supplies the full read a calibration-only read needs for C1 and C2
          coverage <folder> [--out report.csv] [--ext bin,ori,mod | --ext all] [--limit N]
                                         which files in a folder have a checksum layout this build can read, how many
                                         verified, how many were corrected in memory, and what has no reader yet;
                                 --ext all reads every extension except archives, pictures, documents and definitions
          edc16 <file> [--limit N] [--fix [--write-rom out.bin]]
                                         read and check the protected regions an EDC16U1/U31/U34 file declares;
                                         --fix absorbs the difference into each region's checksum dword
          medc17 <file> [--limit N] [--fix [--write-rom out.bin]]
                                         read the MED17/EDC17 checksum tables a file declares and check them;
                                         --fix corrects them (additive first, then each block's CRC32) and
                                         --write-rom saves the corrected copy
          identify <file>                what ECU is this? family, part numbers, software strings
          scan <folder> [--db x.mapdb] [--out report.csv] [--flat] [--all]
                                         identify every ECU read in a folder; with --db, say which it already knows;
                                         --all also lists .a2l/.dam/.kp/.csv description files
          script <rom> <file.tfs> [--maps <defs>] [--compare <rom>] [--write-rom out.bin] [--dry-run] [--continue]
                                         --compare gives 'select changed' something to compare against
                                         run a TuneForge script over the maps of a rom
                                         apply a rule database to a rom; --against scores it on known definitions
          kp <file.kp> [--rom rom.bin] [--limit N]
                                         read a WinOLS map pack and report its maps
          dam <file.dam> [--rom rom.bin] [--little] [--limit N]
                                         import a DAMOS file; with --rom, check it against the image and pick a byte order
          layout <rom> <file.ini|.tfchk> [--write out.tfchk]
                                         build/load a checksum layout and verify it against the ROM
          layout <rom> --scan [--write out.tfchk] [--write-rom out.bin]
                                         build the layout from the ME7 tables inside the ROM and verify it;
                                         --write-rom saves a copy with every checksum corrected

        Exit code 1 = something did not verify.
        """);
}

int Info(string file)
{
    var fw = FirmwareFile.Load(file);
    var image = new BinaryImage(fw.Data);
    Console.WriteLine($"file        {Path.GetFileName(file)}");
    Console.WriteLine($"format      {fw.Format}" + (fw.GapBytes > 0 ? $" ({fw.GapBytes:N0} gap bytes filled with FF)" : ""));
    Console.WriteLine($"size        {fw.Data.Length:N0} bytes (0x{fw.Data.Length:X})");
    Console.WriteLine($"base        {(fw.BaseAddress != 0 ? $"0x{fw.BaseAddress:X8}" : "0 (raw)")}");
    Console.WriteLine($"sha256      {image.Sha256()}");
    Console.WriteLine($"entropy     {Entropy(fw.Data):0.00} bits/byte");
    return 0;
}

int Checksums(string file, bool includeModules)
{
    var fw = FirmwareFile.Load(file);
    var image = new BinaryImage(fw.Data);
    Console.WriteLine($"{Path.GetFileName(file)}: {fw.Data.Length:N0} bytes, format {fw.Format}");

    var sw = Stopwatch.StartNew();
    var found = ChecksumDetector.Detect(image, new ChecksumDetector.Options { IncludeModules = includeModules });
    sw.Stop();
    Console.WriteLine($"\nDetected checksum blocks ({found.Count}) in {sw.ElapsedMilliseconds} ms:");
    foreach (var d in found)
    {
        var b = d.Block;
        var r = ChecksumEngine.Verify(image, b);
        Console.WriteLine($"  {b.Name,-22} {d.Method,-26} {b.AlgorithmName,-22} store 0x{b.StoreAddress:X}" +
                          (b.ComplementAddress is { } c ? $"+inv 0x{c:X}" : "        ") +
                          $"  [{string.Join(", ", b.Ranges.Select(x => $"0x{x.Start:X}-0x{x.End - 1:X}"))}]" +
                          $"  {d.Confidence}  stored 0x{r.Stored:X} {(r.IsValid ? "OK" : "MISMATCH")}");
    }

    var probes = ChecksumProbe.Run(image.Span);
    if (probes.Count > 0)
    {
        Console.WriteLine("\nModule probes:");
        foreach (var p in probes)
            Console.WriteLine($"  {p.Module} ({p.Family}): {p.Count} verified" +
                              (p.Rejected.Count > 0 ? $", {p.Rejected.Count} rejected" : ""));
    }
    else Console.WriteLine("\nModule probes: no installed module claims this file.");

    var bad = found.Count(d => !ChecksumEngine.Verify(image, d.Block).IsValid);
    Console.WriteLine(bad == 0 ? "\nAll detected values match the file." : $"\n{bad} detected block(s) do not match.");
    return found.Count > 0 && bad == 0 ? 0 : 1;
}

int A2l(string file, string? romPath, int limit)
{
    BinaryImage? image = null;
    if (romPath != null)
    {
        FirmwareImage fw;
        try { fw = FirmwareFile.Load(romPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.Error.WriteLine($"{romPath}: {ex.Message}");
            return 1;
        }
        image = new BinaryImage(fw.Data);
        Console.WriteLine($"ROM {Path.GetFileName(romPath)}: {fw.Data.Length:N0} bytes, base 0x{fw.BaseAddress:X}");
    }

    var sw = Stopwatch.StartNew();
    ImportResult r;
    try
    {
        r = A2lImporter.Load(file, new A2lImporter.Options
        {
            ImageLength = image?.Length ?? 0,
            Image = image,
            AddressOffset = image is { Length: > 0 } && image.Length != 0 ? null : null,
        });
    }
    catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
    {
        Console.Error.WriteLine($"A2L import failed: {ex.Message}");
        return 1;
    }
    sw.Stop();
    Console.WriteLine($"\n{Path.GetFileName(file)}: {r.Maps.Count} characteristics imported in {sw.ElapsedMilliseconds} ms");
    Console.WriteLine($"  kinds: " + string.Join(", ", r.Maps.GroupBy(m => m.Kind).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}")));
    Console.WriteLine($"  sizes: " + string.Join(", ", r.Maps.GroupBy(m => $"{m.Columns}x{m.Rows}").OrderByDescending(g => g.Count()).Take(8).Select(g => $"{g.Key} ({g.Count()})")));
    Console.WriteLine($"  folders: {r.Maps.Select(m => m.Folder).Where(f => f.Length > 0).Distinct().Count()} named folders, " +
                      $"{r.Maps.Count(m => m.Folder.Length > 0)} of {r.Maps.Count} characteristics assigned, " +
                      $"{r.Maps.Count(m => m.Unit.Length > 0)} with a unit");
    Console.WriteLine($"  warnings: {r.Warnings.Count}");
    foreach (var w in r.Warnings.Take(limit)) Console.WriteLine($"    - {w}");
    if (r.Warnings.Count > limit) Console.WriteLine($"    ... {r.Warnings.Count - limit} more");

    if (image != null)
    {
        int outside = r.Maps.Count(m => m.EndAddress > image.Length || m.Address < 0);
        int withAxes = r.Maps.Count(m => m.XAxis.Source == AxisSource.Image);
        Console.WriteLine($"  inside the ROM: {r.Maps.Count - outside} of {r.Maps.Count}, {withAxes} with an axis stored in the image");
        // do the definitions actually land on data? a matching A2L shows varying values, not blank or constant
        int blank = 0, constant = 0, varying = 0;
        foreach (var m in r.Maps)
        {
            if (m.Address < 0 || m.EndAddress > image.Length || m.ByteLength <= m.CellType.Size()) continue; // single values are constant by nature
            var span = image.Span.Slice(m.Address, m.ByteLength);
            bool allSame = true;
            for (int i = 1; i < span.Length && allSame; i++) allSame = span[i] == span[0];
            if (span[0] == 0xFF && allSame) blank++;
            else if (allSame) constant++;
            else varying++;
        }
        Console.WriteLine($"  curves and maps over data: {varying} varying, {constant} constant, {blank} blank (0xFF) of {varying + constant + blank}");
        var sample = r.Maps.OrderBy(m => m.Address).Take(limit == 0 ? int.MaxValue : limit).ToList();
        Console.WriteLine("\n  first characteristics:");
        foreach (var m in sample)
            Console.WriteLine($"    0x{m.Address:X6} {m.Columns,3}x{m.Rows,-3} {m.CellType,-7} {m.Kind,-6} {Trunc(m.Name, 34),-34} {m.Scaling.Describe()}");
    }
    return 0;
}

int FindMaps(string file, int limit, string? a2lPath, string? kpPath)
{
    var fw = FirmwareFile.Load(file);
    var image = new BinaryImage(fw.Data);
    var sw = Stopwatch.StartNew();
    var found = MapFinder.Find(image);
    sw.Stop();
    Console.WriteLine($"{Path.GetFileName(file)}: {found.Count} potential maps in {sw.ElapsedMilliseconds} ms");
    foreach (var f in found.OrderByDescending(f => f.Confidence).Take(limit))
        Console.WriteLine($"  0x{f.Map.Address:X6} {f.Map.Columns,3}x{f.Map.Rows,-3} {f.Map.CellType,-7} {f.Confidence,3}%  axes {(f.Map.XAxis.Source == AxisSource.Image ? $"0x{f.Map.XAxis.Address:X}" : "-")}/{(f.Map.YAxis.Source == AxisSource.Image ? $"0x{f.Map.YAxis.Address:X}" : "-")}");

    if (kpPath != null)
    {
        // A WinOLS pack for this very ROM: the strongest oracle there is, because its addresses are the ones the file has.
        var pack = KpReader.Load(kpPath, new KpReader.Options { ImageLength = image.Length });
        var known2 = pack.Maps.Where(m => m.CellCount >= 4).ToList();
        Console.WriteLine();
        Console.WriteLine($"Against {known2.Count} maps of {Path.GetFileName(kpPath)} (header {pack.HeaderId}):");
        ScoreFinder(found, known2, 16);
        foreach (var w in pack.Warnings.Take(3)) Console.WriteLine($"  ! {w}");
    }

    if (a2lPath != null)
    {
        // ground truth: how many found maps sit on a characteristic the A2L defines, with the same shape?
        var known = A2lImporter.Load(a2lPath).Maps.Where(m => m.Kind != MapKind.Value).ToList();
        var byAddr = known.ToLookup(m => m.Address);
        int exact = 0, near = 0, shape = 0;
        foreach (var f in found)
        {
            int a = f.Map.Address;
            var candidates = known.Where(m => Math.Abs(m.Address - a) <= 64).ToList();
            bool sameShape = candidates.Any(m => m.Columns == f.Map.Columns && m.Rows == f.Map.Rows);
            if (byAddr[a].Any()) exact++;
            if (candidates.Count > 0) near++;
            if (sameShape) shape++;
        }
        Console.WriteLine();
        Console.WriteLine($"Against {known.Count} curves/maps from {Path.GetFileName(a2lPath)}:");
        Console.WriteLine($"  {found.Count} hits: {exact} at exactly a known address, {near} within 64 bytes, {shape} with a matching size");
        ScoreFinder(found, known, 16);
    }
    return 0;
}

int CsvCommand(string path, int limit)
{
    ImportResult r;
    try
    {
        r = WinOlsCsv.Load(path);
    }
    catch (Exception ex) when (ex is FormatException or IOException)
    {
        Console.Error.WriteLine($"{Path.GetFileName(path)}: {ex.Message}");
        return 1;
    }
    Console.WriteLine($"{Path.GetFileName(path)}: {r.Maps.Count} map definitions");
    foreach (var w in r.Warnings.Take(8)) Console.WriteLine($"  ! {w}");
    foreach (var g in r.Maps.GroupBy(m => m.Kind).OrderBy(g => g.Key))
        Console.WriteLine($"  {g.Key,-6} {g.Count(),6:N0}");
    foreach (var m in r.Maps.OrderBy(m => m.Address).Take(limit == 0 ? 20 : limit))
        Console.WriteLine($"    0x{m.Address:X6} {m.Columns,3}x{m.Rows,-3} {m.CellType,-7} {Trunc(m.Unit, 10),-10} " +
                          $"{Trunc(m.Name, 18),-18} {m.Scaling.Describe(),-14} {Trunc(m.Folder, 24)}");
    return 0;
}

int KpCommand(string path, string? romPath, int limit)
{
    KpPack pack;
    try
    {
        pack = KpReader.Load(path, new KpReader.Options { ImageLength = romPath == null ? 0 : (int)new FileInfo(romPath).Length });
    }
    catch (Exception ex) when (ex is FormatException or IOException)
    {
        Console.Error.WriteLine($"{Path.GetFileName(path)}: {ex.Message}");
        return 1;
    }
    Console.WriteLine($"{pack.Signature}  header {pack.HeaderId}  {pack.FileName}  version {pack.Version}");
    Console.WriteLine($"  project '{pack.Project}' {pack.ProjectVersion}; {pack.Folders.Count} folders; {pack.Maps.Count} maps; image {pack.ImageSize:N0}");
    foreach (var (id, name) in pack.Folders.Take(12)) Console.WriteLine($"    folder {id}: {name}");
    foreach (var w in pack.Warnings.Take(8)) Console.WriteLine($"  ! {w}");
    if (pack.Warnings.Count > 8) Console.WriteLine($"  ! … {pack.Warnings.Count - 8} more warnings");
    foreach (var g in pack.Maps.GroupBy(m => m.Kind).OrderBy(g => g.Key))
        Console.WriteLine($"  {g.Key,-6} {g.Count(),6:N0}");
    foreach (var m in pack.Maps.OrderBy(m => m.Address).Take(limit == 0 ? 25 : limit))
        Console.WriteLine($"    0x{m.Address:X6} {m.Columns,3}x{m.Rows,-3} {m.CellType,-7} {Trunc(m.Unit, 10),-10} " +
                          $"{Trunc(m.Name, 18),-18} {m.Scaling.Describe(),-14} {Trunc(m.Folder, 24)}");
    if (romPath != null)
    {
        var image = new BinaryImage(FirmwareFile.Load(romPath).Data);
        int inside = pack.Maps.Count(m => m.EndAddress <= image.Length);
        int varying = pack.Maps.Count(m => m.EndAddress <= image.Length && Varies(image, m));
        Console.WriteLine($"ROM {Path.GetFileName(romPath)}: {image.Length:N0} bytes; {inside:N0} maps fit, {varying:N0} of those hold varying data.");
    }
    return 0;
}

static void ScoreFinder(List<FoundMap> found, List<MapDefinition> known, int window)
{
    int sameShape = known.Count(k => found.Any(f => f.Map.Address == k.Address && f.Map.Columns == k.Columns && f.Map.Rows == k.Rows));
    int near = known.Count(k => found.Any(f => Math.Abs(f.Map.Address - k.Address) <= window));
    int hitsOnKnown = found.Count(f => known.Any(k => Math.Abs(f.Map.Address - k.Address) <= window));
    Console.WriteLine($"  precision: {hitsOnKnown} of {found.Count} hits sit on a known map ({100.0 * hitsOnKnown / Math.Max(1, found.Count):0.0}%)");
    Console.WriteLine($"  recall:    {sameShape} of {known.Count} known maps found at their address with the right shape " +
                      $"({100.0 * sameShape / Math.Max(1, known.Count):0.0}%), {near} within {window} bytes");
}

static bool Varies(BinaryImage image, MapDefinition m)
{
    double first = image.ReadRaw(m.Address, m.CellType, m.Endianness);
    for (int i = 1; i < m.CellCount; i++)
        if (image.ReadRaw(m.Address + i * m.CellType.Size(), m.CellType, m.Endianness) != first) return true;
    return false;
}

int DamosCommand(string damosPath, string? romPath, bool little, int limit)
{
    var options = new DamosReader.Options { ByteOrder = little ? Endianness.Little : Endianness.Big };
    if (romPath != null) options.ImageLength = (int)new FileInfo(romPath).Length;
    var result = DamosReader.Load(damosPath, options);
    Console.WriteLine($"{Path.GetFileName(damosPath)}: {options.Project} {options.Version} {options.Ecu} {options.PartNumber}");
    Console.WriteLine($"  {result.Maps.Count:N0} maps, {result.Warnings.Count} warnings");
    foreach (var g in result.Maps.GroupBy(m => m.Kind).OrderBy(g => g.Key))
        Console.WriteLine($"  {g.Key,-6} {g.Count(),6:N0}");
    foreach (var w in result.Warnings.Take(6)) Console.WriteLine($"  ! {w}");

    if (result.Maps.Count > 0)
    {
        var withFolder = result.Maps.Count(m => m.Folder.Length > 0);
        var named = result.Maps.Count(m => m.XAxis.Name is not ("X" or "Index"));
        Console.WriteLine($"  {withFolder:N0} in a function (folder), {named:N0} with a named axis");
        foreach (var m in result.Maps.Take(limit))
            Console.WriteLine($"    0x{m.Address:X6} {m.Columns,2}x{m.Rows,-2} {m.CellType,-6} {m.Unit,-8} {m.Name,-16} " +
                              (m.Folder.Length > 0 ? m.Folder : m.Description));
    }
    if (romPath == null) return 0;

    var image = new BinaryImage(FirmwareFile.Load(romPath).Data);
    int inside = result.Maps.Count(m => m.EndAddress <= image.Length);
    Console.WriteLine($"ROM {Path.GetFileName(romPath)}: {image.Length:N0} bytes; {inside:N0} of {result.Maps.Count:N0} maps fit.");
    // Byte order is not stored in DAMOS; the one that keeps values inside the stated limits is the right one.
    foreach (var order in new[] { Endianness.Big, Endianness.Little })
    {
        int checkedCells = 0, inRange = 0;
        foreach (var m in result.Maps)
        {
            if (m.EndAddress > image.Length || m.Min is not { } lo || m.Max is not { } hi) continue;
            for (int i = 0; i < m.CellCount && checkedCells < 400000; i++)
            {
                double raw = image.ReadRaw(m.Address + i * m.CellType.Size(), m.CellType, order);
                double physical = m.Scaling.ToPhysical(raw);
                checkedCells++;
                if (physical >= lo - 1e-6 && physical <= hi + 1e-6) inRange++;
            }
        }
        Console.WriteLine($"  {order,-6} byte order: {inRange:N0} of {checkedCells:N0} cells inside their stated limits" +
                          (checkedCells > 0 ? $" ({100.0 * inRange / checkedCells:F1}%)" : ""));
    }
    return 0;
}

int ProjectsImportCommand(string folder, string? outFolder, string? mapsPath, bool commit, int limit)
{
    if (folder.Length == 0) { Usage(); return 2; }
    if (!Directory.Exists(folder))
    {
        Console.Error.WriteLine($"{folder}: no such folder");
        return 1;
    }

    // definitions are read against each file's own image: an .a2l or .kp names addresses, not file names
    Func<BinaryImage, IEnumerable<MapDefinition>>? definitions = mapsPath == null
        ? null
        : image => LoadDefinitions(mapsPath, image);

    IReadOnlyList<ImportOutcome> outcomes;
    try
    {
        outcomes = ImportDirectory.Run(folder, new ImportDirectoryOptions { OutputFolder = outFolder ?? "" }, definitions, commit);
    }
    catch (DirectoryNotFoundException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }

    int created = outcomes.Count(o => o.Status == ImportStatus.Created);
    int planned = outcomes.Count(o => o.Status == ImportStatus.Planned);
    int known = outcomes.Count(o => o.Status == ImportStatus.AlreadyImported);
    int skipped = outcomes.Count(o => o.Status == ImportStatus.Skipped);
    int failed = outcomes.Count(o => o.Status == ImportStatus.Failed);

    Console.WriteLine($"{Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))}: {outcomes.Count} file(s) - " +
                      (commit ? $"{created} project(s) created" : $"{planned} would be imported") +
                      $", {known} already imported, {skipped} skipped, {failed} failed");
    var ordered = outcomes
        .OrderBy(o => o.Status switch
        {
            ImportStatus.Failed => 0,
            ImportStatus.Created or ImportStatus.Planned => 1,
            ImportStatus.Skipped => 2,
            _ => 3,
        })
        .ToList();
    if (limit != 0)
    {
        Console.Write(ImportDirectory.ToLines(ordered.Take(limit)));
        if (ordered.Count > limit) Console.WriteLine($"  ... {ordered.Count - limit} more");
    }
    if (!commit && planned > 0) Console.WriteLine("  Nothing was written. Add --commit to create the projects.");
    return failed == 0 ? 0 : 1;
}

int ProjectsScriptCommand(string? folder, string? scriptPath, bool commit, bool noBackup, string? only, int limit)
{
    if (folder == null || scriptPath == null) { Usage(); return 2; }
    string script;
    try { script = File.ReadAllText(scriptPath); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{scriptPath}: {ex.Message}");
        return 1;
    }
    TuneForge.Core.Projects.ProjectScriptResult result;
    try
    {
        result = TuneForge.Core.Projects.ProjectScript.Run(folder, script, commit,
            new TuneForge.Core.Projects.ProjectBatch.Options { Backup = !noBackup, OnlyMatching = only ?? "" });
    }
    catch (DirectoryNotFoundException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }
    Console.WriteLine($"{Path.GetFileName(scriptPath)} over {result.Files.Count} project(s): " +
                      $"{result.Changed} with changes, {result.Written} written" +
                      (commit ? "" : " (dry run: nothing written, use --commit)"));
    foreach (var file in result.Files.Take(limit))
        Console.WriteLine($"  {Trunc(Path.GetFileName(file.Path), 30),-30} {Trunc(file.Note, 28),-28} " +
                          (file.Errors.Count > 0 ? file.Errors[0] : ""));
    foreach (var warning in result.Warnings.Take(limit)) Console.WriteLine($"  ! {warning}");
    return result.Files.All(f => f.Ok) ? 0 : 1;
}

int ProjectsCommand(string action, List<string> rest, string? propertiesPath, bool commit, bool noBackup, string? only, int limit)
{
    var options = new TuneForge.Core.Projects.ProjectBatch.Options { Backup = !noBackup, OnlyMatching = only ?? "" };
    TuneForge.Core.Projects.BatchUpdateResult result;
    try
    {
        switch (action.ToLowerInvariant())
        {
            case "update":
            {
                if (rest.Count < 1 || propertiesPath == null) { Usage(); return 2; }
                var properties = TuneForge.Core.Projects.ProjectPropertiesFile.Load(propertiesPath);
                result = TuneForge.Core.Projects.ProjectBatch.ApplyProperties(rest[0], properties, commit, options);
                break;
            }
            case "clone":
            {
                if (rest.Count < 2) { Usage(); return 2; }
                result = TuneForge.Core.Projects.ProjectBatch.CloneProperties(rest[0], rest[1], commit, options);
                break;
            }
            default:
                Usage();
                return 2;
        }
    }
    catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException or DirectoryNotFoundException)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }

    Console.WriteLine($"{result.Files.Count} project(s), {result.Changed} with changes, {result.Written} written" +
                      (commit ? "" : " (dry run: nothing written, use --commit)"));
    foreach (var file in result.Files.Where(f => f.Changes.Count > 0).Take(limit))
    {
        Console.WriteLine($"  {Trunc(Path.GetFileName(file.Path), 34),-34} {Trunc(file.Note, 20),-20} " +
                          Trunc(string.Join("; ", file.Changes.Take(2)), 70));
    }
    foreach (var warning in result.Warnings.Take(limit)) Console.WriteLine($"  ! {warning}");
    return result.Warnings.Count == 0 ? 0 : 1;
}

int AutoImportCommand(string folder, string? dbPath, string? statePath, bool commit, int limit)
{
    if (!Directory.Exists(folder))
    {
        Console.Error.WriteLine($"No such folder: {folder}");
        return 1;
    }
    TuneForge.Core.Maps.MapDatabase? database = null;
    if (dbPath != null)
    {
        try { database = TuneForge.Core.Maps.MapDatabase.Load(dbPath); }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"{Path.GetFileName(dbPath)}: {ex.Message}");
            return 1;
        }
    }
    string stateFile = statePath ?? AutoImport.DefaultStatePath(folder);
    AutoImportState state;
    try { state = AutoImportState.Load(stateFile); }
    catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
    {
        Console.Error.WriteLine($"{Path.GetFileName(stateFile)}: {ex.Message}");
        return 1;
    }

    var pending = AutoImport.Scan(folder, state, database);
    Console.WriteLine($"{Path.GetFullPath(folder)}: {pending.Count} new or changed file(s)" +
                      (database != null ? $" (checked against \"{database.Name}\")" : ""));
    foreach (var file in pending.Take(limit))
        Console.WriteLine($"  {Trunc(file.Name, 34),-34} {file.Size,10:N0}  {file.Kind,-8} " +
                          $"{Trunc(file.Identity.Summary, 20),-20} " +
                          $"{(database != null ? $"{file.MapsNamed} maps" : ""),-12} {Trunc(string.Join(", ", file.Identity.PartNumbers.Take(2)), 24)}");
    if (pending.Count > limit) Console.WriteLine($"  … and {pending.Count - limit} more");

    if (commit && pending.Count > 0)
    {
        AutoImport.Remember(state, pending);
        state.Save(stateFile);
        Console.WriteLine($"recorded in {stateFile}");
    }
    else if (pending.Count > 0)
    {
        Console.WriteLine("nothing recorded (use --commit): the same files will be reported again.");
    }
    return 0;
}

int SearchProjectsCommand(string folder, string query, bool flat, int limit)
{
    TuneForge.Core.Projects.ProjectSearchResult result;
    try
    {
        result = TuneForge.Core.Projects.ProjectSearch.InFolder(folder, query, recursive: !flat, limit: limit);
    }
    catch (DirectoryNotFoundException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }
    foreach (var warning in result.Warnings) Console.Error.WriteLine($"  ! {warning}");
    Console.WriteLine($"{result.Hits.Count} hit(s) in {result.FilesWithHits} of {result.FilesScanned} project(s)" +
                      (query.Length > 0 ? $" for \"{query}\"" : ""));
    Console.WriteLine(TuneForge.Core.Projects.ProjectSearch.ToTable(result));
    return 0;
}

int TranslateCommand(string defs, List<string> rest, string? glossaryPath, string? outPath, string? writeGlossary, int limit)
{
    if (writeGlossary != null)
    {
        TuneForge.Core.Maps.Glossary.BoschGerman().Save(writeGlossary);
        Console.WriteLine($"built-in glossary written to {writeGlossary}");
        if (defs.Length == 0) return 0;
    }

    var image = new BinaryImage(new byte[0x01000000]);
    List<MapDefinition> maps;
    try { maps = LoadDefinitions(defs, image); }
    catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
    {
        Console.Error.WriteLine($"{Path.GetFileName(defs)}: {ex.Message}");
        return 1;
    }

    TuneForge.Core.Maps.Glossary glossary;
    try
    {
        glossary = glossaryPath != null ? TuneForge.Core.Maps.Glossary.Load(glossaryPath) : TuneForge.Core.Maps.Glossary.BoschGerman();
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{glossaryPath}: {ex.Message}");
        return 1;
    }

    // remember every description before translating: the sample below then shows the ones that really changed, rather
    // than the first few, which may differ only past their own truncation point
    var before = maps.Select(m => m.Description).ToArray();
    int changed = glossary.ApplyTo(maps);
    Console.WriteLine($"{Path.GetFileName(defs)}: {maps.Count} definition(s), {changed} translated " +
                      $"({glossary.Entries.Count} glossary entries)");
    int shown = 0;
    for (int i = 0; i < maps.Count && shown < limit; i++)
    {
        if (before[i] == maps[i].Description) continue;
        Console.WriteLine($"  {Trunc(maps[i].Name, 18),-18} {Trunc(before[i], 58),-58} -> {Trunc(maps[i].Description, 58)}");
        shown++;
    }
    if (outPath != null)
    {
        TuneForge.Core.Import.WinOlsCsv.Save(outPath, maps, new TuneForge.Core.Import.WinOlsCsv.Options());
        Console.WriteLine($"written to {outPath}");
    }
    return 0;
}

int StructureCommand(string romPath, string? insertSpec, string? deleteSpec, string? fillSpec, string? outPath)
{
    if ((insertSpec == null) == (deleteSpec == null) || outPath == null) { Usage(); return 2; }
    BinaryImage image;
    try { image = new BinaryImage(FirmwareFile.Load(romPath).Data); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{romPath}: {ex.Message}");
        return 1;
    }

    static (int At, int Length) Parse(string spec)
    {
        var parts = spec.Split(':');
        if (parts.Length != 2) throw new FormatException($"{spec}: expected offset:length");
        static int Num(string s) => s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? int.Parse(s.AsSpan(2), System.Globalization.NumberStyles.HexNumber)
            : int.Parse(s);
        return (Num(parts[0]), Num(parts[1]));
    }

    byte[] data;
    int at, signedLength;
    try
    {
        if (insertSpec != null)
        {
            (at, int length) = Parse(insertSpec);
            byte fill = fillSpec == null ? (byte)0xFF : (byte)(fillSpec.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? int.Parse(fillSpec.AsSpan(2), System.Globalization.NumberStyles.HexNumber) : int.Parse(fillSpec));
            data = ImageStructure.Insert(image.Span, at, Enumerable.Repeat(fill, length).ToArray());
            signedLength = length;
        }
        else
        {
            (at, int length) = Parse(deleteSpec!);
            data = ImageStructure.Remove(image.Span, at, length);
            signedLength = -length;
        }
    }
    catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException or OverflowException)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }

    try
    {
        FirmwareFile.Save(outPath, data, 0, FirmwareFormat.Raw);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{outPath}: {ex.Message}");
        return 1;
    }
    Console.WriteLine($"{Path.GetFileName(romPath)}: {image.Length:N0} -> {data.Length:N0} bytes " +
                      $"({(signedLength > 0 ? "insert" : "delete")} {Math.Abs(signedLength)} at 0x{at:X}); written to {outPath}");
    Console.WriteLine("  Addresses after the change move by the same amount; definitions are shifted when a map file is applied.");
    return 0;
}

int TrimCommand(string romPath, string? defsPath, string? mapName, string? rowSpec, string? columnSpec,
    string? outPath, string? writeDefsPath)
{
    if (defsPath == null || mapName == null || outPath == null || (rowSpec == null) == (columnSpec == null))
    {
        Usage();
        return 2;
    }

    BinaryImage image;
    try { image = new BinaryImage(FirmwareFile.Load(romPath).Data); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{romPath}: {ex.Message}");
        return 1;
    }

    List<MapDefinition> maps;
    try { maps = LoadDefinitions(defsPath, image); }
    catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
    {
        Console.Error.WriteLine($"{Path.GetFileName(defsPath)}: {ex.Message}");
        return 1;
    }

    var map = maps.FirstOrDefault(m => m.Name == mapName)
              ?? maps.FirstOrDefault(m => string.Equals(m.Name, mapName, StringComparison.OrdinalIgnoreCase));
    if (map == null)
    {
        Console.Error.WriteLine($"{Path.GetFileName(defsPath)}: no map called '{mapName}' ({maps.Count} definition(s))");
        return 1;
    }

    var axis = rowSpec != null ? TrimAxis.Row : TrimAxis.Column;
    if (!int.TryParse(rowSpec ?? columnSpec, out int index))
    {
        Console.Error.WriteLine($"{(rowSpec ?? columnSpec)}: expected a row or column number");
        return 1;
    }

    TrimPlan plan;
    byte[] data;
    try
    {
        plan = MapTrim.Plan(map, axis, index, maps);
        data = plan.Apply(image.Span);
    }
    catch (ArgumentOutOfRangeException ex)
    {
        Console.Error.WriteLine(ex.Message.Split(" (Parameter '")[0]);   // the index is ours, not the reader's business
        return 1;
    }
    catch (InvalidOperationException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }

    var dropped = new List<MapDefinition>();
    var broken = new List<MapDefinition>();
    int moved = 0, unchanged = 0;
    foreach (var other in maps)
    {
        if (ReferenceEquals(other, map)) continue;
        var shift = plan.Shift(other);
        switch (shift.Outcome)
        {
            case ShiftOutcome.Removed: dropped.Add(other); continue;
            case ShiftOutcome.Broken: broken.Add(other); break;
            case ShiftOutcome.Moved: break;
            default: unchanged++; continue;
        }
        other.Address = shift.Address;
        moved++;
    }
    plan.ApplyTo(map);
    foreach (var gone in dropped) maps.Remove(gone);

    try { FirmwareFile.Save(outPath, data, 0, FirmwareFormat.Raw); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{outPath}: {ex.Message}");
        return 1;
    }

    string what = axis == TrimAxis.Row ? $"row {index}" : $"column {index}";
    Console.WriteLine($"{Path.GetFileName(romPath)}: removed {what} of '{map.Name}' " +
                      $"({plan.Runs.Count} run(s), {plan.RemovedBytes} byte(s)); " +
                      $"{image.Length:N0} -> {data.Length:N0} bytes, written to {outPath}");
    Console.WriteLine($"  '{map.Name}' is now {map.Rows}x{map.Columns} at 0x{map.Address:X}; {moved} definition(s) moved, " +
                      $"{unchanged} unchanged, {dropped.Count} dropped, {broken.Count} cut through" +
                      plan.AxisEffect switch
                      {
                          AxisTrim.ImageCell => "; its axis lost that value too",
                          AxisTrim.FixedValue => "; the value went from its fixed axis too",
                          AxisTrim.SharedImageCell => "; its axis is shared with other maps, so its value stays",
                          _ => "",
                      });
    foreach (var cut in broken) Console.WriteLine($"  check: '{cut.Name}' at 0x{cut.Address:X} lost bytes");
    if (writeDefsPath != null)
    {
        try
        {
            TuneForge.Core.Import.WinOlsCsv.Save(writeDefsPath, maps);
            Console.WriteLine($"  definitions written to {writeDefsPath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"  {writeDefsPath}: {ex.Message}");
            return 1;
        }
    }
    Console.WriteLine("  Checksums cover the bytes that moved: correct them before the file is used.");
    return 0;
}

int A2lExportCommand(string defs, string? outPath, string? romPath)
{
    if (outPath == null) { Usage(); return 2; }
    var image = romPath != null ? new BinaryImage(FirmwareFile.Load(romPath).Data) : new BinaryImage(new byte[0x01000000]);
    List<MapDefinition> maps;
    try { maps = LoadDefinitions(defs, image); }
    catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
    {
        Console.Error.WriteLine($"{Path.GetFileName(defs)}: {ex.Message}");
        return 1;
    }
    try
    {
        TuneForge.Core.Import.A2lExporter.Save(outPath, maps,
            new TuneForge.Core.Import.A2lExporter.Options
            {
                Project = Path.GetFileNameWithoutExtension(defs),
                Module = "ECU",
                Description = Path.GetFileName(defs) + " exported by TuneForge",
            });
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{outPath}: {ex.Message}");
        return 1;
    }

    var back = TuneForge.Core.Import.A2lImporter.Load(outPath, new TuneForge.Core.Import.A2lImporter.Options
    {
        ImageLength = image.Length, Image = romPath != null ? image : null,
    });
    var byName = maps.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First());
    int sameAddress = back.Maps.Count(m => byName.TryGetValue(m.Name, out var k) && k.Address == m.Address);
    Console.WriteLine($"{Path.GetFileName(defs)}: {maps.Count} definition(s) -> {outPath}");
    Console.WriteLine($"  read back: {back.Maps.Count} definition(s), {sameAddress} at the same address" +
                      (back.Warnings.Count > 0 ? $", {back.Warnings.Count} warning(s)" : ""));
    return sameAddress == maps.Count ? 0 : 1;
}

int XdfCommand(List<string> rest, string defs, string? outPath)
{
    if (outPath == null) { Usage(); return 2; }
    // The length only validates addresses; the real ROM is used when given, because an A2L's addresses are rebased
    // against it. Without one, 16 MB leaves room for any ECU read and filters nothing.
    var image = ValueOf("--rom") is { } romPath
        ? new BinaryImage(FirmwareFile.Load(romPath).Data)
        : new BinaryImage(new byte[0x01000000]);
    List<MapDefinition> maps;
    try { maps = LoadDefinitions(defs, image); }
    catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
    {
        Console.Error.WriteLine($"{Path.GetFileName(defs)}: {ex.Message}");
        return 1;
    }
    try
    {
        TuneForge.Core.Import.XdfExporter.Save(outPath, maps,
            new TuneForge.Core.Import.XdfExporter.Options { Title = Path.GetFileNameWithoutExtension(defs) });
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{outPath}: {ex.Message}");
        return 1;
    }

    // say what was written by reading it back, because a round trip is the only check available without TunerPro
    var back = TuneForge.Core.Import.XdfImporter.Load(outPath);
    var byName = maps.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First());
    int sameAddress = back.Maps.Count(m => byName.TryGetValue(m.Name, out var k) && k.Address == m.Address);
    Console.WriteLine($"{Path.GetFileName(defs)}: {maps.Count} definition(s) -> {outPath}");
    Console.WriteLine($"  read back: {back.Maps.Count} definition(s), {sameAddress} at the same address" +
                      (back.Warnings.Count > 0 ? $", {back.Warnings.Count} warning(s)" : ""));
    foreach (var w in back.Warnings.Take(limitOf())) Console.WriteLine($"  ! {w}");
    return sameAddress == maps.Count ? 0 : 1;

    int limitOf() => 5;
}

int DiffCommand(string firstPath, string? secondPath, string? mapsPath, int limit)
{
    if (secondPath == null) { Usage(); return 2; }
    BinaryImage first, second;
    try
    {
        first = new BinaryImage(FirmwareFile.Load(firstPath).Data);
        second = new BinaryImage(FirmwareFile.Load(secondPath).Data);
    }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }
    if (first.Length != second.Length)
    {
        Console.WriteLine($"{Path.GetFileName(firstPath)}: {first.Length:N0} bytes, " +
                          $"{Path.GetFileName(secondPath)}: {second.Length:N0} bytes — comparing the common part.");
    }
    List<MapDefinition> maps = [];
    if (mapsPath != null)
    {
        try { maps = TuneForge.Core.Import.MapListSync.Load(mapsPath, first.Length); }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"{Path.GetFileName(mapsPath)}: {ex.Message}");
            return 1;
        }
    }

    var summary = TuneForge.Core.Compare.BinaryDiff.Compare(first, second, maps);
    Console.WriteLine($"{Path.GetFileName(firstPath)} -> {Path.GetFileName(secondPath)}: " +
                      $"{summary.ChangedBytes:N0} byte(s) changed in {summary.Runs.Count} run(s)");
    if (summary.Identical) { Console.WriteLine("  the files are identical."); return 0; }
    Console.WriteLine($"  {summary.MappedBytes:N0} byte(s) inside a known map, {summary.UnmappedBytes:N0} outside any");
    foreach (var run in summary.Runs.Take(limit))
        Console.WriteLine($"  0x{run.Start:X6}-0x{run.End - 1:X6}  {run.Length,6} bytes  " +
                          (run.Maps.Count > 0 ? Trunc(string.Join(", ", run.Maps.Take(4)), 60) : "(no map)"));
    if (summary.Runs.Count > limit) Console.WriteLine($"  … and {summary.Runs.Count - limit} more run(s)");
    if (summary.Maps.Count > 0)
    {
        Console.WriteLine("  maps changed:");
        foreach (var change in summary.Maps.OrderByDescending(c => c.ChangedCells).Take(limit))
            Console.WriteLine($"    {Trunc(change.Map.Name, 26),-26} {change.ChangedCells,5} cell(s)  max Δ {change.MaxAbsDelta:0.###}");
    }
    return 0;
}

int LimitsCommand(string romPath, string? defsPath, int limit)
{
    if (defsPath == null) { Usage(); return 2; }
    BinaryImage image;
    List<MapDefinition> maps;
    try
    {
        image = new BinaryImage(FirmwareFile.Load(romPath).Data);
        maps = TuneForge.Core.Import.MapListSync.Load(defsPath, image.Length);
    }
    catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{Path.GetFileName(ex is FormatException or InvalidDataException ? defsPath : romPath)}: {ex.Message}");
        return 1;
    }

    Console.WriteLine($"{Path.GetFileName(romPath)} against {Path.GetFileName(defsPath)}: {maps.Count} definition(s)");
    var breaches = TuneForge.Core.Maps.MapLimits.Outside(image, maps);
    if (breaches.Count == 0)
    {
        Console.WriteLine("  every map with a declared range stays inside it");
        return 0;
    }

    int cells = breaches.Sum(b => b.Cells);
    Console.WriteLine($"  {breaches.Count} map(s) outside their declared range, {cells:N0} cell(s):");
    foreach (var b in breaches.OrderByDescending(b => b.Cells).Take(limit))
        Console.WriteLine($"    {b.Describe(b.Map.Unit)}");
    if (breaches.Count > limit) Console.WriteLine($"    ... {breaches.Count - limit} more");
    Console.WriteLine("  note: a cell outside its map's range is intact bytes, so no checksum reports it - raise the map's" +
                      " limits only if the hardware really uses them");
    return 1;
}

int SyncCommand(string romPath, string? defsPath, int limit)
{
    if (defsPath == null) { Usage(); return 2; }
    BinaryImage image;
    try { image = new BinaryImage(FirmwareFile.Load(romPath).Data); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{romPath}: {ex.Message}");
        return 1;
    }
    List<MapDefinition> incoming;
    try { incoming = TuneForge.Core.Import.MapListSync.Load(defsPath, image.Length); }
    catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
    {
        Console.Error.WriteLine($"{Path.GetFileName(defsPath)}: {ex.Message}");
        return 1;
    }
    Console.WriteLine($"{Path.GetFileName(defsPath)}: {incoming.Count} definition(s)");
    foreach (var map in incoming.Take(limit))
        Console.WriteLine($"  0x{map.Address:X6} {map.Columns,3}x{map.Rows,-3} {map.CellType,-7} {Trunc(map.Name, 26),-26} {Trunc(map.Folder, 22)}");
    Console.WriteLine("  (the app applies these to an open project: Export & import > update map list)");
    return 0;
}

int Edc15Command(string path, int limit, bool fix, string? writeRomPath)
{
    BinaryImage image;
    try { image = new BinaryImage(FirmwareFile.Load(path).Data); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{path}: {ex.Message}");
        return 1;
    }

    var scan = TuneForge.Core.Checksums.Edc15Scanner.Scan(image.Span);
    Console.WriteLine($"{Path.GetFileName(path)}: {image.Length:N0} bytes");
    if (scan.Regions.Count == 0)
    {
        foreach (var note in scan.Notes) Console.WriteLine($"  ! {note}");
        return 2;
    }

    Console.WriteLine($"  {scan.Variant}: {scan.CheckableCount} region(s) checked, {scan.VerifiedCount} reproduce" +
                      (scan.AllValid ? " - every one holds" : ""));
    foreach (var region in scan.Regions.Take(limit))
        Console.WriteLine($"    0x{region.Start:X6}-0x{region.End - 1:X6} {(region.Empty ? "padding, skipped" : $"stored 0x{region.Stored:X8} calculated 0x{region.Calculated:X8} {(region.Valid ? "OK" : "differs")}")}");
    if (scan.Regions.Count > limit) Console.WriteLine($"    ... {scan.Regions.Count - limit} more");

    if (!fix)
    {
        Console.WriteLine("  note: this reads what the file declares. Add --fix to correct it.");
        return scan.AllValid ? 0 : 1;
    }

    int corrected = TuneForge.Core.Checksums.Edc15Scanner.Fix(image, scan.Regions);
    var after = TuneForge.Core.Checksums.Edc15Scanner.Scan(image.Span);
    Console.WriteLine($"  corrected {corrected} region(s); " +
                      (after.AllValid ? "every region now reproduces" : $"{after.CheckableCount - after.VerifiedCount} still do not"));
    if (writeRomPath != null)
    {
        try { FirmwareFile.Save(writeRomPath, image.Span, 0, FirmwareFormat.Raw); Console.WriteLine($"  written to {writeRomPath}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{writeRomPath}: {ex.Message}");
            return 1;
        }
    }
    return after.AllValid ? 0 : 1;
}

int MjdCommand(string path, int limit, bool fix, string? writeRomPath, string? originalPath)
{
    BinaryImage image;
    ReadOnlyMemory<byte> original = default;
    try
    {
        image = new BinaryImage(FirmwareFile.Load(path).Data);
        if (originalPath != null) original = FirmwareFile.Load(originalPath).Data;
    }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{path}: {ex.Message}");
        return 1;
    }

    var scan = TuneForge.Core.Checksums.MjdScanner.Scan(image.Span, original.Span);
    Console.WriteLine($"{Path.GetFileName(path)}: {image.Length:N0} bytes");
    if (scan == null)
    {
        Console.WriteLine("  no MJD sector header (AA55CC33 next to a 0x06 'F' id) in this file");
        return 2;
    }

    Console.WriteLine($"  {scan.Family}, calibration sector at 0x{scan.CalBase:X}: {scan.CheckableCount} field(s) checked, " +
                      $"{scan.VerifiedCount} hold" + (scan.CheckableCount > 0 && scan.CheckableCount == scan.VerifiedCount ? " - every one" : ""));
    foreach (var f in scan.Fields.Take(limit))
        Console.WriteLine($"    {f.Name,-4} 0x{f.Offset:X6}  " + (f.Calculated is { } calc
            ? $"stored 0x{f.Stored:X4} calculated 0x{calc:X4}  {(f.Valid ? "OK" : "DIFFERS")}  ({f.How})"
            : $"not checked: {f.How}"));
    foreach (var note in scan.Notes) Console.WriteLine($"  ! {note}");

    if (!fix)
    {
        Console.WriteLine("  note: this reads what the file declares. Add --fix to correct it.");
        return scan.VerifiedCount == scan.CheckableCount ? 0 : 1;
    }

    int corrected = TuneForge.Core.Checksums.MjdScanner.Fix(image, original.Span);
    var after = TuneForge.Core.Checksums.MjdScanner.Scan(image.Span, original.Span)!;
    Console.WriteLine($"  corrected {corrected} field(s); " +
                      (after.VerifiedCount == after.CheckableCount ? "every checkable field now holds" : $"{after.CheckableCount - after.VerifiedCount} still do not"));
    if (writeRomPath != null)
    {
        try { FirmwareFile.Save(writeRomPath, image.Span, 0, FirmwareFormat.Raw); Console.WriteLine($"  written to {writeRomPath}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{writeRomPath}: {ex.Message}");
            return 1;
        }
    }
    return after.VerifiedCount == after.CheckableCount ? 0 : 1;
}

int CoverageCommand(string folder, string? outPath, int limit, string? extList)
{
    if (!Directory.Exists(folder))
    {
        Console.Error.WriteLine($"{folder}: no such folder");
        return 1;
    }

    var options = new TuneForge.Core.Checksums.ChecksumCoverage.Options();
    if (string.Equals(extList, "all", StringComparison.OrdinalIgnoreCase)) options = TuneForge.Core.Checksums.ChecksumCoverage.Options.AllExtensions();
    else if (extList != null && extList.Length > 0) options.Extensions = extList.Split(',', StringSplitOptions.RemoveEmptyEntries);

    var watch = System.Diagnostics.Stopwatch.StartNew();
    TuneForge.Core.Checksums.CoverageReport report;
    try { report = TuneForge.Core.Checksums.ChecksumCoverage.Sweep(folder, options); }
    catch (DirectoryNotFoundException ex) { Console.Error.WriteLine(ex.Message); return 1; }

    Console.WriteLine($"{Path.GetFullPath(folder)} in {watch.Elapsed.TotalSeconds:F0}s");
    Console.WriteLine("  " + report.Summary());
    Console.WriteLine();
    Console.WriteLine("  engine      files  verified  corrected  failed");
    foreach (var (engine, files, verified, corrected, failed) in report.ByEngine())
        Console.WriteLine($"  {engine,-10} {files,6:N0}  {verified,8:N0}  {corrected,9:N0}  {failed,6:N0}");

    var gaps = report.Gaps().Where(g => g.Files > 0).Take(limit).ToList();
    if (gaps.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine("  no reader yet, by what the file says it is:");
        foreach (var (family, files) in gaps) Console.WriteLine($"    {family,-24} {files,6:N0}");
    }

    if (outPath != null)
    {
        try
        {
            File.WriteAllText(outPath, report.ToCsv());
            Console.WriteLine($"\n  per-file report written to {outPath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{outPath}: {ex.Message}");
            return 1;
        }
    }
    return report.FailedToCorrect == 0 ? 0 : 1;
}

int Edc16Command(string path, int limit, bool fix, string? writeRomPath)
{
    BinaryImage image;
    try { image = new BinaryImage(FirmwareFile.Load(path).Data); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{path}: {ex.Message}");
        return 1;
    }

    var scan = TuneForge.Core.Checksums.Edc16Scanner.Scan(image.Span);
    Console.WriteLine($"{Path.GetFileName(path)}: {image.Length:N0} bytes");
    if (scan.Regions.Count == 0)
    {
        foreach (var note in scan.Notes) Console.WriteLine($"  ! {note}");
        Console.WriteLine("  looked for the FA DE CA FE CA FE AF FE signature at region + 0x3C, which EDC16U1/U31/U34 and the " +
                          "calibration area of C39 carry");
        return 2;
    }

    Console.WriteLine($"  {scan.Regions.Count} protected region(s), {scan.VerifiedCount} meet the 0x{Edc16Scanner.TargetSum:X8} invariant");
    foreach (var region in scan.Regions.Take(limit))
        Console.WriteLine($"    0x{region.Start:X6}-0x{region.End:X6} ({region.Length / 1024,6:N0} KB) checksum at 0x{region.ChecksumOffset:X6} " +
                          $"sum 0x{region.Sum:X8} stored 0x{region.Stored:X8} {(region.Valid ? "OK" : $"would be 0x{region.Expected:X8}")}");
    if (scan.Regions.Count > limit) Console.WriteLine($"    ... {scan.Regions.Count - limit} more");

    if (!fix)
    {
        Console.WriteLine("  note: this reads what the file declares. Add --fix to correct it.");
        return scan.AllValid ? 0 : 1;
    }

    int corrected = TuneForge.Core.Checksums.Edc16Scanner.Fix(image, scan.Regions);
    var after = TuneForge.Core.Checksums.Edc16Scanner.Scan(image.Span);
    Console.WriteLine($"  corrected {corrected} region(s); {(after.AllValid ? "every region now meets the invariant" : $"{after.Regions.Count - after.VerifiedCount} still do not")}");
    if (writeRomPath != null)
    {
        try
        {
            FirmwareFile.Save(writeRomPath, image.Span, 0, FirmwareFormat.Raw);
            Console.WriteLine($"  written to {writeRomPath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{writeRomPath}: {ex.Message}");
            return 1;
        }
    }
    return after.AllValid ? 0 : 1;
}

int Medc17Command(string path, int limit, bool fix, string? writeRomPath)
{
    BinaryImage image;
    try { image = new BinaryImage(FirmwareFile.Load(path).Data); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{path}: {ex.Message}");
        return 1;
    }
    var scan = TuneForge.Core.Checksums.Medc17Scanner.Scan(image.Span);
    Console.WriteLine($"{Path.GetFileName(path)}: {image.Length:N0} bytes");
    Console.WriteLine($"  {scan.Blocks.Count} block(s), {scan.CheckableCount} checkable checksum structure(s), " +
                      $"{scan.VerifiedCount} verified" +
                      (scan.ReservedCount > 0 ? $", {scan.ReservedCount} reserved/unprogrammed skipped" : "") +
                      (scan.AllValid ? " - every checksum this file declares holds" : ""));
    foreach (var block in scan.Blocks)
    {
        Console.WriteLine($"  block 0x{block.Offset:X} {block.BlockName} (size 0x{block.Size:X}, " +
                          (block.Unprogrammed
                              ? $"{block.Structures.Count} structure(s) reserved/unprogrammed - nothing to verify"
                              : $"{block.VerifiedCount}/{block.Structures.Count} verified{(block.Verified ? ", consistent" : "")}") + ")");
        foreach (var s in block.Structures.Take(limit))
            Console.WriteLine($"    0x{s.Offset:X} {s.Range} {s.AlgorithmName,-6} seed 0x{s.Seed:X8} " +
                              $"expected 0x{s.Expected:X8} calculated 0x{s.Calculated:X8} {(s.Verified ? "OK" : "differs")}");
    }
    foreach (var note in scan.Notes) Console.WriteLine($"  ! {note}");

    if (!fix)
    {
        Console.WriteLine("  note: this reads what a file declares; it adopts nothing. Add --fix to correct it.");
        return scan.Blocks.Count > 0 ? 0 : 2;
    }

    var fixResult = TuneForge.Core.Checksums.Medc17Fixer.Fix(image, scan.Blocks);
    Console.WriteLine($"  corrected {fixResult.AddCorrected} additive checksum(s) and {fixResult.CrcCorrected} CRC32 checksum(s); " +
                      (fixResult.AllValid ? "every checksum now holds" : $"{fixResult.StillInvalid} still do not"));
    foreach (var note in fixResult.Notes) Console.WriteLine($"  ! {note}");
    if (writeRomPath != null)
    {
        try
        {
            FirmwareFile.Save(writeRomPath, image.Span, 0, FirmwareFormat.Raw);
            Console.WriteLine($"  written to {writeRomPath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{writeRomPath}: {ex.Message}");
            return 1;
        }
    }
    return fixResult.AllValid ? 0 : 1;
}

int IdentifyCommand(string path)
{
    BinaryImage image;
    try { image = new BinaryImage(FirmwareFile.Load(path).Data); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{path}: {ex.Message}");
        return 1;
    }
    var id = TuneForge.Core.Identification.EcuIdentifier.Identify(image);
    Console.WriteLine($"{Path.GetFileName(path)}: {image.Length:N0} bytes");
    Console.WriteLine($"  ECU        {(id.Summary.Length > 0 ? id.Summary : "(unknown)")}   confidence {id.Confidence}%");
    if (id.PartNumbers.Count > 0) Console.WriteLine($"  part no.   {string.Join(", ", id.PartNumbers)}");
    foreach (var s in id.Software.Take(3)) Console.WriteLine($"  software   {Trunc(s, 60)}");
    foreach (var e in id.Evidence) Console.WriteLine($"  because    {e}");
    if (id.Strings.Count > 0)
    {
        Console.WriteLine("  longest strings:");
        foreach (var s in id.Strings.Take(6)) Console.WriteLine($"    {Trunc(s, 70)}");
    }
    return id.Family.Length > 0 ? 0 : 1;
}

int ScanCommand(string folder, string? dbPath, string? outPath, bool flat, bool all)
{
    TuneForge.Core.Maps.MapDatabase? db = null;
    if (dbPath != null)
    {
        try { db = TuneForge.Core.Maps.MapDatabase.Load(dbPath); }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"{Path.GetFileName(dbPath)}: {ex.Message}");
            return 1;
        }
    }
    List<TuneForge.Core.Identification.ScannedFile> files;
    try
    {
        files = TuneForge.Core.Identification.FolderScan.Run(folder, db,
            new TuneForge.Core.Identification.FolderScan.Options { Recursive = !flat, IncludeDescriptions = all });
    }
    catch (DirectoryNotFoundException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }

    Console.WriteLine($"{Path.GetFullPath(folder)}: {files.Count} file(s)" +
                      (db != null ? $", checked against \"{db.Name}\"" : ""));
    foreach (var f in files)
    {
        string name = Path.GetFileName(f.Path);
        string family = f.Identity.Family.Length > 0 ? f.Identity.Family : "?";
        Console.WriteLine($"  {Trunc(name, 34),-34} {f.Size,10:N0}  {family,-14} " +
                          $"{(f.Identity.PartNumbers.Count > 0 ? Trunc(f.Identity.PartNumbers[0], 14) : "-"),-14} " +
                          $"{(db != null ? $"{f.MapsNamed} maps" : ""),-10} {Trunc(f.Note, 28)}");
    }
    if (outPath != null)
    {
        File.WriteAllText(outPath, TuneForge.Core.Identification.FolderScan.ToCsv(files, folder));
        Console.WriteLine($"written to {outPath}");
    }
    return 0;
}

int ScriptCommand(string romPath, string? scriptPath, string? writeRomPath, bool dryRun, bool continueOnError, bool trace,
    bool forceWrite)
{
    if (scriptPath == null) { Usage(); return 2; }
    BinaryImage image;
    try { image = new BinaryImage(FirmwareFile.Load(romPath).Data); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{romPath}: {ex.Message}");
        return 1;
    }
    var maps = new List<MapDefinition>();
    if (ValueOf("--maps") is { } defs)
    {
        try { maps = LoadDefinitions(defs, image); }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"{Path.GetFileName(defs)}: {ex.Message}");
            return 1;
        }
    }

    // --compare gives `select changed` something to compare against (the comparison version or the original)
    BinaryImage? comparison = null;
    if (ValueOf("--compare") is { } comparePath)
    {
        try { comparison = new BinaryImage(FirmwareFile.Load(comparePath).Data); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{comparePath}: {ex.Message}");
            return 1;
        }
    }
    var ctx = new TuneForge.Core.Scripting.ScriptContext(image, maps) { DryRun = dryRun, Comparison = comparison };
    if (File.Exists(romPath))
    {
        // a script may fix checksums, but only if it knows them: --layout names a .tfchk or ME7Sum .ini
        if (ValueOf("--layout") is { } layoutPath)
        {
            try
            {
                var layout = layoutPath.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
                    ? ChecksumLayout.FromMe7SumIni(layoutPath, image.Span, Path.GetFileNameWithoutExtension(romPath))
                    : ChecksumLayout.Load(layoutPath);
                ctx.Checksums.AddRange(layout.Blocks);
            }
            catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
            {
                Console.Error.WriteLine($"{Path.GetFileName(layoutPath)}: {ex.Message}");
                return 1;
            }
        }
    }

    string script;
    try { script = File.ReadAllText(scriptPath); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{scriptPath}: {ex.Message}");
        return 1;
    }

    var result = TuneForge.Core.Scripting.MapScript.Run(script, ctx, continueOnError);
    Console.WriteLine($"{Path.GetFileName(scriptPath)} on {Path.GetFileName(romPath)}" +
                      $" ({maps.Count} map(s){(dryRun ? ", dry run" : "")})");
    if (trace && result.Trace != null)
    {
        Console.WriteLine("  line  selection  changed  command");
        foreach (var step in result.Trace)
        {
            // the selection column already says how many maps a `select` left, so its note would only repeat it
            string note = step.Note is { Length: > 0 } n && !n.StartsWith("selected ", StringComparison.Ordinal)
                ? $"   ({Trunc(n, 44)})" : "";
            Console.WriteLine($"  {step.Line,4}  {step.Selected,9}  {step.Changed,7}  {step.Command}{note}");
        }
    }
    Console.WriteLine(result.Report());

    // A script that failed did not do what it was told, so its half-finished image must not reach a file. This used to
    // write anyway: `checksums fix` with no layout reported an error and still produced a ROM that looked corrected.
    if (!result.Ok && writeRomPath != null && !dryRun)
    {
        Console.Error.WriteLine($"refusing to write {writeRomPath}: the script reported {result.Errors.Count} error(s), so the " +
                                "image is not what the script asked for" + (forceWrite ? " (--force-write overrides this)" : ""));
        if (!forceWrite) return 1;
    }

    if (writeRomPath != null && !dryRun)
    {
        try
        {
            FirmwareFile.Save(writeRomPath, image.Span, 0, FirmwareFormat.Raw);
            Console.WriteLine($"written to {writeRomPath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"could not write {writeRomPath}: {ex.Message}");
            return 1;
        }
    }
    return result.Ok ? 0 : 1;
}

int MapDbCommand(string actionArg, List<string> rest, string? outPath, string? anchorText, string? againstPath,
    string? name, int limit, string? mapName = null)
{
    string action = actionArg.ToLowerInvariant();
    if (rest.Count < 1 || (action == "learn" && rest.Count < 2)) { Usage(); return 2; }
    if (action == "addrule" && (rest.Count < 2 || mapName == null || outPath == null)) { Usage(); return 2; }
    // bulk works on a folder, so the image is loaded only by the actions that take a file
    BinaryImage? LoadImage()
    {
        try { return new BinaryImage(FirmwareFile.Load(rest[0]).Data); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{rest[0]}: {ex.Message}");
            return null;
        }
    }

    if (action == "learn")
    {
        if (LoadImage() is not { } image) return 1;
        string definitions = rest[1];
        List<MapDefinition> maps;
        try { maps = LoadDefinitions(definitions, image); }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"{Path.GetFileName(definitions)}: {ex.Message}");
            return 1;
        }
        var db = MapDatabase.Learn(maps, image, anchorText ?? "", name ?? Path.GetFileNameWithoutExtension(rest[0]),
            Path.GetFileNameWithoutExtension(rest[0]));
        Console.WriteLine($"{Path.GetFileName(definitions)}: {maps.Count} definitions -> {db.Rules.Count} rules");
        foreach (var n in db.Notes) Console.WriteLine($"  ! {n}");
        Console.WriteLine($"  anchor: {(db.Anchors.Count > 0 ? $"\"{db.Anchors[0].Text}\"" : "(none, shape matching only)")}");

        var check = db.Apply(image);
        Console.WriteLine($"  re-applied to the same rom: {check.PositionMatches} by position, {check.ShapeMatches} by shape, " +
                          $"{db.Rules.Count - check.Matches.Count} unmatched");
        if (outPath != null)
        {
            db.Save(outPath);
            Console.WriteLine($"  written to {outPath}");
        }
        return check.Matches.Count == db.Rules.Count ? 0 : 1;
    }

    if (action == "addrule")
    {
        if (rest.Count < 2 || mapName == null || outPath == null) { Usage(); return 2; }
        if (LoadImage() is not { } image) return 1;
        MapDatabase db;
        try { db = MapDatabase.Load(rest[1]); }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"{Path.GetFileName(rest[1])}: {ex.Message}");
            return 1;
        }
        string? defs = ValueOf("--maps");
        if (defs == null)
        {
            Console.Error.WriteLine("addrule needs --maps <file.kp|.a2l|.dam|.csv>: the rule is learned from a definition");
            return 2;
        }
        List<MapDefinition> maps;
        try { maps = LoadDefinitions(defs, image); }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"{Path.GetFileName(defs)}: {ex.Message}");
            return 1;
        }
        var map = maps.FirstOrDefault(m => m.Name == mapName)
                  ?? maps.FirstOrDefault(m => string.Equals(m.Name, mapName, StringComparison.OrdinalIgnoreCase));
        if (map == null)
        {
            Console.Error.WriteLine($"{Path.GetFileName(rest[0])}: no map called '{mapName}' ({maps.Count} definition(s))");
            return 1;
        }
        var rule = db.AddRule(map, image, ValueOf("--anchor") ?? "");
        if (rule == null)
        {
            Console.Error.WriteLine($"'{map.Name}' does not fit inside the image; nothing was added");
            return 1;
        }
        db.Save(outPath);
        Console.WriteLine($"'{rule.MapName}' {rule.Columns}x{rule.Rows} delta {rule.AddressDelta?.ToString("+#;-#;0") ?? "-"}: " +
                          $"{db.Rules.Count} rule(s) written to {outPath}");
        var check = db.Apply(image);
        Console.WriteLine($"  re-applied to this rom: {check.Matches.Count} of {db.Rules.Count} match" +
                          (check.Matches.Count > 0 ? $" (the new rule at 0x{check.Matches[^1].Map.Address:X})" : ""));
        return check.Matches.Count == db.Rules.Count ? 0 : 1;
    }

    if (action == "bulk")
    {
        if (rest.Count < 2 || outPath == null) { Usage(); return 2; }
        string folderPath = rest[0];
        MapDatabase db;
        try { db = MapDatabase.Load(rest[1]); }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"{Path.GetFileName(rest[1])}: {ex.Message}");
            return 1;
        }
        BulkResult bulk;
        try
        {
            bulk = MapDatabaseBulk.Run(folderPath, db, outPath, new MapDatabaseBulk.Options
            {
                Recursive = !Has("--flat"), WriteMapLists = true, WriteCombined = Has("--combined"),
            });
        }
        catch (DirectoryNotFoundException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        Console.WriteLine($"\"{db.Name}\" ({db.Rules.Count} rules) over {Path.GetFullPath(folderPath)}: " +
                          $"{bulk.Files.Count} file(s), {bulk.Named} recognised, {bulk.Maps} map(s) named");
        foreach (var f in bulk.Files)
            Console.WriteLine($"  {Trunc(Path.GetFileName(f.Path), 36),-36} {f.Total,5} map(s)  {Trunc(f.Note, 40)}");
        foreach (var w in bulk.Warnings.Take(limit)) Console.WriteLine($"  ! {w}");
        Console.WriteLine($"map lists written to {Path.GetFullPath(outPath)}");
        return bulk.Named > 0 ? 0 : 1;
    }

    if (action == "apply")
    {
        if (rest.Count < 2) { Usage(); return 2; }
        if (LoadImage() is not { } image) return 1;
        MapDatabase db;
        try { db = MapDatabase.Load(rest[1]); }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"{Path.GetFileName(rest[1])}: {ex.Message}");
            return 1;
        }
        var result = db.Apply(image);
        Console.WriteLine($"{Path.GetFileName(rest[1])} \"{db.Name}\": {db.Rules.Count} rules -> " +
                          $"{result.PositionMatches} matched by position, {result.ShapeMatches} by shape");
        foreach (var w in result.Warnings.Take(limit)) Console.WriteLine($"  ! {w}");
        if (result.Warnings.Count > limit) Console.WriteLine($"  ... {result.Warnings.Count - limit} more");
        foreach (var m in result.Matches.OrderBy(m => m.Map.Address).Take(limit))
            Console.WriteLine($"  0x{m.Map.Address:X6} {m.Map.Columns,3}x{m.Map.Rows,-3} {m.Map.CellType,-7} " +
                              $"{m.Score,3} {m.Kind,-8} {Trunc(m.Map.Name, 26),-26} {Trunc(m.Map.Folder, 22)}");

        if (againstPath == null) return 0;
        List<MapDefinition> known;
        try { known = LoadDefinitions(againstPath, image); }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
        {
            Console.Error.WriteLine($"{Path.GetFileName(againstPath)}: {ex.Message}");
            return 1;
        }
        var byName = known.GroupBy(k => k.Name).ToDictionary(g => g.Key, g => g.ToList());
        int sameAddress = 0, sameShape = 0, found = 0;
        foreach (var m in result.Matches)
        {
            if (!byName.TryGetValue(m.Map.Name, out var candidates)) continue;
            found++;
            if (candidates.Any(c => c.Address == m.Map.Address)) sameAddress++;
            if (candidates.Any(c => c.Address == m.Map.Address && c.Columns == m.Map.Columns && c.Rows == m.Map.Rows)) sameShape++;
        }
        Console.WriteLine();
        Console.WriteLine($"Against {Path.GetFileName(againstPath)} ({known.Count} definitions):");
        Console.WriteLine($"  {result.Matches.Count(m => byName.ContainsKey(m.Map.Name))} matched maps exist in the reference,");
        Console.WriteLine($"  {sameAddress} at the reference address, {sameShape} with the reference shape");
        return sameAddress == found ? 0 : 1;
    }

    Usage();
    return 2;
}

/// <summary>Definitions from any description file the engine reads, chosen by extension.</summary>
static List<MapDefinition> LoadDefinitions(string path, BinaryImage image) => Path.GetExtension(path).ToLowerInvariant() switch
{
    ".kp" => [.. KpReader.Load(path, new KpReader.Options { ImageLength = image.Length }).Maps],
    ".a2l" => [.. A2lImporter.Load(path, new A2lImporter.Options { ImageLength = image.Length }).Maps],
    ".csv" => [.. WinOlsCsv.Load(path, new WinOlsCsv.Options { ImageLength = image.Length }).Maps],
    ".dam" => [.. DamosReader.Load(path, new DamosReader.Options { ImageLength = image.Length }).Maps],
    var other => throw new FormatException($"cannot read definitions from '{other}' (use .kp, .a2l, .csv or .dam)"),
};

int LayoutCommand(string romPath, string? layoutPath, string? writePath, bool scan, string? writeRomPath)
{
    if (layoutPath == null && !scan) { Usage(); return 2; }
    var fw = FirmwareFile.Load(romPath);
    var image = new BinaryImage(fw.Data);
    ChecksumLayout layout;
    try
    {
        if (scan)
        {
            layout = ChecksumLayout.FromMe7Rom(image.Span, fw.BaseAddress != 0 ? fw.BaseAddress : 0x00800000,
                Path.GetFileNameWithoutExtension(romPath), out var found);
            Console.WriteLine($"scanned {Path.GetFileName(romPath)}: " +
                              $"{found.MultipointBlocks} multipoint descriptors at 0x{found.MultipointTable:X6}, " +
                              $"main ranges {(found.MainStore >= 0 ? $"stored at 0x{found.MainStore:X6}" : "not found")}");
        }
        else if (layoutPath!.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
        {
            layout = ChecksumLayout.FromMe7SumIni(layoutPath, image.Span, Path.GetFileNameWithoutExtension(romPath));
        }
        else layout = ChecksumLayout.Load(layoutPath);
    }
    catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException)
    {
        Console.Error.WriteLine($"{Path.GetFileName(layoutPath ?? romPath)}: {ex.Message}");
        return 1;
    }
    Console.WriteLine($"{layout.Name}  [{layout.Family}]  from {layout.Source}");
    Console.WriteLine($"ROM {Path.GetFileName(romPath)}: {image.Length:N0} bytes; layout is for {layout.ImageSize:N0}; fits: {layout.Fits(image)}");

    foreach (var w in layout.Warnings) Console.WriteLine($"  ! {w}");
    var results = layout.Verify(image);
    foreach (var r in results)
    {
        var b = r.Block;
        Console.WriteLine($"  {(r.IsValid ? "OK  " : "FAIL")} {b.Name,-26} {b.AlgorithmName,-14} store 0x{b.StoreAddress:X6}" +
                          (b.ComplementAddress is { } c ? $"+inv 0x{c:X6}" : "           ") +
                          $" [{string.Join(", ", b.Ranges.Select(x => $"0x{x.Start:X6}-0x{x.End - 1:X6}"))}]" +
                          (r.IsValid ? "" : $"  stored 0x{r.Stored:X} calculated 0x{r.Calculated:X}"));
    }
    int bad = results.Count(r => !r.IsValid);
    bool outputVerified = false;
    if (writeRomPath != null)
    {
        try
        {
            string inputFullPath = Path.GetFullPath(romPath);
            string outputFullPath = Path.GetFullPath(writeRomPath);
            if (string.Equals(inputFullPath, outputFullPath, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Refusing to overwrite the input ROM; choose a different --write-rom path.");

            int fixedBlocks = ChecksumEngine.FixAll(image, layout.Blocks);
            var outputResults = layout.Verify(image);
            int outputBad = outputResults.Count(r => !r.IsValid);
            if (outputBad != 0)
                throw new InvalidOperationException($"The corrected copy still has {outputBad} failing checksum(s); it was not written.");

            // Preserve source format and base address (raw BIN, Intel HEX or Motorola S-record).
            FirmwareFile.Save(outputFullPath, image.Span, fw.BaseAddress, fw.Format);
            outputVerified = true;
            Console.WriteLine($"{fixedBlocks} block(s) corrected; output verifies {outputResults.Count}/{outputResults.Count}: {outputFullPath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Console.Error.WriteLine($"Could not write a verified corrected copy: {ex.Message}");
            return 1;
        }
    }
    if (writePath != null)
    {
        layout.Save(writePath);
        Console.WriteLine($"Written {writePath}");
    }
    Console.WriteLine(bad == 0
        ? $"{results.Count} blocks, all verify against this ROM."
        : outputVerified
            ? $"Input ROM: {bad} of {results.Count} blocks were stale; the corrected output verifies."
            : $"{bad} of {results.Count} blocks do not verify against this ROM.");
    return bad == 0 || outputVerified ? 0 : 1;
}

static double Entropy(byte[] data)
{
    var counts = new int[256];
    foreach (byte b in data) counts[b]++;
    double e = 0, n = data.Length;
    foreach (int c in counts)
        if (c > 0) { double p = c / n; e -= p * Math.Log2(p); }
    return e;
}

static string Trunc(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
