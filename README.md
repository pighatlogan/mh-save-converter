# MH Save Converter (NA MH1 → JP MHG / JP MH1)

Desktop app, CLI, and .NET 9 library for converting **North American *Monster Hunter* (`SLUS-20896` / `BASLUS-20896MH`)** PS2 saves for **Japanese *Monster Hunter G* (`SLPM-65869` / `BISLPM-65869MHG`)**.


![MH Save Converter Desktop App](docs/app-screenshot.png)

## Follows Normal Import Rules
- Items below rarity 3 are sold
- Village quest progress is reset to "Your First Monster Hunt!"
- Town progress is reset to 4★
- Hunter Rank is reduced to HR 13 if above that rank
- "GMR" The Chrome Heart and Chrome Voucher are removed from inventory and box
- Items after slot 100 will be removed (there is some smart smooshing, but mostly they get deleted) 

## Two Conversion Paths

### 1. Import MH1W direct to G (`--mode direct`, default)
Converts an NA MH1 save directly into a playable **JP MHG (`BISLPM-65869MHG`)** save.
- **Keeps Dual Blades & Removes GMR Items:** Preserves MH1W-exclusive Dual Blades while removing *GMR The Chrome Heart* (`0x0103`) and *Chrome Voucher* (`0x011D`) from box and inventory.
- **In-tool Data Transfer:** Remaps 327 MH1 item IDs to MHG IDs, converts Rarity 1–3 items (plus Special Mushroom / Goldenfish) to Zenny (`qty * sell_price * 2`, capped at `9,999,999z`) first, caps Rarity 4+ stacks with overflow Zenny refunds, smart-compacts empty gaps and partial stacks, deletes any remaining overflow past MHG's unlocked box pages (100 slots by default), and filters NA-only promo items (`>= 0x011A`) by default.
- **Text & Flags:** Converts ASCII character names/shoutouts to Shift-JIS, caps Hunter Rank at HR 13 (`26,800` HRP), carries over 1★–3★ Town quest clears (resetting Town at 4★), and resets Village quest progress to *"Your First Monster Hunt!"*.

### 2. Convert MH1W to MH1J (`--mode import`)
Converts an NA MH1 save into a **JP MH1 (`BISLPM-65495MH`)** save for MHG's in-game **Data Transfer** menu.
- **Omits MH1W-only items:** Strips Dual Blades, *GMR Chrome Heart*, and NA-only promo items (`>= 0x011A`) so the save passes MHG's validator, and prioritizes equipped gear if the 100-slot NA box exceeds JP MH1's 64-slot limit.
- **Game-handled Transfer:** Preserves MH1 item IDs so MHG performs its native item remap and Zenny conversion on import.
- **Text & Flags:** Converts ASCII character names/shoutouts to Shift-JIS, preserves Hunter Rank / HRP and 1★–3★ Town quest clears for MHG's Data Transfer, and resets Village quest progress to *"Your First Monster Hunt!"*.

## Supported Formats
- **Inputs:** `.ps2` / `.mcd` memory card images (512-byte & 528-byte ECC), `.psu` archives, save/PCSX2 folders, and raw save payloads.
- **Outputs:** `.psu` archives, `.ps2` / `.mcd` memory cards (injects with automatic `.bak` backup & ECC recalculation), save folders, or raw payloads.

## Quick Usage

**Desktop App (Windows):** Drop an MH1W save onto the left icon (or click it to browse), choose your target and output options, and click the center arrow to convert:
- Desktop application can be found in releases 
```powershell
dotnet run --project src/MhSaveConverter.App
```

**CLI:**
```powershell
dotnet run --project src/MhSaveConverter.Cli -- convert <mh1-input> <out-path> --template <donor-save>
dotnet run --project src/MhSaveConverter.Cli -- convert <mh1-input> <out-path> --mode import --template <donor-mh1j-save>
```

Additional CLI commands: `list`, `inspect`, `extract`, `inject`, `decrypt`, `encrypt`, `diff`. See [ARCHITECTURE.md](ARCHITECTURE.md) for solution and module details.
