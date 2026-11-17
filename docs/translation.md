# Translating map texts

Bosch's DAMOS and A2L files are German: a map called `KFZWMNKH` is described as *"Kennfeld Zündwinkel Warmlauf"* and its
unit is *"Grad KW"*. A tuner who does not read German spends the first hour translating by hand, and the translation
never survives the next file.

```
Edit › Translate map texts with a glossary…
tf-inspect translate <defs> [--glossary file.csv] [--out translated.csv] [--write-glossary builtin.csv]
```

## What the glossary does

* **Whole words only.** `Kennfeld` becomes `Map`, but `Kennfeldgrenze` is left alone — replacing inside a word would
  corrupt every German compound, which is most of them. A compound gets translated when it has its own entry.
* **Longest entry first**, so `Leerlaufdrehzahl` is *Idle speed* and not *Idle* + *Speed*.
* **Text keeps its own order.** Words are translated where they stand, so *"Schalter Einspritzung"* becomes *"Switch
  Injection"* rather than inventing English word order. A glossary can promise vocabulary, not grammar.
* **Names, descriptions, folders and units are separate switches** in the API; the dialog translates all four. Units map
  to symbols: `Grad KW` → `°CA`, `Grad C` → `°C`, `Upm` and `U/min` → `rpm`.
* The whole run is **one undo step**.

## The file

CSV, one entry per line, `from;to`, `#` for comments — a spreadsheet is the right editor for it:

```csv
# my glossary
Einspritzung;Injection
Kennfeld;Map
Leerlaufdrehzahl;Idle speed
Grad KW;°CA
```

`--write-glossary builtin.csv` writes the 54 built-in Bosch entries as a starting point. The built-in list is deliberately
short and literal: it is vocabulary for the parts of a calibration, not a claim to translate every comment in a Bosch
file.

## Measured

On the reference DAMOS pack (`8D0907551M-0002.dam`, 4,469 definitions) the built-in glossary translates **2,022
definitions** — the rest either have no German term it knows, or their German sits past the point where DAMOS truncates
the description with `…`. That truncation is why the count is not higher, and it is a property of the file, not of the
glossary.
