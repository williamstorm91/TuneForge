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
| `tests/TuneForge.Core.Tests` | xUnit tests (36), including checksum reference vectors and the WinOLS test-map layout |

## Project format (`.tfp`)
A zip archive with `project.json` (metadata, maps, checksum blocks, versions with SHA-256) and `versions/{id}.bin`, one raw image per version. It's open and documented, and saves are atomic (written to a temp file, then swapped in). Loading checks each version's hash.

## What works (v0.1)
- New project from a raw dump. The original stays read-only, and edits go into versions you can create, rename, delete or import from another `.bin`.
- Hex editor with map regions, selection, highlighting of changed bytes, Go to address (Ctrl+G), and K to define a map at the cursor.
- Map definitions: 8/16/32-bit signed/unsigned and float32, HiLo/LoHi, row- or column-major, factor/offset, min/max, X/Y axes from the image, fixed values or index.
- Map table: heat colours, changed-cell markers, rectangular selection, type to set values, +/− raw steps, =/+/%/× operations, copy/paste (Excel text and WinOLS map text).
- 2D curve chart and rotatable 3D surface, with the original shown as a ghost.
- Compare against any version: changed maps (cells, max delta) and changed bytes outside any map.
- Checksums: configurable blocks (Sum8/16/32, XOR32, CRC-16 CCITT, CRC-32; ranges, store address, byte order, complement, init value). Verify, correct, and correct automatically on save and export.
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

## Roadmap (not built yet)
1. Built-in presets for specific ECU families, made and verified from real customer originals (the detector plus "Save as preset" is the workflow for building them)
2. Code signing certificate for the exe and MSI (stops SmartScreen warnings), online activation and licence revocation
4. Undo for map-definition edits. Map finder: layouts without count fields, and auto-detecting scaling
5. A2L: non-linear COMPU_TAB, NO_AXIS_PTS read from the image, more record-layout variants
6. Dark theme, dockable/floating panels, multi-map compare
