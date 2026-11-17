# WinOLS map packs (`.kp`)

A `.kp` file is WinOLS's own map definition pack: the map list with names, descriptions, scaling, units, limits, view
settings, both axes and the folder tree, stored next to a ROM. TuneForge reads the series WinOLS 2.24 writes, which is
what most packs in circulation are.

Verified against a real 215 KB pack for a 1 MB ME7.5 ROM (`8N0906018CB.kp`, header 292): **4,572 records import as 4,266
maps** in 340 Bosch function folders, every record consuming exactly the bytes it should.

## What is in the file

| Part | Meaning |
|---|---|
| signature, header id, length | `"WinOLS File"`, a decimal header id (292 = the 2xx/3xx series), the file length |
| fixed header to 0x60 | constants WinOLS carries over from its project settings; not needed for maps |
| file name, version | e.g. `8N0906018CB.kp`, `OLS 5.0 (Windows)` — the version string is a product name, not a format id |
| header body | four string slots and terminators, nothing that describes a map |
| project name/version, build | the project the pack was saved from |
| **map block** | a zlib archive with one entry, `intern`, holding the records |
| maps tag, folders | folder ids and names; 1 and 0 are "Hexdump" and "My maps" |
| trailing | mostly uninitialised memory, ignored |

The map block starts with a version byte and a count, then one record per map.

## One map

Fields in file order (all little-endian): marker, link id, comment, the record's description, type (`2` single, `3` curve,
`4` map, `5` map stored transposed), display flags, **data organisation** (`1` 8-bit, `2`/`3` 16-bit big/little-endian,
`4`/`5` 32-bit, `6`/`7` float), width, radix, folder id, **short id**, the value range for 8/16/32-bit, the
reciprocal/signed/difference/percent flags, columns, rows, precision, the value block (description, units, factor,
offset), the data address and its end, the image size, a second address, **two axis records**, the view state and a
three-byte terminator. An axis record carries its own value block, data source (ordinal, EEPROM, EEPROM add/subtract,
free editable, EEPROM backwards), address, data organisation, the backwards flag, and — for free-editable axes — the
points themselves.

Two details are easy to get wrong and both are covered by tests:

* the id-state field is part of this record layout even though it looks like it belongs to the older one; skipping it
  shifts every field after it, which produces plausible-looking garbage,
* the image size lives in the map records, not in the header (the header holds the length of the *pack*).

## What is imported

* **Addresses** are file offsets, so a pack for a 1 MB ROM expects a 1 MB dump opened at offset 0; a pack made for a
  different file size is reported instead of silently landing in the wrong place.
* **Data organisation** gives the cell type and byte order (16-bit data in these packs is mostly LoHi, unlike DAMOS).
* **Value block** becomes the scaling: `factor`/`offset`, or `factor / raw` when the reciprocal flag is set.
* **Axes**: an image axis keeps its address and element type, a free-editable axis keeps its points, an ordinal axis
  becomes an index.
* **Folder** becomes the folder of the definition, so the Bosch function tree (e.g. `ARKME: 5.20 Ansteuerung
  Kraftstoffpumpe`) shows up in the browser.
* Records that repeat a map already listed are kept once: WinOLS lists a series that several functions share under each
  of them, and the real pack has 306 such repeats.
* The unit 0xDD is read as a degree sign, because that is what WinOLS writes for `°KW`/`°C` (it also spells some of them
  `Grad KW`); no code page maps 0xDD to a degree, so this is the pack's own convention.

## Not read

The 5xx and 8xx series (WinOLS 5 and 8) store several fields differently (a different map and axis walk, other
trailers) and are refused with their header id rather than half-read. Hybrid packs (a 2xx header with a zero length)
use the older record layout and are refused for the same reason. A pack stores no checksums and no ECU identity beyond
its file name.

## Checking a pack against a ROM

```
tf-inspect kp 8N0906018CB.kp --rom 8N0906018CB.bin
```

reports the header, project, folders, how many maps fit in the image and how many of those hold varying data. The same
pack is also the best oracle for the map finder, because its addresses are the ones the ROM really has:

```
tf-inspect maps 8N0906018CB.bin --kp 8N0906018CB.kp
```

## Using it in the editor

`Maps › Map import: WinOLS map pack (.kp)…` adds the maps to the current project with their scaling, units, limits,
axes and folders.
