using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace MhSaveConverter.Core;

/// <summary>
/// Orchestrates converting North American MH1 (<see cref="SaveVariant.Mh1Na"/>) or Japanese MH1 (<see cref="SaveVariant.Mh1"/>)
/// saves into Japanese Monster Hunter G (<see cref="SaveVariant.Mhg"/>) or Japanese MH1 (<see cref="SaveVariant.Mh1"/>) saves.
/// </summary>
public static class Mh1ToMhgConverter
{
    public const string MhgDirectoryName = "BISLPM-65869MHG";
    public const string MhgPayloadFileName = "BISLPM-65869MHG";
    public const ushort DefaultMhgEncryptionKey = 0x7900;

    public const string Mh1JpDirectoryName = "BISLPM-65495MH";
    public const string Mh1JpPayloadFileName = "BISLPM-65495MH";
    public const ushort DefaultMh1JpEncryptionKey = 0x00B0;

    // -------------------------------------------------------------------------
    // Verified common header & character core offsets (MH1 NA, MH1 JP, MHG JP)
    // -------------------------------------------------------------------------

    /// <summary>Build tag at 0x10200..0x1020D ("04112108391000" in MHG). Preserved from donor template.</summary>
    public const int BuildTagOffset = 0x10200;
    public const int BuildTagLength = 14;

    /// <summary>8-byte save timestamp at 0x10240..0x10247.</summary>
    public const int TimestampOffset = 0x10240;
    public const int TimestampLength = 8;

    /// <summary>24-byte appearance, gender, voice, colors, and Hunter ID (0x1025C..0x1025F) at 0x10248..0x1025F.</summary>
    public const int AppearanceOffset = 0x10248;
    public const int AppearanceLength = 24;
    public const int HunterIdOffset = 0x1025C;

    /// <summary>
    /// 19-byte character name field at 0x10260..0x10272 (up to 18 content bytes + null terminator),
    /// followed by fixed marker byte 0x7D at 0x10273.
    /// ASCII in NA MH1 -> Shift-JIS (CP932) in MHG/JP MH1.
    /// </summary>
    public const int CharacterNameOffset = 0x10260;
    public const int CharacterNameFieldBytes = 19;
    public const int MaxCharacterNameContentBytes = 18;
    public const int NameTerminatorMarkerOffset = 0x10273;
    public const byte ExpectedNameTerminatorMarker = 0x7D;

    /// <summary>Hunter Rank Points (uint32 LE) at 0x10274..0x10277.</summary>
    public const int HunterRankPointsOffset = 0x10274;

    /// <summary>Zenny (uint32 LE) at 0x10278..0x1027B.</summary>
    public const int ZennyOffset = 0x10278;

    /// <summary>Playtime/points (3 bytes) at 0x1027C..0x1027E. Byte 0x1027F stays 0x40 from MHG donor.</summary>
    public const int PlaytimeOffset = 0x1027C;
    public const int PlaytimeLength = 3;
    public const int MhgPlaytimeFlagOffset = 0x1027F;

    /// <summary>Bit 4 (0x10) of byte 0x1027C indicates online/Hunter Rank data is active (checked by MHG SLPM_658.69 @ 0x0022AA2C).</summary>
    public const byte OnlineHunterRankFlagMask = 0x10;

    /// <summary>Progression / unlock flags at 0x10280..0x1029B (28 bytes).</summary>
    public const int QuestFlagsOffset = 0x10280;
    public const int QuestFlagsLength = 28;

    // -------------------------------------------------------------------------
    // Equipment Box, Item Box, Pouch, and Post-Box offsets
    // -------------------------------------------------------------------------

    public const int EquipmentBoxOffset = 0x1029C;
    public const int Mh1NaEquipmentBoxCapacity = 100;
    public const int Mh1JpEquipmentBoxCapacity = 64;
    public const int MhgEquipmentBoxCapacity = 300;

    public const int Mh1NaItemBoxOffset = 0x104F4;
    public const int Mh1NaItemBoxCapacity = 200;
    public const int Mh1JpItemBoxOffset = 0x1041C;
    public const int Mh1JpItemBoxCapacity = 100;
    public const int DefaultMhgItemBoxOffset = 0x109A4;
    public const int MhgItemBoxCapacity = 300;

    public const int Mh1JpPrePouchBlockOffset = 0x105AC;
    public const int Mh1JpPlaytimeSecondsOffset = 0x105CC;
    public const int Mh1JpHunterRankOffset = 0x105D3;
    public const int Mh1JpItemPouchOffset = 0x105D4;
    public const int Mh1JpEquippedWeaponOffset = 0x10624;
    public const int Mh1JpEquippedArmorIdsOffset = 0x1062A;
    public const int Mh1JpEquippedBoxIndicesOffset = 0x106AE;

    public const int Mh1NaPrePouchBlockOffset = 0x10814;
    public const int MhgPrePouchBlockOffset = 0x10E54;
    public const int PrePouchBlockLength = 0x102;
    public const int QuestClearBitfieldBytes = 32;
    public const int MaxImportedTownQuestBit = 50;
    public const int Mh1TownLaoShanQuestBit = 101;
    public const int MhgTownLaoShanQuestBit = 140;
    public const int Mh1NaPlaytimeSecondsOffset = 0x10834;
    public const int MhgPlaytimeSecondsOffset = 0x10E74;
    public const int Mh1NaHunterRankOffset = 0x1083B;
    public const int MhgHunterRankOffset = 0x10E7B;
    public const int Mh1NaItemPouchOffset = 0x1083C;
    public const int MhgItemPouchOffset = 0x10E7C;
    public const int ItemPouchCapacity = 20;
    public const int Mh1NaAmmoPouchOffset = 0x1083C;
    public const int Mh1NaEquippedWeaponOffset = 0x1088C;
    public const int Mh1NaEquippedGearOffset = 0x1088D;
    public const int Mh1NaEquippedArmorIdsOffset = 0x10892;
    public const int Mh1NaEquippedBoxIndicesOffset = 0x10916;
    public const int MhgEquippedWeaponOffset = 0x10ECC;
    public const int MhgEquippedArmorIdsOffset = 0x10ED2;
    public const int MhgItemBoxGuidesOffset = 0x10EEF;
    public const int MhgItemBoxSlotsPerPage = 100;
    public const int MhgEquippedBoxIndicesOffset = 0x10F56;

    public const int Mh1NaPostBoxOffset = 0x10F1C;
    public const int Mh1JpPostBoxOffset = 0x105CC;
    public const int MhgPostBoxOffset = 0x10E74;
    public const int PostBoxBodyCopyLength = 0xE2;
    public const int MhgPostBoxSentinelOffset = 0x10F58;
    public const int MhgPostBoxSentinelLength = 10;

    // -------------------------------------------------------------------------
    // Shoutouts (12 x 45-byte null-terminated strings)
    // -------------------------------------------------------------------------

    public const int Mh1NaShoutoutsOffset = 0x11730;
    public const int Mh1JpShoutoutsOffset = 0x10FF8;
    public const int MhgShoutoutsOffset = 0x12C78;
    public const int ShoutoutCount = 12;
    public const int ShoutoutSlotBytes = 45;
    public const int MaxShoutoutContentBytes = 44;

    /// <summary>NA MH1 promotional / unmapped item IDs start at 0x011A.</summary>
    public const ushort MinSuspectedNaPromotionalItemId = 0x011A;

    /// <summary>NA MH1 event item "Chrome Voucher" (0x011D), removed from both item box and pouch.</summary>
    public const ushort NaChromeVoucherItemId = 0x011D;

    // Verified JP MH1 (SLPM-65495) equipment ID bounds enforced by MHG Data Transfer (select.bin @ 0x00549D00).
    public const ushort Mh1JpMaxLegsId = 0x0043;
    public const ushort Mh1JpMaxHeadId = 0x004A;
    public const ushort Mh1JpMaxChestId = 0x004D;
    public const ushort Mh1JpMaxArmsId = 0x004C;
    public const ushort Mh1JpMaxWaistId = 0x0043;
    public const ushort Mh1JpMaxMeleeWeaponId = 0x00E9;
    public const ushort Mh1JpMaxBowgunId = 0x0019;

    // MH1W (SLUS-20896) exclusive weapon IDs relative to JP MH1 (Dual Blades are kept in MHG; GMR The Chrome Heart is removed).
    public const ushort MinNaDualBladesWeaponId = 0x00EA;
    public const ushort MaxNaDualBladesWeaponId = 0x0102;
    public const ushort NaGmrChromeHeartWeaponId = 0x0103;

    private static readonly Encoding ShiftJisEncoding;

    static Mh1ToMhgConverter()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ShiftJisEncoding = Encoding.GetEncoding(
            932,
            EncoderFallback.ReplacementFallback,
            DecoderFallback.ReplacementFallback);
    }

    /// <summary>
    /// Resolves the number of unlocked Item Box slots in an MHG save based on Organizer Guide (bit 0)
    /// and Backpacker Guide (bit 1) flags at <see cref="MhgItemBoxGuidesOffset"/> (100, 200, or 300).
    /// </summary>
    public static int GetUnlockedMhgItemBoxCapacity(ReadOnlySpan<byte> mhgPlaintext)
    {
        byte flags = mhgPlaintext[MhgItemBoxGuidesOffset];
        int pages = 1 + (flags & 0x01) + ((flags >> 1) & 0x01);
        return pages * MhgItemBoxSlotsPerPage;
    }

    /// <summary>
    /// Resolves the target save variant for a high-level <see cref="MhTransferMode"/> conversion path.
    /// </summary>
    public static SaveVariant ResolveTargetVariant(MhTransferMode mode) => mode switch
    {
        MhTransferMode.Direct => SaveVariant.Mhg,
        MhTransferMode.Import => SaveVariant.Mh1,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported transfer mode.")
    };

    /// <summary>
    /// Converts a decrypted MH1 save into an encrypted target payload and <see cref="Ps2SaveContainer"/>
    /// using a decrypted donor and its container (for icon.sys / .ico / directory metadata).
    /// </summary>
    public static Mh1ToMhgConversionResult Convert(
        DecryptedSave source,
        DecryptedSave mhgDonor,
        Ps2SaveContainer mhgDonorContainer,
        Mh1ToMhgConversionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(mhgDonor);
        ArgumentNullException.ThrowIfNull(mhgDonorContainer);

        options ??= new Mh1ToMhgConversionOptions();
        var targetLayout = MhSaveLayout.ResolveTarget(options, ShiftJisEncoding);

        if (mhgDonor.Variant != targetLayout.Variant)
        {
            throw new ArgumentException($"Donor save must be {targetLayout.Variant}, got {mhgDonor.Variant}.", nameof(mhgDonor));
        }

        ushort key = options.OutputEncryptionKey ?? (mhgDonor.Header.Key != 0 ? mhgDonor.Header.Key : targetLayout.DefaultKey);

        return Convert(
            source.PlaintextBody,
            source.Variant,
            mhgDonor.PlaintextBody,
            mhgDonorContainer,
            key,
            mhgDonor.TrailingBytes,
            options);
    }

    /// <summary>
    /// Converts raw MH1 plaintext into an encrypted target payload and <see cref="Ps2SaveContainer"/>.
    /// </summary>
    public static Mh1ToMhgConversionResult Convert(
        ReadOnlySpan<byte> sourcePlaintext,
        SaveVariant sourceVariant,
        ReadOnlySpan<byte> mhgDonorPlaintext,
        Ps2SaveContainer mhgDonorContainer,
        ushort outputKey = DefaultMhgEncryptionKey,
        ReadOnlySpan<byte> trailingBytes = default,
        Mh1ToMhgConversionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(mhgDonorContainer);
        options ??= new Mh1ToMhgConversionOptions();
        var targetLayout = MhSaveLayout.ResolveTarget(options, ShiftJisEncoding);

        var (targetPlaintext, report) = ConvertPlaintext(sourcePlaintext, sourceVariant, mhgDonorPlaintext, options);
        ushort effectiveKey = options.OutputEncryptionKey ?? outputKey;
        byte[] encrypted = SaveCipher.Encrypt(targetPlaintext, targetLayout.Variant, effectiveKey, trailingBytes);
        var container = BuildTargetContainer(mhgDonorContainer, encrypted, targetLayout.Variant);

        return new Mh1ToMhgConversionResult(
            MhgPlaintextBody: targetPlaintext,
            MhgEncryptedPayload: encrypted,
            MhgContainer: container,
            Report: report);
    }

    /// <summary>
    /// Converts a loaded MH1 <see cref="Ps2SaveContainer"/> into a complete target <see cref="Ps2SaveContainer"/>
    /// using a donor <see cref="Ps2SaveContainer"/> (such as one read from BISLPM-65869MHG.psu or BISLPM-65495MH.psu).
    /// </summary>
    public static Mh1ToMhgConversionResult ConvertContainer(
        Ps2SaveContainer sourceContainer,
        Ps2SaveContainer mhgDonorContainer,
        SaveVariant? sourceVariantOverride = null,
        Mh1ToMhgConversionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sourceContainer);
        ArgumentNullException.ThrowIfNull(mhgDonorContainer);

        options ??= new Mh1ToMhgConversionOptions();
        var targetLayout = MhSaveLayout.ResolveTarget(options, ShiftJisEncoding);

        var sourcePayloadFile = FindPayloadFile(sourceContainer, sourceVariantOverride);
        var donorPayloadFile = FindPayloadFile(mhgDonorContainer, targetLayout.Variant);

        var sourceDecrypted = SaveCipher.Decrypt(sourcePayloadFile.Data, sourceVariantOverride, sourcePayloadFile.Name);
        var donorDecrypted = SaveCipher.Decrypt(donorPayloadFile.Data, targetLayout.Variant, donorPayloadFile.Name);

        return Convert(sourceDecrypted, donorDecrypted, mhgDonorContainer, options);
    }

    /// <summary>
    /// Converts decrypted MH1 plaintext into decrypted target plaintext based on the provided donor template.
    /// </summary>
    public static (byte[] MhgPlaintextBody, ConversionReport Report) ConvertPlaintext(
        ReadOnlySpan<byte> sourcePlaintext,
        SaveVariant sourceVariant,
        ReadOnlySpan<byte> mhgDonorPlaintext,
        Mh1ToMhgConversionOptions? options = null)
    {
        options ??= new Mh1ToMhgConversionOptions();
        var sourceLayout = MhSaveLayout.ResolveSource(sourceVariant, ShiftJisEncoding);
        var targetLayout = MhSaveLayout.ResolveTarget(options, ShiftJisEncoding);

        ValidateLengthsAndOptions(sourcePlaintext.Length, mhgDonorPlaintext.Length, sourceLayout, targetLayout, options);

        byte[] dst = mhgDonorPlaintext.ToArray();
        var warnings = new List<string>();
        var unmapped = new List<UnmappedEntry>();

        // 1. Character core: timestamp, appearance/Hunter ID, character name (Shift-JIS), and Zenny.
        sourcePlaintext.Slice(TimestampOffset, TimestampLength).CopyTo(dst.AsSpan(TimestampOffset, TimestampLength));
        sourcePlaintext.Slice(AppearanceOffset, AppearanceLength).CopyTo(dst.AsSpan(AppearanceOffset, AppearanceLength));

        string sourceName = ReadFixedString(sourcePlaintext.Slice(CharacterNameOffset, CharacterNameFieldBytes), sourceLayout.TextEncoding);
        string targetName = WriteShiftJisFixedField(
            sourceName,
            dst.AsSpan(CharacterNameOffset, CharacterNameFieldBytes),
            MaxCharacterNameContentBytes,
            out bool nameTruncated,
            out bool nameHadReplacement);

        if (nameTruncated)
        {
            warnings.Add($"Character name '{sourceName}' exceeded {MaxCharacterNameContentBytes} Shift-JIS bytes and was truncated to '{targetName}'.");
        }

        if (nameHadReplacement)
        {
            warnings.Add($"Character name '{sourceName}' contained characters unmappable in Shift-JIS (CP932) and used replacement characters.");
        }

        dst[NameTerminatorMarkerOffset] = sourcePlaintext[NameTerminatorMarkerOffset] != 0
            ? sourcePlaintext[NameTerminatorMarkerOffset]
            : ExpectedNameTerminatorMarker;

        uint zenny = BinaryPrimitives.ReadUInt32LittleEndian(sourcePlaintext.Slice(ZennyOffset, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(ZennyOffset, 4), zenny);

        // 2. Quest/progression flags: keep clean donor bytes when SanitizeImportFlags is active for NA MH1.
        bool sanitizeNaFlags = sourceVariant == SaveVariant.Mh1Na && options.SanitizeImportFlags;
        if (!sanitizeNaFlags)
        {
            sourcePlaintext.Slice(PlaytimeOffset, PlaytimeLength).CopyTo(dst.AsSpan(PlaytimeOffset, PlaytimeLength));
            sourcePlaintext.Slice(QuestFlagsOffset, QuestFlagsLength).CopyTo(dst.AsSpan(QuestFlagsOffset, QuestFlagsLength));
        }

        // 3. Equipment Box & Item Box.
        var (equipRead, equipWritten, equipFiltered, slotMap) = EquipmentMapper.ConvertEquipmentBox(
            sourcePlaintext,
            sourceLayout,
            dst,
            targetLayout,
            options,
            unmapped,
            warnings);

        var (itemRead, itemWritten, itemFiltered, boxZennyRefund) = ItemMapper.ConvertItemBox(
            sourcePlaintext,
            sourceLayout,
            dst,
            targetLayout,
            options,
            unmapped,
            warnings);

        ulong totalZennyRefund = boxZennyRefund;

        // 4. Pre-pouch block (playtime seconds, item pouch, equipped stats).
        if (options.CopyPostBoxBlock)
        {
            CopyPrePouchState(sourcePlaintext, sourceLayout, dst, targetLayout, sanitizeNaFlags);

            if (options.ClearItemPouch)
            {
                dst.AsSpan(targetLayout.ItemPouchOffset, ItemPouchCapacity * ItemEntry.SizeBytes).Clear();
                warnings.Add("Cleared item pouch entries per conversion options.");
            }
            else
            {
                totalZennyRefund += ItemMapper.ConvertItemPouch(
                    sourcePlaintext,
                    sourceLayout,
                    dst,
                    targetLayout,
                    options,
                    unmapped,
                    warnings);
            }
        }

        // 4b. Hunter Rank & Hunter Rank Points (matching MHG Data Transfer).
        var (sourceHr, targetHr, sourceHrp, targetHrp) = TransferHunterRankAndPoints(
            sourcePlaintext,
            sourceLayout,
            mhgDonorPlaintext,
            dst,
            targetLayout,
            warnings);

        // 4c. 1*-3* Town quest clears (resetting Town at 4*, while Village progress starts fresh).
        int townQuestsCleared = TransferTownQuestClears(sourcePlaintext, sourceLayout, dst, targetLayout);

        if (totalZennyRefund > 0)
        {
            ulong updatedZenny = Math.Min(MhgTransferTable.MaxZenny, (ulong)zenny + totalZennyRefund);
            warnings.Add($"MHG Data Transfer item conversion added {totalZennyRefund}z (Zenny: {zenny} -> {updatedZenny}).");
            zenny = (uint)updatedZenny;
            BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(ZennyOffset, 4), zenny);
        }

        // 5. Active equipped gear & shoutouts.
        EquipmentMapper.MapEquippedGearToTarget(sourcePlaintext, sourceLayout, dst, targetLayout, slotMap, warnings);

        int shoutoutsConverted = options.CopyShoutouts
            ? ConvertShoutouts(sourcePlaintext, sourceLayout.ShoutoutsOffset, sourceLayout.TextEncoding, dst, targetLayout.ShoutoutsOffset, warnings)
            : 0;

        if (targetLayout.Variant == SaveVariant.Mhg)
        {
            warnings.Add(
                "Note: Village quest progress starts fresh in MHG; cleared 1*-3* Town quests carry over (Town resets at 4*).");
        }

        var report = new ConversionReport(
            SourceVariant: sourceVariant,
            SourceCharacterName: sourceName,
            TargetCharacterName: targetName,
            CharacterNameTruncated: nameTruncated,
            Zenny: zenny,
            EquipmentEntriesRead: equipRead,
            EquipmentEntriesWritten: equipWritten,
            EquipmentEntriesFiltered: equipFiltered,
            ItemBoxEntriesRead: itemRead,
            ItemBoxEntriesWritten: itemWritten,
            ItemBoxEntriesFiltered: itemFiltered,
            ShoutoutsConverted: shoutoutsConverted,
            UnmappedEntries: unmapped,
            Warnings: warnings,
            SourceHunterRank: sourceHr,
            TargetHunterRank: targetHr,
            SourceHunterRankPoints: sourceHrp,
            TargetHunterRankPoints: targetHrp,
            TownQuestsCleared: townQuestsCleared);

        return (dst, report);
    }

    /// <summary>
    /// Builds a complete MHG <see cref="Ps2SaveContainer"/> (<c>BISLPM-65869MHG</c>).
    /// </summary>
    public static Ps2SaveContainer BuildMhgContainer(Ps2SaveContainer donorContainer, byte[] encryptedMhgPayload)
        => BuildTargetContainer(donorContainer, encryptedMhgPayload, SaveVariant.Mhg);

    /// <summary>
    /// Builds a complete target <see cref="Ps2SaveContainer"/> (<c>BISLPM-65869MHG</c> or <c>BISLPM-65495MH</c>)
    /// preserving the donor's icons and directory metadata while replacing the save payload.
    /// </summary>
    public static Ps2SaveContainer BuildTargetContainer(
        Ps2SaveContainer donorContainer,
        byte[] encryptedPayload,
        SaveVariant targetVariant)
    {
        ArgumentNullException.ThrowIfNull(donorContainer);
        ArgumentNullException.ThrowIfNull(encryptedPayload);

        var (dirName, payloadName) = targetVariant switch
        {
            SaveVariant.Mhg => (MhgDirectoryName, MhgPayloadFileName),
            SaveVariant.Mh1 => (Mh1JpDirectoryName, Mh1JpPayloadFileName),
            _ => throw new ArgumentOutOfRangeException(nameof(targetVariant), targetVariant, "Unsupported target variant.")
        };

        var decryptedCheck = SaveCipher.Decrypt(encryptedPayload, targetVariant, payloadName);
        if (!decryptedCheck.ChecksumValid)
        {
            throw new ArgumentException($"Encrypted {targetVariant} payload failed checksum verification.", nameof(encryptedPayload));
        }

        var files = new List<Ps2SaveFile>(donorContainer.Files.Count + 1);
        bool replacedPayload = false;

        foreach (var file in donorContainer.Files)
        {
            if (IsTargetPayloadFile(file, payloadName, targetVariant))
            {
                if (!replacedPayload)
                {
                    files.Add(file with { Name = payloadName, Data = encryptedPayload.ToArray() });
                    replacedPayload = true;
                }
            }
            else
            {
                files.Add(file with { Data = file.Data.ToArray() });
            }
        }

        if (!replacedPayload)
        {
            files.Insert(0, new Ps2SaveFile(
                Name: payloadName,
                Data: encryptedPayload.ToArray(),
                Mode: Ps2DirEntry.DefaultFileMode,
                Created: donorContainer.Created,
                Modified: donorContainer.Modified));
        }

        return donorContainer with { DirectoryName = dirName, Files = files };
    }

    private static void CopyPrePouchState(
        ReadOnlySpan<byte> sourcePlaintext,
        MhSaveLayout sourceLayout,
        byte[] dst,
        MhSaveLayout targetLayout,
        bool sanitizeNaFlags)
    {
        if (sanitizeNaFlags)
        {
            // Copy only known compatible pre-pouch slices (playtime seconds + equipped gear/stats),
            // preserving clean donor unknown counters and Hunter Rank (handled separately).
            const int PlaytimeRelOffset = 0x20;
            const int EquippedStatsRelOffset = 0x78;
            const int EquippedStatsLength = 0x24;

            sourcePlaintext.Slice(sourceLayout.PrePouchBlockOffset + PlaytimeRelOffset, 4)
                .CopyTo(dst.AsSpan(targetLayout.PrePouchBlockOffset + PlaytimeRelOffset, 4));
            sourcePlaintext.Slice(sourceLayout.PrePouchBlockOffset + EquippedStatsRelOffset, EquippedStatsLength)
                .CopyTo(dst.AsSpan(targetLayout.PrePouchBlockOffset + EquippedStatsRelOffset, EquippedStatsLength));
            return;
        }

        byte donorGuides = dst[MhgItemBoxGuidesOffset];
        sourcePlaintext.Slice(sourceLayout.PrePouchBlockOffset, PrePouchBlockLength)
            .CopyTo(dst.AsSpan(targetLayout.PrePouchBlockOffset, PrePouchBlockLength));
        if (targetLayout.Variant == SaveVariant.Mhg)
        {
            dst[MhgItemBoxGuidesOffset] = donorGuides;
        }
    }

    private static (byte SourceHr, byte TargetHr, uint SourceHrp, uint TargetHrp) TransferHunterRankAndPoints(
        ReadOnlySpan<byte> sourcePlaintext,
        MhSaveLayout sourceLayout,
        ReadOnlySpan<byte> donorPlaintext,
        byte[] dst,
        MhSaveLayout targetLayout,
        List<string> warnings)
    {
        byte sourceHr = sourcePlaintext[sourceLayout.HunterRankOffset];
        uint sourceHrp = BinaryPrimitives.ReadUInt32LittleEndian(sourcePlaintext.Slice(HunterRankPointsOffset, 4));
        bool sourceHasOnlineHrFlag = (sourcePlaintext[PlaytimeOffset] & OnlineHunterRankFlagMask) != 0;

        if (sourceHr == 0 && sourceHrp == 0 && !sourceHasOnlineHrFlag)
        {
            // Offline-only source save: preserve donor's initial HR byte and keep HRP/online bit cleared.
            dst[targetLayout.HunterRankOffset] = donorPlaintext[targetLayout.HunterRankOffset];
            dst.AsSpan(HunterRankPointsOffset, 4).Clear();
            return (0, 0, 0, 0);
        }

        if (targetLayout.Variant == SaveVariant.Mhg)
        {
            var (targetHr, targetHrp) = MhgTransferTable.ComputeImportedHunterRank(sourceHr);
            dst[targetLayout.HunterRankOffset] = targetHr;
            BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(HunterRankPointsOffset, 4), targetHrp);

            if (sourceHasOnlineHrFlag || targetHr > 1)
            {
                dst[PlaytimeOffset] |= OnlineHunterRankFlagMask;
            }

            if (sourceHr > MhgTransferTable.MaxImportedHunterRank)
            {
                warnings.Add(
                    $"MHG Data Transfer caps imported Hunter Rank at HR {targetHr} (HR {sourceHr} / {sourceHrp:N0} HRP -> HR {targetHr} / {targetHrp:N0} HRP).");
            }
            else if (targetHr > 0 && sourceHrp != targetHrp)
            {
                warnings.Add(
                    $"MHG Data Transfer set Hunter Rank to HR {targetHr} with base MHG HRP ({sourceHrp:N0} -> {targetHrp:N0} HRP).");
            }

            return (sourceHr, targetHr, sourceHrp, targetHrp);
        }

        // JP MH1 import target: preserve MH1 HR & HRP so MHG's Data Transfer menu performs the official cap/HRP conversion.
        byte importTargetHr = sourceHr > 0 ? sourceHr : donorPlaintext[targetLayout.HunterRankOffset];
        dst[targetLayout.HunterRankOffset] = importTargetHr;
        BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(HunterRankPointsOffset, 4), sourceHrp);

        if (sourceHasOnlineHrFlag || sourceHr > 1)
        {
            dst[PlaytimeOffset] |= OnlineHunterRankFlagMask;
        }

        return (sourceHr, importTargetHr, sourceHrp, sourceHrp);
    }

    private static int TransferTownQuestClears(
        ReadOnlySpan<byte> sourcePlaintext,
        MhSaveLayout sourceLayout,
        byte[] dst,
        MhSaveLayout targetLayout)
    {
        dst.AsSpan(targetLayout.PrePouchBlockOffset, QuestClearBitfieldBytes).Clear();

        int cleared = 0;
        for (int bit = 1; bit <= MaxImportedTownQuestBit; bit++)
        {
            if (ReadQuestClearBit(sourcePlaintext, sourceLayout.PrePouchBlockOffset, bit))
            {
                SetQuestClearBit(dst, targetLayout.PrePouchBlockOffset, bit);
                cleared++;
            }
        }

        if (ReadQuestClearBit(sourcePlaintext, sourceLayout.PrePouchBlockOffset, Mh1TownLaoShanQuestBit))
        {
            int targetLaoShanBit = targetLayout.Variant == SaveVariant.Mhg
                ? MhgTownLaoShanQuestBit
                : Mh1TownLaoShanQuestBit;
            SetQuestClearBit(dst, targetLayout.PrePouchBlockOffset, targetLaoShanBit);
            cleared++;
        }

        return cleared;
    }

    private static bool ReadQuestClearBit(ReadOnlySpan<byte> plaintext, int bitfieldOffset, int bitIndex)
    {
        int byteOffset = bitfieldOffset + (bitIndex >> 3);
        int bitMask = 1 << (bitIndex & 7);
        return (plaintext[byteOffset] & bitMask) != 0;
    }

    private static void SetQuestClearBit(Span<byte> plaintext, int bitfieldOffset, int bitIndex)
    {
        int byteOffset = bitfieldOffset + (bitIndex >> 3);
        int bitMask = 1 << (bitIndex & 7);
        plaintext[byteOffset] |= (byte)bitMask;
    }

    private static int ConvertShoutouts(
        ReadOnlySpan<byte> sourcePlaintext,
        int sourceOffset,
        Encoding sourceEncoding,
        byte[] dst,
        int targetOffset,
        List<string> warnings)
    {
        int converted = 0;

        for (int i = 0; i < ShoutoutCount; i++)
        {
            string text = ReadFixedString(
                sourcePlaintext.Slice(sourceOffset + i * ShoutoutSlotBytes, ShoutoutSlotBytes),
                sourceEncoding);

            string written = WriteShiftJisFixedField(
                text,
                dst.AsSpan(targetOffset + i * ShoutoutSlotBytes, ShoutoutSlotBytes),
                MaxShoutoutContentBytes,
                out bool truncated,
                out bool hadReplacement);

            if (!string.IsNullOrEmpty(text))
            {
                converted++;
            }

            if (truncated)
            {
                warnings.Add($"Shoutout {i + 1} exceeded {MaxShoutoutContentBytes} Shift-JIS bytes and was truncated to '{written}'.");
            }

            if (hadReplacement)
            {
                warnings.Add($"Shoutout {i + 1} contained characters unmappable in Shift-JIS (CP932) and used replacement characters.");
            }
        }

        return converted;
    }

    private static string ReadFixedString(ReadOnlySpan<byte> field, Encoding encoding)
    {
        int nullIdx = field.IndexOf((byte)0);
        ReadOnlySpan<byte> content = nullIdx >= 0 ? field[..nullIdx] : field;
        return content.IsEmpty ? string.Empty : encoding.GetString(content);
    }

    private static string WriteShiftJisFixedField(
        string text,
        Span<byte> destination,
        int maxContentBytes,
        out bool truncated,
        out bool hadReplacement)
    {
        destination.Clear();
        truncated = false;
        hadReplacement = false;

        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        int writtenBytes = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(text);

        while (enumerator.MoveNext())
        {
            string element = enumerator.GetTextElement();
            byte[] encoded = ShiftJisEncoding.GetBytes(element);

            if (element != "?" && encoded.Length == 1 && encoded[0] == (byte)'?')
            {
                hadReplacement = true;
            }

            if (writtenBytes + encoded.Length > maxContentBytes)
            {
                truncated = true;
                break;
            }

            encoded.CopyTo(destination.Slice(writtenBytes, encoded.Length));
            writtenBytes += encoded.Length;
            builder.Append(element);
        }

        return builder.ToString();
    }

    private static Ps2SaveFile FindPayloadFile(Ps2SaveContainer container, SaveVariant? variantHint)
    {
        foreach (var file in container.Files)
        {
            if (file.Data.Length < SaveHeader.HeaderSizeBytes || !SaveCipher.ReadHeader(file.Data).HasValidConstants)
            {
                continue;
            }

            var detected = SaveCipher.DetectVariant(file.Data, file.Name);
            if (variantHint.HasValue)
            {
                if (detected == variantHint.Value || detected == SaveVariant.Unknown)
                {
                    return file;
                }
            }
            else if (detected != SaveVariant.Unknown)
            {
                return file;
            }
        }

        throw new InvalidDataException($"No Monster Hunter save payload found in container '{container.DirectoryName}'.");
    }

    private static bool IsTargetPayloadFile(Ps2SaveFile file, string payloadFileName, SaveVariant targetVariant)
        => string.Equals(file.Name, payloadFileName, StringComparison.OrdinalIgnoreCase)
           || (file.Data.Length >= SaveHeader.HeaderSizeBytes && SaveCipher.DetectVariant(file.Data, file.Name) == targetVariant);

    private static void ValidateLengthsAndOptions(
        int sourceLength,
        int donorLength,
        MhSaveLayout sourceLayout,
        MhSaveLayout targetLayout,
        Mh1ToMhgConversionOptions options)
    {
        int expectedSourceBytes = SaveCipher.GetTotalBodyBytes(sourceLayout.Variant);
        if (sourceLength != expectedSourceBytes)
        {
            throw new ArgumentException(
                $"Source plaintext length {sourceLength} does not match expected {expectedSourceBytes} bytes for {sourceLayout.Variant}.",
                nameof(sourceLength));
        }

        int expectedTargetBytes = SaveCipher.GetTotalBodyBytes(targetLayout.Variant);
        if (donorLength != expectedTargetBytes)
        {
            throw new ArgumentException(
                $"Donor plaintext length {donorLength} does not match expected {expectedTargetBytes} bytes for {targetLayout.Variant}.",
                nameof(donorLength));
        }

        if (targetLayout.EquipmentBoxCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Target equipment box capacity must be positive.");
        }

        if (targetLayout.ItemBoxCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Target item box capacity must be positive.");
        }

        int equipEnd = EquipmentBoxOffset + targetLayout.EquipmentBoxCapacity * EquipmentEntry.SizeBytes;
        int itemEnd = targetLayout.ItemBoxOffset + targetLayout.ItemBoxCapacity * ItemEntry.SizeBytes;

        if (targetLayout.ItemBoxOffset < equipEnd)
        {
            throw new ArgumentException(
                $"Target item box offset 0x{targetLayout.ItemBoxOffset:X} overlaps equipment box ending at 0x{equipEnd:X}.",
                nameof(options));
        }

        if (itemEnd > targetLayout.PrePouchBlockOffset)
        {
            throw new ArgumentException(
                $"Target item box ending at 0x{itemEnd:X} overlaps pre-pouch block at 0x{targetLayout.PrePouchBlockOffset:X}.",
                nameof(options));
        }
    }
}
