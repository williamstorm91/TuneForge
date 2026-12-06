# Contributing to TuneForge

Thanks for helping. TuneForge is a desktop ECU calibration editor (C# / .NET 10, WPF on Windows; the engine in
`src/TuneForge.Core` has no UI and runs anywhere .NET does).

## Getting started

```bash
dotnet build
dotnet test
dotnet run --project src/TuneForge.App
```

Before opening a pull request, run the full check:

```
powershell -ExecutionPolicy Bypass -File verify.ps1     # Windows
./verify.sh                                            # Linux, macOS
```

It builds with no warnings allowed, runs the .NET and PHP suites, and builds and tests the staged tree on its own.
Use `-SkipPhp` / `--skip-php` if you don't have PHP.

## Real ECU reads are not in this repository

Tests that need real reads, A2L or DAMOS files look for them in a folder called `testdata/external` above the repository
(or wherever `TUNEFORGE_TESTDATA` points). Without it those tests return early and pass, so a green run on a fresh clone
checks the synthetic cases only. Never commit ECU reads, customer files or vendor definition files to this repository.

## Where help is most useful

- **Checksum readers for families that have none.** `docs/checksum-layouts.md` lists what the coverage sweep cannot read
  yet (Siemens SID/SIMOS, Bosch ME9/MS4x, Delphi, Denso, IAW G7 …). Each reader lives in
  `src/TuneForge.Core/Checksums/`, is reached through `ChecksumAuto`, and needs:
  - the rule, and how its location and range are found from the file itself (no per-file constants);
  - tests on real reads (through `ReferenceData`), including a tuned file it corrects;
  - a note on what is proven and what is fitted, in the docs.
  `tf-inspect coverage <folder> --ext all` (in `tools/TuneForge.Inspect`) measures a reader over a whole folder.
- **Open items** in `docs/marelli.md` and the README's Roadmap.
- **Bug reports** with the smallest file or steps that show the problem. Don't attach customer files.

## Licence and contributor agreement

TuneForge is source-available under the [PolyForm Noncommercial License 1.0.0](LICENSE.md): free for non-commercial use;
businesses need a commercial licence. Contributions are accepted under the [contributor agreement](CLA.md), which lets the
project ship them in both. Tick the agreement box in the pull request template.

## Pull requests

- One topic per pull request, with a test for every behaviour change.
- Commit messages say what changed for the user, e.g. `Checksums: Marelli IAW 8P` or `App: …`.
- Keep the engine free of UI code; the app calls into `TuneForge.Core`.
- Never commit secrets. The licence signing key stays outside the repository (`*.pem` is ignored for that reason).
