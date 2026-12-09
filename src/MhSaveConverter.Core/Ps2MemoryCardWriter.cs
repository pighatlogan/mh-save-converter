using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace MhSaveConverter.Core;

/// <summary>
/// Writes and replaces <see cref="Ps2SaveContainer"/> directories in PlayStation 2 memory card images (.ps2 / .mcd),
/// updating FAT chains, directory entries, and 16-byte Hamming ECC spare data when present.
/// </summary>
public static class Ps2MemoryCardWriter
{
    private const int SuperblockMinSize = 0x152;
    private const int SpareBytesPerPage = 16;
    private const int IfcListLength = 32;
    private const int EccChunkBytes = 128;
    private const int EccBytesPerChunk = 3;

    private const uint FatAllocatedMask = 0x8000_0000;
    private const uint FatEndOfChainMask = 0x7FFF_FFFF;
    private const uint FatEndOfChain = 0xFFFF_FFFF;
    private const uint FatFreeEntry = 0x7FFF_FFFF;

    /// <summary>
    /// Injects or replaces <paramref name="container"/> in a cloned copy of <paramref name="cardImage"/>
    /// and returns the updated memory card image.
    /// </summary>
    public static byte[] WriteSaveContainer(
        byte[] cardImage,
        Ps2SaveContainer container,
        bool overwriteExisting = true)
    {
        ArgumentNullException.ThrowIfNull(cardImage);
        ArgumentNullException.ThrowIfNull(container);
        ValidateName(container.DirectoryName, nameof(container));
        ArgumentNullException.ThrowIfNull(container.Files);

        foreach (var file in container.Files)
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentNullException.ThrowIfNull(file.Data);
            ValidateName(file.Name, nameof(container));
        }

        if (!Ps2MemoryCard.IsMemoryCardData(cardImage))
        {
            throw new InvalidDataException("Buffer does not start with a valid Sony PS2 Memory Card superblock.");
        }

        byte[] output = (byte[])cardImage.Clone();
        var ctx = CardContext.Create(output);

        List<uint> rootChain = ctx.GetClusterChain(ctx.RootDirCluster);
        int entriesPerDirCluster = ctx.ClusterSize / Ps2DirEntry.SizeBytes;
        byte[] rootBytes = new byte[rootChain.Count * ctx.ClusterSize];
        for (int i = 0; i < rootChain.Count; i++)
        {
            ctx.ReadPhysicalCluster(
                ctx.AllocOffset + rootChain[i],
                rootBytes.AsSpan(i * ctx.ClusterSize, ctx.ClusterSize));
        }

        var dot = Ps2DirEntry.Read(rootBytes.AsSpan(0, Ps2DirEntry.SizeBytes));
        int maxRootSlots = rootBytes.Length / Ps2DirEntry.SizeBytes;
        int activeBound = dot.Name == "." && dot.Length > 0
            ? (int)Math.Min(dot.Length, (uint)maxRootSlots)
            : maxRootSlots;

        int existingSlot = -1;
        Ps2DirEntry existingEntry = default;
        int firstDeletedSlot = -1;

        for (int i = 0; i < activeBound; i++)
        {
            var entry = Ps2DirEntry.Read(rootBytes.AsSpan(i * Ps2DirEntry.SizeBytes, Ps2DirEntry.SizeBytes));
            if (i >= 2 && !entry.Exists && firstDeletedSlot < 0)
            {
                firstDeletedSlot = i;
            }

            if (entry.Exists &&
                entry.IsDirectory &&
                entry.Name is not ("." or "..") &&
                string.Equals(entry.Name, container.DirectoryName, StringComparison.Ordinal))
            {
                existingSlot = i;
                existingEntry = entry;
                break;
            }
        }

        if (existingSlot >= 0 && !overwriteExisting)
        {
            throw new InvalidOperationException(
                $"Save directory '{container.DirectoryName}' already exists on the memory card.");
        }

        if (existingSlot >= 0)
        {
            FreeDirectoryRecursively(ctx, existingEntry.Cluster, existingEntry.Length);
        }

        int targetSlot;
        uint newRootEntryCount;
        if (existingSlot >= 0)
        {
            targetSlot = existingSlot;
            newRootEntryCount = (uint)activeBound;
        }
        else if (firstDeletedSlot >= 0)
        {
            targetSlot = firstDeletedSlot;
            newRootEntryCount = (uint)activeBound;
        }
        else
        {
            targetSlot = activeBound;
            newRootEntryCount = (uint)(activeBound + 1);
        }

        bool needsRootExtension = targetSlot >= rootChain.Count * entriesPerDirCluster;
        int dirBytesLength = (2 + container.Files.Count) * Ps2DirEntry.SizeBytes;
        int clustersNeeded = (needsRootExtension ? 1 : 0) + ctx.ClustersRequiredForLength(dirBytesLength);
        foreach (var file in container.Files)
        {
            clustersNeeded += ctx.ClustersRequiredForLength(file.Data.Length);
        }

        int freeClusters = ctx.CountFreeClusters();
        if (freeClusters < clustersNeeded)
        {
            throw new InvalidOperationException(
                $"Insufficient free space on PS2 memory card: need {clustersNeeded} clusters ({clustersNeeded * ctx.ClusterSize} bytes), found {freeClusters} free clusters ({freeClusters * ctx.ClusterSize} bytes).");
        }

        if (needsRootExtension)
        {
            uint newRootCluster = ctx.AllocateSingleCluster();
            ctx.SetFatEntry(rootChain[^1], FatAllocatedMask | newRootCluster);
            rootChain.Add(newRootCluster);
            Array.Resize(ref rootBytes, rootChain.Count * ctx.ClusterSize);
        }

        var dirCreated = container.Created == default
            ? Ps2Timestamp.FromDateTime(DateTime.UtcNow)
            : container.Created;
        var dirModified = container.Modified == default ? dirCreated : container.Modified;
        ushort dirMode = container.DirectoryMode == 0
            ? Ps2DirEntry.DefaultDirectoryMode
            : container.DirectoryMode;

        byte[] dirBytes = new byte[dirBytesLength];

        var subDot = new Ps2DirEntry(
            Mode: Ps2DirEntry.DefaultDirectoryMode,
            Reserved: 0,
            Length: 0,
            Created: dirCreated,
            Cluster: 0,
            DirEntry: (uint)targetSlot,
            Modified: dirModified,
            Attr: 0,
            Name: ".");
        subDot.Write(dirBytes.AsSpan(0, Ps2DirEntry.SizeBytes));

        var subDotDot = new Ps2DirEntry(
            Mode: Ps2DirEntry.DefaultDirectoryMode,
            Reserved: 0,
            Length: 0,
            Created: dirCreated,
            Cluster: 0,
            DirEntry: 0,
            Modified: dirModified,
            Attr: 0,
            Name: "..");
        subDotDot.Write(dirBytes.AsSpan(Ps2DirEntry.SizeBytes, Ps2DirEntry.SizeBytes));

        for (int i = 0; i < container.Files.Count; i++)
        {
            var file = container.Files[i];
            var fileCreated = file.Created == default ? dirCreated : file.Created;
            var fileModified = file.Modified == default ? dirModified : file.Modified;
            ushort fileMode = file.Mode == 0 ? Ps2DirEntry.DefaultFileMode : file.Mode;

            uint fileStartCluster = ctx.AllocateAndWriteChain(file.Data);
            var fileEntry = new Ps2DirEntry(
                Mode: fileMode,
                Reserved: 0,
                Length: (uint)file.Data.Length,
                Created: fileCreated,
                Cluster: fileStartCluster,
                DirEntry: 0,
                Modified: fileModified,
                Attr: file.Attr,
                Name: file.Name);
            fileEntry.Write(dirBytes.AsSpan((2 + i) * Ps2DirEntry.SizeBytes, Ps2DirEntry.SizeBytes));
        }

        uint dirStartCluster = ctx.AllocateAndWriteChain(dirBytes);

        var newRootEntry = new Ps2DirEntry(
            Mode: dirMode,
            Reserved: 0,
            Length: (uint)(2 + container.Files.Count),
            Created: dirCreated,
            Cluster: dirStartCluster,
            DirEntry: 0,
            Modified: dirModified,
            Attr: container.Attr,
            Name: container.DirectoryName);
        newRootEntry.Write(rootBytes.AsSpan(targetSlot * Ps2DirEntry.SizeBytes, Ps2DirEntry.SizeBytes));

        var updatedRootDot = dot.Name == "."
            ? dot with { Length = newRootEntryCount, Modified = dirModified }
            : new Ps2DirEntry(
                Ps2DirEntry.DefaultDirectoryMode,
                0,
                newRootEntryCount,
                dirCreated,
                0,
                0,
                dirModified,
                0,
                ".");
        updatedRootDot.Write(rootBytes.AsSpan(0, Ps2DirEntry.SizeBytes));

        int targetRootClusterIdx = targetSlot / entriesPerDirCluster;
        ctx.WritePhysicalCluster(
            ctx.AllocOffset + rootChain[0],
            rootBytes.AsSpan(0, ctx.ClusterSize));
        if (targetRootClusterIdx != 0)
        {
            ctx.WritePhysicalCluster(
                ctx.AllocOffset + rootChain[targetRootClusterIdx],
                rootBytes.AsSpan(targetRootClusterIdx * ctx.ClusterSize, ctx.ClusterSize));
        }

        ctx.FlushDirtyFatClusters();
        return output;
    }

    /// <summary>
    /// Computes the 16-byte PS2 NAND spare area (four 3-byte Hamming ECC blocks + 4 zero bytes)
    /// for a 512-byte page.
    /// </summary>
    public static void ComputePageEcc(ReadOnlySpan<byte> pageData, Span<byte> spareDestination)
    {
        if (spareDestination.Length < SpareBytesPerPage)
        {
            throw new ArgumentException(
                $"Spare destination must be at least {SpareBytesPerPage} bytes.",
                nameof(spareDestination));
        }

        spareDestination[..SpareBytesPerPage].Clear();
        int chunkCount = Math.Min(pageData.Length / EccChunkBytes, (SpareBytesPerPage - 4) / EccBytesPerChunk);
        for (int c = 0; c < chunkCount; c++)
        {
            ComputeChunkEcc(
                pageData.Slice(c * EccChunkBytes, EccChunkBytes),
                spareDestination.Slice(c * EccBytesPerChunk, EccBytesPerChunk));
        }
    }

    /// <summary>
    /// Computes the 3-byte PS2 Hamming ECC for a 128-byte quarter-page chunk.
    /// </summary>
    public static void ComputeChunkEcc(ReadOnlySpan<byte> chunk128, Span<byte> eccDestination)
    {
        if (chunk128.Length < EccChunkBytes)
        {
            throw new ArgumentException($"Chunk must be at least {EccChunkBytes} bytes.", nameof(chunk128));
        }

        if (eccDestination.Length < EccBytesPerChunk)
        {
            throw new ArgumentException($"ECC destination must be at least {EccBytesPerChunk} bytes.", nameof(eccDestination));
        }

        byte cp = 0;
        byte lp0 = 0;
        byte lp1 = 0;

        for (int i = 0; i < EccChunkBytes; i++)
        {
            byte v = chunk128[i];
            int parity = BitOperations.PopCount(v) & 1;

            int c0 = BitOperations.PopCount((uint)(v & 0x55)) & 1;
            int c1 = BitOperations.PopCount((uint)(v & 0x33)) & 1;
            int c2 = BitOperations.PopCount((uint)(v & 0x0F)) & 1;
            int c4 = parity ^ c0;
            int c5 = parity ^ c1;
            int c6 = parity ^ c2;

            cp ^= (byte)(c0 | (c1 << 1) | (c2 << 2) | (c4 << 4) | (c5 << 5) | (c6 << 6));

            if (parity != 0)
            {
                lp0 ^= (byte)(i ^ 0x7F);
                lp1 ^= (byte)i;
            }
        }

        eccDestination[0] = (byte)(cp ^ 0x77);
        eccDestination[1] = (byte)(lp0 ^ 0x7F);
        eccDestination[2] = (byte)(lp1 ^ 0x7F);
    }

    private static void ValidateName(string name, string paramName)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Entry name cannot be empty.", paramName);
        }

        if (name is "." or "..")
        {
            throw new ArgumentException($"Entry name '{name}' is reserved.", paramName);
        }

        if (name.Contains('\0'))
        {
            throw new ArgumentException("Entry name cannot contain NUL characters.", paramName);
        }

        if (Encoding.ASCII.GetByteCount(name) >= Ps2DirEntry.MaxNameBytes)
        {
            throw new ArgumentException(
                $"Entry name '{name}' exceeds maximum {Ps2DirEntry.MaxNameBytes - 1} ASCII bytes.",
                paramName);
        }
    }

    private static void FreeDirectoryRecursively(CardContext ctx, uint startRelCluster, uint fallbackEntryCount)
    {
        List<uint> chain = ctx.GetClusterChain(startRelCluster);
        byte[] dirBytes = new byte[chain.Count * ctx.ClusterSize];
        for (int i = 0; i < chain.Count; i++)
        {
            ctx.ReadPhysicalCluster(
                ctx.AllocOffset + chain[i],
                dirBytes.AsSpan(i * ctx.ClusterSize, ctx.ClusterSize));
        }

        if (dirBytes.Length >= Ps2DirEntry.SizeBytes)
        {
            var dot = Ps2DirEntry.Read(dirBytes.AsSpan(0, Ps2DirEntry.SizeBytes));
            uint count = dot.Name == "." && dot.Length > 0 ? dot.Length : fallbackEntryCount;
            int maxPossible = dirBytes.Length / Ps2DirEntry.SizeBytes;
            int entryCount = count > 0 ? Math.Min((int)count, maxPossible) : maxPossible;

            for (int i = 0; i < entryCount; i++)
            {
                var child = Ps2DirEntry.Read(dirBytes.AsSpan(i * Ps2DirEntry.SizeBytes, Ps2DirEntry.SizeBytes));
                if (!child.Exists || child.Name is "." or "..")
                {
                    continue;
                }

                if (child.IsDirectory)
                {
                    if (child.Cluster != ctx.RootDirCluster)
                    {
                        FreeDirectoryRecursively(ctx, child.Cluster, child.Length);
                    }
                }
                else if (child.IsFile)
                {
                    if (child.Cluster != ctx.RootDirCluster && (child.Length > 0 || child.Cluster != 0))
                    {
                        ctx.FreeClusterChain(child.Cluster);
                    }
                }
            }
        }

        if (startRelCluster != ctx.RootDirCluster)
        {
            ctx.FreeClusterChain(startRelCluster);
        }
    }

    private sealed class CardContext
    {
        private readonly byte[] _image;
        private readonly int _pageLength;
        private readonly int _pageStride;
        private readonly int _pagesPerCluster;
        private readonly uint _clustersPerCard;
        private readonly uint _maxRelClusters;
        private readonly uint[] _ifcList;
        private readonly int _entriesPerFatCluster;
        private readonly Dictionary<uint, uint> _fatPhysClusterCache = new();
        private readonly Dictionary<uint, byte[]> _fatClusterBuffers = new();
        private readonly HashSet<uint> _dirtyFatIndices = new();
        private uint _allocSearchCursor;

        private CardContext(
            byte[] image,
            int pageLength,
            int pageStride,
            int pagesPerCluster,
            uint clustersPerCard,
            uint allocOffset,
            uint maxRelClusters,
            uint rootDirCluster,
            uint[] ifcList)
        {
            _image = image;
            _pageLength = pageLength;
            _pageStride = pageStride;
            _pagesPerCluster = pagesPerCluster;
            ClusterSize = pageLength * pagesPerCluster;
            _clustersPerCard = clustersPerCard;
            AllocOffset = allocOffset;
            _maxRelClusters = maxRelClusters;
            RootDirCluster = rootDirCluster;
            _ifcList = ifcList;
            _entriesPerFatCluster = ClusterSize / sizeof(uint);
        }

        public int ClusterSize { get; }
        public uint AllocOffset { get; }
        public uint RootDirCluster { get; }

        public static CardContext Create(byte[] image)
        {
            ReadOnlySpan<byte> sb = image.AsSpan(0, SuperblockMinSize);
            ushort pageLength = BinaryPrimitives.ReadUInt16LittleEndian(sb.Slice(0x28, 2));
            ushort pagesPerCluster = BinaryPrimitives.ReadUInt16LittleEndian(sb.Slice(0x2A, 2));
            uint clustersPerCard = BinaryPrimitives.ReadUInt32LittleEndian(sb.Slice(0x30, 4));
            uint allocOffset = BinaryPrimitives.ReadUInt32LittleEndian(sb.Slice(0x34, 4));
            uint allocEnd = BinaryPrimitives.ReadUInt32LittleEndian(sb.Slice(0x38, 4));
            uint rootDirCluster = BinaryPrimitives.ReadUInt32LittleEndian(sb.Slice(0x3C, 4));

            if (pageLength == 0 || pagesPerCluster == 0 || clustersPerCard == 0)
            {
                throw new InvalidDataException("Invalid PS2 memory card geometry in superblock.");
            }

            int clusterSize = checked(pageLength * pagesPerCluster);
            if (clusterSize < Ps2DirEntry.SizeBytes || clusterSize % Ps2DirEntry.SizeBytes != 0)
            {
                throw new InvalidDataException(
                    $"Unsupported PS2 memory card cluster size ({clusterSize} bytes).");
            }

            int totalPages = checked((int)(clustersPerCard * pagesPerCluster));
            int pageWithEcc = pageLength + SpareBytesPerPage;
            int pageStride;
            if (image.Length == totalPages * pageWithEcc)
            {
                pageStride = pageWithEcc;
            }
            else if (image.Length == totalPages * pageLength)
            {
                pageStride = pageLength;
            }
            else if (image.Length > totalPages * pageWithEcc && image.Length % pageWithEcc == 0)
            {
                pageStride = pageWithEcc;
            }
            else if (image.Length >= totalPages * pageLength)
            {
                pageStride = pageLength;
            }
            else
            {
                throw new InvalidDataException(
                    $"PS2 memory card image size ({image.Length} bytes) is smaller than expected ({totalPages * pageLength} bytes).");
            }

            if (allocOffset >= clustersPerCard)
            {
                throw new InvalidDataException($"Invalid allocOffset ({allocOffset}) >= clustersPerCard ({clustersPerCard}).");
            }

            uint availableRel = clustersPerCard - allocOffset;
            uint maxRelClusters = allocEnd > 0 ? Math.Min(allocEnd, availableRel) : availableRel;

            uint[] ifcList = new uint[IfcListLength];
            for (int i = 0; i < IfcListLength; i++)
            {
                ifcList[i] = BinaryPrimitives.ReadUInt32LittleEndian(sb.Slice(0x50 + i * 4, 4));
            }

            return new CardContext(
                image,
                pageLength,
                pageStride,
                pagesPerCluster,
                clustersPerCard,
                allocOffset,
                maxRelClusters,
                rootDirCluster,
                ifcList);
        }

        public int ClustersRequiredForLength(int byteLength) =>
            Math.Max(1, (byteLength + ClusterSize - 1) / ClusterSize);

        public void ReadPhysicalCluster(uint physicalCluster, Span<byte> destination)
        {
            if (physicalCluster >= _clustersPerCard)
            {
                throw new InvalidDataException(
                    $"Physical cluster {physicalCluster} is outside card bounds ({_clustersPerCard}).");
            }

            int firstPage = checked((int)(physicalCluster * (uint)_pagesPerCluster));
            for (int p = 0; p < _pagesPerCluster; p++)
            {
                int srcOffset = checked((firstPage + p) * _pageStride);
                _image.AsSpan(srcOffset, _pageLength).CopyTo(destination.Slice(p * _pageLength, _pageLength));
            }
        }

        public void WritePhysicalCluster(uint physicalCluster, ReadOnlySpan<byte> source)
        {
            if (physicalCluster >= _clustersPerCard)
            {
                throw new InvalidDataException(
                    $"Physical cluster {physicalCluster} is outside card bounds ({_clustersPerCard}).");
            }

            bool hasEcc = _pageStride > _pageLength;
            int firstPage = checked((int)(physicalCluster * (uint)_pagesPerCluster));
            for (int p = 0; p < _pagesPerCluster; p++)
            {
                int dstOffset = checked((firstPage + p) * _pageStride);
                ReadOnlySpan<byte> pageSlice = source.Slice(p * _pageLength, _pageLength);
                pageSlice.CopyTo(_image.AsSpan(dstOffset, _pageLength));

                if (hasEcc)
                {
                    ComputePageEcc(pageSlice, _image.AsSpan(dstOffset + _pageLength, _pageStride - _pageLength));
                }
            }
        }

        public uint GetFatEntry(uint relCluster)
        {
            (uint fatIndex, int byteOffset) = ResolveFatLocation(relCluster);
            byte[] fatBuf = GetOrLoadFatCluster(fatIndex);
            return BinaryPrimitives.ReadUInt32LittleEndian(fatBuf.AsSpan(byteOffset, sizeof(uint)));
        }

        public void SetFatEntry(uint relCluster, uint value)
        {
            (uint fatIndex, int byteOffset) = ResolveFatLocation(relCluster);
            byte[] fatBuf = GetOrLoadFatCluster(fatIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(fatBuf.AsSpan(byteOffset, sizeof(uint)), value);
            _dirtyFatIndices.Add(fatIndex);
        }

        public List<uint> GetClusterChain(uint startRelCluster)
        {
            var chain = new List<uint>();
            var visited = new HashSet<uint>();
            uint current = startRelCluster;

            while (true)
            {
                if (!visited.Add(current))
                {
                    throw new InvalidDataException($"Cycle detected in PS2 memory card FAT chain at cluster {current}.");
                }

                uint physicalCluster = checked(AllocOffset + current);
                if (physicalCluster >= _clustersPerCard)
                {
                    throw new InvalidDataException(
                        $"Cluster {physicalCluster} (relative {current}) is outside card bounds ({_clustersPerCard}).");
                }

                chain.Add(current);

                uint fatEntry = GetFatEntry(current);
                if ((fatEntry & FatAllocatedMask) == 0)
                {
                    throw new InvalidDataException(
                        $"Cluster {current} in active chain is marked unallocated in FAT (0x{fatEntry:X8}).");
                }

                uint next = fatEntry & FatEndOfChainMask;
                if (next == FatEndOfChainMask)
                {
                    break;
                }

                current = next;
            }

            return chain;
        }

        public void FreeClusterChain(uint startRelCluster)
        {
            var visited = new HashSet<uint>();
            uint current = startRelCluster;

            while (current < _maxRelClusters && visited.Add(current))
            {
                uint fatEntry = GetFatEntry(current);
                if ((fatEntry & FatAllocatedMask) == 0)
                {
                    break;
                }

                SetFatEntry(current, FatFreeEntry);

                uint next = fatEntry & FatEndOfChainMask;
                if (next == FatEndOfChainMask)
                {
                    break;
                }

                current = next;
            }
        }

        public int CountFreeClusters()
        {
            int count = 0;
            for (uint rel = 0; rel < _maxRelClusters; rel++)
            {
                if ((GetFatEntry(rel) & FatAllocatedMask) == 0)
                {
                    count++;
                }
            }

            return count;
        }

        public uint AllocateSingleCluster()
        {
            for (uint checkedCount = 0; checkedCount < _maxRelClusters; checkedCount++)
            {
                uint rel = (_allocSearchCursor + checkedCount) % _maxRelClusters;
                if ((GetFatEntry(rel) & FatAllocatedMask) == 0)
                {
                    SetFatEntry(rel, FatEndOfChain);
                    _allocSearchCursor = (rel + 1) % _maxRelClusters;
                    return rel;
                }
            }

            throw new InvalidOperationException("No free clusters available on PS2 memory card.");
        }

        public uint AllocateAndWriteChain(ReadOnlySpan<byte> data)
        {
            int needed = ClustersRequiredForLength(data.Length);
            uint firstCluster = 0;
            uint prevCluster = 0;
            byte[] clusterBuf = new byte[ClusterSize];

            for (int i = 0; i < needed; i++)
            {
                uint current = AllocateSingleCluster();
                if (i == 0)
                {
                    firstCluster = current;
                }
                else
                {
                    SetFatEntry(prevCluster, FatAllocatedMask | current);
                }

                clusterBuf.AsSpan().Clear();
                int offset = i * ClusterSize;
                int copyLen = Math.Min(ClusterSize, Math.Max(0, data.Length - offset));
                if (copyLen > 0)
                {
                    data.Slice(offset, copyLen).CopyTo(clusterBuf);
                }

                WritePhysicalCluster(AllocOffset + current, clusterBuf);
                prevCluster = current;
            }

            SetFatEntry(prevCluster, FatEndOfChain);
            return firstCluster;
        }

        public void FlushDirtyFatClusters()
        {
            foreach (uint fatIndex in _dirtyFatIndices)
            {
                uint physCluster = _fatPhysClusterCache[fatIndex];
                WritePhysicalCluster(physCluster, _fatClusterBuffers[fatIndex]);
            }

            _dirtyFatIndices.Clear();
        }

        private (uint FatIndex, int ByteOffset) ResolveFatLocation(uint relCluster)
        {
            if (relCluster >= _maxRelClusters)
            {
                throw new InvalidDataException(
                    $"Relative cluster {relCluster} exceeds allocatable limit ({_maxRelClusters}).");
            }

            uint fatIndex = relCluster / (uint)_entriesPerFatCluster;
            uint fatOffset = relCluster % (uint)_entriesPerFatCluster;
            return (fatIndex, (int)fatOffset * sizeof(uint));
        }

        private byte[] GetOrLoadFatCluster(uint fatIndex)
        {
            if (_fatClusterBuffers.TryGetValue(fatIndex, out byte[]? existing))
            {
                return existing;
            }

            uint ifcIndex = fatIndex / (uint)_entriesPerFatCluster;
            uint ifcOffset = fatIndex % (uint)_entriesPerFatCluster;
            if (ifcIndex >= _ifcList.Length)
            {
                throw new InvalidDataException($"Indirect FAT index {ifcIndex} out of range.");
            }

            uint ifcCluster = _ifcList[ifcIndex];
            if (ifcCluster == FatEndOfChain || ifcCluster >= _clustersPerCard)
            {
                throw new InvalidDataException($"Invalid indirect FAT cluster {ifcCluster} at ifc_list[{ifcIndex}].");
            }

            byte[] ifcBuf = new byte[ClusterSize];
            ReadPhysicalCluster(ifcCluster, ifcBuf);
            uint fatCluster = BinaryPrimitives.ReadUInt32LittleEndian(ifcBuf.AsSpan((int)ifcOffset * sizeof(uint), sizeof(uint)));
            if (fatCluster == FatEndOfChain || fatCluster >= _clustersPerCard)
            {
                throw new InvalidDataException($"Invalid FAT cluster {fatCluster} referenced by indirect FAT.");
            }

            byte[] fatBuf = new byte[ClusterSize];
            ReadPhysicalCluster(fatCluster, fatBuf);
            _fatPhysClusterCache[fatIndex] = fatCluster;
            _fatClusterBuffers[fatIndex] = fatBuf;
            return fatBuf;
        }
    }
}
