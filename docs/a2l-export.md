# A2L export

A2L (ASAM MCD-2 MC / ASAP2) is the description format every calibration tool reads, so exporting it makes a definition
set usable outside TuneForge — for someone with a different editor, a measurement tool, or a script of their own.

```
Export & import › Export all maps as A2L (ASAM MCD-2 MC)…
tf-inspect a2lexport <defs> --out file.a2l [--rom rom.bin]
```

Definitions can come from a WinOLS map pack, a DAMOS file, a map list or the project itself.

## What is written

| A2L element | From |
| --- | --- |
| `PROJECT` / `MODULE` / `MOD_COMMON` | the project name and module; `BYTE_ORDER MSB_FIRST` as the default |
| `MOD_PAR` `ECU` / `EPK` | the project's ECU name and a note that TuneForge wrote the file |
| `RECORD_LAYOUT` | one per cell type × byte order × data organisation, `FNC_VALUES` with `ROW_DIR`/`COLUMN_DIR` |
| `COMPU_METHOD` | `IDENTICAL`, or `LINEAR` with `COEFFS_LINEAR factor offset` |
| `AXIS_PTS` | an axis stored in the binary, named after the axis, so a round trip keeps `nmot` rather than a generated id |
| `CHARACTERISTIC` | `VALUE`, `CURVE` or `MAP`, with address, layout, conversion, limits and `AXIS_DESCR` per axis |
| `AXIS_DESCR` `COM_AXIS` / `STD_AXIS` / `FIX_AXIS` | image axis (via `AXIS_PTS_REF`), index axis, or `FIX_AXIS_PAR_LIST` block |
| `BYTE_ORDER MSB_LAST` | on a characteristic whose definition is little-endian |

## The honest limits

* **Non-linear scalings are written raw.** A table or rational conversion would need a `COMPU_METHOD` that expresses it
  exactly; writing `IDENTICAL` and saying so is better than a formula that silently shows wrong physical values. (The
  importer *reads* `RAT_FUNC` and `TAB_*` on the way in, so a file from Bosch round-trips its own conversions; this
  limitation is about the writer.)
* **No `IF_DATA`, `MEASUREMENT`, `FUNCTION` or `GROUP` blocks.** This is a definition set for calibrating, not a full
  project for a measurement system.
* **Verified by round trip, not by a third-party tool.** A test writes an A2L and reads it back with the importer,
  comparing address, shape, cell type, byte order, scaling, unit and description for every definition; the reference
  pack's **4,266 definitions all come back at the same address**. That proves the writer emits what a reader of the format
  needs. It does not prove every A2L tool accepts it, and that is not claimed.
* **Field order is not free.** Real A2Ls carry an input quantity at the fourth field of `AXIS_PTS` and a second conversion
  field at the sixth, which is why the layout is the *fourth* argument and the conversion the *sixth*. Emitting the
  shorter form put the conversion where the layout belongs and every axis came back as an index — found by the round trip,
  which is why it exists.
