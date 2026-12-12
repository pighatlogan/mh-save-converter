using System.Buffers.Binary;

namespace MhSaveConverter.Core;

/// <summary>
/// Known PS2 Monster Hunter save payload layouts verified against MHSaveRepair.
/// </summary>
public enum SaveVariant
{
    Unknown = 0,
    Mh1 = 1,
    Mhg = 2,
    Mh1Na = 3
}

/// <summary>
/// 8-byte little-endian header at the start of an encrypted PS2 MH1/MHG save payload.
/// </summary>
public readonly record struct SaveHeader(
    ushort Magic,
    ushort Key,
    ushort StoredChecksum,
    ushort Dummy)
{
    public const ushort ExpectedMagic = 0x0100;
    public const ushort ExpectedDummy = 0x5963;
    public const int HeaderSizeBytes = 8;

    public bool HasValidConstants => Magic == ExpectedMagic && Dummy == ExpectedDummy;
}

/// <summary>
/// Result of decrypting and verifying a PS2 MH1/MHG save payload.
/// </summary>
public sealed record DecryptedSave(
    SaveVariant Variant,
    SaveHeader Header,
    ushort ComputedChecksum,
    bool ChecksumValid,
    byte[] PlaintextBody,
    byte[] TrailingBytes);

/// <summary>
/// Encryption, decryption, and checksum operations for PS2 Monster Hunter 1 and Monster Hunter G save payloads.
/// </summary>
public static class SaveCipher
{
    public const int Mh1BodyWords = 0x8A20;
    public const int Mh1NaBodyWords = 0x8DBC;
    public const int MhgBodyWords = 0x9860;
    public const int DefaultTrailerBytes = 8;
    public const ushort PrngMultiplier = 0x00B0;
    public const ushort PrngModulus = 0xFF53;

    public static int GetBodyWordCount(SaveVariant variant) => variant switch
    {
        SaveVariant.Mh1 => Mh1BodyWords,
        SaveVariant.Mh1Na => Mh1NaBodyWords,
        SaveVariant.Mhg => MhgBodyWords,
        _ => throw new ArgumentOutOfRangeException(nameof(variant), variant, "Unsupported save variant.")
    };

    public static int GetTotalBodyBytes(SaveVariant variant) => GetBodyWordCount(variant) * sizeof(ushort);

    public static SaveHeader ReadHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < SaveHeader.HeaderSizeBytes)
        {
            throw new InvalidDataException($"Save data is too short ({data.Length} bytes) to contain the 8-byte header.");
        }

        return new SaveHeader(
            Magic: BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0, 2)),
            Key: BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(2, 2)),
            StoredChecksum: BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(4, 2)),
            Dummy: BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(6, 2)));
    }

    public static SaveVariant DetectVariant(ReadOnlySpan<byte> data, string? fileNameHint = null)
    {
        if (data.Length < SaveHeader.HeaderSizeBytes)
        {
            return SaveVariant.Unknown;
        }

        var header = ReadHeader(data);
        if (!header.HasValidConstants)
        {
            return SaveVariant.Unknown;
        }

        int mhgExpectedBytes = SaveHeader.HeaderSizeBytes + GetTotalBodyBytes(SaveVariant.Mhg);
        int mh1NaExpectedBytes = SaveHeader.HeaderSizeBytes + GetTotalBodyBytes(SaveVariant.Mh1Na);
        int mh1ExpectedBytes = SaveHeader.HeaderSizeBytes + GetTotalBodyBytes(SaveVariant.Mh1);

        if (data.Length == mhgExpectedBytes || data.Length == mhgExpectedBytes + DefaultTrailerBytes)
        {
            return SaveVariant.Mhg;
        }

        if (data.Length == mh1NaExpectedBytes || data.Length == mh1NaExpectedBytes + DefaultTrailerBytes)
        {
            return SaveVariant.Mh1Na;
        }

        if (data.Length == mh1ExpectedBytes || data.Length == mh1ExpectedBytes + DefaultTrailerBytes)
        {
            return SaveVariant.Mh1;
        }

        if (!string.IsNullOrEmpty(fileNameHint))
        {
            if (fileNameHint.EndsWith("MHG", StringComparison.OrdinalIgnoreCase) && data.Length >= mhgExpectedBytes)
            {
                return SaveVariant.Mhg;
            }

            if (fileNameHint.Contains("BASLUS-20896", StringComparison.OrdinalIgnoreCase) && data.Length >= mh1NaExpectedBytes)
            {
                return SaveVariant.Mh1Na;
            }

            if (fileNameHint.EndsWith("MH", StringComparison.OrdinalIgnoreCase) && data.Length >= mh1ExpectedBytes)
            {
                return SaveVariant.Mh1;
            }
        }

        return SaveVariant.Unknown;
    }

    public static DecryptedSave Decrypt(ReadOnlySpan<byte> encryptedData, SaveVariant? variantOverride = null, string? fileNameHint = null)
    {
        var header = ReadHeader(encryptedData);
        if (!header.HasValidConstants)
        {
            throw new InvalidDataException(
                $"Invalid save header constants: Magic=0x{header.Magic:X4} (expected 0x{SaveHeader.ExpectedMagic:X4}), Dummy=0x{header.Dummy:X4} (expected 0x{SaveHeader.ExpectedDummy:X4}).");
        }

        SaveVariant variant = variantOverride ?? DetectVariant(encryptedData, fileNameHint);
        if (variant == SaveVariant.Unknown)
        {
            throw new InvalidDataException(
                $"Could not determine save variant for {encryptedData.Length}-byte payload. Specify --variant mh1 or --variant mhg.");
        }

        int bodyWords = GetBodyWordCount(variant);
        int bodyBytes = bodyWords * sizeof(ushort);
        int requiredBytes = SaveHeader.HeaderSizeBytes + bodyBytes;
        if (encryptedData.Length < requiredBytes)
        {
            throw new InvalidDataException(
                $"Save payload is too short for {variant}: expected at least {requiredBytes} bytes, got {encryptedData.Length}.");
        }

        byte[] plaintext = new byte[bodyBytes];
        ushort computedChecksum = TransformBody(
            encryptedData.Slice(SaveHeader.HeaderSizeBytes, bodyBytes),
            plaintext,
            header.Key,
            encrypt: false);

        byte[] trailing = encryptedData.Length > requiredBytes
            ? encryptedData.Slice(requiredBytes).ToArray()
            : [];

        return new DecryptedSave(
            Variant: variant,
            Header: header,
            ComputedChecksum: computedChecksum,
            ChecksumValid: computedChecksum == header.StoredChecksum,
            PlaintextBody: plaintext,
            TrailingBytes: trailing);
    }

    public static byte[] Encrypt(
        ReadOnlySpan<byte> plaintextBody,
        SaveVariant variant,
        ushort key,
        ReadOnlySpan<byte> trailingBytes = default)
    {
        int expectedBodyBytes = GetTotalBodyBytes(variant);
        if (plaintextBody.Length != expectedBodyBytes)
        {
            throw new ArgumentException(
                $"Plaintext length {plaintextBody.Length} does not match expected {expectedBodyBytes} bytes for {variant}.",
                nameof(plaintextBody));
        }

        byte[] output = new byte[SaveHeader.HeaderSizeBytes + expectedBodyBytes + trailingBytes.Length];
        ushort checksum = TransformBody(
            plaintextBody,
            output.AsSpan(SaveHeader.HeaderSizeBytes, expectedBodyBytes),
            key,
            encrypt: true);

        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(0, 2), SaveHeader.ExpectedMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(2, 2), key);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(4, 2), checksum);
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(6, 2), SaveHeader.ExpectedDummy);

        if (!trailingBytes.IsEmpty)
        {
            trailingBytes.CopyTo(output.AsSpan(SaveHeader.HeaderSizeBytes + expectedBodyBytes));
        }

        return output;
    }

    public static ushort ComputeChecksum(ReadOnlySpan<byte> plaintextBody)
    {
        if (plaintextBody.Length % 2 != 0)
        {
            throw new ArgumentException("Plaintext body length must be a multiple of 2 bytes.", nameof(plaintextBody));
        }

        ushort sum = 0;
        for (int offset = 0; offset < plaintextBody.Length; offset += 2)
        {
            sum += BinaryPrimitives.ReadUInt16LittleEndian(plaintextBody.Slice(offset, 2));
        }

        return sum;
    }

    private static ushort TransformBody(ReadOnlySpan<byte> source, Span<byte> destination, ushort initialKey, bool encrypt)
    {
        ushort key = initialKey;
        ushort sum = 0;

        for (int offset = 0; offset < source.Length; offset += 2)
        {
            ushort inputWord = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(offset, 2));
            ushort outputWord = (ushort)(inputWord ^ key);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(offset, 2), outputWord);

            sum += encrypt ? inputWord : outputWord;
            key = AdvanceKey(key);
        }

        return sum;
    }

    private static ushort AdvanceKey(ushort key)
    {
        if (key == 0)
        {
            key = 1;
        }

        return (ushort)(key * PrngMultiplier % PrngModulus);
    }
}
