# DAMOS import

DAMOS is Bosch's calibration data description: what each value, curve and map in the ECU is, where it sits, how it is
converted and which function it belongs to. ASAP2DAM writes it as a text file (`*.dam`), which is what Bosch data packs
and WinOLS DAMOS exports contain, so TuneForge reads it directly.

Verified against a real pack: `8D0907551M-0002.dam` (ME7.1, 1.9 MB, 4475 records) imports as **4469 maps**, 3334 of them
with the function they belong to and 877 with the axis signal named.

## What one file contains

| Section | Meaning | Used for |
|---|---|---|
| `/EPR`, `/SGB`, `/UP`, `/EPK` | project, version, ECU family, part number, software ID | shown to identify the file |
| `/SPZ` + `/SPW`, `/SPX`, `/SPY`, `/FKX`, `/FKY` | one record per value, curve or map with its axes | the maps |
| `/REG` + `/REP` | conversion registers: `internal = (A·phys + B) / (C·phys + D)` | scaling and units |
| `/TAB` + `/WP`, `/VTB` + `/VWP` | value-pair and verbal lookup tables | table conversations and labels |
| `/SRC` | axis dimension signals (`nmot`, `rl`, `tmot` …) | axis names |
| `/FKT` | function catalogue; its first name group is a complete partition of the records | folders |

The sections come in any order — in the real file the `/REG` conversion rules come *after* the 35 000 lines of records
that use them — so the reader collects everything first and resolves afterwards.

## Record types

| Type | Shape | Axis | Layout |
|---|---|---|---|
| 1 | 1×1 value | — | values at the record address |
| 2 | curve | inline, X | count byte, X points, then values |
| 3 | map | inline, X and Y | a count per axis, row axis, column axis, then values |
| 4 | curve | fixed (none stored) | values at the record address, ordinal axis |
| 5 | map | fixed (none stored) | values at the record address, ordinal axes |
| 6 | axis-point series | — | count byte then points; other records refer to it |
| 7 | curve | shared: a type 6 record | values at the record address |
| 8 | map | shared: two type 6 records | values at the record address |
| 13 | value block | — | values at the record address |
| 12 | fixed-width text (part numbers, dates) | — | skipped |

For a map, `/SPX` and `/FKX` describe the **rows**, `/SPY` and `/FKY` the **columns**. Inline counts are 16 bits when
both axes are, otherwise one byte each, and any field of 16 bits or more starts on an even address — so the axis and
value addresses are derived, not guessed. For example `FKKVS` (16×16, one 8-bit and one 16-bit axis) sits at
`0x1C08E`, its row axis at `0x1C05E` and its column axis at `0x1C06E`.

A record with two different addresses uses the second one: 34 records named `*_0_A` / `*_1_A` in the real pack are
variant slots, and the first address is not where the data is.

## What DAMOS does not say

The format is old and carries no statement about:

* **byte order.** Read as big-endian ("HiLo") by default, because Bosch Motronic calibration data of this generation is
  stored that way and the Bosch A2L files for the same ECUs say `MSB_FIRST`. Use `--little` / `Options.ByteOrder` for a
  little-endian ECU; the warning in the result always says which was used.
* **row vs column major** inside a two-dimensional block. Values are read row by row; a record stored the other way
  round shows as a transposed map.
* **floating point cells.** All 8/16/32-bit cells are read as integers, since no float encoding could be confirmed.
* the meaning of the fixed (type 4/5) axes beyond "min…max over N points", so they become an ordinal axis rather than an
  invented ramp.

## Checking an import against a ROM

```
tf-inspect dam 8D0907551M-0002.dam --rom 8D0907551M.bin
```

reports how many maps fit in the image, and — because the byte order is the one thing that cannot be read from the
file — scores both orders by how many cells land inside the limits the file states for them. The order with the higher
score is the right one; the numbers make that decision visible instead of silent.

## Using it in the editor

`Maps › Map import: Bosch DAMOS text (.dam)…` adds the records to the current project as maps with their scaling,
units, limits, axis signals and function folders, so they appear in the browser like hand-made definitions. Records that
already exist (same address and name) and records that do not fit the image are counted and reported, not silently
dropped.

## Where it stops

DAMOS describes calibration data, not the ECU's code or checksums, and its records do not always line up with an
arbitrary dump of the same part number — a different software version moves addresses. Import into a project whose
image is the file the description was made for; `tf-inspect dam --rom` is the quick check for that.
