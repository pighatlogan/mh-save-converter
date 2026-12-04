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
        "inspect" => RunInspect(args[1..]),
        "decrypt" => RunDecrypt(args[1..]),
        "encrypt" => RunEncrypt(args[1..]),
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
        MH Save Converter (Phase 1: Crypto & Analysis)

        Usage:
          inspect <save-file> [--variant mh1|mhg]
          decrypt <save-file> <out-plaintext.bin> [--variant mh1|mhg]
          encrypt <plaintext.bin> <out-save-file> --variant mh1|mhg [--key 0x1234]
          diff <file-a> <file-b> [--variant-a mh1|mhg] [--variant-b mh1|mhg]
        """);
}

static int RunInspect(string[] args)
{
    if (args.Length < 1)
    {
        Console.Error.WriteLine("Usage: inspect <save-file> [--variant mh1|mhg]");
        return 1;
    }

    string path = args[0];
    SaveVariant? variantOverride = ParseOptionalVariant(args[1..], "--variant");
    byte[] raw = File.ReadAllBytes(path);
    var decrypted = SaveCrypto.Decrypt(raw, variantOverride, Path.GetFileName(path));

    Console.WriteLine($"File:              {path}");
    Console.WriteLine($"Total bytes:       {raw.Length} (0x{raw.Length:X})");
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
        Console.Error.WriteLine("Usage: decrypt <save-file> <out-plaintext.bin> [--variant mh1|mhg]");
        return 1;
    }

    string inputPath = args[0];
    string outputPath = args[1];
    SaveVariant? variantOverride = ParseOptionalVariant(args[2..], "--variant");

    byte[] raw = File.ReadAllBytes(inputPath);
    var decrypted = SaveCrypto.Decrypt(raw, variantOverride, Path.GetFileName(inputPath));
    File.WriteAllBytes(outputPath, decrypted.PlaintextBody);

    Console.WriteLine($"Decrypted {decrypted.Variant} payload ({decrypted.PlaintextBody.Length} bytes) -> {outputPath}");
    Console.WriteLine($"Checksum: {(decrypted.ChecksumValid ? "VALID" : $"MISMATCH (stored 0x{decrypted.Header.StoredChecksum:X4}, computed 0x{decrypted.ComputedChecksum:X4})")}");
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

    byte[] encrypted = SaveCrypto.Encrypt(plaintext, resolvedVariant, key);
    File.WriteAllBytes(outputPath, encrypted);
    ushort checksum = SaveCrypto.ComputeChecksum(plaintext);
    Console.WriteLine($"Encrypted {resolvedVariant} payload -> {outputPath} (key=0x{key:X4}, checksum=0x{checksum:X4})");
    return 0;
}

static int RunDiff(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: diff <file-a> <file-b> [--variant-a mh1|mhg] [--variant-b mh1|mhg]");
        return 1;
    }

    string pathA = args[0];
    string pathB = args[1];
    SaveVariant? variantA = ParseOptionalVariant(args[2..], "--variant-a");
    SaveVariant? variantB = ParseOptionalVariant(args[2..], "--variant-b");

    byte[] plainA = LoadAsPlaintext(pathA, variantA);
    byte[] plainB = LoadAsPlaintext(pathB, variantB);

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

static byte[] LoadAsPlaintext(string path, SaveVariant? variantOverride)
{
    byte[] raw = File.ReadAllBytes(path);
    if (raw.Length >= SaveHeader.HeaderSizeBytes && SaveCrypto.ReadHeader(raw).HasValidConstants)
    {
        return SaveCrypto.Decrypt(raw, variantOverride, Path.GetFileName(path)).PlaintextBody;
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
    if (length == SaveCrypto.GetTotalBodyBytes(SaveVariant.Mh1))
    {
        return SaveVariant.Mh1;
    }

    if (length == SaveCrypto.GetTotalBodyBytes(SaveVariant.Mhg))
    {
        return SaveVariant.Mhg;
    }

    return SaveVariant.Unknown;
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
            "mhg" => SaveVariant.Mhg,
            _ => throw new ArgumentException($"Unsupported variant '{args[i + 1]}'. Use mh1 or mhg.")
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
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return Convert.ToUInt16(raw[2..], 16);
        }

        return ushort.Parse(raw);
    }

    return null;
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
