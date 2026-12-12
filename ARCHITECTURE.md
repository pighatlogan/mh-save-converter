# MH Save Converter — Architecture & File Guide

This document explains what every project, file, and module in `MhSaveConverter` is responsible for, how data flows through the converter, and how the two conversion paths (**Direct** vs **Import**) work.

---

## Solution Structure

- **`src/MhSaveConverter.Core/`** — Reusable .NET 9 class library containing all PS2 container parsing, save ciphering, binary layout mapping, and conversion logic. Designed to be shared by both the CLI and a future desktop/GUI app.
- **`src/MhSaveConverter.Cli/`** — Command-line interface exposing `list`, `inspect`, `decrypt`, `encrypt`, `extract`, `inject`, `convert`, and `diff`.
- **`tests/MhSaveConverter.Tests/`** — Automated test suite verifying cipher round-trips, `.psu` / `.ps2` container handling, ECC generation, and both conversion paths.

---

## `MhSaveConverter.Core` File-by-File

### 1. Save Cipher & Variant Detection
- **`SaveCipher.cs`**
  - Handles PS2 *Monster Hunter* save payload encryption, decryption, and checksum verification.
  - Validates the 8-byte little-endian `SaveHeader` (`Magic = 0x0100`, `Key`, `StoredChecksum`, `Dummy = 0x5963`).
  - Implements the XOR PRNG stream cipher (`key = key * 0x00B0 % 0xFF53`) and 16-bit additive checksum.
  - Detects `SaveVariant` (`Mh1` = JP MH1, `Mh1Na` = NA MH1, `Mhg` = JP MHG) by payload size and filename hints.

### 2. PS2 Save Containers & Memory Cards
- **`Ps2SaveModels.cs`**
  - Data models for PS2 directory entries (`Ps2DirEntry`), timestamps (`Ps2Timestamp`), save files (`Ps2SaveFile`), and save containers (`Ps2SaveContainer`).
- **`Ps2MemoryCard.cs`**
  - Read-only parser for PS2 `.ps2` / `.mcd` memory card images (supports both raw 512-byte pages and 528-byte ECC-padded pages, FAT cluster chains, and multi-save directories).
- **`Ps2MemoryCardWriter.cs`**
  - Writes or overwrites `Ps2SaveContainer` saves inside `.ps2` / `.mcd` memory card images, allocating FAT clusters and computing PS2 Hamming ECC bytes for 528-byte page images.
- **`PsuArchive.cs`**
  - Reads and writes EMS `.psu` save archives (512-byte directory headers + 1024-byte cluster-aligned file payloads).
- **`SaveInputReader.cs`**
  - Unified loader (`Load`, `LoadFromBytes`, `ListContainers`) that auto-detects raw payloads, `.psu` archives, `.ps2` / `.mcd` memory cards, single save folders, and PCSX2 folder memory cards.

### 3. MH1 → MHG / JP MH1 Conversion Pipeline
- **`ConversionModels.cs`**
  - Public records and enums used by callers (CLI and UI):
    - `EquipmentEntry` (6-byte equipment box slot) and `ItemEntry` (4-byte item box/pouch slot).
    - `MhTransferMode` (`Direct` -> `Mhg`, `Import` -> `Mh1`).
    - `Mh1ToMhgConversionOptions`, `ConversionReport`, `UnmappedEntry`, and `Mh1ToMhgConversionResult`.
- **`MhSaveLayout.cs`**
  - Internal `MhSaveLayout` record unifying offsets, capacities, text encodings (`ASCII` vs `Shift-JIS`), and container names across `Mh1Na`, `Mh1`, and `Mhg`.
- **`MhgTransferTable.cs`**
  - Official MH1 → MHG Data Transfer lookup tables extracted from MHG (`SLPM_658.69` & `sub_main.bin`):
    - 327-entry MH1 item ID → MHG item ID remap table.
    - 523-entry MHG item metadata table (`Rarity`, `MaxStack`, `SellPrice`).
    - Rarity 1–3 (and blacklisted items `139` Special Mushroom / `178` Goldenfish) → Zenny conversion rule (`qty * sell_price * 2`, capped at `9,999,999z`).
    - MHG Hunter Rank base HRP table (`sub_main.bin @ 0x004FEC1C`), capping imported MH1 Hunter Rank at HR 13 (`26,800` HRP).
- **`EquipmentMapper.cs`**
  - Converts the Equipment Box and active equipped weapon/armor references (`0x10ECC` / `0x10ED2` / `0x10F56` in MHG; `0x10624` / `0x1062A` / `0x106AE` in JP MH1).
  - Handles equipped-gear overflow prioritization when shrinking 100 slots (NA MH1) → 64 slots (JP MH1), equipped weapon fallback if a weapon is filtered, and NA-only equipment rules (preserving Dual Blades `0x00EA..0x0102` in Direct mode, while removing GMR The Chrome Heart `0x0103` in both modes and omitting Dual Blades in Import mode).
- **`ItemMapper.cs`**
  - Converts the Item Box and Item Pouch:
    - Filters suspected NA-only promotional items (`>= 0x011A`) when `FilterNaPromotionalEntries` is enabled.
    - In **Direct** mode (`SaveVariant.Mhg`), remaps MH1 item IDs to MHG IDs, converts Rarity 1–3 items into Zenny (`qty * sell_price * 2`) first to free space, caps Rarity 4+ items to `MaxStack` with excess refunded as Zenny, smart-compacts gaps and partial stacks up to `MaxStack`, and deletes any remaining overflow beyond MHG's unlocked pages (`100` by default, `200`/`300` with Organizer/Backpacker Guides at `0x10EEF`).
    - In **Import** mode (`SaveVariant.Mh1`), preserves MH1 item IDs so MHG's in-game Data Transfer menu performs the remap and Zenny conversion.
- **`Mh1ToMhgConverter.cs`**
  - Orchestrates the end-to-end plaintext and container conversion (`Convert`, `ConvertContainer`, `ConvertPlaintext`, `BuildTargetContainer`), including Shift-JIS character name/shoutout encoding and clean donor progression/flag sanitization.
- **`MhSaveConverterService.cs`**
  - High-level, UI-friendly facade (`InspectFile`, `ConvertFile`) that handles loading, decrypting, converting, and writing `.ps2`, `.psu`, or raw output files in a single call.

---

## `MhSaveConverter.Cli` (`src/MhSaveConverter.Cli/Program.cs`)

Command-line entry point exposing:
- `list <save-input>` — Lists save directories and detected MH payloads inside a card/archive/folder.
- `inspect <save-input>` — Validates header, XOR key, checksum, and prints non-zero plaintext regions.
- `decrypt` / `encrypt` — Raw payload ciphering for inspection and testing.
- `extract` / `inject` — Extracts a payload from a container or injects a `.psu`/folder save into a `.ps2` memory card.
- `convert` — Runs `--mode direct` (`mh1w` → `mh1g`) or `--mode import` (`mh1w` → `mh1j`) and prints a full `ConversionReport`.
- `diff` — Compares two decrypted saves byte-for-byte.

---

## Conversion Paths Overview

```text
  NA MH1 Save (BASLUS-20896MH)
        │
        ├─── [--mode direct] ──▶ BISLPM-65869MHG (Monster Hunter G)
        │      • ASCII -> Shift-JIS (name & shoutouts)
        │      • Hunter Rank: capped at HR 13 with MHG base HRP (`sub_main.bin @ 0x004FEC1C`) and online HR bit `0x10`
        │      • Equipment: keeps Dual Blades (`0x00EA..0x0102`) and removes GMR The Chrome Heart (`0x0103`)
        │      • Items: removes Chrome Voucher (`0x011D`) & NA-only >= 0x011A, remaps 327 MH1->MHG IDs, converts Rarity 1–3 to Zenny (qty*sell*2) first,
        │        keeps Rarity 4+ capped at MaxStack with overflow Zenny refund, smart-smooshes partial stacks, and deletes overflow past unlocked pages (100/200/300 via `0x10EEF`)
        │      • Flags: clean MHG donor quest/progression flags, with 1★–3★ Town quest clears (bits `1..50` and `101 -> 140`) carried over so Town resets at 4★ and Village starts fresh
        │
        └─── [--mode import] ──▶ BISLPM-65495MH (JP MH1, for MHG Data Transfer)
               • ASCII -> Shift-JIS (name & shoutouts)
               • Hunter Rank: preserves MH1 HR, HRP (`0x10274`), and online HR bit `0x10` for MHG's Data Transfer menu
               • Equipment: omits MH1W-only gear (Dual Blades, Chrome Heart) to pass MHG's validator,
                 prioritizes equipped gear if >64 slots
               • Items: strips NA-only >= 0x011A; MHG Data Transfer handles remap & Zenny
               • Flags: clean JP MH1 donor flags, preserving 1★–3★ Town quest clears (`1..50` and `101`) with Village reset
```
