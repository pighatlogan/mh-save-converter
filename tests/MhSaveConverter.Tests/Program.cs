using System.Buffers.Binary;
using System.Text;
using MhSaveConverter.Core;

int passed = 0;

RunTest("MH1 encrypt/decrypt round-trip preserves plaintext and checksum", () =>
{
    byte[] plaintext = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    BinaryPrimitives.WriteUInt32LittleEndian(plaintext.AsSpan(0x100, 4), 123456);
    BinaryPrimitives.WriteUInt16LittleEndian(plaintext.AsSpan(plaintext.Length - 2, 2), 0xBEEF);

    byte[] encrypted = SaveCipher.Encrypt(plaintext, SaveVariant.Mh1, key: 0x42AF);
    var decrypted = SaveCipher.Decrypt(encrypted);

    Assert(decrypted.Variant == SaveVariant.Mh1, "Expected MH1 variant.");
    Assert(decrypted.ChecksumValid, "Expected valid checksum.");
    Assert(decrypted.PlaintextBody.AsSpan().SequenceEqual(plaintext), "Plaintext mismatch after round-trip.");
});

RunTest("MHG encrypt/decrypt round-trip preserves plaintext and trailing bytes", () =>
{
    byte[] plaintext = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mhg)];
    plaintext[0] = 0x5A;
    plaintext[^1] = 0xA5;
    byte[] trailing = [0xDE, 0xAD, 0xBE, 0xEF];

    byte[] encrypted = SaveCipher.Encrypt(plaintext, SaveVariant.Mhg, key: 0x0001, trailing);
    var decrypted = SaveCipher.Decrypt(encrypted, fileNameHint: "BISLPM-65869MHG");

    Assert(decrypted.Variant == SaveVariant.Mhg, "Expected MHG variant.");
    Assert(decrypted.ChecksumValid, "Expected valid checksum.");
    Assert(decrypted.PlaintextBody.AsSpan().SequenceEqual(plaintext), "Plaintext mismatch.");
    Assert(decrypted.TrailingBytes.AsSpan().SequenceEqual(trailing), "Trailing bytes mismatch.");
});

RunTest("Tampered ciphertext reports checksum mismatch", () =>
{
    byte[] plaintext = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    byte[] encrypted = SaveCipher.Encrypt(plaintext, SaveVariant.Mh1, key: 0x1357);
    encrypted[12] ^= 0x01;

    var decrypted = SaveCipher.Decrypt(encrypted);
    Assert(!decrypted.ChecksumValid, "Tampered payload should fail checksum verification.");
});

RunTest("Zero initial key is handled consistently between encrypt and decrypt", () =>
{
    byte[] plaintext = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    plaintext[10] = 0x77;

    byte[] encrypted = SaveCipher.Encrypt(plaintext, SaveVariant.Mh1, key: 0x0000);
    var decrypted = SaveCipher.Decrypt(encrypted);

    Assert(decrypted.ChecksumValid, "Checksum should match for key=0.");
    Assert(decrypted.PlaintextBody.AsSpan().SequenceEqual(plaintext), "Plaintext mismatch for key=0.");
});

RunTest("Invalid header constants throw InvalidDataException", () =>
{
    byte[] bad = new byte[SaveHeader.HeaderSizeBytes + SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    bool threw = false;
    try
    {
        SaveCipher.Decrypt(bad);
    }
    catch (InvalidDataException)
    {
        threw = true;
    }

    Assert(threw, "Expected InvalidDataException on invalid magic/dummy.");
});

RunTest("PSU archive round-trip preserves metadata, icon, and encrypted MH1 payload", () =>
{
    byte[] plaintext = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    BinaryPrimitives.WriteUInt32LittleEndian(plaintext.AsSpan(0x20, 4), 99999);
    byte[] encrypted = SaveCipher.Encrypt(plaintext, SaveVariant.Mh1, key: 0x3A1F);

    byte[] iconSys = "PS2D"u8.ToArray().Concat(new byte[960]).ToArray();
    var ts = new Ps2Timestamp(12, 34, 15, 3, 12, 2026);
    var container = new Ps2SaveContainer(
        DirectoryName: "BASLUS-20896",
        Files:
        [
            new Ps2SaveFile("icon.sys", iconSys, Created: ts, Modified: ts),
            new Ps2SaveFile("BASLUS-20896MH", encrypted, Created: ts, Modified: ts)
        ],
        Created: ts,
        Modified: ts);

    byte[] psuBytes = PsuArchive.Write(container);
    Assert(PsuArchive.IsPsuData(psuBytes), "Expected valid .psu header.");
    Assert((psuBytes.Length - (3 + container.Files.Count) * Ps2DirEntry.SizeBytes) % PsuArchive.ClusterAlignmentBytes == 0,
        "Expected 1024-byte cluster-aligned payloads in .psu archive.");

    var loaded = SaveInputReader.LoadFromBytes(psuBytes, "BASLUS-20896.psu");
    Assert(loaded.Format == SaveInputFormat.PsuArchive, "Expected PsuArchive format.");
    Assert(loaded.ContainerName == "BASLUS-20896", "Expected container directory name.");
    Assert(loaded.PayloadFileName == "BASLUS-20896MH", "Expected MH payload file name.");

    var decrypted = SaveCipher.Decrypt(loaded.EncryptedPayload, fileNameHint: loaded.PayloadFileName);
    Assert(decrypted.Variant == SaveVariant.Mh1, "Expected MH1 variant.");
    Assert(decrypted.ChecksumValid, "Expected valid checksum after PSU round-trip.");
    Assert(decrypted.PlaintextBody.AsSpan().SequenceEqual(plaintext), "Plaintext mismatch after PSU round-trip.");
});

RunTest("PS2 memory card (non-ECC) extracts multi-cluster MH1 and MHG saves", () =>
{
    byte[] mh1Plain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    mh1Plain[0x42] = 0xAB;
    byte[] mh1Enc = SaveCipher.Encrypt(mh1Plain, SaveVariant.Mh1, key: 0x1111);

    byte[] mhgPlain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mhg)];
    mhgPlain[0x84] = 0xCD;
    byte[] mhgEnc = SaveCipher.Encrypt(mhgPlain, SaveVariant.Mhg, key: 0x2222);

    var mh1Save = new Ps2SaveContainer("BASLUS-20896", [
        new Ps2SaveFile("icon.sys", "PS2D"u8.ToArray()),
        new Ps2SaveFile("BASLUS-20896MH", mh1Enc)
    ]);
    var otherSave = new Ps2SaveContainer("BASCUS-97197", [
        new Ps2SaveFile("icon.sys", "PS2D"u8.ToArray()),
        new Ps2SaveFile("OTHERDATA", [1, 2, 3, 4, 5])
    ]);
    var mhgSave = new Ps2SaveContainer("BISLPM-65869", [
        new Ps2SaveFile("icon.sys", "PS2D"u8.ToArray()),
        new Ps2SaveFile("BISLPM-65869MHG", mhgEnc)
    ]);

    byte[] cardImage = BuildSyntheticPs2Card([otherSave, mh1Save, mhgSave], includeEcc: false);
    Assert(Ps2MemoryCard.IsMemoryCardData(cardImage), "Expected valid PS2 memory card superblock.");

    bool threwAmbiguous = false;
    try
    {
        SaveInputReader.LoadFromBytes(cardImage, "Mcd001.ps2");
    }
    catch (InvalidDataException)
    {
        threwAmbiguous = true;
    }

    Assert(threwAmbiguous, "Expected ambiguity error when card contains both MH1 and MHG saves.");

    var loadedMh1 = SaveInputReader.LoadFromBytes(cardImage, "Mcd001.ps2", variantHint: SaveVariant.Mh1);
    Assert(loadedMh1.Format == SaveInputFormat.Ps2MemoryCard, "Expected Ps2MemoryCard format.");
    Assert(loadedMh1.ContainerName == "BASLUS-20896", "Expected MH1 save directory.");
    Assert(SaveCipher.Decrypt(loadedMh1.EncryptedPayload).PlaintextBody.AsSpan().SequenceEqual(mh1Plain),
        "MH1 plaintext mismatch from .ps2 card.");

    var loadedMhg = SaveInputReader.LoadFromBytes(cardImage, "Mcd001.ps2", saveSelector: "BISLPM-65869");
    Assert(loadedMhg.ContainerName == "BISLPM-65869", "Expected MHG save directory.");
    Assert(SaveCipher.Decrypt(loadedMhg.EncryptedPayload).PlaintextBody.AsSpan().SequenceEqual(mhgPlain),
        "MHG plaintext mismatch from .ps2 card.");
});

RunTest("PS2 memory card (528-byte ECC pages) extracts save accurately", () =>
{
    byte[] mh1Plain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    mh1Plain[0x1234] = 0xEF;
    byte[] mh1Enc = SaveCipher.Encrypt(mh1Plain, SaveVariant.Mh1, key: 0x55AA);

    var mh1Save = new Ps2SaveContainer("BASLUS-20896", [
        new Ps2SaveFile("icon.sys", "PS2D"u8.ToArray()),
        new Ps2SaveFile("BASLUS-20896MH", mh1Enc)
    ]);

    byte[] eccCard = BuildSyntheticPs2Card([mh1Save], includeEcc: true);
    var card = Ps2MemoryCard.Open(eccCard);
    Assert(card.HasEcc, "Expected ECC flag to be true.");

    var loaded = SaveInputReader.LoadFromBytes(eccCard, "McdEcc.ps2");
    Assert(loaded.Format == SaveInputFormat.Ps2MemoryCard, "Expected Ps2MemoryCard format.");
    var decrypted = SaveCipher.Decrypt(loaded.EncryptedPayload);
    Assert(decrypted.ChecksumValid, "Expected valid checksum from ECC .ps2 card.");
    Assert(decrypted.PlaintextBody.AsSpan().SequenceEqual(mh1Plain), "Plaintext mismatch from ECC .ps2 card.");
});

RunTest("Directory loader supports both single save folder and PCSX2 folder memory card", () =>
{
    string tempRoot = Path.Combine(Path.GetTempPath(), $"mh_save_test_{Guid.NewGuid():N}");
    try
    {
        string saveDir = Path.Combine(tempRoot, "BASLUS-20896");
        string otherDir = Path.Combine(tempRoot, "OTHER-SAVE");
        Directory.CreateDirectory(saveDir);
        Directory.CreateDirectory(otherDir);

        byte[] mh1Plain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
        mh1Plain[0x50] = 0x99;
        byte[] mh1Enc = SaveCipher.Encrypt(mh1Plain, SaveVariant.Mh1, key: 0x7777);

        File.WriteAllBytes(Path.Combine(saveDir, "icon.sys"), "PS2D"u8.ToArray());
        File.WriteAllBytes(Path.Combine(saveDir, "BASLUS-20896MH"), mh1Enc);
        File.WriteAllBytes(Path.Combine(otherDir, "dummy.bin"), [9, 8, 7]);

        var fromSaveFolder = SaveInputReader.Load(saveDir);
        Assert(fromSaveFolder.Format == SaveInputFormat.Directory, "Expected Directory format for save folder.");
        Assert(fromSaveFolder.ContainerName == "BASLUS-20896", "Expected save folder name.");
        Assert(SaveCipher.Decrypt(fromSaveFolder.EncryptedPayload).PlaintextBody.AsSpan().SequenceEqual(mh1Plain),
            "Plaintext mismatch from direct save folder.");

        var fromMemcardFolder = SaveInputReader.Load(tempRoot);
        Assert(fromMemcardFolder.Format == SaveInputFormat.Directory, "Expected Directory format for folder memcard.");
        Assert(fromMemcardFolder.ContainerName == "BASLUS-20896", "Expected discovered save folder name.");
        Assert(SaveCipher.Decrypt(fromMemcardFolder.EncryptedPayload).PlaintextBody.AsSpan().SequenceEqual(mh1Plain),
            "Plaintext mismatch from folder memory card.");
    }
    finally
    {
        if (Directory.Exists(tempRoot))
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }
});

RunTest("NA MH1 (0x8DBC words + 8-byte trailer) encrypt/decrypt round-trip and auto-detection", () =>
{
    byte[] plaintext = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1Na)];
    Encoding.ASCII.GetBytes("Melissa").CopyTo(plaintext.AsSpan(Mh1ToMhgConverter.CharacterNameOffset));
    BinaryPrimitives.WriteUInt32LittleEndian(plaintext.AsSpan(Mh1ToMhgConverter.ZennyOffset, 4), 889814);
    byte[] trailer = new byte[SaveCipher.DefaultTrailerBytes];

    byte[] encrypted = SaveCipher.Encrypt(plaintext, SaveVariant.Mh1Na, key: 0x6817, trailer);
    var decrypted = SaveCipher.Decrypt(encrypted);

    Assert(decrypted.Variant == SaveVariant.Mh1Na, "Expected Mh1Na variant without filename hint.");
    Assert(decrypted.ChecksumValid, "Expected valid Mh1Na checksum.");
    Assert(decrypted.TrailingBytes.Length == SaveCipher.DefaultTrailerBytes, "Expected 8 trailing bytes.");
    Assert(decrypted.PlaintextBody.AsSpan().SequenceEqual(plaintext), "Mh1Na plaintext mismatch.");
});

RunTest("Ps2MemoryCardWriter computes PS2 Hamming ECC and injects/overwrites saves cleanly", () =>
{
    byte[] zeroChunk = new byte[128];
    byte[] ecc = new byte[3];
    Ps2MemoryCardWriter.ComputeChunkEcc(zeroChunk, ecc);
    Assert(ecc[0] == 0x77 && ecc[1] == 0x7F && ecc[2] == 0x7F, "Expected zero-chunk ECC 77 7F 7F.");

    byte[] existingPayload = SaveCipher.Encrypt(new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1Na)], SaveVariant.Mh1Na, 0x1111);
    var existingSave = new Ps2SaveContainer("BASLUS-20896MH", [
        new Ps2SaveFile("icon.sys", "PS2D"u8.ToArray()),
        new Ps2SaveFile("BASLUS-20896MH", existingPayload)
    ]);

    byte[] card = BuildSyntheticPs2Card([existingSave], includeEcc: true);

    byte[] mhgPlain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mhg)];
    mhgPlain[0x10260] = (byte)'G';
    byte[] mhgPayload = SaveCipher.Encrypt(mhgPlain, SaveVariant.Mhg, 0x7900, new byte[8]);
    var mhgSave = new Ps2SaveContainer("BISLPM-65869MHG", [
        new Ps2SaveFile("icon.sys", "PS2D"u8.ToArray()),
        new Ps2SaveFile("icon00.ico", new byte[1500]),
        new Ps2SaveFile("BISLPM-65869MHG", mhgPayload)
    ]);

    byte[] updated = Ps2MemoryCardWriter.WriteSaveContainer(card, mhgSave, overwriteExisting: false);

    bool threwDuplicate = false;
    try
    {
        Ps2MemoryCardWriter.WriteSaveContainer(updated, mhgSave, overwriteExisting: false);
    }
    catch (InvalidOperationException)
    {
        threwDuplicate = true;
    }
    Assert(threwDuplicate, "Expected InvalidOperationException when overwriteExisting is false.");

    var loadedMh1 = SaveInputReader.LoadFromBytes(updated, "updated.ps2", saveSelector: "BASLUS-20896MH");
    Assert(loadedMh1.EncryptedPayload.AsSpan().SequenceEqual(existingPayload), "Existing save should remain intact.");

    var loadedMhg = SaveInputReader.LoadFromBytes(updated, "updated.ps2", saveSelector: "BISLPM-65869MHG");
    Assert(loadedMhg.EncryptedPayload.AsSpan().SequenceEqual(mhgPayload), "Injected MHG save mismatch.");
    Assert(loadedMhg.Container is not null && loadedMhg.Container.Files.Count == 3, "Expected all 3 injected files.");

    // Overwrite existing BISLPM-65869MHG with modified payload
    mhgPlain[0x10260] = (byte)'H';
    byte[] mhgPayload2 = SaveCipher.Encrypt(mhgPlain, SaveVariant.Mhg, 0x7901, new byte[8]);
    var mhgSave2 = mhgSave with
    {
        Files = [mhgSave.Files[0], mhgSave.Files[1], new Ps2SaveFile("BISLPM-65869MHG", mhgPayload2)]
    };

    byte[] overwritten = Ps2MemoryCardWriter.WriteSaveContainer(updated, mhgSave2, overwriteExisting: true);
    var reloadedMhg = SaveInputReader.LoadFromBytes(overwritten, "updated.ps2", saveSelector: "BISLPM-65869MHG");
    Assert(reloadedMhg.EncryptedPayload.AsSpan().SequenceEqual(mhgPayload2), "Overwritten MHG save mismatch.");
});

RunTest("Mh1ToMhgConverter converts NA MH1 save into valid MHG container and filters NA promo items", () =>
{
    byte[] naPlain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1Na)];
    Encoding.ASCII.GetBytes("04072517501000").CopyTo(naPlain.AsSpan(Mh1ToMhgConverter.BuildTagOffset));
    Encoding.ASCII.GetBytes("Melissa").CopyTo(naPlain.AsSpan(Mh1ToMhgConverter.CharacterNameOffset));
    naPlain[Mh1ToMhgConverter.NameTerminatorMarkerOffset] = Mh1ToMhgConverter.ExpectedNameTerminatorMarker;
    BinaryPrimitives.WriteUInt32LittleEndian(naPlain.AsSpan(Mh1ToMhgConverter.ZennyOffset, 4), 123456);
    new EquipmentEntry(0x01, 0x06, 0x00EE, 0x0000).Write(naPlain.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset));
    new EquipmentEntry(0x01, 0x00, 0x0019, 0x0000).Write(naPlain.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + 6));
    new EquipmentEntry(0x01, 0x03, 0x001D, 0x0000).Write(naPlain.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + 12));
    // Equipped box indices: Weapon=0, Legs=1, Head=0xFF, Chest=2, Arms=0xFF, Waist=0xFF
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset + 0] = 0x00;
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset + 1] = 0x01;
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset + 2] = 0xFF;
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset + 3] = 0x02;
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset + 4] = 0xFF;
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset + 5] = 0xFF;
    new ItemEntry(0x0008, 1).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemBoxOffset)); // Rarity 5 -> kept as MHG 0x001C
    new ItemEntry(0x0001, 10).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemBoxOffset + 4)); // Rarity 1 -> converted to 140z
    new ItemEntry(0x011A, 99).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemBoxOffset + 8)); // NA-only promo item
    BinaryPrimitives.WriteUInt32LittleEndian(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaPlaytimeSecondsOffset, 4), 10804);
    new ItemEntry(0x0008, 1).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemPouchOffset)); // Rarity 5 -> kept as MHG 0x001C
    new ItemEntry(0x0000, 99).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemPouchOffset + 4)); // Invalid zero-ID pouch entry
    Encoding.ASCII.GetBytes("Greetings").CopyTo(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaShoutoutsOffset));

    byte[] donorPlain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mhg)];
    Encoding.ASCII.GetBytes("04112108391000").CopyTo(donorPlain.AsSpan(Mh1ToMhgConverter.BuildTagOffset));
    donorPlain[Mh1ToMhgConverter.MhgPlaytimeFlagOffset] = 0x40;
    donorPlain.AsSpan(Mh1ToMhgConverter.MhgPostBoxSentinelOffset, Mh1ToMhgConverter.MhgPostBoxSentinelLength).Fill(0xFF);
    byte[] donorEnc = SaveCipher.Encrypt(donorPlain, SaveVariant.Mhg, key: 0x7900, new byte[8]);

    var donorContainer = new Ps2SaveContainer("BISLPM-65869MHG", [
        new Ps2SaveFile("icon.sys", "PS2D"u8.ToArray()),
        new Ps2SaveFile("icon00.ico", [1, 2, 3, 4]),
        new Ps2SaveFile("BISLPM-65869MHG", donorEnc)
    ]);

    byte[] naEnc = SaveCipher.Encrypt(naPlain, SaveVariant.Mh1Na, key: 0x6817, new byte[8]);
    var sourceContainer = new Ps2SaveContainer("BASLUS-20896MH", [
        new Ps2SaveFile("icon.sys", "PS2D"u8.ToArray()),
        new Ps2SaveFile("BASLUS-20896MH", naEnc)
    ]);

    var result = Mh1ToMhgConverter.ConvertContainer(sourceContainer, donorContainer);
    Assert(result.Report.SourceVariant == SaveVariant.Mh1Na, "Expected Mh1Na source variant.");
    Assert(result.Report.TargetCharacterName == "Melissa", "Expected character name Melissa.");
    Assert(result.Report.Zenny == 123456 + 140, $"Expected Zenny 123596 (123456 + 140z refund), got {result.Report.Zenny}.");
    Assert(result.Report.EquipmentEntriesWritten == 3, "Expected 3 equipment entries written.");
    Assert(result.Report.ItemBoxEntriesRead == 3 && result.Report.ItemBoxEntriesWritten == 1 && result.Report.ItemBoxEntriesFiltered == 2,
        "Expected 1 kept Rarity 4+ item, 1 Rarity 1 item converted to Zenny, and 1 NA-only item filtered.");

    var decMhg = SaveCipher.Decrypt(result.MhgEncryptedPayload, SaveVariant.Mhg, "BISLPM-65869MHG");
    Assert(decMhg.ChecksumValid, "Converted MHG save checksum should be valid.");
    Assert(Encoding.ASCII.GetString(decMhg.PlaintextBody.AsSpan(Mh1ToMhgConverter.BuildTagOffset, 14)) == "04112108391000",
        "Expected MHG donor build tag to be preserved.");
    Assert(decMhg.PlaintextBody[Mh1ToMhgConverter.MhgPlaytimeFlagOffset] == 0x40,
        "Expected MHG playtime/box flag 0x40 to be preserved.");
    var eqWeapon = EquipmentEntry.Read(decMhg.PlaintextBody.AsSpan(Mh1ToMhgConverter.MhgEquippedWeaponOffset, 6));
    Assert(eqWeapon.Id == 0x00EE && eqWeapon.Flags == 0x00, "Expected equipped weapon 0x00EE at 0x10ECC.");
    Assert(decMhg.PlaintextBody[Mh1ToMhgConverter.MhgEquippedArmorIdsOffset + 0] == 0x19 &&
           decMhg.PlaintextBody[Mh1ToMhgConverter.MhgEquippedArmorIdsOffset + 1] == 0x00 &&
           decMhg.PlaintextBody[Mh1ToMhgConverter.MhgEquippedArmorIdsOffset + 2] == 0x1D,
        "Expected equipped armor IDs at 0x10ED2.");
    Assert(BinaryPrimitives.ReadUInt16LittleEndian(decMhg.PlaintextBody.AsSpan(Mh1ToMhgConverter.MhgEquippedBoxIndicesOffset, 2)) == 0 &&
           BinaryPrimitives.ReadUInt16LittleEndian(decMhg.PlaintextBody.AsSpan(Mh1ToMhgConverter.MhgEquippedBoxIndicesOffset + 2, 2)) == 1 &&
           BinaryPrimitives.ReadUInt16LittleEndian(decMhg.PlaintextBody.AsSpan(Mh1ToMhgConverter.MhgEquippedBoxIndicesOffset + 4, 2)) == 0xFFFF &&
           BinaryPrimitives.ReadUInt16LittleEndian(decMhg.PlaintextBody.AsSpan(Mh1ToMhgConverter.MhgEquippedBoxIndicesOffset + 6, 2)) == 2,
        "Expected equipped box slot indices at 0x10F56.");
    var boxItem = ItemEntry.Read(decMhg.PlaintextBody.AsSpan(Mh1ToMhgConverter.DefaultMhgItemBoxOffset, 4));
    Assert(boxItem.Id == 0x001C && boxItem.Quantity == 1, "Expected remapped Item Box entry 0x001C at 0x109A4.");
    Assert(BinaryPrimitives.ReadUInt32LittleEndian(decMhg.PlaintextBody.AsSpan(Mh1ToMhgConverter.MhgPlaytimeSecondsOffset, 4)) == 10804,
        "Expected Playtime 10804s at 0x10E74.");
    var pouch0 = ItemEntry.Read(decMhg.PlaintextBody.AsSpan(Mh1ToMhgConverter.MhgItemPouchOffset, 4));
    var pouch1 = ItemEntry.Read(decMhg.PlaintextBody.AsSpan(Mh1ToMhgConverter.MhgItemPouchOffset + 4, 4));
    Assert(pouch0.Id == 0x001C && pouch0.Quantity == 1 && pouch1.IsEmpty,
        "Expected remapped pouch item 0x001C at 0x10E7C and filtered zero-ID entry at slot 1.");

    byte[] psu = PsuArchive.Write(result.MhgContainer);
    var reloaded = SaveInputReader.LoadFromBytes(psu, "BISLPM-65869MHG.psu");
    Assert(reloaded.ContainerName == "BISLPM-65869MHG" && reloaded.Container?.Files.Count == 3,
        "Expected complete MHG .psu container.");
});

RunTest("Mh1ToMhgConverter converts NA MH1 to JP MH1 (BISLPM-65495MH) and prioritizes equipped gear on overflow", () =>
{
    byte[] naPlain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1Na)];
    Encoding.ASCII.GetBytes("Melissa").CopyTo(naPlain.AsSpan(Mh1ToMhgConverter.CharacterNameOffset));
    naPlain[Mh1ToMhgConverter.NameTerminatorMarkerOffset] = Mh1ToMhgConverter.ExpectedNameTerminatorMarker;
    BinaryPrimitives.WriteUInt32LittleEndian(naPlain.AsSpan(Mh1ToMhgConverter.ZennyOffset, 4), 50000);
    BinaryPrimitives.WriteUInt32LittleEndian(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaPlaytimeSecondsOffset, 4), 7200);

    // Populate 70 equipment entries (> 64 JP MH1 cap), with equipped weapon in slot 68 and chest in slot 69.
    for (int i = 0; i < 70; i++)
    {
        byte type = i == 68 ? (byte)0x06 : i == 69 ? (byte)0x03 : (byte)0x04;
        ushort id = (ushort)(i + 1);
        new EquipmentEntry(0x01, type, id, 0x0000).Write(naPlain.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + i * 6));
    }

    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset + 0] = 68;
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset + 1] = 0xFF;
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset + 2] = 0xFF;
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset + 3] = 69;
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset + 4] = 0xFF;
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset + 5] = 0xFF;

    // Populate 105 items (> 100 JP MH1 cap).
    for (int i = 0; i < 105; i++)
    {
        new ItemEntry((ushort)(i + 1), 2).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemBoxOffset + i * 4));
    }

    new ItemEntry(0x0005, 3).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemPouchOffset));
    Encoding.ASCII.GetBytes("Hello").CopyTo(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaShoutoutsOffset));

    byte[] jp1DonorPlain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    Encoding.ASCII.GetBytes("1000").CopyTo(jp1DonorPlain.AsSpan(0x1020A));
    byte[] jp1DonorEnc = SaveCipher.Encrypt(jp1DonorPlain, SaveVariant.Mh1, key: 0x00B0, new byte[8]);

    var jp1DonorContainer = new Ps2SaveContainer("BISLPM-65495MH", [
        new Ps2SaveFile("icon.sys", "PS2D"u8.ToArray()),
        new Ps2SaveFile("icon00.ico", [5, 6, 7, 8]),
        new Ps2SaveFile("BISLPM-65495MH", jp1DonorEnc)
    ]);

    byte[] naEnc = SaveCipher.Encrypt(naPlain, SaveVariant.Mh1Na, key: 0x6817, new byte[8]);
    var sourceContainer = new Ps2SaveContainer("BASLUS-20896MH", [
        new Ps2SaveFile("icon.sys", "PS2D"u8.ToArray()),
        new Ps2SaveFile("BASLUS-20896MH", naEnc)
    ]);

    var options = new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mh1);
    var result = Mh1ToMhgConverter.ConvertContainer(sourceContainer, jp1DonorContainer, options: options);

    Assert(result.Report.EquipmentEntriesRead == 70 &&
           result.Report.EquipmentEntriesWritten == Mh1ToMhgConverter.Mh1JpEquipmentBoxCapacity &&
           result.Report.EquipmentEntriesFiltered == 6,
        "Expected 64 equipment kept and 6 overflow dropped for JP MH1.");
    Assert(result.Report.ItemBoxEntriesRead == 105 &&
           result.Report.ItemBoxEntriesWritten == Mh1ToMhgConverter.Mh1JpItemBoxCapacity &&
           result.Report.ItemBoxEntriesFiltered == 5,
        "Expected 100 items kept and 5 overflow dropped for JP MH1.");

    var decJp1 = SaveCipher.Decrypt(result.MhgEncryptedPayload, SaveVariant.Mh1, "BISLPM-65495MH");
    Assert(decJp1.ChecksumValid, "Converted JP MH1 checksum should be valid.");
    Assert(result.MhgContainer.DirectoryName == "BISLPM-65495MH", "Expected BISLPM-65495MH container name.");

    var eqWeapon = EquipmentEntry.Read(decJp1.PlaintextBody.AsSpan(Mh1ToMhgConverter.Mh1JpEquippedWeaponOffset, 6));
    Assert(eqWeapon.Id == 69 && eqWeapon.Type == 0x06, "Expected prioritized equipped weapon (slot 68, id 69) preserved.");
    Assert(decJp1.PlaintextBody[Mh1ToMhgConverter.Mh1JpEquippedArmorIdsOffset + 2] == 70,
        "Expected prioritized equipped chest armor (slot 69, id 70) preserved.");

    byte weaponSlot = decJp1.PlaintextBody[Mh1ToMhgConverter.Mh1JpEquippedBoxIndicesOffset + 0];
    byte chestSlot = decJp1.PlaintextBody[Mh1ToMhgConverter.Mh1JpEquippedBoxIndicesOffset + 3];
    Assert(weaponSlot < 64 && chestSlot < 64, "Expected remapped equipped box indices within 0..63.");
    Assert(EquipmentEntry.Read(decJp1.PlaintextBody.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + weaponSlot * 6, 6)).Id == 69,
        "Remapped weapon box slot should point to id 69.");

    var jpBox0 = ItemEntry.Read(decJp1.PlaintextBody.AsSpan(Mh1ToMhgConverter.Mh1JpItemBoxOffset, 4));
    Assert(jpBox0.Id == 1 && jpBox0.Quantity == 2, "Expected JP MH1 item box at 0x1041C.");
    Assert(BinaryPrimitives.ReadUInt32LittleEndian(decJp1.PlaintextBody.AsSpan(Mh1ToMhgConverter.Mh1JpPlaytimeSecondsOffset, 4)) == 7200,
        "Expected JP MH1 playtime 7200s at 0x105CC.");
    Assert(Encoding.ASCII.GetString(decJp1.PlaintextBody.AsSpan(Mh1ToMhgConverter.Mh1JpShoutoutsOffset, 5)) == "Hello",
        "Expected JP MH1 shoutout at 0x10FF8.");
});

RunTest("Ps2MemoryCardWriter and PsuArchive keep default 0x8427 mode on dot and dotdot entries", () =>
{
    var protectedContainer = new Ps2SaveContainer(
        DirectoryName: "BISLPM-65495MH",
        Files:
        [
            new Ps2SaveFile("BISLPM-65495MH", new byte[128], Mode: Ps2DirEntry.DefaultFileMode)
        ],
        DirectoryMode: 0x842F);

    byte[] psuBytes = PsuArchive.Write(protectedContainer);
    var psuRoot = Ps2DirEntry.Read(psuBytes.AsSpan(0, Ps2DirEntry.SizeBytes));
    var psuDot = Ps2DirEntry.Read(psuBytes.AsSpan(Ps2DirEntry.SizeBytes, Ps2DirEntry.SizeBytes));
    var psuDotDot = Ps2DirEntry.Read(psuBytes.AsSpan(Ps2DirEntry.SizeBytes * 2, Ps2DirEntry.SizeBytes));
    Assert(psuRoot.Mode == 0x842F, $"Expected PSU root mode 0x842F, got 0x{psuRoot.Mode:X4}.");
    Assert(psuDot.Mode == Ps2DirEntry.DefaultDirectoryMode, $"Expected PSU '.' mode 0x8427, got 0x{psuDot.Mode:X4}.");
    Assert(psuDotDot.Mode == Ps2DirEntry.DefaultDirectoryMode, $"Expected PSU '..' mode 0x8427, got 0x{psuDotDot.Mode:X4}.");

    byte[] baseCard = BuildSyntheticPs2Card([], includeEcc: true);
    byte[] writtenCard = Ps2MemoryCardWriter.WriteSaveContainer(baseCard, protectedContainer);
    var parsedCard = Ps2MemoryCard.Open(writtenCard);
    var dir = parsedCard.ListSaveDirectories().Single(d => d.Name == "BISLPM-65495MH");
    Assert(dir.Mode == 0x842F, $"Expected card root dir mode 0x842F, got 0x{dir.Mode:X4}.");

    var children = parsedCard.ReadChildDirectoryEntries(dir);
    var mcDot = children.Single(c => c.Name == ".");
    var mcDotDot = children.Single(c => c.Name == "..");
    Assert(mcDot.Mode == Ps2DirEntry.DefaultDirectoryMode, $"Expected card '.' mode 0x8427, got 0x{mcDot.Mode:X4}.");
    Assert(mcDotDot.Mode == Ps2DirEntry.DefaultDirectoryMode, $"Expected card '..' mode 0x8427, got 0x{mcDotDot.Mode:X4}.");
});

RunTest("Import path preserves donor 0x105D3 flag and avoids writing blocked equipped weapon", () =>
{
    Assert(Mh1ToMhgConverter.ResolveTargetVariant(MhTransferMode.Direct) == SaveVariant.Mhg, "Direct should map to Mhg.");
    Assert(Mh1ToMhgConverter.ResolveTargetVariant(MhTransferMode.Import) == SaveVariant.Mh1, "Import should map to Mh1.");

    byte[] naPlain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1Na)];
    "NAHunter"u8.CopyTo(naPlain.AsSpan(Mh1ToMhgConverter.CharacterNameOffset));
    naPlain[Mh1ToMhgConverter.NameTerminatorMarkerOffset] = Mh1ToMhgConverter.ExpectedNameTerminatorMarker;
    naPlain[Mh1ToMhgConverter.Mh1NaPrePouchBlockOffset + 0x27] = 0x00;
    naPlain[Mh1ToMhgConverter.PlaytimeOffset] = 0x05;
    naPlain[Mh1ToMhgConverter.QuestFlagsOffset + 8] = 0xB0;
    naPlain[Mh1ToMhgConverter.Mh1NaPrePouchBlockOffset + 0x10] = 0xF8; // 0x105BC in JP MH1
    naPlain[Mh1ToMhgConverter.Mh1NaPrePouchBlockOffset + 0x9C] = 0xEF; // 0x10648 in JP MH1
    new ItemEntry(0x008E, 99).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemPouchOffset));

    // Put a blocked weapon in slot 0 (equipped) and a valid fallback weapon in slot 1.
    var blockedWeapon = new EquipmentEntry(0x01, 0x06, 0x00FA, 0x0000);
    var validWeapon = new EquipmentEntry(0x01, 0x06, 0x009C, 0x0000);
    blockedWeapon.Write(naPlain.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset, EquipmentEntry.SizeBytes));
    validWeapon.Write(naPlain.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + EquipmentEntry.SizeBytes, EquipmentEntry.SizeBytes));
    (blockedWeapon with { Flags = 0x00 }).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaEquippedWeaponOffset, EquipmentEntry.SizeBytes));
    naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset, 6).Fill(0xFF);
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset] = 0;

    byte[] jpDonorPlain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    jpDonorPlain[Mh1ToMhgConverter.PlaytimeOffset] = 0x04;
    jpDonorPlain[Mh1ToMhgConverter.Mh1JpPrePouchBlockOffset + 0x27] = 0x01; // 0x105D3 in real JP MH1

    var options = new Mh1ToMhgConversionOptions(
        TargetVariant: Mh1ToMhgConverter.ResolveTargetVariant(MhTransferMode.Import),
        AdditionalBlockedEquipment: new HashSet<(byte Type, ushort Id)> { (0x06, 0x00FA) },
        ClearItemPouch: true);

    var (outPlain, _) = Mh1ToMhgConverter.ConvertPlaintext(naPlain, SaveVariant.Mh1Na, jpDonorPlain, options);

    Assert(outPlain[0x105D3] == 0x01, $"Expected donor 0x105D3=0x01 to be preserved, got 0x{outPlain[0x105D3]:X2}.");
    Assert(outPlain[Mh1ToMhgConverter.PlaytimeOffset] == 0x04, "Expected clean JP MH1 donor 0x1027C preserved.");
    Assert(outPlain[Mh1ToMhgConverter.QuestFlagsOffset + 8] == 0x00, "Expected NA MH1 quest flags stripped for JP MH1 import.");
    Assert(outPlain[0x105BC] == 0x00 && outPlain[0x10648] == 0x00, "Expected NA MH1 unknown pre-pouch counters stripped.");
    Assert(ItemEntry.Read(outPlain.AsSpan(Mh1ToMhgConverter.Mh1JpItemPouchOffset, 4)).IsEmpty, "Expected pouch cleared when ClearItemPouch=true.");
    var equipped = EquipmentEntry.Read(outPlain.AsSpan(Mh1ToMhgConverter.Mh1JpEquippedWeaponOffset, EquipmentEntry.SizeBytes));
    Assert(equipped.Id == 0x009C, $"Expected fallback weapon 0x009C when slot 0 was blocked, got 0x{equipped.Id:X4}.");
    Assert(outPlain[Mh1ToMhgConverter.Mh1JpEquippedBoxIndicesOffset] == 0,
        $"Expected reindexed equipped box slot 0, got {outPlain[Mh1ToMhgConverter.Mh1JpEquippedBoxIndicesOffset]}.");
});

RunTest("MH1W-only Dual Blades survive in MHG while GMR Chrome Heart and Chrome Voucher are removed", () =>
{
    byte[] naPlain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1Na)];
    "MH1WHunt"u8.CopyTo(naPlain.AsSpan(Mh1ToMhgConverter.CharacterNameOffset));
    naPlain[Mh1ToMhgConverter.NameTerminatorMarkerOffset] = Mh1ToMhgConverter.ExpectedNameTerminatorMarker;

    // Slot 0: GMR The Chrome Heart (0x0103, equipped) -> removed; fallback equips Dual Blades (0x00EA)
    // Slot 1: Dual Blades Twin Dagger (0x00EA) -> MHG Twin Dagger (0x00EA)
    // Slot 2: Core Iron Sword (0x0001)
    // Slot 3: Unmapped melee ID beyond MH1W/MHG parity (0x0104) -> not converted
    var gmr = new EquipmentEntry(0x01, 0x06, 0x0103, 0x0000);
    var duals = new EquipmentEntry(0x01, 0x06, 0x00EA, 0x0000);
    var iron = new EquipmentEntry(0x01, 0x06, 0x0001, 0x0000);
    var unmappedWeapon = new EquipmentEntry(0x01, 0x06, 0x0104, 0x0000);
    gmr.Write(naPlain.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset));
    duals.Write(naPlain.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + 6));
    iron.Write(naPlain.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + 12));
    unmappedWeapon.Write(naPlain.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + 18));
    (gmr with { Flags = 0x00 }).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaEquippedWeaponOffset));
    naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset, 6).Fill(0xFF);
    naPlain[Mh1ToMhgConverter.Mh1NaEquippedBoxIndicesOffset] = 0;

    new ItemEntry(0x0008, 3).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemBoxOffset)); // Rarity 5 -> kept as 0x001C (max 1), 2 refunded (6908z)
    new ItemEntry(0x0006, 5).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemBoxOffset + 4)); // Rarity 2 -> converted to 1250z
    new ItemEntry(0x011A, 3).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemBoxOffset + 8));
    new ItemEntry(Mh1ToMhgConverter.NaChromeVoucherItemId, 5).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemBoxOffset + 12)); // Chrome Voucher in box
    new ItemEntry(Mh1ToMhgConverter.NaChromeVoucherItemId, 2).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemPouchOffset)); // Chrome Voucher in pouch

    byte[] mhgDonor = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mhg)];
    var (mhgOut, mhgReport) = Mh1ToMhgConverter.ConvertPlaintext(
        naPlain,
        SaveVariant.Mh1Na,
        mhgDonor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mhg));

    Assert(mhgReport.EquipmentEntriesWritten == 2 && mhgReport.EquipmentEntriesFiltered == 2,
        $"Expected 2 kept equipment entries and 2 filtered for MHG, got {mhgReport.EquipmentEntriesWritten}/{mhgReport.EquipmentEntriesFiltered}.");
    Assert(EquipmentEntry.Read(mhgOut.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset, 6)).Id == 0x00EA,
        "Expected Dual Blades (0x00EA) compacted to slot 0 in MHG.");
    Assert(EquipmentEntry.Read(mhgOut.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset + 6, 6)).Id == 0x0001,
        "Expected Iron Sword (0x0001) compacted to slot 1 in MHG.");
    Assert(EquipmentEntry.Read(mhgOut.AsSpan(Mh1ToMhgConverter.MhgEquippedWeaponOffset, 6)).Id == 0x00EA,
        "Expected equipped weapon fallback to Dual Blades (0x00EA) when GMR The Chrome Heart is removed.");
    Assert(BinaryPrimitives.ReadUInt16LittleEndian(mhgOut.AsSpan(Mh1ToMhgConverter.MhgEquippedBoxIndicesOffset, 2)) == 0,
        "Expected equipped weapon box index to point to reindexed slot 0.");
    Assert(mhgReport.Warnings.Any(w => w.Contains("GMR The Chrome Heart", StringComparison.Ordinal)),
        "Expected conversion warning noting GMR The Chrome Heart removal.");
    Assert(mhgReport.Warnings.Any(w => w.Contains("Chrome Voucher", StringComparison.Ordinal)),
        "Expected conversion warning noting Chrome Voucher removal.");
    Assert(!mhgReport.Warnings.Any(w => w.Contains("G-Blade", StringComparison.Ordinal)),
        "Did not expect GMR Chrome Heart to map to G-Blade.");
    Assert(mhgReport.ItemBoxEntriesWritten == 1 && mhgReport.ItemBoxEntriesFiltered == 3,
        $"Expected 1 kept Rarity 5 item and 3 filtered/converted items, got {mhgReport.ItemBoxEntriesWritten}/{mhgReport.ItemBoxEntriesFiltered}.");
    Assert(mhgReport.Zenny == 6908 + 1250,
        $"Expected Zenny 8158 from max-stack overflow + Rarity 2 refund (and 0z for Chrome Voucher), got {mhgReport.Zenny}.");
    Assert(ItemEntry.Read(mhgOut.AsSpan(Mh1ToMhgConverter.DefaultMhgItemBoxOffset, 4)) == new ItemEntry(0x001C, 1),
        "Expected remapped MHG item 0x001C capped to max stack 1.");
    Assert(ItemEntry.Read(mhgOut.AsSpan(Mh1ToMhgConverter.MhgItemPouchOffset, 4)).IsEmpty,
        "Expected Chrome Voucher (0x011D) removed from MHG pouch.");

    // Even when FilterNaPromotionalEntries is disabled, GMR The Chrome Heart and Chrome Voucher are still removed.
    var (unfilteredOut, unfilteredReport) = Mh1ToMhgConverter.ConvertPlaintext(
        naPlain,
        SaveVariant.Mh1Na,
        mhgDonor,
        new Mh1ToMhgConversionOptions(FilterNaPromotionalEntries: false, TargetVariant: SaveVariant.Mhg));
    Assert(unfilteredReport.EquipmentEntriesWritten == 3 && unfilteredReport.EquipmentEntriesFiltered == 1,
        $"Expected GMR The Chrome Heart removed even with FilterNaPromotionalEntries=false, got {unfilteredReport.EquipmentEntriesWritten}/{unfilteredReport.EquipmentEntriesFiltered}.");
    Assert(EquipmentEntry.Read(unfilteredOut.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset, 6)).Id == 0x00EA,
        "Expected Dual Blades (0x00EA) at slot 0 when GMR Chrome Heart is removed with FilterNaPromotionalEntries=false.");
    Assert(unfilteredReport.ItemBoxEntriesWritten == 1 && unfilteredReport.ItemBoxEntriesFiltered == 3,
        $"Expected Chrome Voucher removed from box even with FilterNaPromotionalEntries=false, got {unfilteredReport.ItemBoxEntriesWritten}/{unfilteredReport.ItemBoxEntriesFiltered}.");
    Assert(ItemEntry.Read(unfilteredOut.AsSpan(Mh1ToMhgConverter.MhgItemPouchOffset, 4)).IsEmpty,
        "Expected Chrome Voucher (0x011D) removed from pouch even with FilterNaPromotionalEntries=false.");

    // Now convert the same save for JP MH1 import without manual AdditionalBlockedEquipment:
    // GMR The Chrome Heart (0x0103), Dual Blades (0x00EA), and 0x0104 all lack JP MH1 counterparts -> omit all 3 and fall back to Iron Sword (0x0001).
    byte[] jp1Donor = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    var (jp1Out, jp1Report) = Mh1ToMhgConverter.ConvertPlaintext(
        naPlain,
        SaveVariant.Mh1Na,
        jp1Donor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mh1));

    Assert(jp1Report.EquipmentEntriesWritten == 1 && jp1Report.EquipmentEntriesFiltered == 3,
        $"Expected only 1 valid JP MH1 weapon kept and 3 omitted, got {jp1Report.EquipmentEntriesWritten}/{jp1Report.EquipmentEntriesFiltered}.");
    Assert(EquipmentEntry.Read(jp1Out.AsSpan(Mh1ToMhgConverter.EquipmentBoxOffset, 6)).Id == 0x0001,
        "Expected core Iron Sword (0x0001) retained for JP MH1.");
    Assert(EquipmentEntry.Read(jp1Out.AsSpan(Mh1ToMhgConverter.Mh1JpEquippedWeaponOffset, 6)).Id == 0x0001,
        "Expected equipped weapon fallback to Iron Sword (0x0001) when GMR The Chrome Heart is removed.");
    Assert(jp1Report.ItemBoxEntriesWritten == 2 && jp1Report.ItemBoxEntriesFiltered == 2,
        $"Expected 2 JP MH1 box items kept and 2 filtered (0x011A + Chrome Voucher), got {jp1Report.ItemBoxEntriesWritten}/{jp1Report.ItemBoxEntriesFiltered}.");
    Assert(ItemEntry.Read(jp1Out.AsSpan(Mh1ToMhgConverter.Mh1JpItemPouchOffset, 4)).IsEmpty,
        "Expected Chrome Voucher (0x011D) removed from JP MH1 pouch.");
});

RunTest("Hunter Rank and HRP carry over per official MHG Data Transfer rules across Direct and Import modes", () =>
{
    byte[] MakeNaSave(byte hr, uint hrp, bool onlineFlag)
    {
        byte[] plain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1Na)];
        "Ridley327"u8.CopyTo(plain.AsSpan(Mh1ToMhgConverter.CharacterNameOffset));
        plain[Mh1ToMhgConverter.NameTerminatorMarkerOffset] = Mh1ToMhgConverter.ExpectedNameTerminatorMarker;
        plain[Mh1ToMhgConverter.Mh1NaHunterRankOffset] = hr;
        BinaryPrimitives.WriteUInt32LittleEndian(plain.AsSpan(Mh1ToMhgConverter.HunterRankPointsOffset, 4), hrp);
        if (onlineFlag)
        {
            plain[Mh1ToMhgConverter.PlaytimeOffset] = Mh1ToMhgConverter.OnlineHunterRankFlagMask;
        }

        plain[Mh1ToMhgConverter.QuestFlagsOffset + 8] = 0xB0;
        return plain;
    }

    byte[] mhgDonor = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mhg)];
    mhgDonor[Mh1ToMhgConverter.MhgHunterRankOffset] = 0x01;
    mhgDonor[Mh1ToMhgConverter.PlaytimeOffset] = 0x04;
    mhgDonor[Mh1ToMhgConverter.MhgPlaytimeFlagOffset] = 0x40;

    byte[] jp1Donor = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    jp1Donor[Mh1ToMhgConverter.Mh1JpHunterRankOffset] = 0x01;
    jp1Donor[Mh1ToMhgConverter.PlaytimeOffset] = 0x04;

    // 1. NA MH1 -> MHG Direct with HR 15 / 55,174 HRP (Ridley327 case): capped to HR 13 / 26,800 HRP.
    var (mhg15Out, mhg15Report) = Mh1ToMhgConverter.ConvertPlaintext(
        MakeNaSave(15, 55_174, onlineFlag: true),
        SaveVariant.Mh1Na,
        mhgDonor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mhg));
    Assert(mhg15Out[Mh1ToMhgConverter.MhgHunterRankOffset] == 13,
        $"Expected MHG HR capped at 13, got {mhg15Out[Mh1ToMhgConverter.MhgHunterRankOffset]}.");
    Assert(BinaryPrimitives.ReadUInt32LittleEndian(mhg15Out.AsSpan(Mh1ToMhgConverter.HunterRankPointsOffset, 4)) == 26_800,
        "Expected MHG HR 13 base HRP 26,800 at 0x10274.");
    Assert((mhg15Out[Mh1ToMhgConverter.PlaytimeOffset] & Mh1ToMhgConverter.OnlineHunterRankFlagMask) != 0,
        "Expected online/HR display bit 0x10 set at 0x1027C.");
    Assert(mhg15Out[Mh1ToMhgConverter.MhgPlaytimeFlagOffset] == 0x40,
        "Expected MHG 0x1027F flag 0x40 preserved.");
    Assert(mhg15Report.SourceHunterRank == 15 && mhg15Report.TargetHunterRank == 13 &&
           mhg15Report.SourceHunterRankPoints == 55_174 && mhg15Report.TargetHunterRankPoints == 26_800,
        "Expected ConversionReport HR/HRP fields to reflect HR 15 (55,174) -> HR 13 (26,800).");
    Assert(mhg15Report.Warnings.Any(w => w.Contains("caps imported Hunter Rank at HR 13", StringComparison.Ordinal)),
        "Expected warning noting HR 13 cap.");

    // 2. NA MH1 -> MHG Direct with HR 8 / 10,500 HRP: keeps HR 8 and sets MHG HR 8 base HRP (8,800).
    var (mhg8Out, mhg8Report) = Mh1ToMhgConverter.ConvertPlaintext(
        MakeNaSave(8, 10_500, onlineFlag: true),
        SaveVariant.Mh1Na,
        mhgDonor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mhg));
    Assert(mhg8Out[Mh1ToMhgConverter.MhgHunterRankOffset] == 8,
        $"Expected MHG HR 8, got {mhg8Out[Mh1ToMhgConverter.MhgHunterRankOffset]}.");
    Assert(BinaryPrimitives.ReadUInt32LittleEndian(mhg8Out.AsSpan(Mh1ToMhgConverter.HunterRankPointsOffset, 4)) == 8_800,
        "Expected MHG HR 8 base HRP 8,800.");
    Assert((mhg8Out[Mh1ToMhgConverter.PlaytimeOffset] & Mh1ToMhgConverter.OnlineHunterRankFlagMask) != 0,
        "Expected online/HR display bit 0x10 set for HR 8.");
    Assert(mhg8Report.TargetHunterRank == 8 && mhg8Report.TargetHunterRankPoints == 8_800,
        "Expected report HR 8 / 8,800 HRP.");

    // 3. NA MH1 -> MHG Direct with HR 1 / 200 HRP & online bit 0x10: HR 1, 0 HRP, bit 0x10 set.
    var (mhg1Out, _) = Mh1ToMhgConverter.ConvertPlaintext(
        MakeNaSave(1, 200, onlineFlag: true),
        SaveVariant.Mh1Na,
        mhgDonor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mhg));
    Assert(mhg1Out[Mh1ToMhgConverter.MhgHunterRankOffset] == 1,
        $"Expected MHG HR 1, got {mhg1Out[Mh1ToMhgConverter.MhgHunterRankOffset]}.");
    Assert(BinaryPrimitives.ReadUInt32LittleEndian(mhg1Out.AsSpan(Mh1ToMhgConverter.HunterRankPointsOffset, 4)) == 0,
        "Expected MHG HR 1 base HRP 0.");
    Assert((mhg1Out[Mh1ToMhgConverter.PlaytimeOffset] & Mh1ToMhgConverter.OnlineHunterRankFlagMask) != 0,
        "Expected online/HR display bit 0x10 preserved for HR 1.");

    // 4. JP MH1 -> MHG Direct (sanitizeNaFlags == false) with HR 15 / 55,174 HRP: capped to HR 13 / 26,800 HRP.
    byte[] jpSource = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    "JPTest"u8.CopyTo(jpSource.AsSpan(Mh1ToMhgConverter.CharacterNameOffset));
    jpSource[Mh1ToMhgConverter.NameTerminatorMarkerOffset] = Mh1ToMhgConverter.ExpectedNameTerminatorMarker;
    jpSource[Mh1ToMhgConverter.Mh1JpHunterRankOffset] = 15;
    BinaryPrimitives.WriteUInt32LittleEndian(jpSource.AsSpan(Mh1ToMhgConverter.HunterRankPointsOffset, 4), 55_174);
    jpSource[Mh1ToMhgConverter.PlaytimeOffset] = Mh1ToMhgConverter.OnlineHunterRankFlagMask;
    var (jpToMhgOut, _) = Mh1ToMhgConverter.ConvertPlaintext(
        jpSource,
        SaveVariant.Mh1,
        mhgDonor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mhg));
    Assert(jpToMhgOut[Mh1ToMhgConverter.MhgHunterRankOffset] == 13 &&
           BinaryPrimitives.ReadUInt32LittleEndian(jpToMhgOut.AsSpan(Mh1ToMhgConverter.HunterRankPointsOffset, 4)) == 26_800,
        "Expected JP MH1 -> MHG Direct to cap HR 15 -> HR 13 and set 26,800 HRP.");

    // 5. NA MH1 -> JP MH1 Import with HR 15 / 55,174 HRP: preserves HR 15 & 55,174 HRP while sanitizing quest flags.
    var (importOut, importReport) = Mh1ToMhgConverter.ConvertPlaintext(
        MakeNaSave(15, 55_174, onlineFlag: true),
        SaveVariant.Mh1Na,
        jp1Donor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mh1));
    Assert(importOut[Mh1ToMhgConverter.Mh1JpHunterRankOffset] == 15,
        $"Expected JP MH1 import HR 15 at 0x105D3, got {importOut[Mh1ToMhgConverter.Mh1JpHunterRankOffset]}.");
    Assert(BinaryPrimitives.ReadUInt32LittleEndian(importOut.AsSpan(Mh1ToMhgConverter.HunterRankPointsOffset, 4)) == 55_174,
        "Expected JP MH1 import HRP 55,174 preserved at 0x10274.");
    Assert((importOut[Mh1ToMhgConverter.PlaytimeOffset] & Mh1ToMhgConverter.OnlineHunterRankFlagMask) != 0,
        "Expected online/HR display bit 0x10 set in JP MH1 import.");
    Assert(importOut[Mh1ToMhgConverter.QuestFlagsOffset + 8] == 0x00,
        "Expected unrelated NA quest flags to remain sanitized in JP MH1 import.");
    Assert(importReport.SourceHunterRank == 15 && importReport.TargetHunterRank == 15 &&
           importReport.SourceHunterRankPoints == 55_174 && importReport.TargetHunterRankPoints == 55_174,
        "Expected Import report HR/HRP fields to show HR 15 (55,174) preserved.");

    // 6. Offline source save (HR 0, HRP 0, bit 0x10 clear) preserves donor HR byte (0x01) and keeps HRP/bit clear.
    var (offlineOut, offlineReport) = Mh1ToMhgConverter.ConvertPlaintext(
        MakeNaSave(0, 0, onlineFlag: false),
        SaveVariant.Mh1Na,
        mhgDonor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mhg));
    Assert(offlineOut[Mh1ToMhgConverter.MhgHunterRankOffset] == 0x01,
        $"Expected offline save to preserve donor HR byte 0x01, got 0x{offlineOut[Mh1ToMhgConverter.MhgHunterRankOffset]:X2}.");
    Assert(BinaryPrimitives.ReadUInt32LittleEndian(offlineOut.AsSpan(Mh1ToMhgConverter.HunterRankPointsOffset, 4)) == 0,
        "Expected offline save HRP 0.");
    Assert((offlineOut[Mh1ToMhgConverter.PlaytimeOffset] & Mh1ToMhgConverter.OnlineHunterRankFlagMask) == 0,
        "Expected offline save bit 0x10 to stay clear.");
    Assert(offlineReport.SourceHunterRank == 0 && offlineReport.TargetHunterRank == 0,
        "Expected offline report HR fields to be 0.");
});

RunTest("Town 1*-3* quest clears (bits 1..50 and Lao-Shan 101->140) carry over while Village and 4*+ remain reset", () =>
{
    static void SetBit(byte[] buf, int baseOff, int bit)
        => buf[baseOff + (bit >> 3)] |= (byte)(1 << (bit & 7));

    static bool GetBit(byte[] buf, int baseOff, int bit)
        => (buf[baseOff + (bit >> 3)] & (1 << (bit & 7))) != 0;

    byte[] PopulateQuestClears(byte[] plain, int bitfieldBase)
    {
        // Town 1*-3* bits 1..50
        for (int b = 1; b <= 50; b++)
        {
            SetBit(plain, bitfieldBase, b);
        }

        // Town 4*+ bits 51..54 and 70 (must NOT carry over)
        foreach (int b in new[] { 51, 52, 53, 54, 70 })
        {
            SetBit(plain, bitfieldBase, b);
        }

        // Town 3* Urgent Lao-Shan Lung (MH1 bit 101 -> MHG bit 140)
        SetBit(plain, bitfieldBase, Mh1ToMhgConverter.Mh1TownLaoShanQuestBit);

        // Village quests 131..140 (must NOT carry over; Village stays reset)
        for (int b = 131; b <= 140; b++)
        {
            SetBit(plain, bitfieldBase, b);
        }

        return plain;
    }

    byte[] naPlain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1Na)];
    "Ridley327"u8.CopyTo(naPlain.AsSpan(Mh1ToMhgConverter.CharacterNameOffset));
    naPlain[Mh1ToMhgConverter.NameTerminatorMarkerOffset] = Mh1ToMhgConverter.ExpectedNameTerminatorMarker;
    PopulateQuestClears(naPlain, Mh1ToMhgConverter.Mh1NaPrePouchBlockOffset);

    byte[] mhgDonor = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mhg)];
    mhgDonor[Mh1ToMhgConverter.MhgPlaytimeFlagOffset] = 0x40;
    byte[] jp1Donor = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];

    // 1. Direct (Mh1Na -> Mhg): 51 Town quests carried over (bits 1..50 + MHG bit 140); bits 51..139 and 141..255 clear.
    var (mhgOut, mhgReport) = Mh1ToMhgConverter.ConvertPlaintext(
        naPlain,
        SaveVariant.Mh1Na,
        mhgDonor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mhg));
    Assert(mhgReport.TownQuestsCleared == 51,
        $"Expected 51 Town quests cleared in Direct report, got {mhgReport.TownQuestsCleared}.");
    for (int b = 0; b < 256; b++)
    {
        bool expected = (b >= 1 && b <= 50) || b == Mh1ToMhgConverter.MhgTownLaoShanQuestBit;
        Assert(GetBit(mhgOut, Mh1ToMhgConverter.MhgPrePouchBlockOffset, b) == expected,
            $"Direct MHG bit {b}: expected {expected}.");
    }

    // 2. Direct (Mh1 -> Mhg, sanitizeNaFlags == false): raw MH1 bits 51..54 and 131..135 do not leak into MHG.
    byte[] jpSource = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1)];
    "JPHunter"u8.CopyTo(jpSource.AsSpan(Mh1ToMhgConverter.CharacterNameOffset));
    jpSource[Mh1ToMhgConverter.NameTerminatorMarkerOffset] = Mh1ToMhgConverter.ExpectedNameTerminatorMarker;
    PopulateQuestClears(jpSource, Mh1ToMhgConverter.Mh1JpPrePouchBlockOffset);

    var (jpToMhgOut, jpToMhgReport) = Mh1ToMhgConverter.ConvertPlaintext(
        jpSource,
        SaveVariant.Mh1,
        mhgDonor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mhg));
    Assert(jpToMhgReport.TownQuestsCleared == 51,
        $"Expected 51 Town quests cleared in JP->MHG report, got {jpToMhgReport.TownQuestsCleared}.");
    for (int b = 0; b < 256; b++)
    {
        bool expected = (b >= 1 && b <= 50) || b == Mh1ToMhgConverter.MhgTownLaoShanQuestBit;
        Assert(GetBit(jpToMhgOut, Mh1ToMhgConverter.MhgPrePouchBlockOffset, b) == expected,
            $"JP->MHG bit {b}: expected {expected}.");
    }

    // 3. Import (Mh1Na -> Mh1): 51 Town quests carried over (bits 1..50 + MH1 bit 101); 4*+ and Village bits clear.
    var (importOut, importReport) = Mh1ToMhgConverter.ConvertPlaintext(
        naPlain,
        SaveVariant.Mh1Na,
        jp1Donor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mh1));
    Assert(importReport.TownQuestsCleared == 51,
        $"Expected 51 Town quests cleared in Import report, got {importReport.TownQuestsCleared}.");
    for (int b = 0; b < 256; b++)
    {
        bool expected = (b >= 1 && b <= 50) || b == Mh1ToMhgConverter.Mh1TownLaoShanQuestBit;
        Assert(GetBit(importOut, Mh1ToMhgConverter.Mh1JpPrePouchBlockOffset, b) == expected,
            $"Import JP MH1 bit {b}: expected {expected}.");
    }
});

RunTest("Direct MHG item box sells Rarity 1-3 first, smart-smooshes stacks, and deletes overflow past unlocked pages", () =>
{
    byte[] guideProbe = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mhg)];
    guideProbe[Mh1ToMhgConverter.MhgItemBoxGuidesOffset] = 0x00;
    Assert(Mh1ToMhgConverter.GetUnlockedMhgItemBoxCapacity(guideProbe) == 100, "Expected 100 slots with no guides.");
    guideProbe[Mh1ToMhgConverter.MhgItemBoxGuidesOffset] = 0x01;
    Assert(Mh1ToMhgConverter.GetUnlockedMhgItemBoxCapacity(guideProbe) == 200, "Expected 200 slots with Organizer Guide.");
    guideProbe[Mh1ToMhgConverter.MhgItemBoxGuidesOffset] = 0x02;
    Assert(Mh1ToMhgConverter.GetUnlockedMhgItemBoxCapacity(guideProbe) == 200, "Expected 200 slots with Backpacker Guide.");
    guideProbe[Mh1ToMhgConverter.MhgItemBoxGuidesOffset] = 0x03;
    Assert(Mh1ToMhgConverter.GetUnlockedMhgItemBoxCapacity(guideProbe) == 300, "Expected 300 slots with both guides.");

    byte[] naPlain = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1Na)];
    "Smoosh"u8.CopyTo(naPlain.AsSpan(Mh1ToMhgConverter.CharacterNameOffset));
    naPlain[Mh1ToMhgConverter.NameTerminatorMarkerOffset] = Mh1ToMhgConverter.ExpectedNameTerminatorMarker;

    // 20 x Rarity 1 items (sold first -> 20 * 14z = 280z), plus empty gaps at slots 20..21 and 28..30.
    for (int s = 0; s < 20; s++)
    {
        new ItemEntry(0x0001, 1).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemBoxOffset + s * 4));
    }

    // 6 partial stacks of MH1 0x006A -> MHG 0x009C (Rarity 4, MaxStack 99): total 210 -> smooshes to 99, 99, 12 (3 slots).
    ushort[] partialQtys = [40, 40, 40, 40, 40, 10];
    for (int i = 0; i < partialQtys.Length; i++)
    {
        new ItemEntry(0x006A, partialQtys[i]).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemBoxOffset + (22 + i) * 4));
    }

    // 100 non-stackable Rarity 5 items (MH1 0x0008 -> MHG 0x001C, MaxStack 1).
    for (int i = 0; i < 100; i++)
    {
        new ItemEntry(0x0008, 1).Write(naPlain.AsSpan(Mh1ToMhgConverter.Mh1NaItemBoxOffset + (31 + i) * 4));
    }

    // 1. Fresh MHG donor (0x10EEF = 0x00 -> 100 unlocked slots):
    // 126 read -> 20 sold -> 106 kept -> smooshed to 103 -> 100 written, 3 overflow deleted.
    byte[] mhgFreshDonor = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mhg)];
    mhgFreshDonor[Mh1ToMhgConverter.MhgPlaytimeFlagOffset] = 0x40;
    var (freshOut, freshReport) = Mh1ToMhgConverter.ConvertPlaintext(
        naPlain,
        SaveVariant.Mh1Na,
        mhgFreshDonor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mhg));

    Assert(freshReport.Zenny == 280, $"Expected 280z from 20 Rarity 1 items, got {freshReport.Zenny}.");
    Assert(freshReport.ItemBoxEntriesRead == 126, $"Expected 126 read, got {freshReport.ItemBoxEntriesRead}.");
    Assert(freshReport.ItemBoxEntriesWritten == 100, $"Expected 100 written (Page 1 cap), got {freshReport.ItemBoxEntriesWritten}.");
    Assert(freshReport.ItemBoxEntriesFiltered == 23, $"Expected 23 filtered (20 sold + 3 overflow), got {freshReport.ItemBoxEntriesFiltered}.");
    Assert(ItemEntry.Read(freshOut.AsSpan(Mh1ToMhgConverter.DefaultMhgItemBoxOffset + 0 * 4, 4)) == new ItemEntry(0x009C, 99),
        "Expected slot 0 smooshed to 99.");
    Assert(ItemEntry.Read(freshOut.AsSpan(Mh1ToMhgConverter.DefaultMhgItemBoxOffset + 1 * 4, 4)) == new ItemEntry(0x009C, 99),
        "Expected slot 1 smooshed to 99.");
    Assert(ItemEntry.Read(freshOut.AsSpan(Mh1ToMhgConverter.DefaultMhgItemBoxOffset + 2 * 4, 4)) == new ItemEntry(0x009C, 12),
        "Expected slot 2 smooshed to remainder 12.");
    Assert(ItemEntry.Read(freshOut.AsSpan(Mh1ToMhgConverter.DefaultMhgItemBoxOffset + 99 * 4, 4)) == new ItemEntry(0x001C, 1),
        "Expected slot 99 populated.");
    for (int s = 100; s < Mh1ToMhgConverter.MhgItemBoxCapacity; s++)
    {
        Assert(ItemEntry.Read(freshOut.AsSpan(Mh1ToMhgConverter.DefaultMhgItemBoxOffset + s * 4, 4)).IsEmpty,
            $"Expected locked slot {s} to be empty.");
    }
    Assert(freshReport.Warnings.Any(w => w.Contains("Smart-compacted item box", StringComparison.Ordinal)),
        "Expected smart-compaction summary note.");
    Assert(freshReport.Warnings.Any(w => w.Contains("Deleted overflow item box slot", StringComparison.Ordinal)),
        "Expected deleted overflow item warning.");

    // 2. Donor with Organizer Guide (0x10EEF = 0x01 -> 200 unlocked slots): keeps all 103 smooshed slots.
    byte[] mhgExpandedDonor = new byte[SaveCipher.GetTotalBodyBytes(SaveVariant.Mhg)];
    mhgExpandedDonor[Mh1ToMhgConverter.MhgPlaytimeFlagOffset] = 0x40;
    mhgExpandedDonor[Mh1ToMhgConverter.MhgItemBoxGuidesOffset] = 0x01;
    var (expandedOut, expandedReport) = Mh1ToMhgConverter.ConvertPlaintext(
        naPlain,
        SaveVariant.Mh1Na,
        mhgExpandedDonor,
        new Mh1ToMhgConversionOptions(TargetVariant: SaveVariant.Mhg));

    Assert(expandedReport.ItemBoxEntriesWritten == 103 && expandedReport.ItemBoxEntriesFiltered == 20,
        $"Expected all 103 compacted slots kept with Organizer Guide, got {expandedReport.ItemBoxEntriesWritten}/{expandedReport.ItemBoxEntriesFiltered}.");
    Assert(ItemEntry.Read(expandedOut.AsSpan(Mh1ToMhgConverter.DefaultMhgItemBoxOffset + 102 * 4, 4)) == new ItemEntry(0x001C, 1),
        "Expected slot 102 populated on unlocked Page 2.");
});

Console.WriteLine($"All {passed} tests passed.");
return 0;

static byte[] BuildSyntheticPs2Card(IReadOnlyList<Ps2SaveContainer> saves, bool includeEcc)
{
    const int pageLen = 512;
    const int pagesPerCluster = 2;
    const int clusterSize = pageLen * pagesPerCluster; // 1024
    const uint clustersPerCard = 8192;
    const uint allocOffset = 41;
    const uint ifcCluster = 8;
    const uint fatStartCluster = 9;
    const int fatClusterCount = 32; // 32 * 256 = 8192 entries

    byte[][] logicalClusters = new byte[clustersPerCard][];
    for (int i = 0; i < clustersPerCard; i++)
    {
        logicalClusters[i] = new byte[clusterSize];
    }

    uint[] fat = new uint[clustersPerCard];
    uint nextRelCluster = 0;

    uint AllocChain(ReadOnlySpan<byte> data)
    {
        int needed = Math.Max(1, (data.Length + clusterSize - 1) / clusterSize);
        uint first = nextRelCluster;
        for (int i = 0; i < needed; i++)
        {
            uint current = nextRelCluster++;
            int offset = i * clusterSize;
            int copy = Math.Min(clusterSize, Math.Max(0, data.Length - offset));
            if (copy > 0)
            {
                data.Slice(offset, copy).CopyTo(logicalClusters[allocOffset + current]);
            }

            fat[current] = i == needed - 1
                ? 0xFFFF_FFFF
                : 0x8000_0000 | (current + 1);
        }

        return first;
    }

    // Reserve root directory clusters first
    uint rootEntryCount = (uint)(2 + saves.Count);
    uint rootCluster = AllocChain(new byte[rootEntryCount * Ps2DirEntry.SizeBytes]);
    var rootEntries = new List<Ps2DirEntry>
    {
        new(Ps2DirEntry.DefaultDirectoryMode, 0, rootEntryCount, default, rootCluster, 0, default, 0, "."),
        new(Ps2DirEntry.DefaultDirectoryMode, 0, 0, default, rootCluster, 0, default, 0, "..")
    };

    foreach (var save in saves)
    {
        uint childCount = (uint)(2 + save.Files.Count);
        byte[] dirBytes = new byte[childCount * Ps2DirEntry.SizeBytes];
        uint dirCluster = AllocChain(new byte[dirBytes.Length]);

        new Ps2DirEntry(Ps2DirEntry.DefaultDirectoryMode, 0, childCount, save.Created, dirCluster, 0, save.Modified, 0, ".")
            .Write(dirBytes.AsSpan(0, Ps2DirEntry.SizeBytes));
        new Ps2DirEntry(Ps2DirEntry.DefaultDirectoryMode, 0, 0, save.Created, rootCluster, 0, save.Modified, 0, "..")
            .Write(dirBytes.AsSpan(Ps2DirEntry.SizeBytes, Ps2DirEntry.SizeBytes));

        for (int i = 0; i < save.Files.Count; i++)
        {
            var file = save.Files[i];
            uint fileCluster = AllocChain(file.Data);
            new Ps2DirEntry(file.Mode, 0, (uint)file.Data.Length, file.Created, fileCluster, 0, file.Modified, file.Attr, file.Name)
                .Write(dirBytes.AsSpan((2 + i) * Ps2DirEntry.SizeBytes, Ps2DirEntry.SizeBytes));
        }

        // Write populated directory entries back into its allocated clusters
        uint cur = dirCluster;
        int written = 0;
        while (written < dirBytes.Length)
        {
            int chunk = Math.Min(clusterSize, dirBytes.Length - written);
            dirBytes.AsSpan(written, chunk).CopyTo(logicalClusters[allocOffset + cur]);
            written += chunk;
            uint next = fat[cur];
            if (next == 0xFFFF_FFFF) break;
            cur = next & 0x7FFF_FFFF;
        }

        rootEntries.Add(new Ps2DirEntry(
            save.DirectoryMode,
            0,
            childCount,
            save.Created,
            dirCluster,
            0,
            save.Modified,
            save.Attr,
            save.DirectoryName));
    }

    // Write root directory entries into root clusters
    byte[] rootBytes = new byte[rootEntries.Count * Ps2DirEntry.SizeBytes];
    for (int i = 0; i < rootEntries.Count; i++)
    {
        rootEntries[i].Write(rootBytes.AsSpan(i * Ps2DirEntry.SizeBytes, Ps2DirEntry.SizeBytes));
    }

    {
        uint cur = rootCluster;
        int written = 0;
        while (written < rootBytes.Length)
        {
            int chunk = Math.Min(clusterSize, rootBytes.Length - written);
            rootBytes.AsSpan(written, chunk).CopyTo(logicalClusters[allocOffset + cur]);
            written += chunk;
            uint next = fat[cur];
            if (next == 0xFFFF_FFFF) break;
            cur = next & 0x7FFF_FFFF;
        }
    }

    // Write Indirect FAT and FAT clusters
    for (int i = 0; i < fatClusterCount; i++)
    {
        uint fatPhys = fatStartCluster + (uint)i;
        BinaryPrimitives.WriteUInt32LittleEndian(logicalClusters[ifcCluster].AsSpan(i * 4, 4), fatPhys);
        for (int j = 0; j < 256; j++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                logicalClusters[fatPhys].AsSpan(j * 4, 4),
                fat[i * 256 + j]);
        }
    }

    // Write Superblock in cluster 0
    Span<byte> sb = logicalClusters[0];
    "Sony PS2 Memory Card Format "u8.CopyTo(sb);
    "1.2.0.0\0"u8.CopyTo(sb.Slice(0x1C));
    BinaryPrimitives.WriteUInt16LittleEndian(sb.Slice(0x28, 2), pageLen);
    BinaryPrimitives.WriteUInt16LittleEndian(sb.Slice(0x2A, 2), pagesPerCluster);
    BinaryPrimitives.WriteUInt16LittleEndian(sb.Slice(0x2C, 2), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(sb.Slice(0x30, 4), clustersPerCard);
    BinaryPrimitives.WriteUInt32LittleEndian(sb.Slice(0x34, 4), allocOffset);
    BinaryPrimitives.WriteUInt32LittleEndian(sb.Slice(0x38, 4), clustersPerCard - allocOffset);
    BinaryPrimitives.WriteUInt32LittleEndian(sb.Slice(0x3C, 4), rootCluster);
    BinaryPrimitives.WriteUInt32LittleEndian(sb.Slice(0x50, 4), ifcCluster);
    for (int i = 1; i < 32; i++)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(sb.Slice(0x50 + i * 4, 4), 0xFFFF_FFFF);
    }

    int pageStride = includeEcc ? pageLen + 16 : pageLen;
    byte[] raw = new byte[clustersPerCard * pagesPerCluster * pageStride];
    for (int c = 0; c < clustersPerCard; c++)
    {
        for (int p = 0; p < pagesPerCluster; p++)
        {
            int dstOffset = (c * pagesPerCluster + p) * pageStride;
            logicalClusters[c].AsSpan(p * pageLen, pageLen).CopyTo(raw.AsSpan(dstOffset, pageLen));
        }
    }

    return raw;
}

void RunTest(string name, Action body)
{
    body();
    passed++;
    Console.WriteLine($"[PASS] {name}");
}

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new Exception($"Assertion failed: {message}");
    }
}
