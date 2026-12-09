namespace MhSaveConverter.Core;

/// <summary>
/// Detected container or file format for a Monster Hunter PS2 save input.
/// </summary>
public enum SaveInputFormat
{
    RawPayload = 0,
    PsuArchive = 1,
    Ps2MemoryCard = 2,
    Directory = 3
}

/// <summary>
/// Normalized save payload extracted from a raw file, .psu archive, .ps2 memory card, or save folder.
/// </summary>
public sealed record LoadedSaveInput(
    SaveInputFormat Format,
    string? ContainerName,
    string PayloadFileName,
    byte[] EncryptedPayload,
    Ps2SaveContainer? Container = null);

/// <summary>
/// Auto-detects PS2 save inputs (.ps2/.mcd memory cards, .psu archives, save directories, and raw payloads)
/// and extracts the Monster Hunter encrypted save payload.
/// </summary>
public static class SaveInputReader
{
    /// <summary>
    /// Loads a Monster Hunter save payload from a file or directory path, auto-detecting its format.
    /// </summary>
    public static LoadedSaveInput Load(
        string path,
        SaveVariant? variantHint = null,
        string? saveSelector = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Input path cannot be empty.", nameof(path));
        }

        if (Directory.Exists(path))
        {
            return LoadFromDirectory(path, variantHint, saveSelector);
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Save input path not found: {path}", path);
        }

        byte[] data = File.ReadAllBytes(path);
        return LoadFromBytes(data, Path.GetFileName(path), variantHint, saveSelector);
    }

    /// <summary>
    /// Auto-detects the format of an in-memory buffer (.ps2, .psu, or raw payload) and extracts the save payload.
    /// </summary>
    public static LoadedSaveInput LoadFromBytes(
        byte[] data,
        string? fileNameHint = null,
        SaveVariant? variantHint = null,
        string? saveSelector = null)
    {
        ArgumentNullException.ThrowIfNull(data);

        if (Ps2MemoryCard.IsMemoryCardData(data))
        {
            var card = Ps2MemoryCard.Open(data);
            var containers = card.ReadAllSaveContainers();
            return SelectMonsterHunterSave(
                SaveInputFormat.Ps2MemoryCard,
                containers,
                variantHint,
                saveSelector,
                sourceDescription: fileNameHint ?? "PS2 memory card");
        }

        if (PsuArchive.IsPsuData(data))
        {
            var container = PsuArchive.Read(data);
            return SelectMonsterHunterSave(
                SaveInputFormat.PsuArchive,
                [container],
                variantHint,
                saveSelector,
                sourceDescription: fileNameHint ?? ".psu archive");
        }

        if (data.Length >= SaveHeader.HeaderSizeBytes && SaveCrypto.ReadHeader(data).HasValidConstants)
        {
            return new LoadedSaveInput(
                Format: SaveInputFormat.RawPayload,
                ContainerName: null,
                PayloadFileName: fileNameHint ?? "payload",
                EncryptedPayload: data,
                Container: null);
        }

        throw new InvalidDataException(
            $"Unrecognized save input '{fileNameHint ?? "<buffer>"}'. Expected a raw MH save payload, .psu archive, .ps2 memory card image, or save directory.");
    }

    /// <summary>
    /// Lists all PS2 save containers found at <paramref name="path"/> (.ps2/.mcd memory card, .psu archive, or directory).
    /// </summary>
    public static IReadOnlyList<(SaveInputFormat Format, Ps2SaveContainer Container)> ListContainers(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Input path cannot be empty.", nameof(path));
        }

        if (Directory.Exists(path))
        {
            var direct = ReadDirectoryAsContainer(path);
            if (TryFindPayloadFile(direct, null) is not null || !Directory.EnumerateDirectories(path).Any())
            {
                return [(SaveInputFormat.Directory, direct)];
            }

            return Directory.EnumerateDirectories(path)
                .Select(d => (SaveInputFormat.Directory, ReadDirectoryAsContainer(d)))
                .ToList();
        }

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Save input path not found: {path}", path);
        }

        byte[] data = File.ReadAllBytes(path);
        if (Ps2MemoryCard.IsMemoryCardData(data))
        {
            var card = Ps2MemoryCard.Open(data);
            return card.ReadAllSaveContainers()
                .Select(c => (SaveInputFormat.Ps2MemoryCard, c))
                .ToList();
        }

        if (PsuArchive.IsPsuData(data))
        {
            return [(SaveInputFormat.PsuArchive, PsuArchive.Read(data))];
        }

        throw new InvalidDataException($"Input '{path}' is not a .ps2 memory card, .psu archive, or save directory.");
    }

    /// <summary>
    /// Returns true if the buffer is a recognized PS2 save container (.psu or .ps2/.mcd) or raw encrypted MH payload.
    /// </summary>
    public static bool IsSupportedSaveData(ReadOnlySpan<byte> data)
    {
        return Ps2MemoryCard.IsMemoryCardData(data) ||
               PsuArchive.IsPsuData(data) ||
               (data.Length >= SaveHeader.HeaderSizeBytes && SaveCrypto.ReadHeader(data).HasValidConstants);
    }

    private static LoadedSaveInput LoadFromDirectory(
        string directoryPath,
        SaveVariant? variantHint,
        string? saveSelector)
    {
        var directContainer = ReadDirectoryAsContainer(directoryPath);
        if (TryFindPayloadFile(directContainer, variantHint) is not null)
        {
            return SelectMonsterHunterSave(
                SaveInputFormat.Directory,
                [directContainer],
                variantHint,
                saveSelector,
                sourceDescription: directoryPath);
        }

        var subContainers = new List<Ps2SaveContainer>();
        foreach (string subDir in Directory.EnumerateDirectories(directoryPath))
        {
            subContainers.Add(ReadDirectoryAsContainer(subDir));
        }

        return SelectMonsterHunterSave(
            SaveInputFormat.Directory,
            subContainers,
            variantHint,
            saveSelector,
            sourceDescription: directoryPath);
    }

    private static Ps2SaveContainer ReadDirectoryAsContainer(string directoryPath)
    {
        var dirInfo = new DirectoryInfo(directoryPath);
        var files = new List<Ps2SaveFile>();
        foreach (var fileInfo in dirInfo.EnumerateFiles())
        {
            files.Add(new Ps2SaveFile(
                Name: fileInfo.Name,
                Data: File.ReadAllBytes(fileInfo.FullName),
                Mode: Ps2DirEntry.DefaultFileMode,
                Created: Ps2Timestamp.FromDateTime(fileInfo.CreationTimeUtc),
                Modified: Ps2Timestamp.FromDateTime(fileInfo.LastWriteTimeUtc)));
        }

        return new Ps2SaveContainer(
            DirectoryName: dirInfo.Name,
            Files: files,
            DirectoryMode: Ps2DirEntry.DefaultDirectoryMode,
            Created: Ps2Timestamp.FromDateTime(dirInfo.CreationTimeUtc),
            Modified: Ps2Timestamp.FromDateTime(dirInfo.LastWriteTimeUtc));
    }

    private static LoadedSaveInput SelectMonsterHunterSave(
        SaveInputFormat format,
        IReadOnlyList<Ps2SaveContainer> containers,
        SaveVariant? variantHint,
        string? saveSelector,
        string sourceDescription)
    {
        var matches = new List<(Ps2SaveContainer Container, Ps2SaveFile PayloadFile)>();

        foreach (var container in containers)
        {
            if (!string.IsNullOrWhiteSpace(saveSelector) &&
                !container.DirectoryName.Contains(saveSelector, StringComparison.OrdinalIgnoreCase) &&
                !container.Files.Any(f => f.Name.Contains(saveSelector, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var payloadFile = TryFindPayloadFile(container, variantHint);
            if (payloadFile is not null)
            {
                matches.Add((container, payloadFile));
            }
        }

        if (matches.Count == 0)
        {
            string foundDirs = containers.Count == 0
                ? "(none)"
                : string.Join(", ", containers.Select(c => c.DirectoryName));
            throw new InvalidDataException(
                $"No Monster Hunter save payload found in {sourceDescription}. Directories inspected: {foundDirs}.");
        }

        if (matches.Count > 1 && !string.IsNullOrWhiteSpace(saveSelector))
        {
            var exact = matches.Where(m =>
                string.Equals(m.Container.DirectoryName, saveSelector, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(m.PayloadFile.Name, saveSelector, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count == 1)
            {
                matches = exact;
            }
        }

        if (matches.Count > 1)
        {
            string candidates = string.Join(", ", matches.Select(m => $"{m.Container.DirectoryName}/{m.PayloadFile.Name}"));
            throw new InvalidDataException(
                $"Multiple Monster Hunter saves found in {sourceDescription}: {candidates}. Specify --save <name> or --variant mh1|mh1na|mhg.");
        }

        var selected = matches[0];
        return new LoadedSaveInput(
            Format: format,
            ContainerName: selected.Container.DirectoryName,
            PayloadFileName: selected.PayloadFile.Name,
            EncryptedPayload: selected.PayloadFile.Data,
            Container: selected.Container);
    }

    private static Ps2SaveFile? TryFindPayloadFile(Ps2SaveContainer container, SaveVariant? variantHint)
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

            if (variantHint.HasValue)
            {
                int minBytes = SaveHeader.HeaderSizeBytes + SaveCrypto.GetTotalBodyBytes(variantHint.Value);
                if (file.Data.Length < minBytes)
                {
                    continue;
                }

                var detected = SaveCrypto.DetectVariant(file.Data, file.Name);
                if (detected == SaveVariant.Unknown || detected == variantHint.Value)
                {
                    return file;
                }
            }
            else if (SaveCrypto.DetectVariant(file.Data, file.Name) != SaveVariant.Unknown)
            {
                return file;
            }
        }

        return null;
    }
}
