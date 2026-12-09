using System.Buffers.Binary;
using System.Text;

namespace MhSaveConverter.Core;

/// <summary>
/// 8-byte PlayStation 2 memory card timestamp structure.
/// </summary>
public readonly record struct Ps2Timestamp(
    byte Second,
    byte Minute,
    byte Hour,
    byte Day,
    byte Month,
    ushort Year,
    byte PaddingOrTz = 0)
{
    public const int SizeBytes = 8;

    public static Ps2Timestamp Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < SizeBytes)
        {
            throw new InvalidDataException($"Timestamp requires {SizeBytes} bytes, got {data.Length}.");
        }

        return new Ps2Timestamp(
            Second: data[0],
            Minute: data[1],
            Hour: data[2],
            Day: data[3],
            Month: data[4],
            Year: BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(5, 2)),
            PaddingOrTz: data[7]);
    }

    public void Write(Span<byte> destination)
    {
        if (destination.Length < SizeBytes)
        {
            throw new ArgumentException($"Destination requires at least {SizeBytes} bytes.", nameof(destination));
        }

        destination[0] = Second;
        destination[1] = Minute;
        destination[2] = Hour;
        destination[3] = Day;
        destination[4] = Month;
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(5, 2), Year);
        destination[7] = PaddingOrTz;
    }

    public static Ps2Timestamp FromDateTime(DateTime dt) => new(
        Second: (byte)dt.Second,
        Minute: (byte)dt.Minute,
        Hour: (byte)dt.Hour,
        Day: (byte)dt.Day,
        Month: (byte)dt.Month,
        Year: (ushort)dt.Year);
}

/// <summary>
/// Parsed 512-byte PlayStation 2 memory card / .psu directory entry.
/// </summary>
public readonly record struct Ps2DirEntry(
    ushort Mode,
    ushort Reserved,
    uint Length,
    Ps2Timestamp Created,
    uint Cluster,
    uint DirEntry,
    Ps2Timestamp Modified,
    uint Attr,
    string Name)
{
    public const int SizeBytes = 512;
    public const int MaxNameBytes = 32;

    public const ushort ModeExists = 0x8000;
    public const ushort ModeFile = 0x0010;
    public const ushort ModeDirectory = 0x0020;
    public const ushort DefaultDirectoryMode = 0x8427;
    public const ushort DefaultFileMode = 0x8497;

    public bool Exists => (Mode & ModeExists) != 0;
    public bool IsDirectory => (Mode & ModeDirectory) != 0;
    public bool IsFile => (Mode & ModeFile) != 0 && !IsDirectory;

    public static Ps2DirEntry Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < SizeBytes)
        {
            throw new InvalidDataException($"PS2 directory entry requires {SizeBytes} bytes, got {data.Length}.");
        }

        ushort mode = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0x00, 2));
        ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(0x02, 2));
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0x04, 4));
        var created = Ps2Timestamp.Read(data.Slice(0x08, Ps2Timestamp.SizeBytes));
        uint cluster = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0x10, 4));
        uint dirEntry = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0x14, 4));
        var modified = Ps2Timestamp.Read(data.Slice(0x18, Ps2Timestamp.SizeBytes));
        uint attr = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(0x20, 4));

        ReadOnlySpan<byte> nameSpan = data.Slice(0x40, MaxNameBytes);
        int nullIdx = nameSpan.IndexOf((byte)0);
        if (nullIdx >= 0)
        {
            nameSpan = nameSpan[..nullIdx];
        }

        string name = Encoding.ASCII.GetString(nameSpan);

        return new Ps2DirEntry(
            Mode: mode,
            Reserved: reserved,
            Length: length,
            Created: created,
            Cluster: cluster,
            DirEntry: dirEntry,
            Modified: modified,
            Attr: attr,
            Name: name);
    }

    public void Write(Span<byte> destination)
    {
        if (destination.Length < SizeBytes)
        {
            throw new ArgumentException($"Destination requires at least {SizeBytes} bytes.", nameof(destination));
        }

        destination[..SizeBytes].Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0x00, 2), Mode);
        BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0x02, 2), Reserved);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(0x04, 4), Length);
        Created.Write(destination.Slice(0x08, Ps2Timestamp.SizeBytes));
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(0x10, 4), Cluster);
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(0x14, 4), DirEntry);
        Modified.Write(destination.Slice(0x18, Ps2Timestamp.SizeBytes));
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(0x20, 4), Attr);

        byte[] nameBytes = Encoding.ASCII.GetBytes(Name);
        int copyLen = Math.Min(nameBytes.Length, MaxNameBytes - 1);
        nameBytes.AsSpan(0, copyLen).CopyTo(destination.Slice(0x40, copyLen));
    }
}

/// <summary>
/// A file stored inside a PS2 save directory container.
/// </summary>
public sealed record Ps2SaveFile(
    string Name,
    byte[] Data,
    ushort Mode = Ps2DirEntry.DefaultFileMode,
    Ps2Timestamp Created = default,
    Ps2Timestamp Modified = default,
    uint Attr = 0);

/// <summary>
/// A PlayStation 2 save directory container (e.g., BASLUS-20896 or BISLPM-65869) with its contained files.
/// </summary>
public sealed record Ps2SaveContainer(
    string DirectoryName,
    IReadOnlyList<Ps2SaveFile> Files,
    ushort DirectoryMode = Ps2DirEntry.DefaultDirectoryMode,
    Ps2Timestamp Created = default,
    Ps2Timestamp Modified = default,
    uint Attr = 0);
