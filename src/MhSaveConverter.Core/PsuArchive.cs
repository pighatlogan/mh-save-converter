namespace MhSaveConverter.Core;

/// <summary>
/// Reads and writes PlayStation 2 .psu (EMS / uLaunchELF) single-save archive files.
/// </summary>
public static class PsuArchive
{
    public const int ClusterAlignmentBytes = 1024;
    private const int MinimumHeaderCount = 3; // Root directory + "." + ".."

    /// <summary>
    /// Returns true if the buffer begins with a valid .psu directory header sequence (root dir, ".", "..").
    /// </summary>
    public static bool IsPsuData(ReadOnlySpan<byte> data)
    {
        if (data.Length < Ps2DirEntry.SizeBytes * MinimumHeaderCount)
        {
            return false;
        }

        var root = Ps2DirEntry.Read(data.Slice(0, Ps2DirEntry.SizeBytes));
        if (!root.Exists || !root.IsDirectory || root.Length < 2 || string.IsNullOrEmpty(root.Name))
        {
            return false;
        }

        var dot = Ps2DirEntry.Read(data.Slice(Ps2DirEntry.SizeBytes, Ps2DirEntry.SizeBytes));
        var dotDot = Ps2DirEntry.Read(data.Slice(Ps2DirEntry.SizeBytes * 2, Ps2DirEntry.SizeBytes));
        return dot.Exists && dot.IsDirectory && dot.Name == "." &&
               dotDot.Exists && dotDot.IsDirectory && dotDot.Name == "..";
    }

    /// <summary>
    /// Parses a .psu archive into a <see cref="Ps2SaveContainer"/>.
    /// </summary>
    public static Ps2SaveContainer Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < Ps2DirEntry.SizeBytes * MinimumHeaderCount)
        {
            throw new InvalidDataException($"Data is too short ({data.Length} bytes) to be a valid .psu archive.");
        }

        var root = Ps2DirEntry.Read(data.Slice(0, Ps2DirEntry.SizeBytes));
        if (!root.Exists || !root.IsDirectory || string.IsNullOrEmpty(root.Name))
        {
            throw new InvalidDataException("Invalid .psu root directory entry.");
        }

        int offset = Ps2DirEntry.SizeBytes;
        var files = new List<Ps2SaveFile>();
        ReadDirectoryEntries(data, ref offset, root.Length, files);

        return new Ps2SaveContainer(
            DirectoryName: root.Name,
            Files: files,
            DirectoryMode: root.Mode,
            Created: root.Created,
            Modified: root.Modified,
            Attr: root.Attr);
    }

    /// <summary>
    /// Serializes a <see cref="Ps2SaveContainer"/> into a .psu archive byte array.
    /// </summary>
    public static byte[] Write(Ps2SaveContainer container)
    {
        ArgumentNullException.ThrowIfNull(container);
        if (string.IsNullOrWhiteSpace(container.DirectoryName))
        {
            throw new ArgumentException("Save container directory name cannot be empty.", nameof(container));
        }

        int totalSize = Ps2DirEntry.SizeBytes * MinimumHeaderCount;
        foreach (var file in container.Files)
        {
            totalSize += Ps2DirEntry.SizeBytes + AlignToCluster(file.Data.Length);
        }

        byte[] output = new byte[totalSize];
        var rootTimestamp = container.Created == default
            ? Ps2Timestamp.FromDateTime(DateTime.UtcNow)
            : container.Created;
        var modifiedTimestamp = container.Modified == default ? rootTimestamp : container.Modified;

        var rootEntry = new Ps2DirEntry(
            Mode: container.DirectoryMode,
            Reserved: 0,
            Length: (uint)(container.Files.Count + 2),
            Created: rootTimestamp,
            Cluster: 0,
            DirEntry: 0,
            Modified: modifiedTimestamp,
            Attr: container.Attr,
            Name: container.DirectoryName);
        rootEntry.Write(output.AsSpan(0, Ps2DirEntry.SizeBytes));

        var dotEntry = new Ps2DirEntry(
            Mode: Ps2DirEntry.DefaultDirectoryMode,
            Reserved: 0,
            Length: 0,
            Created: rootTimestamp,
            Cluster: 0,
            DirEntry: 0,
            Modified: modifiedTimestamp,
            Attr: 0,
            Name: ".");
        dotEntry.Write(output.AsSpan(Ps2DirEntry.SizeBytes, Ps2DirEntry.SizeBytes));

        var dotDotEntry = dotEntry with { Name = ".." };
        dotDotEntry.Write(output.AsSpan(Ps2DirEntry.SizeBytes * 2, Ps2DirEntry.SizeBytes));

        int offset = Ps2DirEntry.SizeBytes * MinimumHeaderCount;
        foreach (var file in container.Files)
        {
            var fileCreated = file.Created == default ? rootTimestamp : file.Created;
            var fileModified = file.Modified == default ? modifiedTimestamp : file.Modified;

            var fileEntry = new Ps2DirEntry(
                Mode: file.Mode,
                Reserved: 0,
                Length: (uint)file.Data.Length,
                Created: fileCreated,
                Cluster: 0,
                DirEntry: 0,
                Modified: fileModified,
                Attr: file.Attr,
                Name: file.Name);

            fileEntry.Write(output.AsSpan(offset, Ps2DirEntry.SizeBytes));
            offset += Ps2DirEntry.SizeBytes;

            file.Data.CopyTo(output.AsSpan(offset, file.Data.Length));
            offset += AlignToCluster(file.Data.Length);
        }

        return output;
    }

    private static void ReadDirectoryEntries(
        ReadOnlySpan<byte> data,
        ref int offset,
        uint expectedEntries,
        List<Ps2SaveFile> files)
    {
        for (uint i = 0; i < expectedEntries; i++)
        {
            if (offset + Ps2DirEntry.SizeBytes > data.Length)
            {
                throw new InvalidDataException($"Unexpected end of .psu archive at offset 0x{offset:X}.");
            }

            var entry = Ps2DirEntry.Read(data.Slice(offset, Ps2DirEntry.SizeBytes));
            offset += Ps2DirEntry.SizeBytes;

            if (entry.Name is "." or "..")
            {
                continue;
            }

            if (entry.IsDirectory)
            {
                ReadDirectoryEntries(data, ref offset, entry.Length, files);
                continue;
            }

            if (!entry.IsFile)
            {
                continue;
            }

            if (entry.Length > int.MaxValue)
            {
                throw new InvalidDataException($"File '{entry.Name}' length ({entry.Length}) exceeds supported bounds.");
            }

            int byteLength = (int)entry.Length;
            if (offset + byteLength > data.Length)
            {
                throw new InvalidDataException(
                    $"File '{entry.Name}' in .psu archive is truncated (expected {byteLength} bytes at 0x{offset:X}, archive size {data.Length}).");
            }

            byte[] fileBytes = data.Slice(offset, byteLength).ToArray();
            files.Add(new Ps2SaveFile(
                Name: entry.Name,
                Data: fileBytes,
                Mode: entry.Mode,
                Created: entry.Created,
                Modified: entry.Modified,
                Attr: entry.Attr));

            int alignedLength = AlignToCluster(byteLength);
            offset = Math.Min(data.Length, offset + alignedLength);
        }
    }

    private static int AlignToCluster(int length)
    {
        if (length == 0)
        {
            return 0;
        }

        int remainder = length % ClusterAlignmentBytes;
        return remainder == 0 ? length : length + (ClusterAlignmentBytes - remainder);
    }
}
