using System.Buffers.Binary;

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
    /// 0x00=Legs, 0x02=Head, 0x03=Chest, 0x04=Arms, 0x05=Waist, 0x06=Melee Weapon, 0x07=Bowgun.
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
/// Records an equipment or item entry that was skipped, filtered, or converted to Zenny during conversion.
/// </summary>
public sealed record UnmappedEntry(
    string Category,
    int SourceSlot,
    ushort Id,
    byte? EquipmentType,
    ushort QuantityOrExtra,
    string Reason);

/// <summary>
/// Structured summary of an MH1 -> MHG (or NA MH1 -> JP MH1) save conversion.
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
    IReadOnlyList<string> Warnings,
    byte SourceHunterRank = 0,
    byte TargetHunterRank = 0,
    uint SourceHunterRankPoints = 0,
    uint TargetHunterRankPoints = 0,
    int TownQuestsCleared = 0);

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

/// <summary>
/// Configurable options for MH1 -> MHG (or NA MH1 -> JP MH1) conversion.
/// </summary>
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
/// Complete output of converting an MH1 save into a target MHG or JP MH1 save.
/// </summary>
public sealed record Mh1ToMhgConversionResult(
    byte[] MhgPlaintextBody,
    byte[] MhgEncryptedPayload,
    Ps2SaveContainer MhgContainer,
    ConversionReport Report);
