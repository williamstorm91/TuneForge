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
| `select changed` | the maps whose cells differ from the comparison image (the app passes the comparison version, or the original; `tf-inspect script --compare <rom>` passes one) |
| `clear` | select nothing |
| … `and` | add to the current selection instead of replacing it (`select name KF1 and`) |
| `filter name KF*` | **narrow** the current selection, the way to say "these folders, but only these maps" |
| `clear` | select nothing |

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

### Acting on what a tune touched

```
select changed
echo $count map(s) differ from the comparison
add percent 2
```

`select changed` is the script form of the "only maps that differ" tick in the editor. On the reference data, comparing a
stage-1 copy with the original selects **265 maps** - the answer to "what did this file actually change", which is what a
review or a second pass usually starts from. It needs a comparison image: the app supplies one, and `tf-inspect` takes
`--compare <rom>`.

## Variables, conditions and loops

```
let gain = 3
foreach folder as F
  select folder "$F"
  filter name KF*
  if count > 0
    add percent $gain
    echo $F: $count map(s) +$gain%
  endif
endforeach
checksums fix
```

| Construct | Meaning |
| --- | --- |
| `let name = value` | a variable; `$name` is substituted in any later line (`let` also accepts `let name value`) |
| `$count` | always the size of the current selection |
| `if count > 10` … `else` … `endif` | comparisons `> >= < <= = !=`, plus `empty`, `any`, `exists NAME`, `folder NAME` |
| `foreach folder as F` … `endforeach` | iterate over `folder`, `name [pattern]`, `unit`, `kind` or `maps [pattern]` |

Blocks nest up to 8 deep, the whole run is capped at 100,000 steps, and blocks are parsed before anything executes: a
missing `endif` is a parse error, not a half-finished edit. **Quote anything that contains spaces** — a Bosch folder name
is a sentence, so `select folder "$F"` is the normal form.

`select` replaces the selection and `filter` narrows it. Inside a loop this distinction is what makes a job expressible:
select the folder, then filter to the maps you mean.

## Rules of the language

* `#` or `//` starts a comment; blank lines are ignored.
* Double quotes group an argument containing spaces: `select name "KF MIOP"`.
* Numbers are decimal or `0x` hex; a trailing `%` is accepted and means percent.
* An unknown command, a missing selection or a bad argument stops the script with the line number. `--continue` keeps going
  and reports every error.
* Nothing is written during `--dry-run`; the counts it reports are computed from the real values.
* A script only sees the maps you give it: with `--maps` it is the definition file, in the app it is the project.

## A script over every project in a folder

```
tf-inspect projects script <folder> <file.tfs> [--commit] [--no-backup] [--only TEXT]
```

The same script language, applied to each project's **latest version** with that project's own maps and checksums - a
script names maps, and names only mean something inside the project they came from. Nothing is written without
`--commit`, each rewritten project gets a `.bak`, and the report says per project whether the script ran, what it changed,
or why it failed (a `select` that matches nothing and then edits is an error, per project).

## What it is not

Not a programming language: there are no functions, no lists, no string handling beyond substitution, and no debugger.
A job that needs those needs a program — the engine is a library (`TuneForge.Core.Maps`, `TuneForge.Core.Checksums`) and
a .NET script or a small console project can drive it directly, which is what `tf-inspect` does. A rule-based `where`
filter, a `foreach map` body that can name the map it is on, and a step-by-step trace are the obvious next additions.

## Watching a script run

```
tf-inspect script <rom> <file.tfs> --maps <defs> --dry-run --trace
```

`--trace` prints one line per executed command - its number in the file, how many maps were selected afterwards, how many
cells it changed and the line as it ran, with variables substituted:

```
  line  selection  changed  command
     1          0        0  let gain = 5
     2          2        0  select folder Injection
     3          2       32  add percent 10
     5          2        0  select folder "Injection"
```

A wrong selection is the usual scripting mistake, and this is the record that shows which line made it: a `select` that
matched nothing is visible before the `add` that followed it, and a loop body shows one line per iteration. The same
trace is in `ScriptResult.Trace` for callers, so a report or a dialog can show it without re-running anything.

## A failed script writes nothing

```
tf-inspect script <rom> <file.tfs> --maps <defs> --layout cb.tfchk --write-rom out.bin
```

If any command reports an error, `--write-rom` is **refused** and the exit code is 1, because the image in memory is not what
the script asked for. The case that made this necessary: `checksums fix` with no layout exits with "no checksums are
defined", and the tool used to write the ROM anyway - a file that looked tuned and corrected, with seven stale checksums in
it. `--force-write` overrides the refusal for the rare case where a partial result is what is wanted, and says so in the
output. Nothing is written in `--dry-run` either way.
