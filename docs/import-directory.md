# Importing a folder of reads

A shop's originals live in one folder, and the job that never ends is getting them into the tool: open one, save a
project, open the next. WinOLS calls the shortcut "Import directory".

```
tf-inspect projects import <folder> [--out dir] [--maps defs] [--commit] [--limit N]
Project › Export & import › Import a folder of reads (a project per file)…
```

## What it does

Every ECU read in the folder (`.bin`, `.ori`, `.mod`, `.bak`, `.hex`, `.s19`, subfolders included, 16 MB at most) becomes
a project of its own:

| Step | Detail |
| --- | --- |
| Identify | manufacturer, family and the part/software strings the binary carries - the same identification AutoImport and `tf-inspect identify` use |
| Project | the read is the read-only original, plus a first working version, so editing starts immediately |
| Properties | ECU name and manufacturer go into the project's properties, with one line saying how sure the identification is |
| Name | the file's own name; if that project name is taken, a number (`car (2).tfp`) - nothing is overwritten, ever |
| Maps | none by default; `--maps <file.kp/.a2l/.dam/.csv>` reads a map file against **each** image and gives every new project that set of definitions |

Nothing is written without `--commit` (on the command line) or without confirming the counts (in the app), because a
hundred accidentally created projects are not an undo.

## What it refuses to do

* **Import the same read twice.** The full SHA-256 of every version of every `.tfp` in the folder is remembered for the
  run; a file whose bytes a project already holds is reported as already imported, with the project that holds it. Move a
  file, rename it, or copy it - it is still the same read.
* **Guess at files that are not reads.** Empty files, files over the size limit and unreadable files are listed with the
  reason, not turned into a project.
* **Fail the whole run for one bad file.** Each file is on its own: a corrupt read is one failed line, the rest still go in.

## Afterwards

The projects are ordinary `.tfp` files: search them, mass-export them, run a script over them, or give them definitions
later with *Update map list from a definition file*. The `--maps` route is the shortcut for a folder where every file is
the same ECU - one `.kp` or `.a2l` describes all of them.

An import is reported as one line per file, so it can be read, piped to a file, or diffed against the previous run:

```
roms: 1 file(s) - 1 project(s) created, 0 already imported, 0 skipped, 0 failed
  8N0906018CB.bin                  Bosch ME7.5            created 8N0906018CB.tfp: 4266 map(s)
```

Seven tests cover the run: a dry run writes nothing, a commit writes a project with two versions and the identification,
a second run imports nothing, a changed read under an old name gets a new numbered project, definitions are copied per
project rather than shared, files that are not reads are reported, and a separate project folder is found and skipped on
the way through.
