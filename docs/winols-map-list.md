# WinOLS map list (`.csv`)

WinOLS exports and imports its map list as a semicolon-separated file with one row per map, using the property names it
shows in its own list: `Fieldvalues.Factor`, `AxisX.DataAddr`, `bReciprocal` and so on. That makes it the practical way
to move a whole definition set between WinOLS and TuneForge, or to hand one to another tuner.

Verified against a file WinOLS wrote (the sample in the external reference data): 2 maps read with their type, data
organisation, sign, columns, rows, scaling, folder and axis, and a written file that WinOLS reads back.

## The two addresses

Every row carries the address twice:

| Column | Meaning |
|---|---|
| `Fieldvalues.StartAddr.Cpu` | the address in the ECU (`$801000`) |
| `Fieldvalues.StartAddr` | the offset into the file (`$1000`) |

TuneForge reads and writes the **offset**, because that is what a definition addresses, and fills the CPU column from
the project's base address. The same pair exists for each axis as `AxisX.DataAddr.Cpu` and `AxisX.DataAddr`.

## Columns that carry meaning

| Column | Read as |
|---|---|
| `Name`, `IdName`, `FolderName` | description, short name, folder |
| `Type` | `eEinzel` value, `eEindim` curve, `eZweidim` map, `eZweidimInv` map stored transposed |
| `DataOrg` | `eByte`, `eHiLo`/`eLoHi`, `eDWordHiLo`/`eDWordLoHi`, `eFloatHiLo`/`eFloatLoHi` |
| `bSigned` | signed cells (WinOLS keeps the sign in a flag, not in the data organisation) |
| `bReciprocal` | physical = factor / raw, written as a formula with its exact inverse |
| `Columns`, `Rows` | the shape |
| `Fieldvalues.Unit`, `.Factor`, `.Offset` | the conversion |
| `ValueRangeMin`, `ValueRangeMax` | the editing limits WinOLS states, in physical units |
| `AxisX.*`, `AxisY.*` | axis name, unit, conversion, address, data organisation |
| `AxisX.DataSrc` | `eDataSrcNone` → index axis, `eRom`/`eRam` → image axis, free-editable and add/subtract axes are reported |

Columns that only describe how WinOLS draws a map (`ViewMode`, `RWin`, `Radix`, `bDelta`, `bPercent`, `Marker`,
`Precision`, `SkipBytes`) are read without changing the numbers, and written back with neutral values; `bDelta` and
`bPercent` are noted in the description so nothing is lost silently.

An unknown data organisation or a row without a readable address is reported with its line number and skipped; a file
that is not a map list at all is refused by name.

## Writing

`Maps › Export all maps as a WinOLS map list (.csv)…` writes every definition in the project with the exact 64-column
header WinOLS uses, so the file opens there. A written file reads back to the same definitions: the round trip is
covered by tests, including a description that contains the separator (it is quoted and unquoted again).

## Command line

```
tf-inspect csv map-list.csv
```

reports how many definitions the file holds, their kinds and the first rows with address, shape, cell type, unit,
scaling and folder — a quick way to check an export before handing it over.
