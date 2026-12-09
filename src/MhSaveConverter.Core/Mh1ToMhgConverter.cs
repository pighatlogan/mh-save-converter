using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace MhSaveConverter.Core;

/// <summary>
/// 6-byte equipment box entry stored at 0x1029C in PS2 MH1 and MHG saves:
/// [byte Flags, byte Type, ushort Id (LE), ushort Extra (LE)].
/// </summary>
public readonly record struct EquipmentEntry(
    byte Flags,
    byte Type,
    ushort Id,
    ushort Extra)
{
    public const int SizeBytes = 6;

    public bool IsEmpty => Flags == 0 && Type == 0 && Id == 0 && Extra == 0;

    /// <summary>
    /// Equipment type codes observed in real NA MH1 / JP MH1 / JP MHG saves:
    /// 0x00=Legs, 0x02=Waist, 0x03=Head, 0x04=Chest, 0x05=Arms, 0x06=Melee Weapon, 0x07=Bowgun.
    /// </summary>
    public bool HasKnownMh1Type => Type is 0x00 or 0x02 or 0x03 or 0x04 or 0x05 or 0x06 or 0x07;

    public static EquipmentEntry Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < SizeBytes)
        {
            throw new InvalidDataException($"Equipment entry requires {SizeBytes} bytes, got {data.Length}.");
        }

        return new EquipmentEntry(
            Flags: data[0],
            Type: data[1],
            Id: BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2, 2)),
            Extra: BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(4, 2)));
    }

    public void Write(Span<byte> destination)
    {
        if (destination.Length < SizeBytes)
        {
            throw new ArgumentException($"Destination requires at least {SizeBytes} bytes.", nameof(destination));
        }

        destination[0] = Flags;
        destination[1] = Type;
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), Id);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4, 2), Extra);
    }
}

/// <summary>
/// 4-byte item box / pouch entry: [ushort Id (LE), ushort Quantity (LE)].
/// </summary>
public readonly record struct ItemEntry(
    ushort Id,
    ushort Quantity)
{
    public const int SizeBytes = 4;

    public bool IsEmpty => Id == 0 && Quantity == 0;

    public static ItemEntry Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < SizeBytes)
        {
            throw new InvalidDataException($"Item entry requires {SizeBytes} bytes, got {data.Length}.");
        }

        return new ItemEntry(
            Id: BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0, 2)),
            Quantity: BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2, 2)));
    }

    public void Write(Span<byte> destination)
    {
        if (destination.Length < SizeBytes)
        {
            throw new ArgumentException($"Destination requires at least {SizeBytes} bytes.", nameof(destination));
        }

        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0, 2), Id);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), Quantity);
    }
}

/// <summary>
/// Records an equipment or item entry that was skipped, filtered, or could not be mapped cleanly during conversion.
/// </summary>
public sealed record UnmappedEntry(
    string Category,
    int SourceSlot,
    ushort Id,
    byte? EquipmentType,
    ushort QuantityOrExtra,
    string Reason);

/// <summary>
/// Structured summary of an MH1 -> MHG save conversion.
/// </summary>
public sealed record ConversionReport(
    SaveVariant SourceVariant,
    string SourceCharacterName,
    string TargetCharacterName,
    bool CharacterNameTruncated,
    uint Zenny,
    int EquipmentEntriesRead,
    int EquipmentEntriesWritten,
    int EquipmentEntriesFiltered,
    int ItemBoxEntriesRead,
    int ItemBoxEntriesWritten,
    int ItemBoxEntriesFiltered,
    int ShoutoutsConverted,
    IReadOnlyList<UnmappedEntry> UnmappedEntries,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Configurable options for MH1 -> MHG (or NA MH1 -> JP MH1) conversion.
/// </summary>
/// <summary>
/// High-level conversion paths supported by the converter.
/// </summary>
public enum MhTransferMode
{
    /// <summary>
    /// Converts directly into a Monster Hunter G save (<c>BISLPM-65869MHG</c>).
    /// </summary>
    Direct,

    /// <summary>
    /// Converts into a Japanese Monster Hunter 1 save (<c>BISLPM-65495MH</c>) for MHG's in-game Data Transfer menu.
    /// </summary>
    Import
}

public sealed record Mh1ToMhgConversionOptions(
    bool FilterNaPromotionalEntries = true,
    int MhgEquipmentBoxCapacity = Mh1ToMhgConverter.MhgEquipmentBoxCapacity,
    int MhgItemBoxOffset = Mh1ToMhgConverter.DefaultMhgItemBoxOffset,
    int MhgItemBoxCapacity = Mh1ToMhgConverter.MhgItemBoxCapacity,
    bool CopyShoutouts = true,
    bool CopyPostBoxBlock = true,
    ushort? OutputEncryptionKey = null,
    IReadOnlySet<ushort>? AdditionalBlockedItemIds = null,
    IReadOnlySet<(byte Type, ushort Id)>? AdditionalBlockedEquipment = null,
    SaveVariant TargetVariant = SaveVariant.Mhg,
    bool SanitizeImportFlags = true,
    bool ClearItemPouch = false);

/// <summary>
/// Complete output of converting an MH1 save into a JP Monster Hunter G save.
/// </summary>
public sealed record Mh1ToMhgConversionResult(
    byte[] MhgPlaintextBody,
    byte[] MhgEncryptedPayload,
    Ps2SaveContainer MhgContainer,
    ConversionReport Report);

/// <summary>
/// Converts North American MH1 (<see cref="SaveVariant.Mh1Na"/>) or Japanese MH1 (<see cref="SaveVariant.Mh1"/>)
/// saves into Japanese Monster Hunter G (<see cref="SaveVariant.Mhg"/>) saves using an MHG donor template.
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

    /// <summary>Build tag at 0x10200..0x1020D ("04112108391000" in MHG). Preserved from MHG donor.</summary>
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
    /// ASCII in NA MH1 -> Shift-JIS (CP932) in MHG.
    /// </summary>
    public const int CharacterNameOffset = 0x10260;
    public const int CharacterNameFieldBytes = 19;
    public const int MaxCharacterNameContentBytes = 18;
    public const int NameTerminatorMarkerOffset = 0x10273;
    public const byte ExpectedNameTerminatorMarker = 0x7D;

    /// <summary>Zenny (uint32 LE) at 0x10278..0x1027B.</summary>
    public const int ZennyOffset = 0x10278;

    /// <summary>Playtime/points (3 bytes) at 0x1027C..0x1027E. Byte 0x1027F stays 0x40 from MHG donor.</summary>
    public const int PlaytimeOffset = 0x1027C;
    public const int PlaytimeLength = 3;
    public const int MhgPlaytimeFlagOffset = 0x1027F;

    /// <summary>Progression / unlock flags at 0x10280..0x1029B (28 bytes).</summary>
    public const int QuestFlagsOffset = 0x10280;
    public const int QuestFlagsLength = 28;

    // -------------------------------------------------------------------------
    // Equipment Box, Item Box, Pouch, and Post-Box offsets
    // -------------------------------------------------------------------------

    /// <summary>
    /// Equipment Box starts at 0x1029C in NA MH1, JP MH1, and JP MHG (6-byte entries).
    /// - NA MH1 (BASLUS-20896MH): 100 slots (0x1029C..0x104F3 = 600 bytes)
    /// - JP MH1 (BISLPM-65495MH): 64 slots (0x1029C..0x1041B = 384 bytes)
    /// - JP MHG (BISLPM-65869MHG): 300 slots (0x1029C..0x109A3 = 1,800 bytes)
    /// </summary>
    public const int EquipmentBoxOffset = 0x1029C;
    public const int Mh1NaEquipmentBoxCapacity = 100;
    public const int Mh1JpEquipmentBoxCapacity = 64;
    public const int MhgEquipmentBoxCapacity = 300;

    /// <summary>
    /// Item Box mapping (4-byte entries: [ushort Id, ushort Quantity]):
    /// - NA MH1: 0x104F4..0x10813 (200 slots = 800 bytes), immediately after 100-slot equipment box (600 bytes).
    /// - JP MH1: 0x1041C..0x105AB (100 slots = 400 bytes), immediately after 64-slot equipment box (384 bytes)
    ///   and 0x20 bytes before Playtime at 0x105CC (matching NA MH1's 0x268-byte offset shift).
    /// - JP MHG: 0x109A4..0x10E53 (300 slots = 1,200 bytes), immediately after 300-slot equipment box (1,800 bytes)
    ///   and 0x20 bytes before Playtime at 0x10E74.
    /// </summary>
    public const int Mh1NaItemBoxOffset = 0x104F4;
    public const int Mh1NaItemBoxCapacity = 200;
    public const int Mh1JpItemBoxOffset = 0x1041C;
    public const int Mh1JpItemBoxCapacity = 100;
    public const int DefaultMhgItemBoxOffset = 0x109A4;
    public const int MhgItemBoxCapacity = 300;

    public const int Mh1JpPrePouchBlockOffset = 0x105AC;
    public const int Mh1JpPlaytimeSecondsOffset = 0x105CC;
    public const int Mh1JpItemPouchOffset = 0x105D4;
    public const int Mh1JpEquippedWeaponOffset = 0x10624;
    public const int Mh1JpEquippedArmorIdsOffset = 0x1062A;
    public const int Mh1JpEquippedBoxIndicesOffset = 0x106AE;

    /// <summary>
    /// Observed NA MH1 / MHG pre-pouch, playtime, pouch, and equipped state offsets (MHG = NA + 0x640):
    /// - NA 0x10814..0x10915 (258 bytes) <-> MHG 0x10E54..0x10F55:
    ///   - Playtime (uint32 LE seconds): NA 0x10834 <-> MHG 0x10E74 (verified live: incremented +443s during play)
    ///   - Item Pouch (20 x 4-byte [ushort Id, ushort Qty]): NA 0x1083C <-> MHG 0x10E7C (verified live: 20z purchase wrote 0x0081 qty 1)
    ///   - Active equipped weapon (6-byte EquipmentEntry, Flags=0x00): NA 0x1088C <-> MHG 0x10ECC
    ///   - Active equipped armor IDs [Legs, Head, Chest, Arms, Waist] (5 bytes): NA 0x10892 <-> MHG 0x10ED2
    /// - Active equipped equipment box slot indices [Weapon, Legs, Head, Chest, Arms, Waist]:
    ///   - NA 0x10916..0x1091B (6 x byte, 0xFF=none) <-> MHG 0x10F56..0x10F61 (6 x uint16 LE, 0xFFFF=none)
    /// </summary>
    public const int Mh1NaPrePouchBlockOffset = 0x10814;
    public const int MhgPrePouchBlockOffset = 0x10E54;
    public const int PrePouchBlockLength = 0x102; // 258 bytes (0x10814..0x10915 -> 0x10E54..0x10F55)
    public const int Mh1NaPlaytimeSecondsOffset = 0x10834;
    public const int MhgPlaytimeSecondsOffset = 0x10E74;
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
    public const int MhgEquippedBoxIndicesOffset = 0x10F56;

    /// <summary>
    /// JP MH1 post-box block (0x105CC..0x106AD = 226 bytes) maps to MHG 0x10E74..0x10F55.
    /// </summary>
    public const int Mh1NaPostBoxOffset = 0x10F1C;
    public const int Mh1JpPostBoxOffset = 0x105CC;
    public const int MhgPostBoxOffset = 0x10E74;
    public const int PostBoxBodyCopyLength = 0xE2; // 226 bytes (0x105CC..0x106AD)
    public const int MhgPostBoxSentinelOffset = 0x10F58;
    public const int MhgPostBoxSentinelLength = 10;

    // -------------------------------------------------------------------------
    // Shoutouts (12 x 45-byte null-terminated strings)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Shoutout table: 12 entries x 45 bytes (0x2D stride; max 44 content bytes + null terminator).
    /// - NA MH1: 0x11730..0x1194B (ASCII -> Shift-JIS CP932)
    /// - JP MH1: 0x10FF8..0x11213 (Shift-JIS CP932)
    /// - JP MHG: 0x12C78..0x12E93 (Shift-JIS CP932)
    /// </summary>
    public const int Mh1NaShoutoutsOffset = 0x11730;
    public const int Mh1JpShoutoutsOffset = 0x10FF8;
    public const int MhgShoutoutsOffset = 0x12C78;
    public const int ShoutoutCount = 12;
    public const int ShoutoutSlotBytes = 45;
    public const int MaxShoutoutContentBytes = 44;

    /// <summary>
    /// Item IDs >= 0x011A in NA MH1 (observed 0x011A qty 99 in slot 53 of primary character and
    /// 0x011B qty 1 in slot 135 of secondary character in BASLUS-20896MH.plain.bin) sit beyond the
    /// core 0x0001..0x0101 MH1 item range and have no verified JP counterpart mapping.
    /// </summary>
    public const ushort MinSuspectedNaPromotionalItemId = 0x011A;

    // Verified JP MH1 (SLPM-65495) equipment ID bounds enforced by MHG Data Transfer (SLPM_658.69 @ 0x00549D00).
    public const ushort Mh1JpMaxLegsId = 0x0043;
    public const ushort Mh1JpMaxHeadId = 0x004A;
    public const ushort Mh1JpMaxChestId = 0x004D;
    public const ushort Mh1JpMaxArmsId = 0x004C;
    public const ushort Mh1JpMaxWaistId = 0x0043;
    public const ushort Mh1JpMaxMeleeWeaponId = 0x00E9;
    public const ushort Mh1JpMaxBowgunId = 0x0019;

    // MH1W (SLUS-20896) exclusive weapon IDs relative to JP MH1 (verified against MHG SLPM_658.69 tables).
    public const ushort MinNaDualBladesWeaponId = 0x00EA;
    public const ushort MaxNaDualBladesWeaponId = 0x0102;
    public const ushort NaGmrChromeHeartWeaponId = 0x0103;
    public const ushort MhgGBladeWeaponId = 0x0103;

    private static readonly Encoding ShiftJisEncoding;

    static Mh1ToMhgConverter()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ShiftJisEncoding = Encoding.GetEncoding(
            932,
            EncoderFallback.ReplacementFallback,
            DecoderFallback.ReplacementFallback);
    }

    private sealed record TargetLayout(
        SaveVariant Variant,
        string DirectoryName,
        string PayloadFileName,
        ushort DefaultKey,
        int EquipmentBoxCapacity,
        int ItemBoxOffset,
        int ItemBoxCapacity,
        int PrePouchBlockOffset,
        int ItemPouchOffset,
        int EquippedWeaponOffset,
        int EquippedArmorIdsOffset,
        int EquippedBoxIndicesOffset,
        bool EquippedBoxIndicesAreUInt16,
        int ShoutoutsOffset);

    /// <summary>
    /// Resolves the target save variant for a high-level <see cref="MhTransferMode"/> conversion path.
    /// </summary>
    public static SaveVariant ResolveTargetVariant(MhTransferMode mode) => mode switch
    {
        MhTransferMode.Direct => SaveVariant.Mhg,
        MhTransferMode.Import => SaveVariant.Mh1,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported transfer mode.")
    };

    private static TargetLayout ResolveTargetLayout(Mh1ToMhgConversionOptions options) => options.TargetVariant switch
    {
        SaveVariant.Mhg => new TargetLayout(
            Variant: SaveVariant.Mhg,
            DirectoryName: MhgDirectoryName,
            PayloadFileName: MhgPayloadFileName,
            DefaultKey: DefaultMhgEncryptionKey,
            EquipmentBoxCapacity: options.MhgEquipmentBoxCapacity,
            ItemBoxOffset: options.MhgItemBoxOffset,
            ItemBoxCapacity: options.MhgItemBoxCapacity,
            PrePouchBlockOffset: MhgPrePouchBlockOffset,
            ItemPouchOffset: MhgItemPouchOffset,
            EquippedWeaponOffset: MhgEquippedWeaponOffset,
            EquippedArmorIdsOffset: MhgEquippedArmorIdsOffset,
            EquippedBoxIndicesOffset: MhgEquippedBoxIndicesOffset,
            EquippedBoxIndicesAreUInt16: true,
            ShoutoutsOffset: MhgShoutoutsOffset),
        SaveVariant.Mh1 => new TargetLayout(
            Variant: SaveVariant.Mh1,
            DirectoryName: Mh1JpDirectoryName,
            PayloadFileName: Mh1JpPayloadFileName,
            DefaultKey: DefaultMh1JpEncryptionKey,
            EquipmentBoxCapacity: Mh1JpEquipmentBoxCapacity,
            ItemBoxOffset: Mh1JpItemBoxOffset,
            ItemBoxCapacity: Mh1JpItemBoxCapacity,
            PrePouchBlockOffset: Mh1JpPrePouchBlockOffset,
            ItemPouchOffset: Mh1JpItemPouchOffset,
            EquippedWeaponOffset: Mh1JpEquippedWeaponOffset,
            EquippedArmorIdsOffset: Mh1JpEquippedArmorIdsOffset,
            EquippedBoxIndicesOffset: Mh1JpEquippedBoxIndicesOffset,
            EquippedBoxIndicesAreUInt16: false,
            ShoutoutsOffset: Mh1JpShoutoutsOffset),
        _ => throw new ArgumentOutOfRangeException(
            nameof(options),
            options.TargetVariant,
            $"Unsupported conversion target {options.TargetVariant}. Use {SaveVariant.Mhg} or {SaveVariant.Mh1}.")
    };

    /// <summary>
    /// Converts a decrypted MH1 save (<see cref="SaveVariant.Mh1Na"/> or <see cref="SaveVariant.Mh1"/>)
    /// into a complete encrypted target payload and <see cref="Ps2SaveContainer"/> using a decrypted donor
    /// and its donor container (for icon.sys / .ico / directory metadata).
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
        var layout = ResolveTargetLayout(options);

        if (mhgDonor.Variant != layout.Variant)
        {
            throw new ArgumentException($"Donor save must be {layout.Variant}, got {mhgDonor.Variant}.", nameof(mhgDonor));
        }

        ushort key = options.OutputEncryptionKey ?? (mhgDonor.Header.Key != 0 ? mhgDonor.Header.Key : layout.DefaultKey);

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
        var layout = ResolveTargetLayout(options);

        var (targetPlaintext, report) = ConvertPlaintext(sourcePlaintext, sourceVariant, mhgDonorPlaintext, options);
        ushort effectiveKey = options.OutputEncryptionKey ?? outputKey;
        byte[] encrypted = SaveCrypto.Encrypt(targetPlaintext, layout.Variant, effectiveKey, trailingBytes);
        var container = BuildTargetContainer(mhgDonorContainer, encrypted, layout.Variant);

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
        var layout = ResolveTargetLayout(options);

        var sourcePayloadFile = FindPayloadFile(sourceContainer, sourceVariantOverride);
        var donorPayloadFile = FindPayloadFile(mhgDonorContainer, layout.Variant);

        var sourceDecrypted = SaveCrypto.Decrypt(sourcePayloadFile.Data, sourceVariantOverride, sourcePayloadFile.Name);
        var donorDecrypted = SaveCrypto.Decrypt(donorPayloadFile.Data, layout.Variant, donorPayloadFile.Name);

        return Convert(sourceDecrypted, donorDecrypted, mhgDonorContainer, options);
    }

    /// <summary>
    /// Converts decrypted MH1 plaintext (<see cref="SaveVariant.Mh1Na"/> or <see cref="SaveVariant.Mh1"/>)
    /// into decrypted target plaintext (<see cref="SaveVariant.Mhg"/> or <see cref="SaveVariant.Mh1"/>)
    /// based on the provided donor plaintext template.
    /// </summary>
    public static (byte[] MhgPlaintextBody, ConversionReport Report) ConvertPlaintext(
        ReadOnlySpan<byte> sourcePlaintext,
        SaveVariant sourceVariant,
        ReadOnlySpan<byte> mhgDonorPlaintext,
        Mh1ToMhgConversionOptions? options = null)
    {
        if (sourceVariant is not (SaveVariant.Mh1Na or SaveVariant.Mh1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(sourceVariant),
                sourceVariant,
                $"Source variant must be {SaveVariant.Mh1Na} or {SaveVariant.Mh1}.");
        }

        options ??= new Mh1ToMhgConversionOptions();
        var layout = ResolveTargetLayout(options);

        int expectedSourceBytes = SaveCrypto.GetTotalBodyBytes(sourceVariant);
        if (sourcePlaintext.Length != expectedSourceBytes)
        {
            throw new ArgumentException(
                $"Source plaintext length {sourcePlaintext.Length} does not match expected {expectedSourceBytes} bytes for {sourceVariant}.",
                nameof(sourcePlaintext));
        }

        int expectedTargetBytes = SaveCrypto.GetTotalBodyBytes(layout.Variant);
        if (mhgDonorPlaintext.Length != expectedTargetBytes)
        {
            throw new ArgumentException(
                $"Donor plaintext length {mhgDonorPlaintext.Length} does not match expected {expectedTargetBytes} bytes for {layout.Variant}.",
                nameof(mhgDonorPlaintext));
        }

        ValidateOptions(options, layout);

        byte[] dst = mhgDonorPlaintext.ToArray();
        var warnings = new List<string>();
        var unmapped = new List<UnmappedEntry>();

        // 0x10200..0x1020D: Build tag preserved from donor template.

        // 0x10240..0x10247: Save timestamp (8 bytes)
        sourcePlaintext.Slice(TimestampOffset, TimestampLength).CopyTo(dst.AsSpan(TimestampOffset, TimestampLength));

        // 0x10248..0x1025F: Appearance, gender, voice, colors, Hunter ID (0x1025C..0x1025F)
        sourcePlaintext.Slice(AppearanceOffset, AppearanceLength).CopyTo(dst.AsSpan(AppearanceOffset, AppearanceLength));

        // 0x10260..0x10272: Character Name (ASCII in NA MH1 / CP932 in JP MH1 -> Shift-JIS CP932)
        string sourceName = ReadFixedString(
            sourcePlaintext.Slice(CharacterNameOffset, CharacterNameFieldBytes),
            sourceVariant == SaveVariant.Mh1Na ? Encoding.ASCII : ShiftJisEncoding);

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

        // 0x10273: Fixed 0x7D marker
        dst[NameTerminatorMarkerOffset] = sourcePlaintext[NameTerminatorMarkerOffset] != 0
            ? sourcePlaintext[NameTerminatorMarkerOffset]
            : ExpectedNameTerminatorMarker;

        // 0x10278..0x1027B: Zenny (uint32 LE)
        uint zenny = BinaryPrimitives.ReadUInt32LittleEndian(sourcePlaintext.Slice(ZennyOffset, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(ZennyOffset, 4), zenny);

        // 0x1027C..0x1029B: MH1W status/points & quest flags. On NA MH1 -> JP MH1 import with sanitization enabled,
        // keep the clean JP MH1 donor bytes instead of copying incompatible NA MH1 quest/progression flags.
        bool sanitizeNaToJpImport = sourceVariant == SaveVariant.Mh1Na &&
                                    layout.Variant == SaveVariant.Mh1 &&
                                    options.SanitizeImportFlags;
        if (!sanitizeNaToJpImport)
        {
            // 0x1027C..0x1027E: Playtime / points (3 bytes); 0x1027F stays from donor (0x40 in MHG, 0x00 in JP MH1)
            sourcePlaintext.Slice(PlaytimeOffset, PlaytimeLength).CopyTo(dst.AsSpan(PlaytimeOffset, PlaytimeLength));

            // 0x10280..0x1029B: Progression / quest flags (28 bytes)
            sourcePlaintext.Slice(QuestFlagsOffset, QuestFlagsLength).CopyTo(dst.AsSpan(QuestFlagsOffset, QuestFlagsLength));
        }

        // 0x1029C: Equipment Box (6-byte entries), prioritizing equipped slots if overflowing target capacity
        int srcEquipCapacity = sourceVariant == SaveVariant.Mh1Na ? Mh1NaEquipmentBoxCapacity : Mh1JpEquipmentBoxCapacity;
        int srcEquippedIndicesOffset = sourceVariant == SaveVariant.Mh1Na ? Mh1NaEquippedBoxIndicesOffset : Mh1JpEquippedBoxIndicesOffset;
        var (equipRead, equipWritten, equipFiltered, slotMap) = ConvertEquipmentBox(
            sourcePlaintext,
            sourceVariant,
            srcEquipCapacity,
            srcEquippedIndicesOffset,
            dst,
            layout.EquipmentBoxCapacity,
            options,
            unmapped,
            warnings);

        // Item Box (4-byte entries)
        int srcItemOffset = sourceVariant == SaveVariant.Mh1Na ? Mh1NaItemBoxOffset : Mh1JpItemBoxOffset;
        int srcItemCapacity = sourceVariant == SaveVariant.Mh1Na ? Mh1NaItemBoxCapacity : Mh1JpItemBoxCapacity;
        var (itemRead, itemWritten, itemFiltered) = ConvertItemBox(
            sourcePlaintext,
            sourceVariant,
            srcItemOffset,
            srcItemCapacity,
            dst,
            layout.ItemBoxOffset,
            layout.ItemBoxCapacity,
            options,
            unmapped,
            warnings);

        // Pre-pouch / playtime / pouch / stats / equipped state:
        // NA 0x10814..0x10915 (258B) <-> JP1 0x105AC..0x106AD (258B) <-> MHG 0x10E54..0x10F55 (258B)
        if (options.CopyPostBoxBlock)
        {
            int srcPrePouchOffset = sourceVariant == SaveVariant.Mh1Na ? Mh1NaPrePouchBlockOffset : Mh1JpPrePouchBlockOffset;
            int srcItemPouchOffset = sourceVariant == SaveVariant.Mh1Na ? Mh1NaItemPouchOffset : Mh1JpItemPouchOffset;

            if (sanitizeNaToJpImport)
            {
                // Copy only known compatible pre-pouch slices (playtime seconds + equipped gear/stats),
                // preserving JP MH1 donor unknown counters (e.g., 0x105BC..0x105BD and 0x10648..0x1064A).
                const int PlaytimeRelOffset = 0x20;
                const int EquippedStatsRelOffset = 0x78;
                const int EquippedStatsLength = 0x24; // +0x78..+0x9B (0x10624..0x10647)

                sourcePlaintext.Slice(srcPrePouchOffset + PlaytimeRelOffset, 4)
                    .CopyTo(dst.AsSpan(layout.PrePouchBlockOffset + PlaytimeRelOffset, 4));
                sourcePlaintext.Slice(srcPrePouchOffset + EquippedStatsRelOffset, EquippedStatsLength)
                    .CopyTo(dst.AsSpan(layout.PrePouchBlockOffset + EquippedStatsRelOffset, EquippedStatsLength));
            }
            else
            {
                sourcePlaintext.Slice(srcPrePouchOffset, PrePouchBlockLength)
                    .CopyTo(dst.AsSpan(layout.PrePouchBlockOffset, PrePouchBlockLength));

                // Preserve the donor's non-zero pre-pouch region flag (+0x27: 0x105D3 in JP MH1, 0x10E7B in MHG),
                // which is 0x01 in genuine JP MH1/MHG saves and 0x00 in NA MH1.
                const int PrePouchRegionFlagOffset = 0x27;
                byte donorPrePouchFlag = mhgDonorPlaintext[layout.PrePouchBlockOffset + PrePouchRegionFlagOffset];
                if (donorPrePouchFlag != 0)
                {
                    dst[layout.PrePouchBlockOffset + PrePouchRegionFlagOffset] = donorPrePouchFlag;
                }
            }

            if (options.ClearItemPouch)
            {
                dst.AsSpan(layout.ItemPouchOffset, ItemPouchCapacity * ItemEntry.SizeBytes).Clear();
                warnings.Add("Cleared item pouch entries per conversion options.");
            }
            else
            {
                ConvertItemPouch(sourcePlaintext, srcItemPouchOffset, dst, layout.ItemPouchOffset, sourceVariant, options, unmapped, warnings);
            }
        }

        MapEquippedGearToTarget(sourcePlaintext, sourceVariant, dst, layout, slotMap, warnings);

        // Shoutouts: 0x11730 NA / 0x10FF8 JP1 -> 0x12C78 MHG or 0x10FF8 JP1 (12 x 45-byte entries)
        int shoutoutsConverted = 0;
        if (options.CopyShoutouts)
        {
            int srcShoutoutOffset = sourceVariant == SaveVariant.Mh1Na ? Mh1NaShoutoutsOffset : Mh1JpShoutoutsOffset;
            Encoding srcEncoding = sourceVariant == SaveVariant.Mh1Na ? Encoding.ASCII : ShiftJisEncoding;
            shoutoutsConverted = ConvertShoutouts(
                sourcePlaintext,
                srcShoutoutOffset,
                srcEncoding,
                dst,
                layout.ShoutoutsOffset,
                warnings);
        }

        if (layout.Variant == SaveVariant.Mhg)
        {
            warnings.Add(
                "Note: MHG does not carry over MH1 village quest clear stamps directly (0x10293 / 0x10E66 / 0x10FE6 track MHG quest progression).");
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
            Warnings: warnings);

        return (dst, report);
    }

    /// <summary>
    /// Builds a complete MHG <see cref="Ps2SaveContainer"/> (<c>BISLPM-65869MHG</c>) preserving the donor's
    /// <c>icon.sys</c>, <c>.ico</c>, and directory metadata while replacing the save payload with the converted encrypted data.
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

        var decryptedCheck = SaveCrypto.Decrypt(encryptedPayload, targetVariant, payloadName);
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
                    files.Add(file with
                    {
                        Name = payloadName,
                        Data = encryptedPayload.ToArray()
                    });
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

        return donorContainer with
        {
            DirectoryName = dirName,
            Files = files
        };
    }

    private static (int Read, int Written, int Filtered, Dictionary<int, int> SlotMap) ConvertEquipmentBox(
        ReadOnlySpan<byte> sourcePlaintext,
        SaveVariant sourceVariant,
        int sourceCapacity,
        int sourceEquippedIndicesOffset,
        byte[] dst,
        int targetCapacity,
        Mh1ToMhgConversionOptions options,
        List<UnmappedEntry> unmapped,
        List<string> warnings)
    {
        dst.AsSpan(EquipmentBoxOffset, targetCapacity * EquipmentEntry.SizeBytes).Clear();

        var equippedSourceSlots = new HashSet<int>();
        ReadOnlySpan<byte> equippedBytes = sourcePlaintext.Slice(sourceEquippedIndicesOffset, 6);
        foreach (byte idx in equippedBytes)
        {
            if (idx != 0xFF)
            {
                equippedSourceSlots.Add(idx);
            }
        }

        int readCount = 0;
        int filteredCount = 0;
        var validEntries = new List<(int SourceSlot, EquipmentEntry Entry)>();

        for (int slot = 0; slot < sourceCapacity; slot++)
        {
            var entry = EquipmentEntry.Read(
                sourcePlaintext.Slice(EquipmentBoxOffset + slot * EquipmentEntry.SizeBytes, EquipmentEntry.SizeBytes));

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

            if (sourceVariant == SaveVariant.Mh1Na)
            {
                if (!TryConvertNaEquipmentToTarget(entry, slot, options.TargetVariant, options, out EquipmentEntry mapped, out string? unmappedReason, out string? note))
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

        List<(int SourceSlot, EquipmentEntry Entry)> toWrite;
        if (validEntries.Count <= targetCapacity)
        {
            toWrite = validEntries;
        }
        else
        {
            // Keep currently equipped equipment first so equipped pointers never dangle on overflow.
            toWrite = new List<(int SourceSlot, EquipmentEntry Entry)>(targetCapacity);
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
                    warnings.Add($"Dropped overflow equipment slot {item.SourceSlot} (id=0x{item.Entry.Id:X4}): exceeded {options.TargetVariant} capacity of {targetCapacity} slots.");
                }
            }
        }

        var slotMap = new Dictionary<int, int>(toWrite.Count);
        for (int targetSlot = 0; targetSlot < toWrite.Count; targetSlot++)
        {
            var (sourceSlot, entry) = toWrite[targetSlot];
            entry.Write(dst.AsSpan(EquipmentBoxOffset + targetSlot * EquipmentEntry.SizeBytes, EquipmentEntry.SizeBytes));
            slotMap[sourceSlot] = targetSlot;
        }

        return (readCount, toWrite.Count, filteredCount, slotMap);
    }

    private static (int Read, int Written, int Filtered) ConvertItemBox(
        ReadOnlySpan<byte> sourcePlaintext,
        SaveVariant sourceVariant,
        int sourceOffset,
        int sourceCapacity,
        byte[] dst,
        int targetOffset,
        int targetCapacity,
        Mh1ToMhgConversionOptions options,
        List<UnmappedEntry> unmapped,
        List<string> warnings)
    {
        dst.AsSpan(targetOffset, targetCapacity * ItemEntry.SizeBytes).Clear();

        int readCount = 0;
        int writtenCount = 0;
        int filteredCount = 0;

        for (int slot = 0; slot < sourceCapacity; slot++)
        {
            var entry = ItemEntry.Read(
                sourcePlaintext.Slice(sourceOffset + slot * ItemEntry.SizeBytes, ItemEntry.SizeBytes));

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

            if (sourceVariant == SaveVariant.Mh1Na &&
                !ShouldCopyNaItem("ItemBox", slot, entry, options, unmapped, warnings))
            {
                filteredCount++;
                continue;
            }

            if (writtenCount >= targetCapacity)
            {
                filteredCount++;
                unmapped.Add(new UnmappedEntry("ItemBox", slot, entry.Id, null, entry.Quantity, $"Exceeded {options.TargetVariant} item box capacity"));
                warnings.Add($"Dropped overflow item box slot {slot} (id=0x{entry.Id:X4}, qty={entry.Quantity}): exceeded {options.TargetVariant} capacity of {targetCapacity} slots.");
                continue;
            }

            entry.Write(dst.AsSpan(targetOffset + writtenCount * ItemEntry.SizeBytes, ItemEntry.SizeBytes));
            writtenCount++;
        }

        return (readCount, writtenCount, filteredCount);
    }

    private static void ConvertItemPouch(
        ReadOnlySpan<byte> sourcePlaintext,
        int sourceOffset,
        byte[] dst,
        int targetOffset,
        SaveVariant sourceVariant,
        Mh1ToMhgConversionOptions options,
        List<UnmappedEntry> unmapped,
        List<string> warnings)
    {
        dst.AsSpan(targetOffset, ItemPouchCapacity * ItemEntry.SizeBytes).Clear();

        for (int slot = 0; slot < ItemPouchCapacity; slot++)
        {
            var entry = ItemEntry.Read(sourcePlaintext.Slice(sourceOffset + slot * ItemEntry.SizeBytes, ItemEntry.SizeBytes));
            if (entry.IsEmpty)
            {
                continue;
            }

            if (entry.Id == 0 || entry.Quantity == 0)
            {
                unmapped.Add(new UnmappedEntry("ItemPouch", slot, entry.Id, null, entry.Quantity, "Invalid zero item ID or quantity"));
                continue;
            }

            if (sourceVariant == SaveVariant.Mh1Na &&
                !ShouldCopyNaItem("ItemPouch", slot, entry, options, unmapped, warnings))
            {
                continue;
            }

            entry.Write(dst.AsSpan(targetOffset + slot * ItemEntry.SizeBytes, ItemEntry.SizeBytes));
        }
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
            ReadOnlySpan<byte> srcSlot = sourcePlaintext.Slice(sourceOffset + i * ShoutoutSlotBytes, ShoutoutSlotBytes);
            Span<byte> dstSlot = dst.AsSpan(targetOffset + i * ShoutoutSlotBytes, ShoutoutSlotBytes);

            string text = ReadFixedString(srcSlot, sourceEncoding);
            WriteShiftJisFixedField(text, dstSlot, MaxShoutoutContentBytes, out bool truncated, out bool hadReplacement);

            if (truncated)
            {
                warnings.Add($"Shoutout {i} exceeded {MaxShoutoutContentBytes} Shift-JIS bytes and was truncated.");
            }

            if (hadReplacement)
            {
                warnings.Add($"Shoutout {i} contained characters unmappable in Shift-JIS (CP932).");
            }

            converted++;
        }

        return converted;
    }

    private static void MapEquippedGearToTarget(
        ReadOnlySpan<byte> sourcePlaintext,
        SaveVariant sourceVariant,
        byte[] dst,
        TargetLayout layout,
        IReadOnlyDictionary<int, int> slotMap,
        List<string> warnings)
    {
        int srcIndicesOffset = sourceVariant == SaveVariant.Mh1Na ? Mh1NaEquippedBoxIndicesOffset : Mh1JpEquippedBoxIndicesOffset;
        int srcWeaponOffset = sourceVariant == SaveVariant.Mh1Na ? Mh1NaEquippedWeaponOffset : Mh1JpEquippedWeaponOffset;

        ReadOnlySpan<byte> srcIndices = sourcePlaintext.Slice(srcIndicesOffset, 6);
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
                dst.AsSpan(EquipmentBoxOffset + targetSlots[0] * EquipmentEntry.SizeBytes, EquipmentEntry.SizeBytes));
            (weapon with { Flags = 0x00 }).Write(dst.AsSpan(layout.EquippedWeaponOffset, EquipmentEntry.SizeBytes));
        }
        else if (srcIndices[0] == 0xFF)
        {
            sourcePlaintext.Slice(srcWeaponOffset, EquipmentEntry.SizeBytes)
                .CopyTo(dst.AsSpan(layout.EquippedWeaponOffset, EquipmentEntry.SizeBytes));
        }
        else
        {
            int fallbackSlot = -1;
            EquipmentEntry fallbackWeapon = default;
            for (int slot = 0; slot < layout.EquipmentBoxCapacity; slot++)
            {
                var candidate = EquipmentEntry.Read(
                    dst.AsSpan(EquipmentBoxOffset + slot * EquipmentEntry.SizeBytes, EquipmentEntry.SizeBytes));
                if (!candidate.IsEmpty && candidate.Id != 0 && candidate.Type is 0x06 or 0x07)
                {
                    fallbackSlot = slot;
                    fallbackWeapon = candidate;
                    break;
                }
            }

            if (fallbackSlot >= 0)
            {
                targetSlots[0] = (ushort)fallbackSlot;
                (fallbackWeapon with { Flags = 0x00 }).Write(dst.AsSpan(layout.EquippedWeaponOffset, EquipmentEntry.SizeBytes));
                warnings.Add(
                    $"Equipped weapon box slot {srcIndices[0]} was filtered/unmapped; equipped fallback weapon in box slot {fallbackSlot} (type=0x{fallbackWeapon.Type:X2}, id=0x{fallbackWeapon.Id:X4}).");
            }
            else
            {
                dst.AsSpan(layout.EquippedWeaponOffset, EquipmentEntry.SizeBytes).Clear();
            }
        }

        for (int i = 0; i < 6; i++)
        {
            if (layout.EquippedBoxIndicesAreUInt16)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(
                    dst.AsSpan(layout.EquippedBoxIndicesOffset + i * sizeof(ushort), sizeof(ushort)),
                    targetSlots[i]);
            }
            else
            {
                dst[layout.EquippedBoxIndicesOffset + i] = targetSlots[i] == 0xFFFF ? (byte)0xFF : (byte)targetSlots[i];
            }
        }

        // Write active equipped armor IDs [Legs, Head, Chest, Arms, Waist].
        for (int i = 0; i < 5; i++)
        {
            ushort armorSlot = targetSlots[i + 1];
            byte armorId = armorSlot != 0xFFFF
                ? (byte)EquipmentEntry.Read(
                    dst.AsSpan(EquipmentBoxOffset + armorSlot * EquipmentEntry.SizeBytes, EquipmentEntry.SizeBytes)).Id
                : (byte)0;
            dst[layout.EquippedArmorIdsOffset + i] = armorId;
        }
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
                unmappedReason = entry.Type == 0x06 && entry.Id == NaGmrChromeHeartWeaponId
                    ? "MH1W-only GMR Chrome Heart (0x0103) has no JP MH1 counterpart"
                    : entry.Type == 0x06 && entry.Id is >= MinNaDualBladesWeaponId and <= MaxNaDualBladesWeaponId
                        ? "MH1W-only Dual Blades weapon has no JP MH1 counterpart"
                        : "MH1W equipment ID has no JP MH1 counterpart";
                return false;
            }

            return true;
        }

        if (entry.Type == 0x06 && entry.Id == NaGmrChromeHeartWeaponId)
        {
            mapped = entry with { Id = MhgGBladeWeaponId };
            note = $"Converted MH1W-only equipment slot {slot}: GMR Chrome Heart (type=0x06, id=0x{NaGmrChromeHeartWeaponId:X4}) -> MHG G-Blade (id=0x{MhgGBladeWeaponId:X4}).";
            return true;
        }

        if (entry.Type == 0x06 && entry.Id is >= MinNaDualBladesWeaponId and <= MaxNaDualBladesWeaponId)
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
        0x00 => entry.Id <= Mh1JpMaxLegsId,
        0x01 => true,
        0x02 => entry.Id <= Mh1JpMaxHeadId,
        0x03 => entry.Id <= Mh1JpMaxChestId,
        0x04 => entry.Id <= Mh1JpMaxArmsId,
        0x05 => entry.Id <= Mh1JpMaxWaistId,
        0x06 => entry.Id <= Mh1JpMaxMeleeWeaponId,
        0x07 => entry.Id <= Mh1JpMaxBowgunId,
        _ => false
    };

    private static bool ShouldCopyNaItem(
        string containerName,
        int slot,
        ItemEntry entry,
        Mh1ToMhgConversionOptions options,
        List<UnmappedEntry> unmapped,
        List<string> warnings)
    {
        if (!IsSuspectedNaOnlyItem(entry.Id, options))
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
                $"NA-only promotional / unmapped item ID with no verified {options.TargetVariant} counterpart (>= 0x{MinSuspectedNaPromotionalItemId:X4})"));
            warnings.Add(
                $"Filtered unmapped NA-only {containerName} item in slot {slot}: id=0x{entry.Id:X4} ({entry.Id}), qty={entry.Quantity}.");
            return false;
        }

        warnings.Add(
            $"Copied unverified high {containerName} item ID in slot {slot}: id=0x{entry.Id:X4} ({entry.Id}), qty={entry.Quantity}; verify ID parity in {options.TargetVariant}.");
        return true;
    }

    private static bool IsSuspectedNaOnlyItem(ushort id, Mh1ToMhgConversionOptions options)
    {
        if (options.AdditionalBlockedItemIds is not null && options.AdditionalBlockedItemIds.Contains(id))
        {
            return true;
        }

        return id >= MinSuspectedNaPromotionalItemId;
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
            if (file.Data.Length < SaveHeader.HeaderSizeBytes)
            {
                continue;
            }

            var header = SaveCrypto.ReadHeader(file.Data);
            if (!header.HasValidConstants)
            {
                continue;
            }

            var detected = SaveCrypto.DetectVariant(file.Data, file.Name);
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

        throw new InvalidDataException(
            $"No Monster Hunter save payload found in container '{container.DirectoryName}'.");
    }

    private static bool IsTargetPayloadFile(Ps2SaveFile file, string payloadFileName, SaveVariant targetVariant)
    {
        if (string.Equals(file.Name, payloadFileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return file.Data.Length >= SaveHeader.HeaderSizeBytes &&
               SaveCrypto.DetectVariant(file.Data, file.Name) == targetVariant;
    }

    private static void ValidateOptions(Mh1ToMhgConversionOptions options, TargetLayout layout)
    {
        if (layout.EquipmentBoxCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Target equipment box capacity must be positive.");
        }

        if (layout.ItemBoxCapacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Target item box capacity must be positive.");
        }

        int equipEnd = EquipmentBoxOffset + layout.EquipmentBoxCapacity * EquipmentEntry.SizeBytes;
        int itemEnd = layout.ItemBoxOffset + layout.ItemBoxCapacity * ItemEntry.SizeBytes;

        if (layout.ItemBoxOffset < equipEnd)
        {
            throw new ArgumentException(
                $"Target item box offset 0x{layout.ItemBoxOffset:X} overlaps equipment box ending at 0x{equipEnd:X}.",
                nameof(options));
        }

        if (itemEnd > layout.PrePouchBlockOffset)
        {
            throw new ArgumentException(
                $"Target item box ending at 0x{itemEnd:X} overlaps pre-pouch block at 0x{layout.PrePouchBlockOffset:X}.",
                nameof(options));
        }
    }
}
