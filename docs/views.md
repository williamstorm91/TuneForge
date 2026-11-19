# Views and axes

Two halves of the same job: seeing a table, and knowing what its edges mean.

## Views

Each map opens with a strip at the bottom: **Text**, **2D**, **3D**, **Text + 2D**, **Text + 3D**. The same view can also
be picked from *View › Map view* (F6–F10). The **Show** box in the header decides whether the table, the chart and the
difference are drawn from the values, the difference to the comparison version, the difference in percent, or the
comparison's values; the chart follows it — including the percent view, which plots `(new − old) / |old| × 100` and
carries the `%` in its legend.

### 2D

* A curve (one row or one column) is drawn as a line against its axis, with the axis values as ticks and the comparison
  as a dashed line.
* A table is drawn as one line per row, with the row's Y value at the right-hand end. Lines whose bytes changed against
  the comparison get a dashed ghost of the original underneath.
* The selected cells are marked: the rows a selection touches get a band behind the lines, and a thick line.
* **Wheel** zooms the axis, **drag** pans, **double-click** puts it back. Hovering reads out the nearest point:
  `row 5000 · col 9542 → 41.2 %`.
* In difference mode a zero line is drawn, so "above" and "below the original" is visible at a glance.

### 3D

* The surface is coloured by value (blue → green → yellow → red) and, with **Shaded surface** on, lit by its slope so a
  ridge reads as a ridge rather than a patch of colour.
* **3D view: surface / wireframe / surface + wire grid** switches the drawing; the wire grid is the same surface without
  fill, which is what a tuner uses to see the shape of a table whose colours are flat.
* The floor grid, the axis ticks (real axis values, not cell numbers) and the colour legend can each be switched off in
  *View*.
* The selected cells are outlined on the surface, and the original is a dotted ghost wherever it differs.
* **Drag** rotates, **wheel** zooms, **double-click** resets. In difference mode the surface is the *change*, and the
  legend is symmetric around zero.

### Optimise value range

A 0.4 % change is invisible next to a table whose own range is 0…56. *View › Fit the colour range to the selection* takes
both the colours and the height from the selected cells only; *…to the whole map* goes back. The legend always shows the
range that is actually in use. This is WinOLS's "optimise value range".

## Axes

An axis is one of three things:

| Source | Where the numbers live | Editing them |
| --- | --- | --- |
| **Image** | cells at an address in the binary | writes to the file — a normal undoable edit |
| **Fixed** | the list in the map definition | changes the map, not the file |
| **Index** | nowhere: 0, 1, 2 … | nothing to edit until the axis is given values |

*Edit › Edit axis values…* shows both axes side by side, one line per point, and writes back what you type. It also
offers the two jobs that are otherwise a spreadsheet exercise:

* **Straighten** — spread the values evenly between the first and last point, the usual fix for a hand-typed scaling.
* **Reverse** — the same points, back to front (a falling axis where the table was written for a rising one).
* **Copy the other axis** — for maps whose axes were built by cloning.

An axis that has no numbers (Index) or that lies outside the image is not editable in place; the dialog then offers
**Keep the values in the map definition**: the numbers are copied into the axis as a fixed list, so the map has real axis
values and the binary is left untouched. A warning is not needed to see the common failure — the dialog states whether
the axis rises, is flat, or goes backwards.

The map table's own axis headers are editable too: click a header cell and type a value, and the same rules apply
(image axis → file, fixed axis → definition).

### What an axis edit does not do

It does not reshape the map. Adding or removing an axis *point* is a structural change and lives in *Edit › Remove a row
/ column from this map* ([docs/structure.md](structure.md)), which moves every address after it and takes the axis value
with it — the two features are deliberately separate, because one is an edit and the other is a change to the file size.

### Shared axes

Bosch ROMs often let several maps read the same axis table. Reshaping one of those maps (removing a column) therefore
leaves the shared axis alone and says so; editing the *values* of a shared axis changes it for every map that reads it,
which is what the file says and what a tuner expects when the axis really is shared.

## Tests

The chart itself is drawing code, checked by rendering it (the pictures in this repository's history were produced by
rendering `MapChartView` offscreen, not by screenshots of the app). The axis arithmetic is `TuneForge.Core.Maps.AxisEditor`
and has ten tests: reading through a scaling, writing one cell of an image axis, editing a fixed axis without touching the
binary, converting an index axis to a fixed one, refusing an axis outside the image, reversing, straightening, and the
out-of-range cases.
