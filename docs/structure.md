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

**Checksums have to be corrected afterwards.** They cover byte ranges, and those ranges have moved: after an insert the
ME7 layout fails verification, which the test asserts rather than assumes. Run *Correct checksums now* on the new version.
