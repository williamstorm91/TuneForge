# Checksum layouts

A **layout** is the list of checksums that belong to one ECU and software version: which bytes each covers, where its
value is stored, and how it is computed. TuneForge can import one, verify it against an original, apply it, and save it
for the next file of the same ECU.

## Why a layout instead of automatic detection

Detection works when an ECU stores its checksums in a recognisable pattern. Real ECUs often do not:

* Bosch ME7.x keeps the covered ranges as **per-ROM constants** that its own checksum routine reads. Two ROMs from the
  same family can have different ranges, and scanning for them finds nothing (verified: a real 1 MB ME7.5 dump yields
  no detectable block, even though its `value/~value` checksum pair is present and valid).
* The ranges may also live in a table the tool has to be told about — which is exactly why ME7Sum ships a
  configuration file per firmware and WinOLS ships a checksum plugin per ECU.

A layout supplies that knowledge once. Everything is still **verified against the original** before it is used, so a
wrong layout fails loudly instead of writing a wrong value into the file.

## File format (`.tfchk`)

JSON, one file per ECU/software version:

```json
{
  "format": "tuneforge-checksum-layout",
  "version": 1,
  "name": "Bosch ME7.5 8D0907551M",
  "family": "Bosch ME7.x",
  "source": "ME7Sum 8D0907551M.ini",
  "baseAddress": 8388608,
  "imageSize": 1048576,
  "warnings": [],
  "blocks": [
    {
      "name": "Main checksum",
      "algorithm": "Sum16Wide",
      "ranges": [ { "start": 0, "end": 129970 }, { "start": 131072, "end": 258050 } ],
      "storeAddress": 1048544,
      "endianness": "Little",
      "complementAddress": 1048548,
      "storeSize": 4
    }
  ]
}
```

* `baseAddress` — the address the image's first byte has (ME7 flash is at `0x800000`; raw dumps use 0).
* `imageSize` — the size this layout was made for. `0` means any; a mismatch is reported by the UI and by
  `tf-inspect layout`.
* `blocks` — the same `ChecksumBlock` objects a project stores, so layouts move between projects, machines and files
  without translation. `complementAddress` is where the bitwise inverse of the value lives, if the ECU keeps one.
* `algorithm` — any built-in (`Sum16Wide`, `Crc32`, …) or `Module` with a `module` name for a plugin.

## Importing an ME7Sum configuration (`.ini`)

ME7Sum's per-ROM `.ini` names **where** the ROM keeps its descriptors; the ranges themselves are read from the ROM:

| ini key | meaning |
|---|---|
| `rom_firmware_start` | base address, e.g. `0x800000` |
| `rom_checksum_offset` | offset of the 16-byte table holding the two main ranges |
| `rom_checksum_final` | offset of the main `value/~value` pair |
| `rom_checksum_block_start` | offset of the multipoint descriptors (16 bytes each, terminated by `0xFFFFFFFF`) |
| `rom_checksum_block_len` | descriptor size, default `0x10` |
| `rom_crc1_start` / `rom_crc1_end` / `rom_crc1` | first CRC-32 range (inclusive) and where its value is stored, same for 2 and 3 |

TuneForge reads them with ME7's own semantics, taken from `me7sum.c`:

* a block checksum is the sum of **16-bit little-endian words** from `start/2` to `end/2` **inclusive** in a 32-bit
  accumulator (`Sum16Wide`, little-endian) — so an even end address pulls in one extra byte;
* the result is stored as-is, with its bitwise inverse in the next 4 bytes (`complementAddress`);
* each CRC is standard CRC-32 (zlib polynomial, init/final `0xFFFFFFFF`) over `[start, end]` inclusive, stored as a
  little-endian `u32`.

If the ini does not belong to the ROM, that is reported rather than hidden: entries outside the file become warnings,
and blocks whose values do not reproduce the ROM fail verification.

## Checking a layout against an original

```
tf-inspect layout 8N0906018CB.bin 8D0907551M.ini
```

Exit code 0 means every block reproduced the file. Otherwise each failing block is printed with the stored and the
calculated value. `--write out.tfchk` saves the layout in the portable format while checking it.

## Reading the layout out of the ROM itself (Bosch ME7.x)

```
tf-inspect layout 8N0906018CB.bin --scan
```

No `.ini` is needed: a ME7 ROM carries its own checksum tables and this finds them by structure rather than by value,
so it also works on a file whose map data has been edited and whose checksums are therefore out of date.

* **Multipoint table** — the longest run of 16-byte descriptors `start, end, value, ~value` at a fixed stride with both
  addresses inside the image and the pair complementary, ended by `0xFFFFFFFF`. Each one becomes a block: the sum of
  little-endian 16-bit words over `[start, end]` inclusive, stored as the pair in the descriptor.
* **Main checksum** — the one 16-byte window of two ranges whose first starts at the firmware base and whose second ends
  at the last byte of the image. ME7 leaves the calibration window between them out of the sum. The pair is then the
  only complementary `value/~value` pair inside the ranges it covers.

One detail that is easy to get wrong: ME7 adds **every** word of a range, including the stored pair itself. That is not
circular, because a value and its complement add up to `0xFFFFFFFF` whatever the value is. The generic engine cuts a
block's own stored bytes out of its range, so these blocks set `IncludeStoredBytes` and the `.tfchk` keeps that flag.

The same property is why the checksums of a ME7 table can be repaired in one pass even though one block covers the
table that holds all the others' values: rewriting a pair cannot move a sum, since every pair contributes the same
`0xFFFFFFFF`. "Correct all" still repeats until nothing changes, because a checksum kept without a complement copy -
a CRC, say - does move the block that covers it.

On the reference ROM (a modified 1 MB `8N0 906 018 CB`) the scan finds 64 multipoint descriptors at `0x1FBFE` and the
main ranges `0x800000-0x80FBFF` + `0x820000-0x8FFFFF` stored at `0x0FFFE0`, with 58 of 65 blocks correct: the four
calibration blocks and two edited blocks are stale, as is the main checksum — and its difference from the stored value is
**exactly** the sum of the differences of the two stale blocks inside its ranges, which is what proves the ranges are
right. Repairing them makes every one of the 65 verify and changes nothing but the seven checksum fields.

In the app this is **Checksums › Read from ROM…**, which offers the discovered blocks like an imported layout.
**Auto-detect…** tries the same scan first: if the tables explain the whole file they are used and the generic passes are
skipped, and if they do not, the dialog reports how many blocks no longer reproduce the file rather than claiming that no
checksums were found. Opening a project with no checksums defined does the same silently, and adopts them only when they
verify — a stock file then needs no setup at all.

## Making a layout

1. **From the ROM** — `--scan`, or *Read from ROM…* in the app: no per-ECU data needed, checked against the file.
2. **From an ME7Sum ini** — the fastest path for Bosch ME7.x; then save as `.tfchk`.
3. **From a project** — once the checksums of an ECU are known (established with another tool, or by working them out),
   save the project's blocks as a layout and reuse them for every file of that software version.
4. **By hand** — write the JSON. Ranges are half-open (`end` is exclusive), which is how the rest of TuneForge treats
   ranges; the ME7 importer converts ME7's word-inclusive ends for you.

A layout is only as good as the original it was verified against. Keep the `.tfchk` next to the definition pack for the
same ECU so future files of that version are a single click.

## Family readers

Checksums that an ECU family computes in code rather than declaring in tables - Bosch EDC16, EDC15P, MED17/EDC17 and
Magneti Marelli IAW/MJD - are read by family readers that plug into `ChecksumAuto` through `IChecksumReader`
(`src/TuneForge.Core/Checksums/ChecksumReaders.cs`). They ship in the TuneForge Pro add-on of official builds, which the
app and `tf-inspect` load from their own folder. Without it, the generic detector, presets and the ME7 layout above are
what checks a file. `tf-inspect coverage <folder> [--ext all]` measures whatever readers the build has over a folder.
