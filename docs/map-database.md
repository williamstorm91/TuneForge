# Map database

WinOLS's map database is what makes it feel like it knows an ECU: rules learned once from a definition set are applied
to unknown ROMs, naming maps and giving them scaling, shape and folder. TuneForge now has the same idea, in a file you can
read, diff and share.

```
Map database: learn from this project…     (Export & import menu)
Map database: apply to this original…      (Export & import menu)

tf-inspect mapdb learn <rom> <defs> --out ecu.mapdb [--anchor TEXT] [--name N]
tf-inspect mapdb apply <rom> ecu.mapdb [--against <defs>] [--limit N]
```

Definitions can come from any description file the engine reads: `.kp` (WinOLS map pack), `.a2l`, `.dam` (DAMOS) or
`.csv` (WinOLS map list).

## What a rule is

One rule per map: the name, folder, unit, cell type and byte order, the linear factor and offset, the shape, the raw
value range, and how to find it again.

```json
{
  "mapName": "KFMIOP",
  "folder": "Einspritzung",
  "cellType": "UInt16", "endianness": "Big",
  "columns": 16, "rows": 16,
  "factor": 0.0234, "offset": 0,
  "minRaw": 122, "maxRaw": 3901,
  "anchors": [ { "text": "41/1/ME7.5/5/4019.XX//X24bi/Dst5i/050302", "relation": "Anywhere" } ],
  "addressDelta": 81743
}
```

`addressDelta` is the map's distance from the **end of the anchor text**, not an absolute address. That is why a database
also fits the same software at another base address, and why an anchor is a software-version gate: no anchor, no match.

## How matching works

1. **By position.** The anchor is searched for in the image; at `anchorEnd + addressDelta` the rule expects data of its
   shape. The value range only has to be plausible, because the position plus a Bosch ID string is already strong
   evidence — a tuned map must still be recognised.
2. **By shape.** If the position does not hold, the rule is matched against the blocks the map finder proposes for that
   image, requiring the exact shape and a raw range close to the learned one. Weaker evidence: shape matches are reported
   with a lower score and the summary says how many there were.

A rule with no anchor applies to any image, so leave `anchors` empty only when you mean it. Two rules cannot claim the
same address — the first wins and the clash is reported.

## Learning

"Learn" writes one rule per map in the project and then **re-applies the database to the same original** before telling
you it worked. If the database cannot re-find what it was learned from, that is reported rather than saved as if correct:
a database that does not reproduce its own source is worthless.

The anchor is picked automatically: the longest **readable** run of printable characters (letters, digits, spaces, dots,
dashes, slashes) that occurs exactly once in the image, preferring one that starts with a digit. That finds
`41/1/ME7.5/5/4019.XX//X24bi/Dst5i/050302` in the reference ROM rather than the longer scrambled string ME7 also stores,
which is printable but is cipher text. Pass `--anchor TEXT` (or type one in the app) to choose it yourself.

Raw bounds are learned with a 10% margin and checked against the learned span with more slack, so an edited map still
matches where a shape match would not.

## Measured behaviour

On the reference data (`8N0906018CB.bin`, 1 MB, with `8N0906018CB.kp` as the definition source):

| | Result |
| --- | --- |
| Rules learned | 4,266 |
| Anchor found automatically | `41/1/ME7.5/5/4019.XX//X24bi/Dst5i/050302` |
| Re-applied to the same ROM | **4,266 by position, 0 by shape, 0 unmatched** |
| Agreement with the pack | 4,266 of 4,266 at the reference address *and* shape |
| Database size | 2.4 MB of JSON |
| A database for this ECU applied to a Siemens MS43 ROM | **0 matches** (the anchor is absent), as it should be |

Learning from the Bosch A2L for the sibling calibration version (`8N0906018BB-0002.A2L`, 5,061 characteristics) produces
5,061 rules that likewise reproduce that file exactly.

**What is not proven:** a database learned on one software version does not find the *other* version's maps by position —
the anchors differ, which is the point of them — and there is no BB ROM in the reference data to measure the shape
fallback across versions properly. Shape matching only considers blocks the map finder proposes, so its recall is bounded
by the finder's (see `docs/` and the finder's measured floors). Treat a shape match as a suggestion, which is what the
report calls it.

## Honest limits

* **Not a map finder.** The database names blocks; it does not search the whole image for tables it has never seen.
* **One software version per position.** Use a separate database per version, or rely on the shape fallback and check.
* **Non-linear scalings** are not stored in a rule (factor/offset are linear); those maps are imported with identity
  scaling and a note in the description, so the numbers are visible but their physical meaning comes from the source file.
* **No rule editor yet.** WinOLS lets a rule be edited field by field with a live preview; here the file is JSON, and
  editing it by hand is supported and checked on load. A rule editor is the natural next step.

## Finding files: identification and folder scan

A database is only useful if you know which file to apply it to. Two commands answer that:

```
tf-inspect identify <file>            # what ECU is this?
tf-inspect scan <folder> [--db ecu.mapdb] [--out scan.csv] [--all]
Miscellaneous › Scan a folder of binaries…
```

Identification reads what the binary says about itself: printable strings, the type token every manufacturer embeds
(`ME7.5`, `EDC17CP46`, `MS43`, `MJD` …) and part numbers in their printed shapes. Nothing is guessed silently: every
claim carries the evidence that produced it, and a file nothing matches is reported as unknown rather than assigned a
family it might not be.

| Reference file | Reported | Confidence |
| --- | --- | --- |
| `8N0906018CB.bin` | Bosch **ME7.5**, part numbers `8N0906018CB`, `0261206795`, software `41/1/ME7.5/5/4019.XX/…` | 95 % |
| `ms43-base.bin` | Siemens/Continental **MS43** | 88 % |
| `gs20-base.bin` | *unknown* — its strings (`G2210_0090C0AD10`) carry no token this tool knows | 0 % |

Two rules keep the part-number list honest, and both were beaten out by measurement rather than guessed:

* **Vendor formats, not shapes.** `8N0906018CB` and `03L906018CG` are a 3-character platform prefix, a *function group*
  (`906`, `907`, `997`, `145`), three digits and a suffix; Bosch numbers are ten digits in the `0260`/`0261`/`0280`/`0281`
  ranges. A shape like "letters with six digits" also matches counters in scrambled text — MS43 offered
  `61330037MS` and `69Y50843006`, which are not part numbers.
* **Readable context only.** Part numbers are only taken from strings that read as text (≥ 90 % identifier characters),
  because scrambled regions produce digit runs that pass any shape test.

Scanning a folder identifies every read and, with `--db`, says how many maps that database names in each file — the
difference between "I have this original" and "I have definitions for this original".

## A whole folder at once

```
tf-inspect mapdb bulk <folder> ecu.mapdb --out <dir> [--combined] [--flat]
Map database: apply to a folder…      (Export & import menu)
```

Every ECU read in the folder is identified, the database is applied, and a WinOLS map list is written for each file the
database recognises — one CSV per file, plus `all-maps.csv` with the file name in the folder column with `--combined`.
Files the database does not know are listed with the reason ("not this database: the anchor is absent") and get no file
at all, because a map list of another ECU's maps is worse than no map list.

On the reference data, a folder holding the ME7 reference ROM and a Siemens MS43 read gives:

```
"8N0906018CB" (4266 rules) over …\bulkin: 2 file(s), 1 recognised, 4266 map(s) named
  cb.bin          4266 map(s)  4266 by position, 0 by shape
  ms43.bin           0 map(s)  not this database: the anchor is absent
```

## The rule editor

```
Map database: rules editor…      (Export & import menu)
```

The list on the left, the selected rule's fields on the right (name, folder, unit, shape, factor, offset, address delta,
raw bounds), and **Preview on this original**: every rule is run against the open file and the list says, per rule,
whether it fired and where — `0x01C08E  Position  score 100`, or `no match - anchor or data wrong for this file`.
Rules that fail are shown failing; they are the ones worth fixing.

The preview calls the same `MapDatabase.ApplyRule` that a full apply and the bulk run use, and a test asserts the two
agree, so the editor cannot drift from the engine. What it does not do yet is edit *anchors* or add conditions beyond the
raw range; a rule's anchor comes from the database, which is set when the database is learned.

## Creating a rule from a selection

The rule *editor* had no way to grow a database one map at a time; it does now.

* **In the app:** *Map database › rules editor › Add rule from map…* lists the open project's maps (name, shape, address)
  and turns the one you pick into a rule. Whatever the map came from — a `.kp`/`.a2l`/`.dam` pack, the map finder, or
  cells drawn in the hex dump and turned into a map with *New map from hex selection* — it already carries the shape, the
  address and the raw values a rule needs, so no extra data is asked for.
* **From the command line:** `tf-inspect mapdb addrule <rom> <db.mapdb> --maps <defs> --map NAME --out <db.mapdb>`, which
  is the same call. It prints the rule's shape and delta, writes the database, and re-applies it to the same ROM so you
  see immediately that it fires at the address it was learned from.

A rule is positioned from the database's own anchor when that anchor occurs in the image, and from a freshly found one
otherwise, so a database grown from a single map can identify the next file of the same software. Adding a map that is
already in the database **replaces** its rule rather than listing it twice; the address delta is recomputed, so
re-learning a map after moving it is the way to fix a rule that fires in the wrong place.

Learning from one map is not the same as `mapdb learn`, which writes one rule per map of a whole definition file. Both go
through the same rule builder, so a rule learned alone and a rule learned in bulk are the same object.
