namespace MhSaveConverter.Core;

/// <summary>
/// Summary of a loaded save input for UI display and selection.
/// </summary>
public sealed record SaveInspectionSummary(
    SaveInputFormat Format,
    SaveVariant Variant,
    string? ContainerName,
    string PayloadFileName,
    int PayloadBytes,
    ushort EncryptionKey,
    ushort StoredChecksum,
    ushort ComputedChecksum,
    bool ChecksumValid);

/// <summary>
/// High-level, UI-friendly facade for inspecting and converting Monster Hunter PS2 saves across
/// raw payloads, <c>.psu</c> archives, <c>.ps2</c>/<c>.mcd</c> memory cards, and save folders.
/// </summary>
public static class MhSaveConverterService
{
    /// <summary>
    /// Loads and verifies a Monster Hunter save from disk.
    /// </summary>
    public static SaveInspectionSummary InspectFile(
        string inputPath,
        SaveVariant? variantHint = null,
        string? saveSelector = null)
    {
        var loaded = SaveInputReader.Load(inputPath, variantHint, saveSelector);
        var decrypted = SaveCipher.Decrypt(loaded.EncryptedPayload, variantHint, loaded.PayloadFileName);

        return new SaveInspectionSummary(
            Format: loaded.Format,
            Variant: decrypted.Variant,
            ContainerName: loaded.ContainerName,
            PayloadFileName: loaded.PayloadFileName,
            PayloadBytes: loaded.EncryptedPayload.Length,
            EncryptionKey: decrypted.Header.Key,
            StoredChecksum: decrypted.Header.StoredChecksum,
            ComputedChecksum: decrypted.ComputedChecksum,
            ChecksumValid: decrypted.ChecksumValid);
    }

    /// <summary>
    /// Converts a source MH1 save file (<c>.ps2</c>, <c>.psu</c>, directory, or raw payload)
    /// into either MHG (<see cref="MhTransferMode.Direct"/>) or JP MH1 (<see cref="MhTransferMode.Import"/>)
    /// using the specified donor template path, and writes the converted result to <paramref name="outputPath"/>.
    /// </summary>
    public static Mh1ToMhgConversionResult ConvertFile(
        string sourcePath,
        string donorTemplatePath,
        string outputPath,
        MhTransferMode mode = MhTransferMode.Direct,
        SaveVariant? sourceVariantOverride = null,
        string? sourceSaveSelector = null,
        string? donorSaveSelector = null,
        Mh1ToMhgConversionOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(donorTemplatePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        SaveVariant targetVariant = Mh1ToMhgConverter.ResolveTargetVariant(mode);
        var effectiveOptions = (options ?? new Mh1ToMhgConversionOptions()) with { TargetVariant = targetVariant };

        var sourceLoaded = SaveInputReader.Load(sourcePath, sourceVariantOverride, sourceSaveSelector);
        var sourceDecrypted = SaveCipher.Decrypt(sourceLoaded.EncryptedPayload, sourceVariantOverride, sourceLoaded.PayloadFileName);

        var donorLoaded = SaveInputReader.Load(donorTemplatePath, targetVariant, donorSaveSelector);
        var donorDecrypted = SaveCipher.Decrypt(donorLoaded.EncryptedPayload, targetVariant, donorLoaded.PayloadFileName);

        var (defaultDirName, defaultPayloadName) = targetVariant == SaveVariant.Mh1
            ? (Mh1ToMhgConverter.Mh1JpDirectoryName, Mh1ToMhgConverter.Mh1JpPayloadFileName)
            : (Mh1ToMhgConverter.MhgDirectoryName, Mh1ToMhgConverter.MhgPayloadFileName);

        var donorContainer = donorLoaded.Container ?? new Ps2SaveContainer(
            defaultDirName,
            [new Ps2SaveFile(defaultPayloadName, donorLoaded.EncryptedPayload)]);

        var result = Mh1ToMhgConverter.Convert(sourceDecrypted, donorDecrypted, donorContainer, effectiveOptions);
        WriteOutput(result, sourcePath, outputPath, donorLoaded.Container is not null);
        return result;
    }

    private static void WriteOutput(Mh1ToMhgConversionResult result, string sourcePath, string outputPath, bool hasDonorContainer)
    {
        if (outputPath.EndsWith(".ps2", StringComparison.OrdinalIgnoreCase) ||
            outputPath.EndsWith(".mcd", StringComparison.OrdinalIgnoreCase))
        {
            if (!hasDonorContainer)
            {
                throw new InvalidDataException("Writing to a .ps2/.mcd memory card requires a container donor (.psu/.ps2/dir) with icon.sys.");
            }

            byte[] baseCardBytes = File.Exists(outputPath)
                ? File.ReadAllBytes(outputPath)
                : File.Exists(sourcePath) && Ps2MemoryCard.IsMemoryCardData(File.ReadAllBytes(sourcePath))
                    ? File.ReadAllBytes(sourcePath)
                    : throw new FileNotFoundException($"Target memory card '{outputPath}' does not exist.", outputPath);

            if (File.Exists(outputPath))
            {
                File.Copy(outputPath, outputPath + ".bak", overwrite: true);
            }

            byte[] updatedCard = Ps2MemoryCardWriter.WriteSaveContainer(baseCardBytes, result.MhgContainer, overwriteExisting: true);
            EnsureParentDirectory(outputPath);
            File.WriteAllBytes(outputPath, updatedCard);
            return;
        }

        if (outputPath.EndsWith(".psu", StringComparison.OrdinalIgnoreCase))
        {
            if (!hasDonorContainer)
            {
                throw new InvalidDataException("Writing a .psu archive requires a container donor (.psu/.ps2/dir) with icon.sys.");
            }

            EnsureParentDirectory(outputPath);
            File.WriteAllBytes(outputPath, PsuArchive.Write(result.MhgContainer));
            return;
        }

        EnsureParentDirectory(outputPath);
        File.WriteAllBytes(outputPath, result.MhgEncryptedPayload);
    }

    private static void EnsureParentDirectory(string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }
}
