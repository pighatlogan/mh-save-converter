# MH Save Converter (NA MH1 → JP MHG / JP MH1)

Desktop app, CLI, and .NET 9 library to convert **North American *Monster Hunter* (`SLUS-20896` / `BASLUS-20896MH`)** PS2 saves into **Japanese *Monster Hunter G* (`SLPM-65869` / `BISLPM-65869MHG`)** or **Japanese *Monster Hunter* (`SLPM-65495` / `BISLPM-65495MH`)** saves.


![MH Save Converter Desktop App](docs/app-screenshot.png)

## Current Features

### Two Conversion Modes
- **Direct to MHG (`--mode direct`, default):** Converts an NA MH1 save directly into a playable `BISLPM-65869MHG` (*Monster Hunter G*) save.
  - Converts character name and shoutouts from ASCII to Shift-JIS.
  - Preserves Zenny, equipment (including MH1W-exclusive Dual Blades and mapping *GMR Chrome Heart* `0x0103` → *G-Blade* `0x0103`), and active equipped gear references.
  - Remaps 327 MH1 item IDs to MHG IDs using official MHG Data Transfer tables, converts Rarity 1–3 items (and blacklisted Special Mushroom / Goldenfish) to Zenny (`qty * sell_price * 2`, capped at `9,999,999z`), caps Rarity 4+ items at `MaxStack` with overflow Zenny refunds, and filters NA-only promotional items (`>= 0x011A`) by default.
  - Applies clean quest/progression flags from a donor MHG save.
- **Import via JP MH1 (`--mode import` / `--target mh1jp`):** Converts an NA MH1 save into `BISLPM-65495MH` (JP MH1) for use with MHG's in-game Data Transfer menu.
  - Converts character name and shoutouts from ASCII to Shift-JIS.
  - Omits MH1W-only equipment (Dual Blades, Chrome Heart) and NA-only items (`>= 0x011A`) so the save passes MHG's validator, and prioritizes equipped gear when shrinking the 100-slot NA equipment box to JP MH1's 64-slot box.
  - Preserves MH1 item IDs so MHG's in-game Data Transfer handles the item remap and Zenny conversion.

### PS2 Save & Memory Card Support
- **Supported inputs:** Raw save payloads, EMS `.psu` archives, PS2 `.ps2` / `.mcd` memory card images (512-byte and 528-byte ECC-padded pages), single save folders, and PCSX2 folder memory cards.
- **Supported outputs:** `.psu` archives, `.ps2` / `.mcd` memory card images (injects into an existing card with automatic `.bak` backup and PS2 Hamming ECC calculation, or creates a new card), save directories, or raw payloads.
- **Save ciphering:** Validates `SaveHeader` (`0x0100` / `0x5963`), runs the PS2 *Monster Hunter* XOR PRNG stream cipher (`key = key * 0x00B0 % 0xFF53`), and verifies/recomputes 16-bit additive checksums.

### Desktop App (`MhSaveConverter.App`)
- .NET 9 WPF GUI (`net9.0-windows`) with drag-and-drop save loading and spinning 3D PS2 save icons.
- One-click buttons for **Convert MH1W to MH1J** (Import mode) and **Import MH1W direct to G** (Direct mode).
- Automatic donor template discovery (with file-picker fallback) and a post-conversion summary showing character name, Zenny, equipment/item counts, and any warnings.

### CLI (`MhSaveConverter.Cli`) & Core Library (`MhSaveConverter.Core`)
- Commands: `list`, `inspect`, `decrypt`, `encrypt`, `extract`, `inject`, `convert`, and `diff`.
- Reusable `MhSaveConverter.Core` library shared by both the CLI and WPF app, plus an automated test suite in `tests/MhSaveConverter.Tests`.

For a detailed breakdown of the solution layout and internal modules, see [ARCHITECTURE.md](ARCHITECTURE.md).

## Usage

### Desktop App (Windows)
```powershell
dotnet run --project src/MhSaveConverter.App
```

### CLI
```powershell
# List saves inside a memory card, .psu archive, or folder
dotnet run --project src/MhSaveConverter.Cli -- list <save-input>

# Inspect and verify a save's header, XOR key, and checksum
dotnet run --project src/MhSaveConverter.Cli -- inspect <save-input>

# Convert NA MH1 directly to JP MHG (default) or to JP MH1 for Data Transfer
dotnet run --project src/MhSaveConverter.Cli -- convert <mh1-input> <out-path> --template <donor-save>
dotnet run --project src/MhSaveConverter.Cli -- convert <mh1-input> <out-path> --mode import --template <donor-mh1j-save>

# Extract or inject saves, decrypt/encrypt raw payloads, or diff two saves
dotnet run --project src/MhSaveConverter.Cli -- extract <save-input> <out-file>
dotnet run --project src/MhSaveConverter.Cli -- inject <save-input> <out-card.ps2>
dotnet run --project src/MhSaveConverter.Cli -- decrypt <save-input> <out-plaintext.bin>
dotnet run --project src/MhSaveConverter.Cli -- encrypt <plaintext.bin> <out-save> --variant mhg
dotnet run --project src/MhSaveConverter.Cli -- diff <input-a> <input-b>
```
