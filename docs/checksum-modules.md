# Checksum modules

A checksum block uses either a built-in algorithm or a **module**: a named algorithm from the CRC catalogue, a definition file or a plugin DLL. To manage them, open Miscellaneous › Checksum modules…. The module list is grouped by declared ECU family, with generic and unclassified algorithms in their own group. Modules are loaded from:

```
%APPDATA%\TuneForge\ChecksumModules\
```

At startup TuneForge loads every `*.json` and `*.dll` in that folder. Use **Reload** in the modules window to pick up changes without restarting.

## Definition files (no code)

A `*.json` file holds a list of modules. A CRC uses the Rocksoft model (the one the CRC catalogue uses). A sum adds or XORs words of 1, 2 or 4 bytes; the words are read in the block's byte order.

```json
{
  "modules": [
    { "type": "crc", "name": "CRC-16/My ECU", "family": "Bosch EDC17 (unverified)", "width": 16, "poly": "0x8005", "init": "0xFFFF",
      "refIn": true, "refOut": true, "xorOut": "0x0000", "description": "Example only: a CRC-16 definition; not an EDC17 checksum plugin" },
    { "type": "sum", "name": "Sum16 to 32", "family": "Bosch ME7.x", "wordSize": 2, "resultSize": 4, "xor": false, "endAroundCarry": false }
  ]
}
```

*New CRC module…* and *New sum module…* write to `my-modules.json` for you. Their optional ECU-family field is descriptive metadata, not evidence that an algorithm matches that ECU. The CRC dialog shows the check value: the CRC of the ASCII text `123456789`. If it matches the catalogue's check value, your parameters are right.

A non-zero **Initial value** on a checksum block replaces the module's own initial value.

## Plugin DLLs (any algorithm)

A plugin is a .NET 10 class library that references `TuneForge.Core.dll` (found in the TuneForge install folder). It contains public classes that implement `IChecksumModule` and have a parameterless constructor:

```csharp
using TuneForge.Core.Checksums;

public sealed class MyEcuChecksum : IChecksumModule
{
    public string Name => "My ECU checksum";
    public string Description => "Sum of 32-bit words, rotated left by one after each word";
    public int ResultSize => 4;

    public uint Compute(ReadOnlySpan<byte> data, IReadOnlyList<ByteRange> ranges, bool bigEndian, uint initialValue)
    {
        uint s = initialValue;
        foreach (var r in ranges)
            for (int i = r.Start; i + 3 < r.End; i += 4)
            {
                uint w = bigEndian
                    ? (uint)(data[i] << 24 | data[i + 1] << 16 | data[i + 2] << 8 | data[i + 3])
                    : (uint)(data[i + 3] << 24 | data[i + 2] << 16 | data[i + 1] << 8 | data[i]);
                s = uint.RotateLeft(s + w, 1);
            }
        return s;
    }
}
```

Copy the built DLL into the modules folder and click **Reload**. `ranges` already excludes the bytes where the checksum itself (and any inverse copy) is stored. Complementing the result, the stored size and writing the value back are handled by TuneForge.

A locator plugin can also describe where it expects to find checksums. `IChecksumModule.Locate(rom)` returns proposed blocks; TuneForge runs each through the module and accepts only blocks whose stored value actually matches. `Family` places the module in the UI group. Neither the family label nor a successful synthetic test proves an ECU-family implementation works: a production ECU plugin needs an identified algorithm/layout and verification against a real, unmodified ROM from that family.

**EDC17 / MEDC17 status:** the family grouping supports an `EDC17` label now, but TuneForge does not yet ship an EDC17-specific checksum plugin. Reference analyzer code alone is not enough to implement one accurately, and the external reference set currently has no EDC17 ROM to verify against. No module named “EDC17” is presented as working until both a real algorithm/layout and real-ROM verification exist.

Plugins run with full trust inside TuneForge. Only install DLLs from people you trust. Definitions and DLLs cannot silently replace a built-in or previously loaded module with the same name; the module window reports duplicate names and keeps the earlier implementation.

## Built-in catalogue

CRC-8, CRC-8/SAE-J1850, CRC-8/AUTOSAR, CRC-8/MAXIM, CRC-16/ARC, CRC-16/MODBUS, CRC-16/CCITT-FALSE, CRC-16/XMODEM, CRC-16/KERMIT, CRC-16/X-25, CRC-16/BUYPASS, CRC-32, CRC-32/BZIP2, CRC-32/MPEG-2, CRC-32/POSIX, CRC-32/JAMCRC, CRC-32C, Sum16 with end-around carry, XOR8 and XOR16. The tests check each CRC against its published check value.

Built-in algorithms that need no module: Sum8/16/32 (truncated or with a 32-bit accumulator), XOR32, CRC-16/CCITT, CRC-32, Adler-32, Fletcher-16 and Fletcher-32.
