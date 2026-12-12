using System.Text;
using MhSaveConverter.Core;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

if (args.Length == 0)
{
    PrintUsage();
    return 1;
}

string command = args[0].ToLowerInvariant();

try
{
    return command switch
    {
        "list" => RunList(args[1..]),
        "inspect" => RunInspect(args[1..]),
        "decrypt" => RunDecrypt(args[1..]),
        "encrypt" => RunEncrypt(args[1..]),
        "extract" => RunExtract(args[1..]),
        "inject" => RunInject(args[1..]),
        "convert" => RunConvert(args[1..]),
        "diff" => RunDiff(args[1..]),
        _ => PrintUnknownCommand(command)
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}

static int PrintUnknownCommand(string command)
{
    Console.Error.WriteLine($"Unknown command: {command}");
    PrintUsage();
    return 1;
}

static void PrintUsage()
{
    Console.WriteLine("""
        MH Save Converter (NA/JP MH1 -> JP MHG / JP MH1)

        Usage:
          list <save-input>
          inspect <save-input> [--variant mh1|mh1na|mhg] [--save <name>]
          decrypt <save-input> <out-plaintext.bin> [--variant mh1|mh1na|mhg] [--save <name>]
          encrypt <plaintext.bin> <out-save-file> --variant mh1|mh1na|mhg [--key 0x1234]
          extract <save-input> <out-file> [--variant mh1|mh1na|mhg] [--save <name>]
          inject <save-input> <out-card.ps2> [--variant mh1|mh1na|mhg] [--save <name>]
          convert <mh1-input> <out-path> [--mode direct|import] [--target mhg|mh1jp] [--template <donor>] [--save <name>] [--template-save <name>] [--variant mh1|mh1na] [--key 0x7900] [--keep-na-promo] [--clear-pouch] [--block-equip type:id]
          diff <input-a> <input-b> [--variant-a mh1|mh1na|mhg] [--variant-b mh1|mh1na|mhg] [--save-a <name>] [--save-b <name>]

        Conversion paths (--mode / --target):
          direct (default, --target mhg):   Convert directly to JP MHG (BISLPM-65869MHG).
          import (--target mh1jp):          Convert to JP MH1 (BISLPM-65495MH) for MHG's Data Transfer menu.

        Supported <save-input> formats:
          raw payload, .psu archive, .ps2/.mcd memory card image, or save/memcard directory.

        Supported convert <out-path> targets:
          .psu archive, existing/new .ps2/.mcd card image, directory, or raw payload file.
        """);
}

static int RunList(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Usage: list <save-input>");
        return 1;
    }

    string path = args[0];
    var containers = SaveInputReader.ListContainers(path);
    Console.WriteLine($"Source: {path} ({containers.Count} save directories)");
    foreach (var (_, container) in containers)
    {
        string mhInfo = "";
        foreach (var file in container.Files)
        {
            if (file.Data.Length >= SaveHeader.HeaderSizeBytes && SaveCipher.ReadHeader(file.Data).HasValidConstants)
            {
                var variant = SaveCipher.DetectVariant(file.Data, file.Name);
                if (variant != SaveVariant.Unknown)
                {
                    var dec = SaveCipher.Decrypt(file.Data, variant, file.Name);
                    mhInfo = $" [{variant}, payload={file.Name}, checksum={(dec.ChecksumValid ? "VALID" : "MISMATCH")}]";
                    break;
                }
            }
        }

        Console.WriteLine($"  - {container.DirectoryName} ({container.Files.Count} files){mhInfo}");
    }

    return 0;
}

static int RunInspect(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Usage: inspect <save-input> [--variant mh1|mhg] [--save <name>]");
        return 1;
    }

    string path = args[0];
    SaveVariant? variantOverride = ParseOptionalVariant(args[1..], "--variant");
    string? saveSelector = ParseOptionalString(args[1..], "--save");

    var loaded = SaveInputReader.Load(path, variantOverride, saveSelector);
    var decrypted = SaveCipher.Decrypt(loaded.EncryptedPayload, variantOverride, loaded.PayloadFileName);

    Console.WriteLine($"Input:             {path}");
    Console.WriteLine($"Input format:      {loaded.Format}");
    if (loaded.Container is not null)
    {
        Console.WriteLine($"Save directory:    {loaded.Container.DirectoryName} ({loaded.Container.Files.Count} files)");
    }

    Console.WriteLine($"Payload file:      {loaded.PayloadFileName}");
    Console.WriteLine($"Payload bytes:     {loaded.EncryptedPayload.Length} (0x{loaded.EncryptedPayload.Length:X})");
    Console.WriteLine($"Detected variant:  {decrypted.Variant}");
    Console.WriteLine($"Magic / Dummy:     0x{decrypted.Header.Magic:X4} / 0x{decrypted.Header.Dummy:X4}");
    Console.WriteLine($"XOR Key:           0x{decrypted.Header.Key:X4}");
    Console.WriteLine($"Stored Checksum:   0x{decrypted.Header.StoredChecksum:X4}");
    Console.WriteLine($"Computed Checksum: 0x{decrypted.ComputedChecksum:X4} ({(decrypted.ChecksumValid ? "VALID" : "MISMATCH")})");
    Console.WriteLine($"Plaintext bytes:   {decrypted.PlaintextBody.Length} (0x{decrypted.PlaintextBody.Length:X})");
    Console.WriteLine($"Trailing bytes:    {decrypted.TrailingBytes.Length}");

    PrintNonZeroRanges(decrypted.PlaintextBody);
    return decrypted.ChecksumValid ? 0 : 2;
}

static int RunDecrypt(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: decrypt <save-input> <out-plaintext.bin> [--variant mh1|mhg] [--save <name>]");
        return 1;
    }

    string inputPath = args[0];
    string outputPath = args[1];
    SaveVariant? variantOverride = ParseOptionalVariant(args[2..], "--variant");
    string? saveSelector = ParseOptionalString(args[2..], "--save");

    var loaded = SaveInputReader.Load(inputPath, variantOverride, saveSelector);
    var decrypted = SaveCipher.Decrypt(loaded.EncryptedPayload, variantOverride, loaded.PayloadFileName);
    File.WriteAllBytes(outputPath, decrypted.PlaintextBody);

    Console.WriteLine($"Decrypted {decrypted.Variant} payload from {loaded.Format} ({decrypted.PlaintextBody.Length} bytes) -> {outputPath}");
    Console.WriteLine($"Checksum: {(decrypted.ChecksumValid ? "VALID" : $"MISMATCH (stored 0x{decrypted.Header.StoredChecksum:X4}, computed 0x{decrypted.ComputedChecksum:X4})")}");
    return 0;
}

static int RunExtract(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: extract <save-input> <out-file> [--variant mh1|mhg] [--save <name>]");
        return 1;
    }

    string inputPath = args[0];
    string outputPath = args[1];
    SaveVariant? variantOverride = ParseOptionalVariant(args[2..], "--variant");
    string? saveSelector = ParseOptionalString(args[2..], "--save");

    var loaded = SaveInputReader.Load(inputPath, variantOverride, saveSelector);
    if (outputPath.EndsWith(".psu", StringComparison.OrdinalIgnoreCase))
    {
        if (loaded.Container is null)
        {
            throw new InvalidDataException("Cannot export a .psu archive from a raw payload without container metadata/files.");
        }

        byte[] psuBytes = PsuArchive.Write(loaded.Container);
        File.WriteAllBytes(outputPath, psuBytes);
        Console.WriteLine($"Exported '{loaded.Container.DirectoryName}' ({loaded.Container.Files.Count} files) -> {outputPath}");
    }
    else
    {
        File.WriteAllBytes(outputPath, loaded.EncryptedPayload);
        Console.WriteLine($"Extracted '{loaded.PayloadFileName}' ({loaded.EncryptedPayload.Length} bytes) -> {outputPath}");
    }

    return 0;
}

static int RunEncrypt(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: encrypt <plaintext.bin> <out-save-file> --variant mh1|mhg [--key 0x1234]");
        return 1;
    }

    string inputPath = args[0];
    string outputPath = args[1];
    SaveVariant? variant = ParseOptionalVariant(args[2..], "--variant");
    ushort key = ParseOptionalUShort(args[2..], "--key") ?? 0x1234;

    byte[] plaintext = File.ReadAllBytes(inputPath);
    SaveVariant resolvedVariant = variant ?? GuessVariantFromPlaintextLength(plaintext.Length);
    if (resolvedVariant == SaveVariant.Unknown)
    {
        Console.Error.WriteLine("Could not infer variant from plaintext size; pass --variant mh1 or --variant mhg.");
        return 1;
    }

    byte[] encrypted = SaveCipher.Encrypt(plaintext, resolvedVariant, key);
    File.WriteAllBytes(outputPath, encrypted);
    ushort checksum = SaveCipher.ComputeChecksum(plaintext);
    Console.WriteLine($"Encrypted {resolvedVariant} payload -> {outputPath} (key=0x{key:X4}, checksum=0x{checksum:X4})");
    return 0;
}

static int RunInject(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: inject <save-input> <out-card.ps2> [--variant mh1|mh1na|mhg] [--save <name>]");
        return 1;
    }

    string inputPath = args[0];
    string cardPath = args[1];
    SaveVariant? variantOverride = ParseOptionalVariant(args[2..], "--variant");
    string? saveSelector = ParseOptionalString(args[2..], "--save");

    var loaded = SaveInputReader.Load(inputPath, variantOverride, saveSelector);
    if (loaded.Container is null)
    {
        throw new InvalidDataException("Injecting into a .ps2/.mcd card requires a container input (.psu/.ps2/dir).");
    }

    if (!File.Exists(cardPath))
    {
        throw new FileNotFoundException($"Target memory card '{cardPath}' does not exist.", cardPath);
    }

    string backupPath = cardPath + ".bak";
    File.Copy(cardPath, backupPath, overwrite: true);
    Console.WriteLine($"Backup created: {backupPath}");

    byte[] cardBytes = File.ReadAllBytes(cardPath);
    byte[] updatedCard = Ps2MemoryCardWriter.WriteSaveContainer(cardBytes, loaded.Container, overwriteExisting: true);
    File.WriteAllBytes(cardPath, updatedCard);
    Console.WriteLine($"Injected '{loaded.Container.DirectoryName}' ({loaded.Container.Files.Count} files) -> {cardPath}");
    return 0;
}

static int RunConvert(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: convert <mh1-input> <out-path> [--mode direct|import] [--target mhg|mh1jp] [--template <donor>] [--save <name>] [--template-save <name>] [--variant mh1|mh1na] [--key 0x7900] [--keep-na-promo] [--clear-pouch] [--block-equip type:id]");
        return 1;
    }

    string inputPath = args[0];
    string outputPath = args[1];
    string[] flags = args[2..];

    SaveVariant? sourceVariantOverride = ParseOptionalVariant(flags, "--variant");
    SaveVariant targetVariant = ResolveCliTargetVariant(ParseOptionalString(flags, "--mode"), ParseOptionalString(flags, "--target"));
    string? saveSelector = ParseOptionalString(flags, "--save");
    string? templatePath = ParseOptionalString(flags, "--template");
    string? templateSaveSelector = ParseOptionalString(flags, "--template-save");
    ushort? outputKey = ParseOptionalUShort(flags, "--key");
    bool keepNaPromo = flags.Any(a => string.Equals(a, "--keep-na-promo", StringComparison.OrdinalIgnoreCase));
    bool clearPouch = flags.Any(a => string.Equals(a, "--clear-pouch", StringComparison.OrdinalIgnoreCase));
    var blockedEquipment = ParseBlockedEquipment(flags, "--block-equip");

    var sourceLoaded = LoadMh1Source(inputPath, sourceVariantOverride, saveSelector);
    var sourceDecrypted = SaveCipher.Decrypt(sourceLoaded.EncryptedPayload, sourceVariantOverride, sourceLoaded.PayloadFileName);
    if (sourceDecrypted.Variant is not (SaveVariant.Mh1 or SaveVariant.Mh1Na))
    {
        throw new InvalidDataException($"Source save must be MH1 or MH1-NA, got {sourceDecrypted.Variant}.");
    }

    var donorLoaded = LoadDonor(templatePath, targetVariant, inputPath, outputPath, templateSaveSelector);
    var donorDecrypted = SaveCipher.Decrypt(donorLoaded.EncryptedPayload, targetVariant, donorLoaded.PayloadFileName);
    var (defaultDirName, defaultPayloadName) = targetVariant == SaveVariant.Mh1
        ? (Mh1ToMhgConverter.Mh1JpDirectoryName, Mh1ToMhgConverter.Mh1JpPayloadFileName)
        : (Mh1ToMhgConverter.MhgDirectoryName, Mh1ToMhgConverter.MhgPayloadFileName);
    var donorContainer = donorLoaded.Container ?? new Ps2SaveContainer(
        defaultDirName,
        [new Ps2SaveFile(defaultPayloadName, donorLoaded.EncryptedPayload)]);

    var options = new Mh1ToMhgConversionOptions(
        FilterNaPromotionalEntries: !keepNaPromo,
        OutputEncryptionKey: outputKey,
        AdditionalBlockedEquipment: blockedEquipment.Count > 0 ? blockedEquipment : null,
        TargetVariant: targetVariant,
        ClearItemPouch: clearPouch);

    var result = Mh1ToMhgConverter.Convert(sourceDecrypted, donorDecrypted, donorContainer, options);

    WriteConvertedOutput(result, inputPath, outputPath, donorLoaded.Container is not null);
    PrintConversionReport(result.Report, targetVariant, outputPath);
    return 0;
}

static SaveVariant ResolveCliTargetVariant(string? rawMode, string? rawTarget)
{
    SaveVariant? modeVariant = null;
    if (!string.IsNullOrWhiteSpace(rawMode))
    {
        var mode = rawMode.ToLowerInvariant() switch
        {
            "direct" or "mhg" => MhTransferMode.Direct,
            "import" or "mh1jp" or "mh1" => MhTransferMode.Import,
            _ => throw new ArgumentException($"Unsupported --mode '{rawMode}'. Use direct or import.")
        };
        modeVariant = Mh1ToMhgConverter.ResolveTargetVariant(mode);
    }

    SaveVariant? targetVariant = null;
    if (!string.IsNullOrWhiteSpace(rawTarget))
    {
        targetVariant = ParseTargetVariant(rawTarget);
    }

    if (modeVariant.HasValue && targetVariant.HasValue && modeVariant.Value != targetVariant.Value)
    {
        throw new ArgumentException($"Conflicting --mode '{rawMode}' and --target '{rawTarget}'.");
    }

    return modeVariant ?? targetVariant ?? SaveVariant.Mhg;
}

static SaveVariant ParseTargetVariant(string? rawTarget)
{
    if (string.IsNullOrWhiteSpace(rawTarget))
    {
        return SaveVariant.Mhg;
    }

    return rawTarget.ToLowerInvariant() switch
    {
        "mhg" or "direct" => SaveVariant.Mhg,
        "mh1jp" or "mh1-jp" or "mh1" or "import" => SaveVariant.Mh1,
        _ => throw new ArgumentException($"Unsupported --target '{rawTarget}'. Use mhg or mh1jp.")
    };
}

static LoadedSaveInput LoadMh1Source(string inputPath, SaveVariant? variantOverride, string? saveSelector)
{
    if (variantOverride.HasValue || !string.IsNullOrWhiteSpace(saveSelector))
    {
        return SaveInputReader.Load(inputPath, variantOverride, saveSelector);
    }

    if (!Directory.Exists(inputPath) && File.Exists(inputPath))
    {
        byte[] probe = File.ReadAllBytes(inputPath);
        if (!Ps2MemoryCard.IsMemoryCardData(probe) && !PsuArchive.IsPsuData(probe))
        {
            return SaveInputReader.LoadFromBytes(probe, Path.GetFileName(inputPath));
        }
    }

    var containers = SaveInputReader.ListContainers(inputPath);
    var mh1Candidates = new List<(Ps2SaveContainer Container, SaveVariant Variant)>();
    foreach (var (_, container) in containers)
    {
        foreach (var file in container.Files)
        {
            if (file.Data.Length >= SaveHeader.HeaderSizeBytes && SaveCipher.ReadHeader(file.Data).HasValidConstants)
            {
                var v = SaveCipher.DetectVariant(file.Data, file.Name);
                if (v is SaveVariant.Mh1 or SaveVariant.Mh1Na)
                {
                    mh1Candidates.Add((container, v));
                    break;
                }
            }
        }
    }

    if (mh1Candidates.Count == 1)
    {
        return SaveInputReader.Load(inputPath, mh1Candidates[0].Variant, mh1Candidates[0].Container.DirectoryName);
    }

    if (mh1Candidates.Count > 1)
    {
        string list = string.Join(", ", mh1Candidates.Select(c => $"{c.Container.DirectoryName} ({c.Variant})"));
        throw new InvalidDataException($"Multiple MH1 saves found in {inputPath}: {list}. Specify --save <name> or --variant mh1|mh1na.");
    }

    return SaveInputReader.Load(inputPath);
}

static LoadedSaveInput LoadDonor(
    string? templatePath,
    SaveVariant targetVariant,
    string inputPath,
    string outputPath,
    string? templateSaveSelector)
{
    if (!string.IsNullOrWhiteSpace(templatePath))
    {
        return SaveInputReader.Load(templatePath, targetVariant, templateSaveSelector);
    }

    // Auto-discover a matching donor on the source memory card/directory or target memory card if present.
    try
    {
        return SaveInputReader.Load(inputPath, targetVariant, templateSaveSelector);
    }
    catch (Exception) when (File.Exists(outputPath) || Directory.Exists(outputPath))
    {
        try
        {
            return SaveInputReader.Load(outputPath, targetVariant, templateSaveSelector);
        }
        catch
        {
            // Fall through to clear error below.
        }
    }
    catch
    {
        // Fall through to clear error below.
    }

    string sampleName = targetVariant == SaveVariant.Mh1 ? "BISLPM-65495MH" : "BISLPM-65869MHG";
    throw new InvalidDataException(
        $"No {targetVariant} donor template found. Pass --template <donor.psu-or-ps2> (e.g., a {sampleName} .psu or a .ps2 card containing {targetVariant}).");
}

static void WriteConvertedOutput(Mh1ToMhgConversionResult result, string inputPath, string outputPath, bool hasDonorContainer)
{
    if (outputPath.EndsWith(".ps2", StringComparison.OrdinalIgnoreCase) ||
        outputPath.EndsWith(".mcd", StringComparison.OrdinalIgnoreCase))
    {
        if (!hasDonorContainer)
        {
            throw new InvalidDataException("Injecting into a .ps2/.mcd card requires a container donor (.psu/.ps2/dir) with icon.sys.");
        }

        byte[] baseCardBytes;
        if (File.Exists(outputPath))
        {
            string backupPath = outputPath + ".bak";
            File.Copy(outputPath, backupPath, overwrite: true);
            Console.WriteLine($"Backup created: {backupPath}");
            baseCardBytes = File.ReadAllBytes(outputPath);
        }
        else if (File.Exists(inputPath) && Ps2MemoryCard.IsMemoryCardData(File.ReadAllBytes(inputPath)))
        {
            baseCardBytes = File.ReadAllBytes(inputPath);
        }
        else
        {
            throw new FileNotFoundException(
                $"Target memory card '{outputPath}' does not exist and source '{inputPath}' is not a .ps2/.mcd image.",
                outputPath);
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
            throw new InvalidDataException("Exporting a .psu archive requires a container donor (.psu/.ps2/dir) with icon.sys.");
        }

        EnsureParentDirectory(outputPath);
        File.WriteAllBytes(outputPath, PsuArchive.Write(result.MhgContainer));
        return;
    }

    if (Directory.Exists(outputPath))
    {
        string targetDir = string.Equals(
                Path.GetFileName(Path.TrimEndingDirectorySeparator(outputPath)),
                result.MhgContainer.DirectoryName,
                StringComparison.OrdinalIgnoreCase)
            ? outputPath
            : Path.Combine(outputPath, result.MhgContainer.DirectoryName);
        Directory.CreateDirectory(targetDir);
        foreach (var file in result.MhgContainer.Files)
        {
            File.WriteAllBytes(Path.Combine(targetDir, file.Name), file.Data);
        }

        return;
    }

    EnsureParentDirectory(outputPath);
    File.WriteAllBytes(outputPath, result.MhgEncryptedPayload);
}

static void EnsureParentDirectory(string filePath)
{
    string? parent = Path.GetDirectoryName(Path.GetFullPath(filePath));
    if (!string.IsNullOrEmpty(parent))
    {
        Directory.CreateDirectory(parent);
    }
}

static void PrintConversionReport(ConversionReport report, SaveVariant targetVariant, string outputPath)
{
    Console.WriteLine($"Converted {report.SourceVariant} -> {targetVariant} ({outputPath})");
    Console.WriteLine($"  Character:   '{report.SourceCharacterName}' -> '{report.TargetCharacterName}'{(report.CharacterNameTruncated ? " (truncated)" : "")}");
    Console.WriteLine($"  Zenny:       {report.Zenny}");
    if (report.SourceHunterRank > 0 || report.TargetHunterRank > 0 || report.SourceHunterRankPoints > 0 || report.TargetHunterRankPoints > 0)
    {
        Console.WriteLine($"  Hunter Rank: HR {report.SourceHunterRank} ({report.SourceHunterRankPoints:N0} HRP) -> HR {report.TargetHunterRank} ({report.TargetHunterRankPoints:N0} HRP)");
    }
    if (report.TownQuestsCleared > 0)
    {
        Console.WriteLine($"  Town Quests: {report.TownQuestsCleared} cleared (1*-3* carried over; Village reset)");
    }
    Console.WriteLine($"  Equipment:   {report.EquipmentEntriesWritten}/{report.EquipmentEntriesRead} written ({report.EquipmentEntriesFiltered} filtered)");
    Console.WriteLine($"  Item Box:    {report.ItemBoxEntriesWritten}/{report.ItemBoxEntriesRead} written ({report.ItemBoxEntriesFiltered} filtered)");
    Console.WriteLine($"  Shoutouts:   {report.ShoutoutsConverted} converted");

    if (report.UnmappedEntries.Count > 0)
    {
        Console.WriteLine("  Filtered/Unmapped entries:");
        foreach (var entry in report.UnmappedEntries)
        {
            Console.WriteLine($"    - [{entry.Category} slot {entry.SourceSlot}] ID=0x{entry.Id:X4} ({entry.Reason})");
        }
    }

    if (report.Warnings.Count > 0)
    {
        Console.WriteLine("  Warnings:");
        foreach (var warning in report.Warnings)
        {
            Console.WriteLine($"    - {warning}");
        }
    }
}

static int RunDiff(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: diff <input-a> <input-b> [--variant-a mh1|mhg] [--variant-b mh1|mhg] [--save-a <name>] [--save-b <name>]");
        return 1;
    }

    string pathA = args[0];
    string pathB = args[1];
    SaveVariant? variantA = ParseOptionalVariant(args[2..], "--variant-a");
    SaveVariant? variantB = ParseOptionalVariant(args[2..], "--variant-b");
    string? saveA = ParseOptionalString(args[2..], "--save-a");
    string? saveB = ParseOptionalString(args[2..], "--save-b");

    byte[] plainA = LoadAsPlaintext(pathA, variantA, saveA);
    byte[] plainB = LoadAsPlaintext(pathB, variantB, saveB);

    int minLen = Math.Min(plainA.Length, plainB.Length);
    if (plainA.Length != plainB.Length)
    {
        Console.WriteLine($"Size difference: A={plainA.Length} bytes, B={plainB.Length} bytes (comparing first {minLen} bytes).");
    }

    int i = 0;
    int diffRegions = 0;
    while (i < minLen)
    {
        if (plainA[i] == plainB[i])
        {
            i++;
            continue;
        }

        int start = i;
        while (i < minLen && plainA[i] != plainB[i])
        {
            i++;
        }

        diffRegions++;
        int length = i - start;
        int previewLen = Math.Min(length, 32);
        Console.WriteLine($"0x{start:X5}..0x{i - 1:X5} ({length} bytes):");
        Console.WriteLine($"  A: {FormatHex(plainA.AsSpan(start, previewLen))}{(length > previewLen ? " ..." : "")}");
        Console.WriteLine($"  B: {FormatHex(plainB.AsSpan(start, previewLen))}{(length > previewLen ? " ..." : "")}");
    }

    Console.WriteLine($"Total contiguous diff regions: {diffRegions}");
    return 0;
}

static byte[] LoadAsPlaintext(string path, SaveVariant? variantOverride, string? saveSelector)
{
    if (Directory.Exists(path))
    {
        var loaded = SaveInputReader.Load(path, variantOverride, saveSelector);
        return SaveCipher.Decrypt(loaded.EncryptedPayload, variantOverride, loaded.PayloadFileName).PlaintextBody;
    }

    byte[] raw = File.ReadAllBytes(path);
    if (SaveInputReader.IsSupportedSaveData(raw))
    {
        var loaded = SaveInputReader.LoadFromBytes(raw, Path.GetFileName(path), variantOverride, saveSelector);
        return SaveCipher.Decrypt(loaded.EncryptedPayload, variantOverride, loaded.PayloadFileName).PlaintextBody;
    }

    return raw;
}

static void PrintNonZeroRanges(ReadOnlySpan<byte> data)
{
    Console.WriteLine("Non-zero regions in plaintext:");
    int i = 0;
    int count = 0;
    while (i < data.Length)
    {
        if (data[i] == 0)
        {
            i++;
            continue;
        }

        int start = i;
        while (i < data.Length && data[i] != 0)
        {
            i++;
        }

        count++;
        if (count <= 20)
        {
            Console.WriteLine($"  0x{start:X5}..0x{i - 1:X5} ({i - start} bytes)");
        }
    }

    if (count > 20)
    {
        Console.WriteLine($"  ... ({count - 20} more non-zero runs)");
    }
}

static SaveVariant GuessVariantFromPlaintextLength(int length)
{
    if (length == SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1))
    {
        return SaveVariant.Mh1;
    }

    if (length == SaveCipher.GetTotalBodyBytes(SaveVariant.Mh1Na))
    {
        return SaveVariant.Mh1Na;
    }

    if (length == SaveCipher.GetTotalBodyBytes(SaveVariant.Mhg))
    {
        return SaveVariant.Mhg;
    }

    return SaveVariant.Unknown;
}

static string? ParseOptionalString(string[] args, string flagName)
{
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], flagName, StringComparison.OrdinalIgnoreCase))
        {
            return args[i + 1];
        }
    }

    return null;
}

static SaveVariant? ParseOptionalVariant(string[] args, string flagName)
{
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (!string.Equals(args[i], flagName, StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        return args[i + 1].ToLowerInvariant() switch
        {
            "mh1" => SaveVariant.Mh1,
            "mh1na" or "mh1-na" or "na" => SaveVariant.Mh1Na,
            "mhg" => SaveVariant.Mhg,
            _ => throw new ArgumentException($"Unsupported variant '{args[i + 1]}'. Use mh1, mh1na, or mhg.")
        };
    }

    return null;
}

static ushort? ParseOptionalUShort(string[] args, string flagName)
{
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (!string.Equals(args[i], flagName, StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        string raw = args[i + 1];
        return ParseUShortToken(raw);
    }

    return null;
}

static ushort ParseUShortToken(string raw)
{
    if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
    {
        return Convert.ToUInt16(raw[2..], 16);
    }

    return ushort.Parse(raw);
}

static HashSet<(byte Type, ushort Id)> ParseBlockedEquipment(string[] args, string flagName)
{
    var blocked = new HashSet<(byte Type, ushort Id)>();
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (!string.Equals(args[i], flagName, StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        foreach (string token in args[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = token.Split(':', StringSplitOptions.TrimEntries);
            if (parts.Length != 2)
            {
                throw new ArgumentException($"Invalid {flagName} spec '{token}'. Expected <type>:<id> (e.g. 0x06:0x00EE).");
            }

            ushort rawType = ParseUShortToken(parts[0]);
            if (rawType > byte.MaxValue)
            {
                throw new ArgumentException($"Equipment type 0x{rawType:X} exceeds byte range.");
            }

            ushort id = ParseUShortToken(parts[1]);
            blocked.Add(((byte)rawType, id));
        }
    }

    return blocked;
}

static string FormatHex(ReadOnlySpan<byte> bytes)
{
    var sb = new StringBuilder(bytes.Length * 3);
    for (int i = 0; i < bytes.Length; i++)
    {
        if (i > 0) sb.Append(' ');
        sb.Append($"{bytes[i]:X2}");
    }

    return sb.ToString();
}
