using System.Buffers.Binary;

namespace MhSaveConverter.Core;

/// <summary>
/// Converts Equipment Box entries and active equipped weapon/armor references between MH1 and MHG/JP MH1 layouts.
/// </summary>
internal static class EquipmentMapper
{
    public static (int Read, int Written, int Filtered, Dictionary<int, int> SlotMap) ConvertEquipmentBox(
        ReadOnlySpan<byte> sourcePlaintext,
        MhSaveLayout sourceLayout,
        byte[] dst,
        MhSaveLayout targetLayout,
        Mh1ToMhgConversionOptions options,
        List<UnmappedEntry> unmapped,
        List<string> warnings)
    {
        dst.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset, targetLayout.EquipmentBoxCapacity * EquipmentEntry.SizeBytes).Clear();

        // Track currently equipped box slot indices so they are prioritized if the target box is smaller (e.g. 100 -> 64).
        var equippedSourceSlots = new HashSet<int>();
        foreach (byte idx in sourcePlaintext.Slice(sourceLayout.EquippedBoxIndicesOffset, 6))
        {
            if (idx != 0xFF)
            {
                equippedSourceSlots.Add(idx);
            }
        }

        int readCount = 0;
        int filteredCount = 0;
        var validEntries = new List<(int SourceSlot, EquipmentEntry Entry)>();

        for (int slot = 0; slot < sourceLayout.EquipmentBoxCapacity; slot++)
        {
            var entry = EquipmentEntry.Read(
                sourcePlaintext.Slice(Mh1ToMhgConverter.EquipmentBoxOffset + slot * EquipmentEntry.SizeBytes, EquipmentEntry.SizeBytes));

            if (entry.IsEmpty)
            {
                continue;
            }

            readCount++;

            if (entry.Flags == 0 || entry.Id == 0 || !entry.HasKnownMh1Type)
            {
                filteredCount++;
                string reason = entry.Flags == 0
                    ? "Zero flags on non-empty equipment entry"
                    : entry.Id == 0
                        ? "Zero equipment ID"
                        : $"Unsupported equipment type 0x{entry.Type:X2}";
                unmapped.Add(new UnmappedEntry("EquipmentBox", slot, entry.Id, entry.Type, entry.Extra, reason));
                warnings.Add($"Filtered invalid equipment slot {slot}: type=0x{entry.Type:X2}, id=0x{entry.Id:X4}, flags=0x{entry.Flags:X2} ({reason}).");
                continue;
            }

            if (sourceLayout.Variant == SaveVariant.Mh1Na)
            {
                if (!TryConvertNaEquipmentToTarget(entry, slot, targetLayout.Variant, options, out EquipmentEntry mapped, out string? unmappedReason, out string? note))
                {
                    filteredCount++;
                    unmapped.Add(new UnmappedEntry("EquipmentBox", slot, entry.Id, entry.Type, entry.Extra, unmappedReason!));
                    warnings.Add($"Filtered NA-only equipment slot {slot}: type=0x{entry.Type:X2}, id=0x{entry.Id:X4} ({unmappedReason}).");
                    continue;
                }

                if (note is not null)
                {
                    warnings.Add(note);
                }

                entry = mapped;
            }

            validEntries.Add((slot, entry));
        }

        List<(int SourceSlot, EquipmentEntry Entry)> toWrite = PrioritizeAndTrim(
            validEntries,
            equippedSourceSlots,
            targetLayout.EquipmentBoxCapacity,
            targetLayout.Variant,
            ref filteredCount,
            unmapped,
            warnings);

        var slotMap = new Dictionary<int, int>(toWrite.Count);
        for (int targetSlot = 0; targetSlot < toWrite.Count; targetSlot++)
        {
            var (sourceSlot, entry) = toWrite[targetSlot];
            entry.Write(dst.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + targetSlot * EquipmentEntry.SizeBytes, EquipmentEntry.SizeBytes));
            slotMap[sourceSlot] = targetSlot;
        }

        return (readCount, toWrite.Count, filteredCount, slotMap);
    }

    public static void MapEquippedGearToTarget(
        ReadOnlySpan<byte> sourcePlaintext,
        MhSaveLayout sourceLayout,
        byte[] dst,
        MhSaveLayout targetLayout,
        IReadOnlyDictionary<int, int> slotMap,
        List<string> warnings)
    {
        ReadOnlySpan<byte> srcIndices = sourcePlaintext.Slice(sourceLayout.EquippedBoxIndicesOffset, 6);
        ushort[] targetSlots = new ushort[6];
        for (int i = 0; i < 6; i++)
        {
            byte srcSlot = srcIndices[i];
            if (srcSlot == 0xFF)
            {
                targetSlots[i] = 0xFFFF;
                continue;
            }

            if (slotMap.TryGetValue(srcSlot, out int mappedSlot))
            {
                targetSlots[i] = (ushort)mappedSlot;
            }
            else
            {
                targetSlots[i] = 0xFFFF;
                warnings.Add($"Equipped equipment slot {i} referenced unmapped/filtered box slot {srcSlot}; reset to unequipped.");
            }
        }

        // Write active equipped weapon (Flags=0x00) from mapped box entry, or fall back safely if filtered.
        if (targetSlots[0] != 0xFFFF)
        {
            var weapon = EquipmentEntry.Read(
                dst.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + targetSlots[0] * EquipmentEntry.SizeBytes, EquipmentEntry.SizeBytes));
            (weapon with { Flags = 0x00 }).Write(dst.AsSpan(targetLayout.EquippedWeaponOffset, EquipmentEntry.SizeBytes));
        }
        else if (srcIndices[0] == 0xFF)
        {
            sourcePlaintext.Slice(sourceLayout.EquippedWeaponOffset, EquipmentEntry.SizeBytes)
                .CopyTo(dst.AsSpan(targetLayout.EquippedWeaponOffset, EquipmentEntry.SizeBytes));
        }
        else
        {
            EquipFallbackWeapon(dst, targetLayout, srcIndices[0], targetSlots, warnings);
        }

        // Write equipped box slot indices ([Weapon, Legs, Head, Chest, Arms, Waist]).
        for (int i = 0; i < 6; i++)
        {
            if (targetLayout.EquippedBoxIndicesAreUInt16)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(
                    dst.AsSpan(targetLayout.EquippedBoxIndicesOffset + i * sizeof(ushort), sizeof(ushort)),
                    targetSlots[i]);
            }
            else
            {
                dst[targetLayout.EquippedBoxIndicesOffset + i] = targetSlots[i] == 0xFFFF ? (byte)0xFF : (byte)targetSlots[i];
            }
        }

        // Write active equipped armor IDs ([Legs, Head, Chest, Arms, Waist]).
        for (int i = 0; i < 5; i++)
        {
            ushort armorSlot = targetSlots[i + 1];
            byte armorId = armorSlot != 0xFFFF
                ? (byte)EquipmentEntry.Read(
                    dst.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + armorSlot * EquipmentEntry.SizeBytes, EquipmentEntry.SizeBytes)).Id
                : (byte)0;
            dst[targetLayout.EquippedArmorIdsOffset + i] = armorId;
        }
    }

    private static List<(int SourceSlot, EquipmentEntry Entry)> PrioritizeAndTrim(
        List<(int SourceSlot, EquipmentEntry Entry)> validEntries,
        HashSet<int> equippedSourceSlots,
        int targetCapacity,
        SaveVariant targetVariant,
        ref int filteredCount,
        List<UnmappedEntry> unmapped,
        List<string> warnings)
    {
        if (validEntries.Count <= targetCapacity)
        {
            return validEntries;
        }

        var toWrite = new List<(int SourceSlot, EquipmentEntry Entry)>(targetCapacity);
        var overflow = new List<(int SourceSlot, EquipmentEntry Entry)>();

        foreach (var item in validEntries)
        {
            if (equippedSourceSlots.Contains(item.SourceSlot) && toWrite.Count < targetCapacity)
            {
                toWrite.Add(item);
            }
            else
            {
                overflow.Add(item);
            }
        }

        foreach (var item in overflow)
        {
            if (toWrite.Count < targetCapacity)
            {
                toWrite.Add(item);
            }
            else
            {
                filteredCount++;
                unmapped.Add(new UnmappedEntry("EquipmentBox", item.SourceSlot, item.Entry.Id, item.Entry.Type, item.Entry.Extra, "Exceeded target equipment box capacity"));
                warnings.Add($"Dropped overflow equipment slot {item.SourceSlot} (id=0x{item.Entry.Id:X4}): exceeded {targetVariant} capacity of {targetCapacity} slots.");
            }
        }

        return toWrite;
    }

    private static void EquipFallbackWeapon(
        byte[] dst,
        MhSaveLayout targetLayout,
        byte originalWeaponSlot,
        ushort[] targetSlots,
        List<string> warnings)
    {
        for (int slot = 0; slot < targetLayout.EquipmentBoxCapacity; slot++)
        {
            var candidate = EquipmentEntry.Read(
                dst.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + slot * EquipmentEntry.SizeBytes, EquipmentEntry.SizeBytes));
            if (!candidate.IsEmpty && candidate.Id != 0 && candidate.Type is 0x06 or 0x07)
            {
                targetSlots[0] = (ushort)slot;
                (candidate with { Flags = 0x00 }).Write(dst.AsSpan(targetLayout.EquippedWeaponOffset, EquipmentEntry.SizeBytes));
                warnings.Add(
                    $"Equipped weapon box slot {originalWeaponSlot} was filtered/unmapped; equipped fallback weapon in box slot {slot} (type=0x{candidate.Type:X2}, id=0x{candidate.Id:X4}).");
                return;
            }
        }

        dst.AsSpan(targetLayout.EquippedWeaponOffset, EquipmentEntry.SizeBytes).Clear();
    }

    private static bool TryConvertNaEquipmentToTarget(
        EquipmentEntry entry,
        int slot,
        SaveVariant targetVariant,
        Mh1ToMhgConversionOptions options,
        out EquipmentEntry mapped,
        out string? unmappedReason,
        out string? note)
    {
        mapped = entry;
        unmappedReason = null;
        note = null;

        if (options.FilterNaPromotionalEntries &&
            options.AdditionalBlockedEquipment is not null &&
            options.AdditionalBlockedEquipment.Contains((entry.Type, entry.Id)))
        {
            unmappedReason = "Blocked NA-only promotional equipment ID";
            return false;
        }

        if (targetVariant == SaveVariant.Mh1)
        {
            if (options.FilterNaPromotionalEntries && !IsSupportedMh1JpEquipment(entry))
            {
                unmappedReason = entry.Type == 0x06 && entry.Id == Mh1ToMhgConverter.NaGmrChromeHeartWeaponId
                    ? "MH1W-only GMR Chrome Heart (0x0103) has no JP MH1 counterpart"
                    : entry.Type == 0x06 && entry.Id is >= Mh1ToMhgConverter.MinNaDualBladesWeaponId and <= Mh1ToMhgConverter.MaxNaDualBladesWeaponId
                        ? "MH1W-only Dual Blades weapon has no JP MH1 counterpart"
                        : "MH1W equipment ID has no JP MH1 counterpart";
                return false;
            }

            return true;
        }

        // In MHG, 0x0103 is G-Blade (Great Sword) and 0x00EA..0x0102 are Dual Blades.
        if (entry.Type == 0x06 && entry.Id == Mh1ToMhgConverter.NaGmrChromeHeartWeaponId)
        {
            mapped = entry with { Id = Mh1ToMhgConverter.MhgGBladeWeaponId };
            note = $"Converted MH1W-only equipment slot {slot}: GMR Chrome Heart (type=0x06, id=0x{Mh1ToMhgConverter.NaGmrChromeHeartWeaponId:X4}) -> MHG G-Blade (id=0x{Mh1ToMhgConverter.MhgGBladeWeaponId:X4}).";
            return true;
        }

        if (entry.Type == 0x06 && entry.Id is >= Mh1ToMhgConverter.MinNaDualBladesWeaponId and <= Mh1ToMhgConverter.MaxNaDualBladesWeaponId)
        {
            return true;
        }

        if (options.FilterNaPromotionalEntries && !IsSupportedMh1JpEquipment(entry))
        {
            unmappedReason = "MH1W equipment ID has no verified JP MHG counterpart";
            return false;
        }

        return true;
    }

    private static bool IsSupportedMh1JpEquipment(EquipmentEntry entry) => entry.Type switch
    {
        0x00 => entry.Id <= Mh1ToMhgConverter.Mh1JpMaxLegsId,
        0x01 => true,
        0x02 => entry.Id <= Mh1ToMhgConverter.Mh1JpMaxHeadId,
        0x03 => entry.Id <= Mh1ToMhgConverter.Mh1JpMaxChestId,
        0x04 => entry.Id <= Mh1ToMhgConverter.Mh1JpMaxArmsId,
        0x05 => entry.Id <= Mh1ToMhgConverter.Mh1JpMaxWaistId,
        0x06 => entry.Id <= Mh1ToMhgConverter.Mh1JpMaxMeleeWeaponId,
        0x07 => entry.Id <= Mh1ToMhgConverter.Mh1JpMaxBowgunId,
        _ => false
    };
}
