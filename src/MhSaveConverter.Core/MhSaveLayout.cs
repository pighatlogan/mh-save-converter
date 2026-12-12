using System.Text;

namespace MhSaveConverter.Core;

/// <summary>
/// Describes the binary offsets, box capacities, and container metadata for a specific PS2 Monster Hunter save variant.
/// Unifies source and target layout lookups across NA MH1, JP MH1, and JP MHG.
/// </summary>
internal sealed record MhSaveLayout(
    SaveVariant Variant,
    string DirectoryName,
    string PayloadFileName,
    ushort DefaultKey,
    Encoding TextEncoding,
    int EquipmentBoxCapacity,
    int ItemBoxOffset,
    int ItemBoxCapacity,
    int PrePouchBlockOffset,
    int ItemPouchOffset,
    int EquippedWeaponOffset,
    int EquippedArmorIdsOffset,
    int EquippedBoxIndicesOffset,
    bool EquippedBoxIndicesAreUInt16,
    int ShoutoutsOffset,
    int HunterRankOffset)
{
    public static MhSaveLayout ResolveSource(SaveVariant sourceVariant, Encoding shiftJisEncoding) => sourceVariant switch
    {
        SaveVariant.Mh1Na => new MhSaveLayout(
            Variant: SaveVariant.Mh1Na,
            DirectoryName: "BASLUS-20896MH",
            PayloadFileName: "BASLUS-20896MH",
            DefaultKey: 0x6817,
            TextEncoding: Encoding.ASCII,
            EquipmentBoxCapacity: Mh1ToMhgConverter.Mh1NaEquipmentBoxCapacity,
            ItemBoxOffset: Mh1ToMhgConverter.Mh1NaItemBoxOffset,
            ItemBoxCapacity: Mh1ToMhgConverter.Mh1NaItemBoxCapacity,
            PrePouchBlockOffset: Mh1ToMhgConverter.Mh1NaPrePouchBlockOffset,
            ItemPouchOffset: Mh1ToMhgConverter.Mh1NaItemPouchOffset,
            EquippedWeaponOffset: Mh1ToMhgConverter.Mh1NaEquippedWeaponOffset,
            EquippedArmorIdsOffset: Mh1ToMhgConverter.Mh1NaEquippedArmorIdsOffset,
            EquippedBoxIndicesOffset: Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset,
            EquippedBoxIndicesAreUInt16: false,
            ShoutoutsOffset: Mh1ToMhgConverter.Mh1NaShoutoutsOffset,
            HunterRankOffset: Mh1ToMhgConverter.Mh1NaHunterRankOffset),
        SaveVariant.Mh1 => ResolveJpMh1(shiftJisEncoding),
        _ => throw new ArgumentOutOfRangeException(
            nameof(sourceVariant),
            sourceVariant,
            $"Source variant must be {SaveVariant.Mh1Na} or {SaveVariant.Mh1}.")
    };

    public static MhSaveLayout ResolveTarget(Mh1ToMhgConversionOptions options, Encoding shiftJisEncoding) => options.TargetVariant switch
    {
        SaveVariant.Mhg => new MhSaveLayout(
            Variant: SaveVariant.Mhg,
            DirectoryName: Mh1ToMhgConverter.MhgDirectoryName,
            PayloadFileName: Mh1ToMhgConverter.MhgPayloadFileName,
            DefaultKey: Mh1ToMhgConverter.DefaultMhgEncryptionKey,
            TextEncoding: shiftJisEncoding,
            EquipmentBoxCapacity: options.MhgEquipmentBoxCapacity,
            ItemBoxOffset: options.MhgItemBoxOffset,
            ItemBoxCapacity: options.MhgItemBoxCapacity,
            PrePouchBlockOffset: Mh1ToMhgConverter.MhgPrePouchBlockOffset,
            ItemPouchOffset: Mh1ToMhgConverter.MhgItemPouchOffset,
            EquippedWeaponOffset: Mh1ToMhgConverter.MhgEquippedWeaponOffset,
            EquippedArmorIdsOffset: Mh1ToMhgConverter.MhgEquippedArmorIdsOffset,
            EquippedBoxIndicesOffset: Mh1ToMhgConverter.MhgEquippedBoxIndicesOffset,
            EquippedBoxIndicesAreUInt16: true,
            ShoutoutsOffset: Mh1ToMhgConverter.MhgShoutoutsOffset,
            HunterRankOffset: Mh1ToMhgConverter.MhgHunterRankOffset),
        SaveVariant.Mh1 => ResolveJpMh1(shiftJisEncoding),
        _ => throw new ArgumentOutOfRangeException(
            nameof(options),
            options.TargetVariant,
            $"Unsupported conversion target {options.TargetVariant}. Use {SaveVariant.Mhg} or {SaveVariant.Mh1}.")
    };

    private static MhSaveLayout ResolveJpMh1(Encoding shiftJisEncoding) => new(
        Variant: SaveVariant.Mh1,
        DirectoryName: Mh1ToMhgConverter.Mh1JpDirectoryName,
        PayloadFileName: Mh1ToMhgConverter.Mh1JpPayloadFileName,
        DefaultKey: Mh1ToMhgConverter.DefaultMh1JpEncryptionKey,
        TextEncoding: shiftJisEncoding,
        EquipmentBoxCapacity: Mh1ToMhgConverter.Mh1JpEquipmentBoxCapacity,
        ItemBoxOffset: Mh1ToMhgConverter.Mh1JpItemBoxOffset,
        ItemBoxCapacity: Mh1ToMhgConverter.Mh1JpItemBoxCapacity,
        PrePouchBlockOffset: Mh1ToMhgConverter.Mh1JpPrePouchBlockOffset,
        ItemPouchOffset: Mh1ToMhgConverter.Mh1JpItemPouchOffset,
        EquippedWeaponOffset: Mh1ToMhgConverter.Mh1JpEquippedWeaponOffset,
        EquippedArmorIdsOffset: Mh1ToMhgConverter.Mh1JpEquippedArmorIdsOffset,
        EquippedBoxIndicesOffset: Mh1ToMhgConverter.Mh1JpEquippedBoxIndicesOffset,
        EquippedBoxIndicesAreUInt16: false,
        ShoutoutsOffset: Mh1ToMhgConverter.Mh1JpShoutoutsOffset,
        HunterRankOffset: Mh1ToMhgConverter.Mh1JpHunterRankOffset);
}
