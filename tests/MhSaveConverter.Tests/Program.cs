using System.Buffers.Binary;
using MhSaveConverter.Core;

int passed = 0;

RunTest("MH1 encrypt/decrypt round-trip preserves plaintext and checksum", () =>
{
    byte[] plaintext = new byte[SaveCrypto.GetTotalBodyBytes(SaveVariant.Mh1)];
    BinaryPrimitives.WriteUInt32LittleEndian(plaintext.AsSpan(0x100, 4), 123456);
    BinaryPrimitives.WriteUInt16LittleEndian(plaintext.AsSpan(plaintext.Length - 2, 2), 0xBEEF);

    byte[] encrypted = SaveCrypto.Encrypt(plaintext, SaveVariant.Mh1, key: 0x42AF);
    var decrypted = SaveCrypto.Decrypt(encrypted);

    Assert(decrypted.Variant == SaveVariant.Mh1, "Expected MH1 variant.");
    Assert(decrypted.ChecksumValid, "Expected valid checksum.");
    Assert(decrypted.PlaintextBody.AsSpan().SequenceEqual(plaintext), "Plaintext mismatch after round-trip.");
});

RunTest("MHG encrypt/decrypt round-trip preserves plaintext and trailing bytes", () =>
{
    byte[] plaintext = new byte[SaveCrypto.GetTotalBodyBytes(SaveVariant.Mhg)];
    plaintext[0] = 0x5A;
    plaintext[^1] = 0xA5;
    byte[] trailing = [0xDE, 0xAD, 0xBE, 0xEF];

    byte[] encrypted = SaveCrypto.Encrypt(plaintext, SaveVariant.Mhg, key: 0x0001, trailing);
    var decrypted = SaveCrypto.Decrypt(encrypted, fileNameHint: "BISLPM-65869MHG");

    Assert(decrypted.Variant == SaveVariant.Mhg, "Expected MHG variant.");
    Assert(decrypted.ChecksumValid, "Expected valid checksum.");
    Assert(decrypted.PlaintextBody.AsSpan().SequenceEqual(plaintext), "Plaintext mismatch.");
    Assert(decrypted.TrailingBytes.AsSpan().SequenceEqual(trailing), "Trailing bytes mismatch.");
});

RunTest("Tampered ciphertext reports checksum mismatch", () =>
{
    byte[] plaintext = new byte[SaveCrypto.GetTotalBodyBytes(SaveVariant.Mh1)];
    byte[] encrypted = SaveCrypto.Encrypt(plaintext, SaveVariant.Mh1, key: 0x1357);
    encrypted[12] ^= 0x01;

    var decrypted = SaveCrypto.Decrypt(encrypted);
    Assert(!decrypted.ChecksumValid, "Tampered payload should fail checksum verification.");
});

RunTest("Zero initial key is handled consistently between encrypt and decrypt", () =>
{
    byte[] plaintext = new byte[SaveCrypto.GetTotalBodyBytes(SaveVariant.Mh1)];
    plaintext[10] = 0x77;

    byte[] encrypted = SaveCrypto.Encrypt(plaintext, SaveVariant.Mh1, key: 0x0000);
    var decrypted = SaveCrypto.Decrypt(encrypted);

    Assert(decrypted.ChecksumValid, "Checksum should match for key=0.");
    Assert(decrypted.PlaintextBody.AsSpan().SequenceEqual(plaintext), "Plaintext mismatch for key=0.");
});

RunTest("Invalid header constants throw InvalidDataException", () =>
{
    byte[] bad = new byte[SaveHeader.HeaderSizeBytes + SaveCrypto.GetTotalBodyBytes(SaveVariant.Mh1)];
    bool threw = false;
    try
    {
        SaveCrypto.Decrypt(bad);
    }
    catch (InvalidDataException)
    {
        threw = true;
    }

    Assert(threw, "Expected InvalidDataException on invalid magic/dummy.");
});

Console.WriteLine($"All {passed} tests passed.");
return 0;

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
