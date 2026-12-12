namespace MhSaveConverter.Core;

/// <summary>
/// Converts Item Box and Item Pouch entries, applying NA-only promo filtering and MHG's official
/// Data Transfer item remap, Rarity 1-3 -> Zenny conversion, and MaxStack overflow refunds.
/// </summary>
internal static class ItemMapper
{
    public static (int Read, int Written, int Filtered, ulong ZennyRefund) ConvertItemBox(
        ReadOnlySpan<byte> sourcePlaintext,
        MhSaveLayout sourceLayout,
        byte[] dst,
        MhSaveLayout targetLayout,
        Mh1ToMhgConversionOptions options,
        List<UnmappedEntry> unmapped,
        List<string> warnings)
    {
        dst.AsSpan(targetLayout.ItemBoxOffset, targetLayout.ItemBoxCapacity * ItemEntry.SizeBytes).Clear();

        int readCount = 0;
        int writtenCount = 0;
        int filteredCount = 0;
        ulong zennyRefundTotal = 0;

        for (int slot = 0; slot < sourceLayout.ItemBoxCapacity; slot++)
        {
            var entry = ItemEntry.Read(
                sourcePlaintext.Slice(sourceLayout.ItemBoxOffset + slot * ItemEntry.SizeBytes, ItemEntry.SizeBytes));

            if (entry.IsEmpty)
            {
                continue;
            }

            readCount++;

            if (entry.Id == 0 || entry.Quantity == 0)
            {
                filteredCount++;
                string reason = entry.Id == 0 ? "Zero item ID with non-zero quantity" : "Zero quantity with non-zero item ID";
                unmapped.Add(new UnmappedEntry("ItemBox", slot, entry.Id, null, entry.Quantity, reason));
                warnings.Add($"Filtered invalid item box slot {slot}: id=0x{entry.Id:X4}, qty={entry.Quantity} ({reason}).");
                continue;
            }

            if (!TryTransformItemForTarget("ItemBox", slot, entry, sourceLayout.Variant, options, unmapped, warnings, out ItemEntry mapped, out ulong slotRefund))
            {
                filteredCount++;
                zennyRefundTotal += slotRefund;
                continue;
            }

            zennyRefundTotal += slotRefund;

            if (writtenCount >= targetLayout.ItemBoxCapacity)
            {
                filteredCount++;
                unmapped.Add(new UnmappedEntry("ItemBox", slot, entry.Id, null, entry.Quantity, $"Exceeded {targetLayout.Variant} item box capacity"));
                warnings.Add($"Dropped overflow item box slot {slot} (id=0x{entry.Id:X4}, qty={entry.Quantity}): exceeded {targetLayout.Variant} capacity of {targetLayout.ItemBoxCapacity} slots.");
                continue;
            }

            mapped.Write(dst.AsSpan(targetLayout.ItemBoxOffset + writtenCount * ItemEntry.SizeBytes, ItemEntry.SizeBytes));
            writtenCount++;
        }

        return (readCount, writtenCount, filteredCount, zennyRefundTotal);
    }

    public static ulong ConvertItemPouch(
        ReadOnlySpan<byte> sourcePlaintext,
        MhSaveLayout sourceLayout,
        byte[] dst,
        MhSaveLayout targetLayout,
        Mh1ToMhgConversionOptions options,
        List<UnmappedEntry> unmapped,
        List<string> warnings)
    {
        dst.AsSpan(targetLayout.ItemPouchOffset, Mh1ToMhgConverter.ItemPouchCapacity * ItemEntry.SizeBytes).Clear();
        ulong zennyRefundTotal = 0;

        for (int slot = 0; slot < Mh1ToMhgConverter.ItemPouchCapacity; slot++)
        {
            var entry = ItemEntry.Read(
                sourcePlaintext.Slice(sourceLayout.ItemPouchOffset + slot * ItemEntry.SizeBytes, ItemEntry.SizeBytes));
            if (entry.IsEmpty)
            {
                continue;
            }

            if (entry.Id == 0 || entry.Quantity == 0)
            {
                unmapped.Add(new UnmappedEntry("ItemPouch", slot, entry.Id, null, entry.Quantity, "Invalid zero item ID or quantity"));
                continue;
            }

            if (!TryTransformItemForTarget("ItemPouch", slot, entry, sourceLayout.Variant, options, unmapped, warnings, out ItemEntry mapped, out ulong slotRefund))
            {
                zennyRefundTotal += slotRefund;
                continue;
            }

            zennyRefundTotal += slotRefund;
            mapped.Write(dst.AsSpan(targetLayout.ItemPouchOffset + slot * ItemEntry.SizeBytes, ItemEntry.SizeBytes));
        }

        return zennyRefundTotal;
    }

    private static bool TryTransformItemForTarget(
        string containerName,
        int slot,
        ItemEntry entry,
        SaveVariant sourceVariant,
        Mh1ToMhgConversionOptions options,
        List<UnmappedEntry> unmapped,
        List<string> warnings,
        out ItemEntry mapped,
        out ulong zennyRefund)
    {
        mapped = entry;
        zennyRefund = 0;

        if (sourceVariant == SaveVariant.Mh1Na &&
            !ShouldCopyNaItem(containerName, slot, entry, options, unmapped, warnings))
        {
            return false;
        }

        // For JP MH1 import targets, MHG's in-game Data Transfer will perform the item remap and Zenny conversion.
        if (options.TargetVariant != SaveVariant.Mhg)
        {
            return true;
        }

        if (!MhgTransferTable.TryRemapMh1ItemToMhg(entry.Id, out ushort mhgId, out MhgItemInfo info))
        {
            unmapped.Add(new UnmappedEntry(
                containerName,
                slot,
                entry.Id,
                null,
                entry.Quantity,
                "MH1 item ID has no MHG Data Transfer mapping"));
            warnings.Add($"Filtered unmapped {containerName} item in slot {slot}: id=0x{entry.Id:X4} ({entry.Id}), qty={entry.Quantity}.");
            return false;
        }

        if (MhgTransferTable.IsItemConvertedToZenny(mhgId, info))
        {
            zennyRefund = (ulong)entry.Quantity * info.SellPrice * 2;
            string reason = mhgId is MhgTransferTable.SpecialMushroomItemId or MhgTransferTable.GoldenfishItemId
                ? $"MHG Data Transfer non-transferable item (0x{entry.Id:X4} -> 0x{mhgId:X4}, Rarity {info.Rarity}) converted to {zennyRefund}z"
                : $"MHG Data Transfer Rarity {info.Rarity} item (0x{entry.Id:X4} -> 0x{mhgId:X4}) converted to {zennyRefund}z";
            unmapped.Add(new UnmappedEntry(containerName, slot, entry.Id, null, entry.Quantity, reason));
            warnings.Add($"{containerName} slot {slot} (0x{entry.Id:X4} -> 0x{mhgId:X4}, Rarity {info.Rarity}, qty={entry.Quantity}): not kept, converted to {zennyRefund}z.");
            return false;
        }

        ushort keptQty = entry.Quantity;
        if (keptQty > info.MaxStack)
        {
            uint excess = (uint)(keptQty - info.MaxStack);
            zennyRefund = (ulong)excess * info.SellPrice * 2;
            keptQty = info.MaxStack;
            warnings.Add($"{containerName} slot {slot} (0x{entry.Id:X4} -> 0x{mhgId:X4}): capped qty {entry.Quantity} to max stack {info.MaxStack}; refunded {zennyRefund}z.");
        }

        mapped = new ItemEntry(mhgId, keptQty);
        return true;
    }

    private static bool ShouldCopyNaItem(
        string containerName,
        int slot,
        ItemEntry entry,
        Mh1ToMhgConversionOptions options,
        List<UnmappedEntry> unmapped,
        List<string> warnings)
    {
        if (entry.Id == Mh1ToMhgConverter.NaChromeVoucherItemId)
        {
            unmapped.Add(new UnmappedEntry(
                containerName,
                slot,
                entry.Id,
                null,
                entry.Quantity,
                $"MH1W-only Chrome Voucher (0x{Mh1ToMhgConverter.NaChromeVoucherItemId:X4}) removed during conversion"));
            warnings.Add(
                $"Removed MH1W-only Chrome Voucher from {containerName} slot {slot}: id=0x{entry.Id:X4} ({entry.Id}), qty={entry.Quantity}.");
            return false;
        }

        bool blocked = (options.AdditionalBlockedItemIds is not null && options.AdditionalBlockedItemIds.Contains(entry.Id))
                       || entry.Id >= Mh1ToMhgConverter.MinSuspectedNaPromotionalItemId;
        if (!blocked)
        {
            return true;
        }

        if (options.FilterNaPromotionalEntries)
        {
            unmapped.Add(new UnmappedEntry(
                containerName,
                slot,
                entry.Id,
                null,
                entry.Quantity,
                $"NA-only promotional / unmapped item ID with no verified {options.TargetVariant} counterpart (>= 0x{Mh1ToMhgConverter.MinSuspectedNaPromotionalItemId:X4})"));
            warnings.Add(
                $"Filtered unmapped NA-only {containerName} item in slot {slot}: id=0x{entry.Id:X4} ({entry.Id}), qty={entry.Quantity}.");
            return false;
        }

        warnings.Add(
            $"Copied unverified high {containerName} item ID in slot {slot}: id=0x{entry.Id:X4} ({entry.Id}), qty={entry.Quantity}; verify ID parity in {options.TargetVariant}.");
        return true;
    }
}
