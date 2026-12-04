# MH Save Converter (NA MH1 -> JP MHG)

Tooling to convert **North American *Monster Hunter* (`SLUS-20896`)** PS2 saves directly into **Japanese *Monster Hunter G* (`SLPM-65869`)** saves.

## Goal
Perform the entire conversion inside one automated tool:
- Extract/repack PS2 save containers (`.ps2` / `.psu` / raw save payload)
- Decrypt, verify, and re-seal PS2 *Monster Hunter* XOR-encrypted save payloads
- Convert character strings (ASCII -> Shift-JIS)
- Map NA MH1 character, Zenny, equipment (including Dual Blades), 200-slot item box (with MHG box upgrade flag), and quest flags directly into an MHG save template
- Handle NA-only promotional items (such as *GMR Chrome Heart* / *Chrome Vouchers*) cleanly

## Current Status (Phase 1: Crypto & Analysis Tools)
Implemented:
- `SaveCrypto` (`MhSaveConverter.Core`): header validation (`0x0100` / `0x5963`), XOR PRNG decryption/encryption (`key = key * 0xB0 % 0xFF53`), and 16-bit additive checksum verification.
- `MhSaveConverter.Cli`: `inspect`, `decrypt`, `encrypt`, and `diff` commands for analyzing real NA MH1, JP MH1, and JP MHG saves.

Next:
1. Verify NA MH1 (`BASLUS-20896`) save payload header & crypto against `SaveCrypto`.
2. Add PS2 `.psu` / `.ps2` memory card container extraction & injection.
3. Diff decrypted NA MH1 and JP MHG saves to map character, item/equipment IDs, box expansion flag, and quest flags.
4. Implement the full `convert` command.

## Usage (Phase 1)
```powershell
dotnet run --project src/MhSaveConverter.Cli -- inspect <save-payload>
dotnet run --project src/MhSaveConverter.Cli -- decrypt <save-payload> <out-plaintext.bin>
dotnet run --project src/MhSaveConverter.Cli -- encrypt <plaintext.bin> <out-save> --variant mhg
dotnet run --project src/MhSaveConverter.Cli -- diff <saveA> <saveB>
```
