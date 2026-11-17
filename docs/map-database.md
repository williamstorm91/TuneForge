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
