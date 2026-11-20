# What the tool does with an untrusted file

Every read here comes from somewhere else — a forum, a customer, a memory stick — so the parsers are written to fail on
purpose rather than to trust a header.

| Input | Guard | Why |
| --- | --- | --- |
| `.tfp` project | `project.json` capped at 16 MB, each version at 64 MB, and the copy stops at the cap even if the zip lies about the entry's length | a zip entry can inflate to gigabytes; a few hundred bytes of crafted input would otherwise be an out-of-memory crash |
| `.tfp` version image | SHA-256 is checked against the manifest after loading | a corrupted or swapped image is reported, not edited |
| `.tfchk` layout, `.mapdb`, `.json` map lists | parsed with the same bounded deserialiser settings, unknown formats rejected by their `format` field | a file that is not what it claims is named as such |
| Scripts (`.tfs`) | blocks nest at most 8 deep, a run is capped at 100,000 steps, and a script that reported an error **refuses to write** its output | a mistake must cost a run, not a file |
| Firmware image | every write goes through a bounds-checked `WriteBytes`; checksum fixers only write fields their own rule has located and confirmed | a wrong rule cannot scatter bytes through a 2 MB image |
| `.ols` extraction | writes candidates next to the source, verifies each with a family reader, and reports "no image found" rather than guessing | a project file is not a binary, and the wrong window still "verifies" |
| Licences | signed keys verified offline (ECDSA P-256); the private key never enters the repository | no activation server needed, nothing to leak |

Not protected on purpose: the checksum signature blocks that some ECUs carry. The checksums are corrected and the
signature is left exactly as it was — forging it is protection work, not checksum work, and this tool does not do it.
