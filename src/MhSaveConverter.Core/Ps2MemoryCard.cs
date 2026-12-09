using System.Buffers.Binary;
using System.Text;

namespace MhSaveConverter.Core;

/// <summary>
/// Read-only parser for PlayStation 2 memory card images (.ps2 / .mcd), with or without 16-byte ECC spare data.
/// </summary>
public sealed class Ps2MemoryCard
{
    private static ReadOnlySpan<byte> SuperblockMagic => "Sony PS2 Memory Card Format "u8;
    private const int SuperblockMinSize = 0x152;
    private const int SpareBytesPerPage = 16;
    private const int IfcListLength = 32;
    private const uint FatAllocatedMask = 0x8000_0000;
    private const uint FatEndOfChainMask = 0x7FFF_FFFF;

    private readonly byte[] _image;
    private readonly int _pageLength;
    private readonly int _pageStride;
    private readonly int _pagesPerCluster;
    private readonly int _clusterSize;
    private readonly uint _clustersPerCard;
    private readonly uint _allocOffset;
    private readonly uint _rootDirCluster;
    private readonly uint[] _ifcList;

    private Ps2MemoryCard(
        byte[] image,
        int pageLength,
        int pageStride,
        int pagesPerCluster,
        uint clustersPerCard,
        uint allocOffset,
        uint rootDirCluster,
        uint[] ifcList)
    {
        _image = image;
        _pageLength = pageLength;
        _pageStride = pageStride;
        _pagesPerCluster = pagesPerCluster;
        _clusterSize = pageLength * pagesPerCluster;
        _clustersPerCard = clustersPerCard;
        _allocOffset = allocOffset;
        _rootDirCluster = rootDirCluster;
        _ifcList = ifcList;
    }

    public bool HasEcc => _pageStride > _pageLength;

    /// <summary>
    /// Returns true if the buffer begins with the Sony PS2 Memory Card superblock magic string.
    /// </summary>
    public static bool IsMemoryCardData(ReadOnlySpan<byte> data)
    {
        return data.Length >= SuperblockMinSize &&
               data[..SuperblockMagic.Length].SequenceEqual(SuperblockMagic);
    }

    /// <summary>
    /// Opens a raw PS2 memory card image buffer (.ps2 / .mcd).
    /// </summary>
    public static Ps2MemoryCard Open(byte[] imageData)
    {
        ArgumentNullException.ThrowIfNull(imageData);
        if (!IsMemoryCardData(imageData))
        {
            throw new InvalidDataException("Buffer does not start with a valid Sony PS2 Memory Card superblock.");
        }

        ReadOnlySpan<byte> sb = imageData.AsSpan(0, SuperblockMinSize);
        ushort pageLength = BinaryPrimitives.ReadUInt16LittleEndian(sb.Slice(0x28, 2));
        ushort pagesPerCluster = BinaryPrimitives.ReadUInt16LittleEndian(sb.Slice(0x2A, 2));
        uint clustersPerCard = BinaryPrimitives.ReadUInt32LittleEndian(sb.Slice(0x30, 4));
        uint allocOffset = BinaryPrimitives.ReadUInt32LittleEndian(sb.Slice(0x34, 4));
        uint rootDirCluster = BinaryPrimitives.ReadUInt32LittleEndian(sb.Slice(0x3C, 4));

        if (pageLength == 0 || pagesPerCluster == 0 || clustersPerCard == 0)
        {
            throw new InvalidDataException("Invalid PS2 memory card geometry in superblock.");
        }

        int totalPages = checked((int)(clustersPerCard * pagesPerCluster));
        int pageWithEcc = pageLength + SpareBytesPerPage;
        int pageStride;
        if (imageData.Length == totalPages * pageWithEcc)
        {
            pageStride = pageWithEcc;
        }
        else if (imageData.Length == totalPages * pageLength)
        {
            pageStride = pageLength;
        }
        else if (imageData.Length > totalPages * pageWithEcc && imageData.Length % pageWithEcc == 0)
        {
            pageStride = pageWithEcc;
        }
        else if (imageData.Length >= totalPages * pageLength)
        {
            pageStride = pageLength;
        }
        else
        {
            throw new InvalidDataException(
                $"PS2 memory card image size ({imageData.Length} bytes) is smaller than expected ({totalPages * pageLength} bytes).");
        }

        uint[] ifcList = new uint[IfcListLength];
        for (int i = 0; i < IfcListLength; i++)
        {
            ifcList[i] = BinaryPrimitives.ReadUInt32LittleEndian(sb.Slice(0x50 + i * 4, 4));
        }

        return new Ps2MemoryCard(
            imageData,
            pageLength,
            pageStride,
            pagesPerCluster,
            clustersPerCard,
            allocOffset,
            rootDirCluster,
            ifcList);
    }

    /// <summary>
    /// Lists all active top-level directory entries on the memory card.
    /// </summary>
    public IReadOnlyList<Ps2DirEntry> ListSaveDirectories()
    {
        var rootEntries = ReadDirectoryEntries(_rootDirCluster);
        var result = new List<Ps2DirEntry>();
        foreach (var entry in rootEntries)
        {
            if (entry.Exists && entry.IsDirectory && entry.Name is not ("." or ".."))
            {
                result.Add(entry);
            }
        }

        return result;
    }

    /// <summary>
    /// Reads all active top-level save directories and their files into <see cref="Ps2SaveContainer"/> instances.
    /// </summary>
    public IReadOnlyList<Ps2SaveContainer> ReadAllSaveContainers()
    {
        var dirs = ListSaveDirectories();
        var containers = new List<Ps2SaveContainer>(dirs.Count);
        foreach (var dir in dirs)
        {
            containers.Add(ReadSaveContainer(dir));
        }

        return containers;
    }

    /// <summary>
    /// Reads all raw child directory entries (including <c>.</c> and <c>..</c>) inside a save directory.
    /// </summary>
    public IReadOnlyList<Ps2DirEntry> ReadChildDirectoryEntries(Ps2DirEntry directoryEntry)
    {
        if (!directoryEntry.Exists || !directoryEntry.IsDirectory)
        {
            throw new ArgumentException($"Entry '{directoryEntry.Name}' is not an active directory.", nameof(directoryEntry));
        }

        return ReadDirectoryEntries(directoryEntry.Cluster, directoryEntry.Length);
    }

    /// <summary>
    /// Extracts a single save directory into a <see cref="Ps2SaveContainer"/>.
    /// </summary>
    public Ps2SaveContainer ReadSaveContainer(Ps2DirEntry directoryEntry)
    {
        if (!directoryEntry.Exists || !directoryEntry.IsDirectory)
        {
            throw new ArgumentException($"Entry '{directoryEntry.Name}' is not an active directory.", nameof(directoryEntry));
        }

        var childEntries = ReadDirectoryEntries(directoryEntry.Cluster, directoryEntry.Length);
        var files = new List<Ps2SaveFile>();

        foreach (var child in childEntries)
        {
            if (!child.Exists || child.Name is "." or "..")
            {
                continue;
            }

            if (child.IsFile)
            {
                byte[] fileData = ReadClusterChain(child.Cluster, checked((int)child.Length));
                files.Add(new Ps2SaveFile(
                    Name: child.Name,
                    Data: fileData,
                    Mode: child.Mode,
                    Created: child.Created,
                    Modified: child.Modified,
                    Attr: child.Attr));
            }
        }

        return new Ps2SaveContainer(
            DirectoryName: directoryEntry.Name,
            Files: files,
            DirectoryMode: directoryEntry.Mode,
            Created: directoryEntry.Created,
            Modified: directoryEntry.Modified,
            Attr: directoryEntry.Attr);
    }

    private List<Ps2DirEntry> ReadDirectoryEntries(uint startRelCluster, uint fallbackEntryCount = 0)
    {
        byte[] rawDir = ReadClusterChain(startRelCluster, maxBytes: null);
        if (rawDir.Length < Ps2DirEntry.SizeBytes)
        {
            return [];
        }

        var dot = Ps2DirEntry.Read(rawDir.AsSpan(0, Ps2DirEntry.SizeBytes));
        uint count = dot.Name == "." && dot.Length > 0 ? dot.Length : fallbackEntryCount;
        int maxPossible = rawDir.Length / Ps2DirEntry.SizeBytes;
        int entryCount = count > 0 ? Math.Min((int)count, maxPossible) : maxPossible;

        var entries = new List<Ps2DirEntry>(entryCount);
        for (int i = 0; i < entryCount; i++)
        {
            entries.Add(Ps2DirEntry.Read(rawDir.AsSpan(i * Ps2DirEntry.SizeBytes, Ps2DirEntry.SizeBytes)));
        }

        return entries;
    }

    private byte[] ReadClusterChain(uint startRelCluster, int? maxBytes)
    {
        if (maxBytes == 0)
        {
            return [];
        }

        using var ms = maxBytes.HasValue ? new MemoryStream(maxBytes.Value) : new MemoryStream();
        var visited = new HashSet<uint>();
        byte[] clusterBuf = new byte[_clusterSize];
        uint currentRel = startRelCluster;

        while (true)
        {
            if (!visited.Add(currentRel))
            {
                throw new InvalidDataException($"Cycle detected in PS2 memory card FAT chain at cluster {currentRel}.");
            }

            uint physicalCluster = checked(_allocOffset + currentRel);
            if (physicalCluster >= _clustersPerCard)
            {
                throw new InvalidDataException(
                    $"Cluster {physicalCluster} (relative {currentRel}) is outside card bounds ({_clustersPerCard}).");
            }

            ReadPhysicalCluster(physicalCluster, clusterBuf);

            int toWrite = maxBytes.HasValue
                ? Math.Min(_clusterSize, maxBytes.Value - (int)ms.Length)
                : _clusterSize;
            ms.Write(clusterBuf, 0, toWrite);

            if (maxBytes.HasValue && ms.Length >= maxBytes.Value)
            {
                break;
            }

            uint fatEntry = ReadFatEntry(currentRel);
            if ((fatEntry & FatAllocatedMask) == 0)
            {
                throw new InvalidDataException($"Cluster {currentRel} in active chain is marked unallocated in FAT (0x{fatEntry:X8}).");
            }

            uint nextRel = fatEntry & FatEndOfChainMask;
            if (nextRel == FatEndOfChainMask)
            {
                break;
            }

            currentRel = nextRel;
        }

        if (maxBytes.HasValue && ms.Length < maxBytes.Value)
        {
            throw new InvalidDataException(
                $"PS2 memory card cluster chain ended early: expected {maxBytes.Value} bytes, got {ms.Length}.");
        }

        return ms.ToArray();
    }

    private uint ReadFatEntry(uint relCluster)
    {
        uint entriesPerCluster = (uint)(_clusterSize / sizeof(uint));
        uint fatIndex = relCluster / entriesPerCluster;
        uint fatOffset = relCluster % entriesPerCluster;
        uint ifcIndex = fatIndex / entriesPerCluster;
        uint ifcOffset = fatIndex % entriesPerCluster;

        if (ifcIndex >= _ifcList.Length)
        {
            throw new InvalidDataException($"Indirect FAT index {ifcIndex} out of range for cluster {relCluster}.");
        }

        uint ifcCluster = _ifcList[ifcIndex];
        if (ifcCluster >= _clustersPerCard)
        {
            throw new InvalidDataException($"Invalid indirect FAT cluster {ifcCluster} at ifc_list[{ifcIndex}].");
        }

        byte[] clusterBuf = new byte[_clusterSize];
        ReadPhysicalCluster(ifcCluster, clusterBuf);
        uint fatCluster = BinaryPrimitives.ReadUInt32LittleEndian(clusterBuf.AsSpan((int)ifcOffset * 4, 4));
        if (fatCluster >= _clustersPerCard)
        {
            throw new InvalidDataException($"Invalid FAT cluster {fatCluster} referenced by indirect FAT.");
        }

        ReadPhysicalCluster(fatCluster, clusterBuf);
        return BinaryPrimitives.ReadUInt32LittleEndian(clusterBuf.AsSpan((int)fatOffset * 4, 4));
    }

    private void ReadPhysicalCluster(uint physicalCluster, Span<byte> destination)
    {
        int firstPage = checked((int)(physicalCluster * (uint)_pagesPerCluster));
        for (int p = 0; p < _pagesPerCluster; p++)
        {
            int srcOffset = checked((firstPage + p) * _pageStride);
            _image.AsSpan(srcOffset, _pageLength).CopyTo(destination.Slice(p * _pageLength, _pageLength));
        }
    }
}
