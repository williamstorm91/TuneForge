# Scripts

A script applies a batch of edits to a version's maps. WinOLS offers Lua for this; TuneForge uses a line-based language
instead, because the jobs tuners script are selections and arithmetic, and a line-based script can be read, reviewed and
diffed by somebody who does not program.

```
Miscellaneous › Run script (.tfs)…

tf-inspect script <rom> <file.tfs> [--maps <defs>] [--layout <tfchk|ini>] [--write-rom out.bin] [--dry-run] [--continue]
```

The whole run in the app is **one undo step**, and every command writes a line to the report, so a script that does the
wrong thing can be undone and read.

## A complete example

```
# stage 1 on a Bosch ME7: +5 % on the KF* tables, clamp to their limits, then fix the checksums
select name KF*
add percent 5
clamp
checksums fix
```

```
tf-inspect script 8N0906018CB.bin stage1.tfs --maps 8N0906018CB.kp --layout cb.tfchk --dry-run
    selected 308 map(s)
    add percent 5 on 308 map(s)
    clamp to limits on 308 map(s)
    checksums: fix skipped (dry run)
    4 command(s) ran, 17606 cell(s) would change.
```

Drop `--dry-run` and add `--write-rom out.bin`: 17,606 cells change, 7 checksum blocks are corrected, and
`tf-inspect layout out.bin --scan` reports 65 of 65 blocks correct.

## Commands

### Selecting

| Command | Meaning |
| --- | --- |
| `select all` | every map in the project |
| `select name KF*` | by name, `*` and `?` wildcards, case-insensitive |
| `select folder Injection*` | by folder |
| `select unit %` | by unit |
| `select kind curve\|map\|value` | by shape kind |
| `select shape 16x16` | exact shape; `16x*` and `*x8` are allowed too |
| `select address 0x1C08E` | the map at an offset |
| `clear` | select nothing |
| … `and` | add to the current selection instead of replacing it (`select name KF1 and`) |

### Editing

| Command | Meaning |
| --- | --- |
| `set phys 12.5` | every selected cell to a physical value |
| `set raw 20` | … to a raw value, bypassing the scaling |
| `set percent 50` | scale each cell to 50 % of its own value |
| `add phys 0.5` / `add raw 4` | add |
| `add percent 5` | add 5 % of each cell's own value |
| `mul 1.05` | multiply |
| `clamp` | apply the map's own minimum and maximum |
| `interpolate` | interpolate across the map from its edges |
| `smooth` | 3×3 mean of each cell and its neighbours |

`phys` values are written through `MapAccessor.Set`, which rounds to the raw grid and honours the map's limits; `raw`
values are written directly. Writing a value that is already there does not count as a change and does not touch the
image, so a script that changes nothing leaves an untouched file.

### Checksums and output

| Command | Meaning |
| --- | --- |
| `checksums verify` | report which blocks are wrong, with stored and calculated values |
| `checksums fix` | correct every block (needs `--layout` on the command line, or checksums defined in the project) |
| `export maps out.csv` | write the selection (or every map) as a WinOLS map list |
| `export rom out.bin` | write the image |
| `log some text` | put a line in the report |

## Rules of the language

* `#` or `//` starts a comment; blank lines are ignored.
* Numbers are decimal or `0x` hex; a trailing `%` is accepted and means percent.
* An unknown command, a missing selection or a bad argument stops the script with the line number. `--continue` keeps going
  and reports every error.
* Nothing is written during `--dry-run`; the counts it reports are computed from the real values.
* A script only sees the maps you give it: with `--maps` it is the definition file, in the app it is the project.

## What it is not

No loops, no variables, no conditions. If a job needs those, it needs a program: the engine is a library
(`TuneForge.Core.Maps`, `TuneForge.Core.Checksums`) and a .NET script or a small console project can drive it directly,
which is what `tf-inspect` does. A rule-based `where` filter and repeatable blocks are the obvious next additions if
scripted jobs grow.
