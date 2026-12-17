using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace Eso.Studio.Xts;

public sealed class EsokeyException : Exception
{
    public EsokeyError Error { get; }
    public EsokeyException(EsokeyError error, string message) : base(message) => Error = error;
}

public enum EsokeyError
{
    InvalidFormat,
    UnsupportedKdf,
    UnsupportedCipher,
    CorruptHeader,
    WrongPasswordOrTampered,
    KeyIdMismatch,
    ContainerMismatch,
}

public sealed record EsokeyEnvelope(
    byte[] Bytes,
    string KeyId,
    int MemoryKiB,
    int Iterations,
    int Parallelism)
{
    public string QrPayload => "ESOK1:" + Base64UrlEncode(Bytes);

    public static string Base64UrlEncode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Base64UrlDecode(string text)
    {
        string padded = text.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
            case 1: throw new EsokeyException(EsokeyError.InvalidFormat, "二维码内容不是有效的 Base64URL。");
        }
        return Convert.FromBase64String(padded);
    }
}

/// <summary>
/// ESOK1：密码加密的 DEK 信封。
/// 只保存密文 DEK、KDF 参数和 key_id；不保存明文 DEK，也不保存密码。
/// 校验顺序：头部 CRC → AES-GCM tag → key_id → 容器 KeyCheck（由调用方完成）。
/// </summary>
public static class Esokey
{
    public const string Magic = "ESOK1";
    public const int EnvelopeSize = 100;
    public const int DekSize = 32;
    public const int SaltSize = 16;
    public const int NonceSize = 12;
    public const int TagSize = 16;
    public const int KeyIdSize = 5;
    public const int DefaultMemoryKiB = 65_536;
    public const int DefaultIterations = 3;
    public const int DefaultParallelism = 1;
    public const int MinimumMemoryKiB = 8_192;
    public const int MaximumMemoryKiB = 1_048_576;
    public const int MaximumIterations = 20;
    public const int MaximumParallelism = 8;

    private const byte Version = 1;
    private const byte KdfArgon2id = 1;
    private const byte CipherAes256Gcm = 1;
    private const int HeaderCrcOffset = 96;

    private static readonly byte[] KeyIdLabel = Encoding.UTF8.GetBytes("ESO/key-id");

    public static EsokeyEnvelope Create(byte[] dek, string password,
        int memoryKiB = DefaultMemoryKiB,
        int iterations = DefaultIterations,
        int parallelism = DefaultParallelism)
    {
        ValidateDek(dek);
        ValidatePassword(password);
        if (memoryKiB < MinimumMemoryKiB || memoryKiB > MaximumMemoryKiB)
            throw new ArgumentOutOfRangeException(nameof(memoryKiB));
        if (iterations < 1 || iterations > MaximumIterations)
            throw new ArgumentOutOfRangeException(nameof(iterations));
        if (parallelism < 1 || parallelism > MaximumParallelism)
            throw new ArgumentOutOfRangeException(nameof(parallelism));

        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
        byte[] keyId = ComputeKeyId(dek);
        byte[] header = new byte[HeaderCrcOffset];
        Encoding.ASCII.GetBytes(Magic, header.AsSpan(0, 5));
        header[5] = Version;
        header[6] = KdfArgon2id;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(7, 4), memoryKiB);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(11, 2), (ushort)iterations);
        header[13] = (byte)parallelism;
        salt.CopyTo(header, 14);
        nonce.CopyTo(header, 30);
        header[42] = CipherAes256Gcm;
        keyId.CopyTo(header, 91);

        byte[] kek = DeriveKek(password, salt, memoryKiB, iterations, parallelism);
        byte[] ciphertext = new byte[DekSize];
        byte[] tag = new byte[TagSize];
        byte[] aad = BuildAad(header, keyId);
        using (var aes = new AesGcm(kek, TagSize))
            aes.Encrypt(nonce, dek, ciphertext, tag, aad);
        CryptographicOperations.ZeroMemory(kek);

        byte[] bytes = new byte[EnvelopeSize];
        header.CopyTo(bytes, 0);
        ciphertext.CopyTo(bytes, 43);
        tag.CopyTo(bytes, 75);
        keyId.CopyTo(bytes, 91);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(96, 4), Crc32(bytes.AsSpan(0, HeaderCrcOffset)));

        return new EsokeyEnvelope(bytes, FormatKeyId(keyId), memoryKiB, iterations, parallelism);
    }

    public static byte[] Open(byte[] envelope, string password)
    {
        if (envelope is null || envelope.Length != EnvelopeSize)
            throw new EsokeyException(EsokeyError.InvalidFormat, "密钥文件长度不正确，可能不是 ESOK1 文件。");
        if (!Encoding.ASCII.GetBytes(Magic).AsSpan().SequenceEqual(envelope.AsSpan(0, 5)))
            throw new EsokeyException(EsokeyError.InvalidFormat, "密钥文件 magic 不正确。");
        if (envelope[5] != Version)
            throw new EsokeyException(EsokeyError.InvalidFormat, $"不支持的 ESOK1 版本：{envelope[5]}。");
        if (envelope[6] != KdfArgon2id)
            throw new EsokeyException(EsokeyError.UnsupportedKdf, "不支持的 KDF；v1 只接受 Argon2id。");
        if (envelope[42] != CipherAes256Gcm)
            throw new EsokeyException(EsokeyError.UnsupportedCipher, "不支持的加密算法；v1 只接受 AES-256-GCM。");

        int memoryKiB = BinaryPrimitives.ReadInt32LittleEndian(envelope.AsSpan(7, 4));
        int iterations = BinaryPrimitives.ReadUInt16LittleEndian(envelope.AsSpan(11, 2));
        int parallelism = envelope[13];
        if (memoryKiB < MinimumMemoryKiB || memoryKiB > MaximumMemoryKiB ||
            iterations < 1 || iterations > MaximumIterations ||
            parallelism < 1 || parallelism > MaximumParallelism)
            throw new EsokeyException(EsokeyError.InvalidFormat, "密钥文件的 KDF 参数超出允许范围。");

        uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(envelope.AsSpan(96, 4));
        uint actualCrc = Crc32(envelope.AsSpan(0, HeaderCrcOffset));
        if (expectedCrc != actualCrc)
            throw new EsokeyException(EsokeyError.CorruptHeader, "密钥文件头部校验失败，文件可能已损坏。");

        byte[] salt = envelope.AsSpan(14, SaltSize).ToArray();
        byte[] nonce = envelope.AsSpan(30, NonceSize).ToArray();
        byte[] keyId = envelope.AsSpan(91, KeyIdSize).ToArray();
        byte[] aad = BuildAad(envelope.AsSpan(0, HeaderCrcOffset), keyId);
        byte[] ciphertext = envelope.AsSpan(43, DekSize).ToArray();
        byte[] tag = envelope.AsSpan(75, TagSize).ToArray();
        byte[] dek = new byte[DekSize];

        byte[] kek = DeriveKek(password, salt, memoryKiB, iterations, parallelism);
        try
        {
            using var aes = new AesGcm(kek, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, dek, aad);
        }
        catch (CryptographicException)
        {
            CryptographicOperations.ZeroMemory(dek);
            throw new EsokeyException(EsokeyError.WrongPasswordOrTampered,
                "密码错误，或密钥文件被篡改。");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }

        byte[] recomputed = ComputeKeyId(dek);
        if (!CryptographicOperations.FixedTimeEquals(recomputed, keyId))
        {
            CryptographicOperations.ZeroMemory(dek);
            throw new EsokeyException(EsokeyError.KeyIdMismatch,
                "解出的 DEK 与 key_id 不一致，密钥文件可能被替换。");
        }
        return dek;
    }

    public static EsokeyEnvelope Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length != EnvelopeSize)
            throw new EsokeyException(EsokeyError.InvalidFormat, "密钥文件长度不正确。");
        // Parse parameters for display; Open() performs the actual authentication.
        int memoryKiB = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(7, 4));
        int iterations = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(11, 2));
        int parallelism = bytes[13];
        string keyId = FormatKeyId(bytes.AsSpan(91, KeyIdSize));
        return new EsokeyEnvelope(bytes, keyId, memoryKiB, iterations, parallelism);
    }

    public static EsokeyEnvelope FromQrPayload(string payload)
    {
        const string prefix = "ESOK1:";
        if (!payload.StartsWith(prefix, StringComparison.Ordinal))
            throw new EsokeyException(EsokeyError.InvalidFormat, "二维码不是 ESOK1 密钥信封。");
        byte[] bytes = EsokeyEnvelope.Base64UrlDecode(payload[prefix.Length..].Trim());
        if (bytes.Length != EnvelopeSize)
            throw new EsokeyException(EsokeyError.InvalidFormat, "二维码内的密钥信封长度不正确。");
        return new EsokeyEnvelope(bytes, FormatKeyId(bytes.AsSpan(91, KeyIdSize)),
            BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(7, 4)),
            BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(11, 2)),
            bytes[13]);
    }

    public static string FormatKeyId(ReadOnlySpan<byte> keyId)
    {
        if (keyId.Length != KeyIdSize) throw new ArgumentException("key_id must be 5 bytes.");
        ulong value = 0;
        foreach (byte b in keyId) value = (value << 8) | b;
        const string alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        char[] chars = new char[8];
        for (int i = 7; i >= 0; i--)
        {
            chars[i] = alphabet[(int)(value & 31)];
            value >>= 5;
        }
        return new string(chars);
    }

    public static byte[] ComputeKeyId(ReadOnlySpan<byte> dek)
    {
        using var sha = SHA256.Create();
        byte[] input = new byte[KeyIdLabel.Length + dek.Length];
        KeyIdLabel.CopyTo(input, 0);
        dek.CopyTo(input.AsSpan(KeyIdLabel.Length));
        return sha.ComputeHash(input).AsSpan(0, KeyIdSize).ToArray();
    }

    private static byte[] DeriveKek(string password, byte[] salt, int memoryKiB, int iterations, int parallelism)
    {
        string normalized = password.Normalize(NormalizationForm.FormKC);
        byte[] passwordBytes = Encoding.UTF8.GetBytes(normalized);
        try
        {
            using var argon = new Argon2id(passwordBytes)
            {
                Salt = salt,
                MemorySize = memoryKiB,
                Iterations = iterations,
                DegreeOfParallelism = parallelism,
            };
            return argon.GetBytes(32);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    private static void ValidateDek(byte[] dek)
    {
        if (dek is null || dek.Length != DekSize)
            throw new ArgumentException("DEK must be 32 bytes.", nameof(dek));
    }

    private static void ValidatePassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("密钥文件密码不能为空。", nameof(password));
    }

    private static byte[] BuildAad(ReadOnlySpan<byte> headerPrefix, ReadOnlySpan<byte> keyId)
    {
        byte[] aad = new byte[43 + KeyIdSize];
        headerPrefix[..43].CopyTo(aad);
        keyId.CopyTo(aad.AsSpan(43));
        return aad;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc >> 1) ^ (0xEDB88320u & (uint)(-(int)(crc & 1)));
        }
        return ~crc;
    }
}
