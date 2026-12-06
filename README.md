# TuneForge (working name)

Desktop ECU calibration editor for professional tuning shops and file services. C# / .NET 10, WPF.

## Build and run

```bash
dotnet build
dotnet test
dotnet run --project src/TuneForge.App
```

You can pass a `.bin` or `.tfp` path as the first argument, or drop a file on the window.

## Layout

| Project | Contents |
|---|---|
| `src/TuneForge.Core` | Engine, no UI: binary access, map definitions and scaling, projects and versions (`.tfp`), diff, checksum engine, XDF and A2L import |
| `src/TuneForge.App` | WPF app: hex view, map table editor, 2D/3D chart, compare, checksum manager |
| `tests/TuneForge.Core.Tests` | xUnit tests (138), including checksum reference vectors and the WinOLS test-map layout |

## Project format (`.tfp`)
A zip archive with `project.json` (metadata, maps, checksum blocks, versions with SHA-256) and `versions/{id}.bin`, one raw image per version. It's open and documented, and saves are atomic (written to a temp file, then swapped in). Loading checks each version's hash.

## What works (v0.1)
- New project from a raw dump. The original stays read-only, and edits go into versions you can create, rename, delete or import from another `.bin`.
- Hex editor with map regions, selection, highlighting of changed bytes, Go to address (Ctrl+G), and K to define a map at the cursor.
- Map definitions: 8/16/32-bit signed/unsigned and float32, HiLo/LoHi, row- or column-major, factor/offset, min/max, X/Y axes from the image, fixed values or index.
- Map table: heat colours, changed-cell markers, rectangular selection, type to set values, +/− raw steps, =/+/%/× operations, copy/paste (Excel text and WinOLS map text).
- 2D curve chart and rotatable 3D surface, with the original shown as a ghost.
- Compare against any version: changed maps (cells, max delta) and changed bytes outside any map.
- Checksums: configurable blocks (Sum8/16/32, XOR32, CRC-16 CCITT, CRC-32; ranges, store address, byte order, complement, init value). Verify, correct, and correct automatically on save and export. Beyond that, the layouts real ECUs use are read out of the files themselves: Bosch ME7 (64 multipoint blocks plus the two-range main checksum), MED17/EDC17 (block tables, corrected by solving each block's CRC32 adjust dword) and EDC16U1/U31/U34 (a per-region constant, corrected by one subtraction). See [docs/checksum-layouts.md](docs/checksum-layouts.md).
- Import of TunerPro XDF (tables, constants, categories, linked and fixed axes) and A2L (CHARACTERISTIC VALUE/CURVE/MAP/VAL_BLK, COM/STD/FIX axes, LINEAR/RAT_FUNC, groups, address rebasing).

## Added in v0.2
- **Undo/redo** (Ctrl+Z / Ctrl+Y) per version. A map operation, paste, reset or checksum correction counts as one step, and the menu shows what will be undone. Changes to map definitions are not undoable yet.
- **Ori/mod tuning library** in a folder (it can be a shared network drive): add original → tuned pairs with vehicle, ECU, SW/HW and options. Find matches for the open original (identical = 100 %, otherwise 256-byte block similarity, labelled Exact/Close/Related), then apply a tune as a new version. The patch engine uses the same rules as Tuning-Portal: same size, every changed region ±16 bytes identical, at most 20 % changed. Checksums are corrected afterwards when they're defined.
- **Automatic map finder** (Maps › Find potential maps): finds inline `[count][count][X axis][Y axis][data]` maps and `[count][axis][data]` curves in 8-bit and both 16-bit byte orders, using rising axes and a size-independent smoothness test. Random data gives no hits (tested across seeds).
- **New UI:**
  - toolbar with icons;
  - sidebar with Maps (grouped by folder, with a changed-cells column), Versions (with change counts and comments) and Library tabs;
  - each map opens in its own closable tab with a table / table + 3D / 3D switch;
  - a changes panel that labels checksum bytes;
  - find in binary (hex, text, 16/32-bit values; Ctrl+F, F3);
  - command palette (Ctrl+P) for all maps and commands;
  - a start page with recent projects;
  - a checksum status indicator in the toolbar;
  - settings stored in `%APPDATA%\TuneForge`.

## Added in v0.3
- **WinOLS-style interface:**
  - menus Project / Edit / View / Selection / Find / Miscellaneous / Window / ?;
  - a second toolbar row with data display settings (8/16/32-bit, HiLo/LoHi, Hex/Dec, signed, row width, zoom) and map view/difference/selection buttons;
  - a status bar like WinOLS (`Cursor: addr => value (comparison) -> Δ (Δ%)`, selection, width, map), plus licence status.
- **Hexdump:** 8/16/32-bit elements, both byte orders, hex or decimal, signed. Edit by nibble (8-bit hex) or by typing a value and pressing Enter. Ctrl+wheel zoom; Ctrl+Home/End.
- **Binary 2D graph** (Hexdump › 2D / Text + 2D): the whole file plotted as values, with the comparison in red and map regions shaded. Autoscale (A), Ctrl+wheel zoom, drag to select (synced with the hexdump), K to make a map from the selection, double-click to jump.
- **Map windows:** Text / 2D (a line per row) / 3D / Text+2D / Text+3D view strip (F6–F10). Show values, difference, difference % or comparison values.
- **Selection tools:** set / add / percent / multiply, interpolate (bilinear; Ctrl+I), smooth (3×3; Ctrl+M), fill with cursor value, copy from comparison (Ctrl+R). Each is one undo step.
- Map CSV export/import; previous/next map; next change (F5); Window menu listing open maps; close project.
- **Bookmarks** with notes (Ctrl+B, F4 / Shift+F4, Bookmarks tab, orange flags in the hexdump), saved in the project.
- **Change report:** HTML for customers, or text copied to the clipboard. Lists changed maps with cells and before/after ranges, unmapped bytes and checksum status.
- PNG export of a map window.
- **Autosave:** a recovery copy every 3 minutes, offered on the next start after a crash.
- **Licensing:**
  - signed ECDSA P-256 licence keys (`TF1-…`), optionally bound to a machine ID, with or without an expiry date;
  - Standard and Pro editions (Pro adds the library and map finder);
  - a 14-day full trial, after which the app is a read-only viewer;
  - licence window (Miscellaneous › Licence…) to paste a key or load a `.tflic` file;
  - vendor tool `tools/TuneForge.LicenseTool` (`keygen`, `issue`, `verify`).
- **Installer:** `build-installer.ps1` runs the tests, publishes a self-contained x64 build and builds `artifacts/installer/TuneForge-Setup.msi` with WiX 5. It installs to Program Files with Start menu and desktop shortcuts, a `.tfp` file association and "Open with" for `.bin`/`.ori`/`.mod`, and supports upgrades. It uses a placeholder EULA (`installer/License.rtf`).

### Issuing licences (vendor)
```bash
dotnet run --project tools/TuneForge.LicenseTool -- issue --key ../licensing-keys/private.pem --name "Shop Ltd" --email shop@example.com --edition Pro --days 365 --machine XXXX-XXXX-XXXX-XXXX --out shop.tflic
```
`licensing-keys/private.pem` is the signing key: keep it secret and back it up. Losing it means you can't issue keys that existing installs accept, and leaking it lets anyone make keys.

## Added in v0.4
- **Checksum auto-detection** (Checksums window › Auto-detect, or Miscellaneous › Checksums: auto-detect). It finds checksums in the unmodified original and keeps only candidates whose stored value equals the calculated one, so it can miss a checksum but never invents one. It knows two layouts:
  - Bosch-style tables of `start, end, checksum, ~checksum` records, with ECU addresses rebased into the file, using 16-bit word sums, byte sums, 32-bit sums or CRC-32;
  - values in the last or first 2/4 bytes of every power-of-two region, using CRC-32, CRC-16, 8/16/32-bit sums and their ones/twos complements, in both byte orders.

  It takes about 1.5 s on a 4 MB file and found nothing on random data (tested across seeds).
- **Checksum engine:** 32-bit-accumulator sums (`Sum8Wide`, `Sum16Wide`), checksum + inverse pairs (`ComplementAddress`), and a configurable stored size. The CRC-16 is now table-driven.
- **Checksum presets:** save a working setup under a name; Apply preset shows how many of each preset's blocks are correct on the current original. Stored in `%APPDATA%\TuneForge\checksum-presets.json`.
- **Patch engine:** checksum locations that are verified on the target's own original no longer block a library patch. They're recalculated afterwards instead. Without this, any whole-file checksum made every cross-car patch fail.
- **Batch processing** (Miscellaneous › Batch processing…, Pro edition) for many files or a whole folder:
  - identify (size, SHA-256, best library match, detected checksums, potential maps);
  - apply the best library tune with checksum correction (preset or auto-detect per original), optionally limited to entries with given options such as `Stage 1`;
  - correct the checksums of modified files with a preset.

  It shows progress, can be cancelled, keeps going past failures, and saves a CSV log. Double-click a result to show the file in Explorer.

## Added in v0.5
- **Undo for map definitions.** New map, edit properties, duplicate, delete, import (XDF/A2L) and Find maps are undoable. Ctrl+Z / Ctrl+Y undo whichever happened last, a definition change or a binary edit (the two histories share one sequence). Undo restores definitions in place, so open map tabs stay open, and a deleted map comes back as the same map.
- **Non-linear scaling.** Besides factor/offset, a scaling can be a rational function or a lookup table (interpolated or stepped). It's stored in `.tfp`, shown in the map header, and kept when you edit other properties. The +/− keys step whole raw values, so they work with any scaling.
- **A2L across ECU families, not just ME7.** Checked against real definition sets for ME7.5, EDC16U34 and EDC17CP46:
  Bosch groups characteristics with `FUNCTION` blocks, which this now reads (EDC17CP46: 26,079 characteristics in 772
  folders), 32-bit TriCore addresses rebase without overflow, and a 64-bit value type skips only its own characteristic
  instead of aborting the file.
- **A2L import:**
  - `RAT_FUNC` of any form (for example 1/x), `TAB_INTP` / `TAB_NOINTP` through `COMPU_TAB`, and `TAB_VERB` shown as raw numbers;
  - axis point counts stored in the binary (`NO_AXIS_PTS_X/Y`) are read from the original, so maps get their real size and the values behind a short axis land at the right address;
  - `STATIC_RECORD_LAYOUT` (space reserved for the maximum size);
  - maps stored `COLUMN_DIR` (column-major) are turned so that the fast-varying axis is horizontal, which is how the
    DAMOS and map-pack readers already present the same table. Bosch's ME7 A2Ls mark all their maps column-major and
    list the row axis first, so without this a table imported from the A2L showed up transposed against the same table
    imported from a map pack: on the reference data that was 165 of 197 shape differences, and it is now 0 of 3,981
    shared maps (3,949 agree). `AxisOrder.YFirst` covers files that list the row axis first without the flag.
- **Map finder without count fields.** Two new passes:
  - *data only*: blocks that are smooth in two dimensions with a jump at every row end. Rising values of the right length just in front are used as the axes. Smooth 1-D data (ramps, long curves) is not taken for a map, and 8-bit tables are not misread as 16-bit;
  - *axes without counts*: `[axis][axis][values]`.

  The test dump's 16×16 map is now found with both axes. Random data still gives no hits, and a 4 MB file takes about 1.5 s. The inline finder no longer takes the start of an evenly rising run for count fields.
- **Dark theme** (View › Theme: Light, Dark or Follow Windows), switchable while the app runs. Dark mode uses WPF's Fluent dark styles for standard controls; the hexdump, map table, heat colours, charts and status colours have their own dark palette. Light mode looks as before.

## Added in v0.6
- **Formulas.** A scaling can be any formula in X, e.g. `X*0.75-40`, `sqrt(X)*2` or `2^(X/16)` (operators + − * / ^, functions sqrt, exp, ln, log10, abs, trig, pow, min, max, round, hex constants). Type one in Map properties › Formula; raw values are found by solving the formula, so editing works too. Non-linear TunerPro equations and A2L `FORM` conversions (with `FORMULA_INV` when given) now import as formulas instead of raw values.
- **Text labels.** A2L `COMPU_VTAB` texts (e.g. 0 = off, 1 = on) are shown in the map table in place of the number.
- **Compare with another map** (Edit menu or Ctrl+P): show a map against another map of the same size in the same version, e.g. bank 1 against bank 2. Difference, difference % and comparison values all refer to it, and Ctrl+R copies cells from it. *Compare with the comparison version* switches back.
- **Map copies.**
  - *Find copies of this map* searches the original for byte-identical copies (redundant maps) and adds definitions for the ones you choose. Axes move with a copy when the same axis bytes sit at the same distance.
  - *Write this map to its copies* writes your edit into every copy as one undo step.
- **Map finder, square maps:** X and Y are now chosen from the data. Along a row the values follow the X axis spacing, so an unevenly spaced axis gives it away. With two evenly spaced axes, the axis stored right in front of the data is X, which matches the WinOLS test dump.
- **Fixes:** the narrow toolbar dropdowns are readable in dark mode; theme switching is in the command palette.

## Added in v0.7
- **Checksum modules (plugins).** A checksum block can use a named module (Algorithm: Module), managed in Miscellaneous › Checksum modules…:
  - a built-in CRC catalogue: CRC-8 (incl. SAE-J1850, AUTOSAR), CRC-16 (ARC, MODBUS, CCITT-FALSE, XMODEM, KERMIT, X-25, BUYPASS), CRC-32 (incl. BZIP2, MPEG-2, POSIX, JAMCRC, CRC-32C), XOR8/16 and a one's complement Sum16. Every CRC is tested against its published check value;
  - definition files (`*.json`) describing any CRC (width, polynomial, init, reflection, final XOR) or sum. The *New CRC module* dialog shows the check value as you type;
  - plugin DLLs implementing `IChecksumModule` for algorithms that need code; the list is grouped by declared ECU family. Family labels are metadata, not proof of compatibility. An EDC17 plugin is not claimed until a real EDC17 ROM verifies it. See [docs/checksum-modules.md](docs/checksum-modules.md).
- **More built-in checksums:** Adler-32, Fletcher-16 and Fletcher-32.
- **Intel HEX and Motorola S-record.** They open like raw dumps (recognised by content, so raw dumps saved as `.hex` still open raw); gaps are filled with FF. The base address is kept in the project, shown as the ECU address in the status bar, and used to rebase A2L imports. Export offers bin, Intel HEX or S-record, defaulting to the original's format. Import as new version reads them too.
- **Alientech `.slave` files** open too (Open, drag and drop, or Import as new version). The image inside the zip becomes the original. The job details from `slave.xml` go into the project notes: ECU, model, the declared address range and whether the declared SHA-256 matches the image. A slave file only carries the part of the flash the job sent out, so the image can be shorter than the declared range. To pack an edited image back into a slave file, use `python tools/slave_file.py encode <folder> --out new.slave --template original.slave`; it updates the hash the tool checks.
- **Edit axis values:** double-click an X or Y axis header in the map table to change that axis point in the binary (one undo step; it warns if the axis stops rising).
- **Hexdump byte tools** (Selection menu): copy bytes as hex (Ctrl+C), paste hex bytes at the cursor (Ctrl+V), fill the selection with a byte pattern, and take the selection from the comparison version.
- **Selection statistics:** the status bar shows min, max and average of the selected elements. Its tooltip adds Sum8, Sum16 and CRC-32 of the selected bytes, which helps when hunting checksums.
- **Find maps outside their range:** Edit › Find maps outside their range… reports every map holding values past the minimum and maximum its own definition declares, and selects those maps in the list. A checksum cannot catch this - the bytes are intact, the value is not. `tf-inspect limits <rom> <defs>` does the same headless and exits 1 when one is outside, so a build or a script can gate on it.

## Added in v0.8
- **WinOLS map pack import (`.kp`).** Maps › Map import: WinOLS map pack (.kp)… reads the pack format WinOLS 2.24 writes
  (header 292): names, descriptions, scaling, units, limits, both axes and the folder tree. Checked against a real 215 KB
  pack for a 1 MB ME7.5 ROM: 4,572 records import as 4,266 maps in 340 Bosch function folders, each record consuming
  exactly its bytes. See [docs/kp.md](docs/kp.md).
- **DAMOS import.** Maps › Map import: Bosch DAMOS text (`.dam`, as ASAP2DAM writes it). Records become maps with their
  scaling, units, limits, axis signals and the function (folder) they belong to; conversions follow the `/REP` coefficients
  (linear or reciprocal), `/TAB` value tables and `/VTB` labels, and both inline and shared axis-point layouts are derived
  from the format's own rules. Checked against a real ME7.1 pack: 4475 records → 4469 maps, 3334 with their function and
  877 with the axis signal named. See [docs/damos.md](docs/damos.md).
- **Checksum layouts.** Checksums › Import layout… loads a portable `.tfchk` layout or an ME7Sum `.ini`; the ranges of an
  ini are read from the original and every block is verified against it before it is offered, so a layout for another
  software version is reported instead of silently writing wrong values. Save layout… writes these blocks back out for the
  next file of the same ECU. See [docs/checksum-layouts.md](docs/checksum-layouts.md).
- **WinOLS map list (`.csv`) read and write.** Maps › Map import: WinOLS map list (.csv)… reads the file WinOLS exports,
  one row per map with its scaling, units, limits, shape, folder and both axes; Maps › Export all maps as a WinOLS map
  list writes the same 64 columns WinOLS uses, so the file opens there. Checked against a file WinOLS wrote, and the
  round trip is covered by tests. See [docs/winols-map-list.md](docs/winols-map-list.md).
- **Auto-detect reads a ME7 ROM's tables before guessing.** "Auto-detect…" first reads the multipoint descriptors and the
  main range table the ROM carries; when they explain the whole file that is the answer and the generic passes are not
  run at all. When they do not, the dialog says so — "N of M blocks do not reproduce this file, so its data has been
  edited" — instead of the old "no checksums found", because that case is repairable with *Read from ROM…* + *Correct all*.
- **Checksums arrive with the file.** Opening a project that defines no checksums reads them out of the ROM and adopts
  them only if they reproduce that ROM exactly — so a stock ME7 file needs no setup, and an already-edited file, whose
  checksums are stale, is left alone rather than trusted. Export then corrects them the usual way.
- **Checksum layouts read out of the ROM itself (ME7.x).** Checksums › Read from ROM… (or `tf-inspect layout <rom> --scan`)
  finds the multipoint descriptor table and the main checksum's two ranges by their structure, so no per-ECU `.ini` is
  needed — and it works on an already-edited ROM, whose checksums are out of date by definition. On the reference 1 MB
  8N0 906 018 CB it finds 64 blocks at 0x1FBFE plus the main pair at 0x0FFFE0, reports the 7 stale ones, and repairs them
  so that all 65 verify, changing nothing but those 7 checksum fields. See [docs/checksum-layouts.md](docs/checksum-layouts.md).
- **`tf-inspect`** (the verification CLI in `tools/`) gained `dam`, `layout`, `kp` and `csv`: both check a description against a ROM,
  and `dam` scores big- and little-endian reading by how many values land inside the limits the file states.

- **Rename maps across all projects.** A naming convention that changed, applied to every `.tfp` in a folder, with a
  wildcard that keeps what it matched (`KF*` → `KF_*` turns KFMIOP into KF_MIOP): dry run first, `.bak` beside each file.
- **Compare two files from the command line.** `tf-inspect diff <a.bin> <b.bin> [--maps defs]` reports each run of changed
  bytes and the maps it falls inside, plus the maps whose contents moved and by how much — 24,548 bytes over 190 runs
  between the reference ROM and a stage-1 copy, 24,499 of them inside known maps and the rest in checksum fields.
- **A script over every project in a folder.** `tf-inspect projects script <folder> <file.tfs>` runs the same script
  language on each project's latest version with its own maps and checksums; dry run by default, `.bak` per file.
- **Saved selections.** Selection › Save this selection keeps the selected cells under a name, with the project, and
  Load a saved selection restores it on the map it was made on.
- **Update the map list from a corrected definition file.** Export & import › Update map list from a definition file
  corrects the open project's definitions from a `.kp`/`.a2l`/`.dam`/`.csv`/`.json`, matched **by name** — the address is
  what changed, so it cannot also be the key. It reports what moved, what was added, and which project maps the file does
  not mention (left alone, never deleted), as one undo step.
- **Map list as JSON.** Alongside the WinOLS CSV list, definitions export as typed JSON that reads back what it writes — so
  a set of definitions can live in a repository and be diffed.
- **MEDC17/EDC17 reporter.** `tf-inspect medc17 <rom>` reads the checksum tables a MEDC17 image declares — block signature,
  32-byte structures, CRC32/ADD32/ADD16 — and reports which ones verify. It adopts and writes nothing, because there is no
  MEDC17 read in the reference data to confirm the documentation against; the day there is, this says so instead of
  guessing. See [docs/medc17.md](docs/medc17.md).
- **Vehicle index (Models.txt).** A CSV of `make;model;engine;ecu;partnumbers;notes` turns a part number or an ECU type into
  a car. Matching is literal — a printed number with spaces, or the ECU type when it names exactly one vehicle — because a
  wrong vehicle on a customer's file is worse than an empty field.
- **Send a version as mail.** Export & import › Send this version as mail writes one zip (binary, WinOLS map list, project
  properties, change report) and opens the mail program with the text that goes with it, plus the folder it is in.
- **Print the map list.** A print-ready page of every definition — address, shape, cell type, unit, scaling, limits, axes,
  and a changed column when a version is chosen — opened in the browser for `Ctrl+P` or "save as PDF". The page is a file,
  so what is printed is testable.
- **Drop folder (AutoImport).** Miscellaneous › Drop folder: what arrived in a folder since last time, identified, with
  one-double-click to open a read as its project or add it as a version. It checks again every minute while open, and the
  state file lives in the folder so a scheduled `tf-inspect autoimport --commit` and the window agree on what is handled.
- **Apply properties to all projects.** Miscellaneous › Apply properties to all projects writes a properties file into
  every `.tfp` in a folder: a dry run lists what would change, and each rewritten project gets a `.bak` beside it, because
  a bulk edit over a project folder needs an undo that survives closing the program.
- **Search maps across projects.** Miscellaneous › Search maps across projects finds a definition (name, folder,
  description or unit) in every `.tfp` project under a folder, and opens the project on a double-click. A damaged project
  is reported and skipped, so one bad file cannot hide three hundred good ones.
- **Mass export.** Export & import › Export all versions writes every version in one run, in the source's own format,
  with checksums corrected, plus a CSV and HTML index naming what changed in each file — the hand-over a customer gets.
  A version whose checksums cannot be corrected is still written and says so in the index, because a file that lies about
  its state is worse than one that admits it.
- **Customer book.** Miscellaneous › Customers: names, contact details, vehicle and notes, with search; "Use for this
  project" sets the project's customer. Stored as a small JSON file beside the settings, and a project keeps only the
  customer's name, so it stays readable if the book is missing.
- **Translate map texts.** Edit › Translate map texts applies a CSV glossary to names, descriptions, folders and units —
  the built-in one covers Bosch's German vocabulary and its written units (`Grad KW` → `°CA`, `Upm` → `rpm`). Whole words
  only and longest phrase first, so German compounds are not corrupted; one undo step. On the reference DAMOS pack it
  translates 2,022 of 4,469 definitions. See [docs/translation.md](docs/translation.md).
- **Insert or delete bytes.** Edit › Insert / delete bytes (as new version): every definition after the change moves with
  the data, ones inside removed bytes are dropped, and ones the change cuts through are moved but marked. It makes a new
  version, so the old file survives, and it says that definitions are project-wide. On the reference ROM a 16-byte insert
  moves the calibration area and 100+ definitions read the identical bytes at their new addresses — and the checksums then
  fail, which the docs and the dialog both say. See [docs/structure.md](docs/structure.md).
- **2D, 3D and the axes.** The chart follows the table: values or differences, curves, one line per row, or a shaded
  rotatable surface with a colour legend, real axis ticks and the selection outlined on it. Wheel zooms, drag
  rotates/pans, double-click resets, and the colour range can be taken from the selection for changes too small to see on
  the map's own scale. *Edit › Edit axis values…* edits the numbers along the edges — straighten, reverse, copy, or keep
  them in the definition when the binary has no axis table. See [docs/views.md](docs/views.md).
- **Remove a row or column.** Edit › Remove a row / column from this map (as new version): the cells of that row or
  column leave the file, the map is one row or column smaller, and every definition after them moves — a run per column
  when the map is stored down its columns, so the shape stays right in both layouts. The map's own axis loses its value
  too, unless another map reads the same axis. On the reference ROM, 100+ definitions read the identical bytes at their
  new addresses after a trim. `tf-inspect trim <rom> <defs> --map NAME --row N --out new.bin` does the same from the
  command line and can write the corrected map list. See [docs/structure.md](docs/structure.md).
- **Import a folder of reads.** Project › Export & import › Import a folder of reads makes a project out of every ECU
  read in a folder, one per file, each identified from its own bytes and named after the file. It plans first and writes
  only after you agree to the counts, and a read whose exact bytes a project already holds is reported rather than
  imported twice. `tf-inspect projects import <folder> [--out dir] [--maps defs] [--commit]` does it from the command
  line, and `--maps` gives every new project the same definitions. See [docs/import-directory.md](docs/import-directory.md).
- **Project properties as a file.** Export & import › Export project properties writes the vehicle, ECU numbers, customer
  and notes as a small JSON file; importing shows exactly what it would change and leaves fields the file does not mention
  alone. A workshop that does twenty of one engine fills it in once.
- **A2L export.** Export all maps as an A2L (ASAM MCD-2 MC): one record layout per cell type, `LINEAR` conversions, shared
  `AXIS_PTS` for axes stored in the binary, and `FIX_AXIS_PAR_LIST` for fixed axes. Verified by round trip — 4,266
  definitions from the reference pack all read back at the same address. Non-linear scalings are written raw rather than
  as an invented conversion. See [docs/a2l-export.md](docs/a2l-export.md).
- **XDF export as well as import.** Export all maps as TunerPro XDF. Linear scalings become a MATH equation, folders
  become categories, inline axes carry their addresses; a non-linear scaling is written raw rather than as an invented
  formula. Verified by round trip — the reference pack's 4,266 definitions all read back at the same address. See
  [docs/xdf.md](docs/xdf.md).
- **Daily editing:** F3 repeats the last change (set, add, percent, multiply) on the new selection, and a "only maps
  that differ" tick above the map list narrows it to what a tune actually touched.
- **A map database over a whole folder.** Learn definitions once from a `.kp`/`.a2l`/`.dam`/map list, then
  `mapdb bulk <folder> ecu.mapdb --out <dir>` writes a WinOLS map list for every file the database recognises and lists
  the files it does not (never a map list full of another ECU's names). 4,266 maps named in the reference ROM, 0 in a
  Siemens MS43 read.
- **Identify a read, or a whole folder of them.** `tf-inspect identify <file>` reports manufacturer, family, part numbers
  and software strings from what the binary says about itself; `scan <folder>` does it for every ECU read in a folder and,
  with a map database, says how many maps it already knows for each (`--out scan.csv` for a spreadsheet).
  Miscellaneous › Scan a folder of binaries… does the same in the app. On the reference data: `8N0906018CB.bin` →
  Bosch ME7.5 with `8N0906018CB` and `0261206795`, `ms43-base.bin` → Siemens MS43, and an unknown read is reported unknown.
- **Scripts (`.tfs`).** A line-based batch language over maps: select by name, folder, unit, kind, shape or address, then
  `set`/`add`/`mul`/`clamp`/`interpolate`/`smooth`, `checksums verify|fix`, `export maps|rom`. Runs as one undo step in the
  app (Miscellaneous › Run script, which always shows a dry-run report before applying) and as
  `tf-inspect script … --dry-run`. Variables, `if`/`else` and `foreach folder as F`
  make it a batch language: one loop over 4,266 Bosch maps, folder by folder, with per-folder reporting, runs 813 commands
  and reports 17,606 cells before a byte is written. `select changed` acts on the maps that differ from the comparison
  version instead of on a name pattern. On the reference ROM one script changed 17,606
  cells over 308 maps, corrected 7 checksum blocks, and the output re-verified 65 of 65. See [docs/scripts.md](docs/scripts.md).
- **Map database (rules).** Learn one rule per map from any description file the engine reads (`.kp`, `.a2l`, `.dam`,
  WinOLS map list), with each position recorded relative to a software-version string found in the ROM, then apply the
  database to unknowns: Export & import › Map database. On the reference data that is 4,266 rules, all 4,266 re-found at
  the pack's address and shape, and none of them fired on a Siemens MS43 image. See [docs/map-database.md](docs/map-database.md).

## Verifying a change

```
powershell -ExecutionPolicy Bypass -File verify.ps1     # Windows
./verify.sh                                            # Linux, macOS, CI
```

One command, five checks: the build must have no warnings, the .NET suite must pass, both PHP suites must pass, and the
**staged tree** — exactly what git would commit, copied elsewhere — must build and test clean. That last step is why the
script exists: a file that was never added, or a stale build output, cannot make a local green run lie. `TUNEFORGE_TESTDATA`
is picked up automatically when the reference data is installed, so the tests that read real ROMs and description files
actually run instead of skipping.

Flags: `-SkipPhp` / `--skip-php` when PHP is not installed, `-SkipStage` / `--skip-stage` for a quick loop.

## Licensing

The desktop app verifies signed licence keys offline (ECDSA P-256, `TF1-…`). Two ways to issue them:

* **Offline**, with the vendor tool: `tools/TuneForge.LicenseTool` (`keygen`, `issue`, `verify`) — see
  [docs/licensing/offline.md](docs/licensing/offline.md).
* **A licensing portal** in `licensing/`: plain PHP that runs on Plesk/Ubuntu, with a web installer, an admin portal
  (licences, seats, revocation, customers, audit) and an activation API the app calls. Deployment:
  [docs/licensing/deployment.md](docs/licensing/deployment.md); the API is documented with curl in
  [docs/licensing/api.md](docs/licensing/api.md).

The public key is compiled into the app and is the only key it trusts; there is no run-time override, so having the
source and the key generator does not let anyone issue licences that official builds accept. Rotating the key means a
new release.

## Where this stands against WinOLS 5

[docs/winols5-features.md](docs/winols5-features.md) lists **every feature in the WinOLS 5.94 manual's table of contents** —
293 entries, one row each, with a decision about this repository: 143 done, 39 done with a narrower scope, 33 partial, 41
out of scope and 37 missing. [docs/winols5-parity.md](docs/winols5-parity.md) is the shorter argument about the gaps and
the order they are worth building in. The
biggest gap is the WinOLS map database - rules learned from existing definitions and applied to unknown ROMs - and it is
the next major feature. Hardware programmers (BDM/BSL/EPROM/simulator), online checksum lookup and project obfuscation
are deliberately out of scope.

## Roadmap (not built yet)
1. Built-in presets for specific ECU families, made and verified from real customer originals (the detector plus "Save as preset" is the workflow for building them)
2. Code signing certificate for the exe and MSI (stops SmartScreen warnings), online activation and licence revocation
4. Map finder: measured against a WinOLS pack for the same ROM (`tf-inspect maps <rom> --kp <pack>`) it now puts **70%**
   of its hits on a real map and finds **15.3%** of the known maps at their address with the right shape (63% and 10.3%
   before the curvature pass and the cell-array rewrite; a 1 MB scan takes 0.57 s instead of 7.0 s). Of the 295
   two-dimensional maps in that pack it finds 90 at the right address but only 56 with the right shape: the values block
   is located, and then the row and column lengths are guessed wrong, because a ME7 table's axes are shared axis-point
   series stored elsewhere (DAMOS types 7/8) instead of a count in front of the values. Raising that shape figure is the
   next pass. `MapFinderQualityTests` holds the figures as floors, and `Ms43GroundTruthTests` checks a Siemens MS43 curve
   that a real tune edited.
5. A2L: more record-layout variants (`ALTERNATE_*`, `SRC_ADDR_*`); editing text-labelled values from a list
6. Dockable/floating panels, multi-map compare

## Licence

Source-available under the [PolyForm Noncommercial License 1.0.0](LICENSE.md). Free for personal and other
non-commercial use; tuning shops, file services and other businesses need a commercial licence. Contributions are welcome
under the [contributor agreement](CLA.md); see [CONTRIBUTING.md](CONTRIBUTING.md).
