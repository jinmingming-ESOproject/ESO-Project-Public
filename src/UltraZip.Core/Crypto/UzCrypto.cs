using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace UltraZip.Core.Crypto;

/// <summary>
/// UltraZip/1 密码学：PBKDF2-SHA256 派生 KEK → HMAC 校验 + AES-256-CBC 包裹 DEK；
/// 数据分块用 DEK 派生的 enc/mac 子密钥做 AES-256-CBC + HMAC-SHA256（encrypt-then-MAC）。
/// 选 CBC+HMAC 而不是 GCM 是为了让 .NET Framework 4.8 的 专用解压器.exe 无需任何额外运行时。
/// </summary>
public static class UzCrypto
{
    public const int KdfIterations = 120000;
    public const int KeySize = 32;
    public const int IvSize = 16;
    public const int MacSize = 32;

    public static byte[] HmacSha256(byte[] key, byte[] data)
    {
        using var h = new HMACSHA256(key);
        return h.ComputeHash(data);
    }

    public static byte[] HmacSha256(byte[] key, string asciiLabel)
        => HmacSha256(key, Encoding.UTF8.GetBytes(asciiLabel));

    public static byte[] DeriveSubkey(byte[] key, string label)
        => HmacSha256(key, Encoding.UTF8.GetBytes("UZIP/1/" + label));

    public static string Hex(byte[] data) => Convert.ToHexString(data).ToLowerInvariant();

    public static byte[] FromHex(string hex)
    {
        if (hex.Length == 0 || (hex.Length & 1) != 0) throw new FormatException("十六进制长度非法");
        return Convert.FromHexString(hex);
    }

    public static bool FixedEquals(byte[] a, byte[] b)
        => a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);

    public static bool FixedEqualsHex(string aHex, byte[] b)
    {
        try { return FixedEquals(FromHex(aHex), b); }
        catch (FormatException) { return false; }
    }

    public static byte[] DeriveKek(byte[] masterKey, byte[] salt, int iterations = KdfIterations)
        => Rfc2898DeriveBytes.Pbkdf2(masterKey, salt, iterations, HashAlgorithmName.SHA256, KeySize);

    public static byte[] ComputeCheck(byte[] kek) => HmacSha256(kek, "UZIP/1/verify");

    public static byte[] GetKeyId(byte[] dek)
    {
        byte[] full = HmacSha256(dek, "UZIP/1/keyid");
        return full.AsSpan(0, 16).ToArray();
    }

    /// <summary>用主密钥包裹 DEK。返回 salt / check(hex) / wrap(base64: IV||ct||mac)。</summary>
    public static (byte[] Salt, string CheckHex, string WrapBase64) WrapDek(byte[] masterKey, byte[] dek, byte[]? saltOverride = null)
    {
        byte[] salt = saltOverride ?? RandomNumberGenerator.GetBytes(16);
        byte[] kek = DeriveKek(masterKey, salt);
        byte[] check = ComputeCheck(kek);
        byte[] encKey = HmacSha256(kek, "UZIP/1/wrap/enc");
        byte[] macKey = HmacSha256(kek, "UZIP/1/wrap/mac");
        byte[] iv = RandomNumberGenerator.GetBytes(IvSize);
        byte[] ct;
        using (var aes = Aes.Create())
        {
            aes.KeySize = 256;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = encKey;
            aes.IV = iv;
            using var enc = aes.CreateEncryptor();
            ct = enc.TransformFinalBlock(dek, 0, dek.Length);
        }
        var macInput = new byte[iv.Length + ct.Length];
        Buffer.BlockCopy(iv, 0, macInput, 0, iv.Length);
        Buffer.BlockCopy(ct, 0, macInput, iv.Length, ct.Length);
        byte[] mac = HmacSha256(macKey, macInput);
        var wrap = new byte[iv.Length + ct.Length + mac.Length];
        Buffer.BlockCopy(iv, 0, wrap, 0, iv.Length);
        Buffer.BlockCopy(ct, 0, wrap, iv.Length, ct.Length);
        Buffer.BlockCopy(mac, 0, wrap, iv.Length + ct.Length, mac.Length);
        return (salt, Hex(check), Convert.ToBase64String(wrap));
    }

    /// <summary>解包 DEK；校验失败统一抛 InvalidDataException("密钥不正确或密钥包已损坏")，不暴露失败步骤。</summary>
    public static byte[] UnwrapDek(byte[] masterKey, byte[] salt, string checkHex, string wrapBase64)
    {
        try
        {
            byte[] kek = DeriveKek(masterKey, salt);
            byte[] expectCheck = ComputeCheck(kek);
            if (!FixedEqualsHex(checkHex, expectCheck))
                throw new InvalidDataException("密钥不正确或密钥包已损坏");

            byte[] wrap = Convert.FromBase64String(wrapBase64);
            if (wrap.Length != IvSize + 48 + MacSize)
                throw new InvalidDataException("密钥包裹长度异常");
            byte[] iv = wrap.AsSpan(0, IvSize).ToArray();
            byte[] ct = wrap.AsSpan(IvSize, 48).ToArray();
            byte[] mac = wrap.AsSpan(IvSize + 48, MacSize).ToArray();

            byte[] macKey = HmacSha256(kek, "UZIP/1/wrap/mac");
            var macInput = new byte[iv.Length + ct.Length];
            Buffer.BlockCopy(iv, 0, macInput, 0, iv.Length);
            Buffer.BlockCopy(ct, 0, macInput, iv.Length, ct.Length);
            if (!FixedEquals(mac, HmacSha256(macKey, macInput)))
                throw new InvalidDataException("密钥不正确或密钥包已损坏");

            byte[] encKey = HmacSha256(kek, "UZIP/1/wrap/enc");
            using var aes = Aes.Create();
            aes.KeySize = 256;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;
            aes.Key = encKey;
            aes.IV = iv;
            using var dec = aes.CreateDecryptor();
            byte[] dek = dec.TransformFinalBlock(ct, 0, ct.Length);
            if (dek.Length != KeySize)
                throw new InvalidDataException("密钥不正确或密钥包已损坏");
            return dek;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            throw new InvalidDataException("密钥不正确或密钥包已损坏", ex);
        }
    }
}

/// <summary>分块加密/解密器：AES-256-CBC + PKCS7，HMAC-SHA256 覆盖 (前缀||index||plainLen||cipherLen||IV||密文)。</summary>
public sealed class UzChunkCipher : IDisposable
{
    private readonly Aes _aes;
    private readonly byte[] _macKey;
    private readonly byte[] _encKey;

    public UzChunkCipher(byte[] dek)
    {
        _encKey = UzCrypto.HmacSha256(dek, "UZIP/1/data/enc");
        _macKey = UzCrypto.HmacSha256(dek, "UZIP/1/data/mac");
        _aes = Aes.Create();
        _aes.KeySize = 256;
        _aes.Mode = CipherMode.CBC;
        _aes.Padding = PaddingMode.PKCS7;
        _aes.Key = _encKey;
    }

    public static byte[] ComputeRecordMac(byte[] macKey, long index, int plainLen, int cipherLen, byte[] iv, byte[] ct, int ctOffset, int ctCount)
    {
        using var h = new HMACSHA256(macKey);
        byte[] prefix = new byte[8];
        Encoding.ASCII.GetBytes(UzFormatRecordPrefix).CopyTo(prefix, 0);
        byte[] le = new byte[16];
        BinaryPrimitives.WriteInt64LittleEndian(le.AsSpan(0, 8), index);
        BinaryPrimitives.WriteInt32LittleEndian(le.AsSpan(8, 4), plainLen);
        BinaryPrimitives.WriteInt32LittleEndian(le.AsSpan(12, 4), cipherLen);
        h.TransformBlock(prefix, 0, prefix.Length, null, 0);
        h.TransformBlock(le, 0, le.Length, null, 0);
        h.TransformBlock(iv, 0, iv.Length, null, 0);
        h.TransformBlock(ct, ctOffset, ctCount, null, 0);
        h.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return h.Hash!;
    }

    private const string UzFormatRecordPrefix = "UZIPCHNK";

    /// <summary>加密一个分块，返回 IV 与 MAC；密文由 TransformFinalBlock 返回。</summary>
    public byte[] EncryptChunk(long index, byte[] plain, int count, out byte[] iv, out byte[] mac)
    {
        iv = RandomNumberGenerator.GetBytes(UzCrypto.IvSize);
        _aes.IV = iv;
        using var enc = _aes.CreateEncryptor();
        byte[] ct = enc.TransformFinalBlock(plain, 0, count);
        mac = ComputeRecordMac(_macKey, index, count, ct.Length, iv, ct, 0, ct.Length);
        return ct;
    }

    /// <summary>先验 MAC 再解密，返回明文。ct 缓冲区可能大于实际密文，必须传 cipherLen。</summary>
    public byte[] DecryptChunk(long index, int plainLen, byte[] iv, byte[] ct, int cipherLen, byte[] expectedMac)
    {
        byte[] mac = ComputeRecordMac(_macKey, index, plainLen, cipherLen, iv, ct, 0, cipherLen);
        if (!UzCrypto.FixedEquals(mac, expectedMac))
            throw new InvalidDataException($"第 {index} 个分块 HMAC 校验失败：载荷被修改或 DEK 不匹配");
        _aes.IV = iv;
        using var dec = _aes.CreateDecryptor();
        return dec.TransformFinalBlock(ct, 0, cipherLen);
    }

    public void Dispose() => _aes.Dispose();
}