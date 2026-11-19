# Inserting and deleting bytes

Some jobs are not an edit of a value but a change to the file's size: making room for a second table, removing a
block that is no longer used, padding a read to the size the flashing tool expects. WinOLS calls these "Insert/Delete
window" and "Change project size".

```
tf-inspect structure <rom> --insert 0xOFF:0xLEN [--fill 0xFF] --out new.bin
tf-inspect structure <rom> --delete 0xOFF:0xLEN --out new.bin
Edit › Insert / delete bytes (as new version)…
```

## What it does to the definitions

Every address after the change moves with the data, and each definition is classified before anything is written:

| Definition | After the change |
| --- | --- |
| entirely before the change | unchanged |
| entirely after it | moved by the inserted or removed length |
| inside the removed bytes | dropped |
| the change cuts through it | moved, and its description is marked so it is checked |

The dialog shows those four counts before you commit, and the command line reports the size change. A test on the
reference ROM inserts 16 bytes before the calibration area, then checks that more than a hundred moved definitions read
**exactly the same bytes** at their new addresses.

## Why it makes a new version

A structural edit is the one change that cannot be undone byte by byte, so it produces a **new version** instead of
rewriting the current one: the file you had is still there. The definitions themselves belong to the project, not to a
version, so the shift moves them for every version — the confirmation says so, because an older version will no longer
line up with the definitions after this.

## Removing a row or a column

Taking one row or column out of a map is the same kind of change: the cells go, the file gets smaller, and every address
after them moves. WinOLS has it in the Edit menu; here it is:

```
tf-inspect trim <rom> <defs> --map NAME (--row N | --column N) --out new.bin [--write-defs out.csv]
Edit › Remove a row from this map… (as new version)
Edit › Remove a column from this map… (as new version)
```

The map keeps its layout: one row is one contiguous run in a row-major map and one run per column in a column-major one,
and a column is one run per row (or one contiguous run, in a map stored down its columns). So the removed bytes are a
*list*, and the definition is reshaped to match rather than left describing cells that are no longer there.

* **The axis.** The removed column's value leaves the map's own X axis (or the removed row's value its Y axis) - as an
  image cell when the axis is stored in the file, as a fixed value otherwise. If another map reads the same image axis
  the cell is **left alone** and the dialog says so, because dropping it would silently break the other map.
* **Every other definition.** The same four outcomes as an insert or delete: before the change unchanged, after it moved,
  inside removed bytes dropped, cut through moved and marked. The dialog shows the counts before anything is written.
* **Checksums.** Still wrong afterwards, for the same reason: their ranges moved.

A test trims a table out of the reference ME7 ROM and checks that over a hundred definitions read exactly the same bytes
at their new addresses, in both directions of the shift, and that the trimmed definition is exactly one row shorter.

**Checksums have to be corrected afterwards.** They cover byte ranges, and those ranges have moved: after an insert the
ME7 layout fails verification, which the test asserts rather than assumes. Run *Correct checksums now* on the new version.
