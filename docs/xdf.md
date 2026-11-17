# TunerPro XDF import and export

TuneForge reads and writes TunerPro definition files (`.xdf`). Reading lets a TunerPro user bring their work here;
writing lets a TuneForge user hand definitions to somebody who does not have this tool.

```
Import:  Export & import › Map import: TunerPro XDF…
Export:  Export & import › Export all maps as TunerPro XDF…
CLI:     tf-inspect xdf <defs> --out file.xdf [--rom rom.bin]
```

## What is written

| XDF element | From |
| --- | --- |
| `XDFTABLE` / `XDFCONSTANT` | every map; a 1×1 definition becomes a constant |
| `EMBEDDEDDATA@mmedaddress`, `mmedelementsizebits`, `mmedrowcount`, `mmedcolcount` | address, cell type, shape |
| `mmedtypeflags` bits | signed (0x01), little endian (0x02), column major (0x04), float (0x10000) |
| `MATH@equation` | `X`, `X*f`, `X+f`, `X*f+f2` for a linear scaling |
| `XDFAXIS` x and y | inline axis addresses when they are stored in the image, otherwise `LABEL` values |
| `CATEGORY` / `CATEGORYMEM` | folders |

## The honest limits

* **A non-linear scaling is written as raw (`X`).** A table or rational conversion would need a MATH expression that
  expresses it exactly, and inventing one would make the receiving tool show wrong physical values silently. Raw numbers
  are obvious; a wrong formula is not.
* **TunerPro's own features are not written**: patching, `IF` conditions, embedded notes and the rest. The export is a
  definition set, not a TunerPro project.
* **Verified by round trip, not by TunerPro.** A test writes an XDF and reads it back with the importer, comparing
  address, shape, cell type and scaling for every definition, and the reference data's 4,266 definitions all come back at
  the same address. That proves the writer emits what a reader of the format needs; it does not prove every TunerPro
  version accepts it, and it is not claimed to.
