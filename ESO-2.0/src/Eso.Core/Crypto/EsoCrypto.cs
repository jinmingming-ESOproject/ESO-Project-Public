using System.Security.Cryptography;
using System.Text;
using Eso.Core.Format;

namespace Eso.Core.Crypto;

public enum EsoKeyRole
{
    None = 0,
    Read = 1,
    Write = 2,
    Recovery = 3,
}

public sealed class EsoUnlockedKey
{
    public required byte[] Dek { get; init; }
    public required EsoKeyRole Role { get; init; }
}

/// <summary>
/// ESO 密钥体系：
///   KEK = PBKDF2-SHA256(用户密钥, salt, iterations, 32)
///   DEK = 每个容器随机生成的 32 字节数据密钥
///   只读密钥包裹 DEK 的副本 A；写入密钥包裹 DEK 的副本 B。
/// 只读密钥无法解开副本 B，因此无法获得写权限；两种密钥都通过常时间比较校验。
/// 分块内容用 AES-256-GCM 加密，附加数据为 (块序号, 明文长度)。
/// </summary>
public static class EsoCrypto
{
    public const int DekSize = 32;
    public const int TagSize = 16;
    public const int NonceSize = 12;
    public const int WrappedSize = DekSize + TagSize;
    private const string ReadLabel = "ESO/1/verify/read";
    private const string WriteLabel = "ESO/1/verify/write";
    private const string RecoveryLabel = "ESO/1/verify/recovery";

    /// <summary>密钥在进入 KDF 前统一做 NFC 归一化；判重必须使用同一把尺子。</summary>
    public static string NormalizeKey(string key)
        => (key ?? string.Empty).Normalize(NormalizationForm.FormC);

    public static bool KeysEquivalent(string a, string b)
        => string.Equals(NormalizeKey(a), NormalizeKey(b), StringComparison.Ordinal);


    public static byte[] DeriveKek(string key, byte[] salt, uint iterations)
    {
        if (string.IsNullOrEmpty(key)) throw new EsoKeyException("密钥不能为空。");
        // 不做 Trim：密钥按用户输入原样参与派生。统一 NFC，避免不同输入法产生不同的组合字符。
        var normalized = NormalizeKey(key);
        var bytes = Encoding.UTF8.GetBytes(normalized);
        return Rfc2898DeriveBytes.Pbkdf2(bytes, salt, (int)iterations, HashAlgorithmName.SHA256, 32);
    }

    public static byte[] ComputeVerifier(byte[] kek, string label)
    {
        using var hmac = new HMACSHA256(kek);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(label));
    }

    public static (byte[] Nonce, byte[] Wrapped) WrapDek(byte[] kek, byte[] dek)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var wrapped = new byte[WrappedSize];
        using var aes = new AesGcm(kek, TagSize);
        aes.Encrypt(nonce, dek, wrapped.AsSpan(0, DekSize), wrapped.AsSpan(DekSize, TagSize));
        return (nonce, wrapped);
    }

    public static byte[]? UnwrapDek(byte[] kek, byte[] nonce, byte[] wrapped)
    {
        try
        {
            var dek = new byte[DekSize];
            using var aes = new AesGcm(kek, TagSize);
            aes.Decrypt(nonce, wrapped.AsSpan(0, DekSize), wrapped.AsSpan(DekSize, TagSize), dek);
            return dek;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>尝试用用户密钥解锁 DEK，并判定其角色。</summary>
    public static EsoUnlockedKey Unlock(Format.EsoHeader header, string key)
    {
        var kek = DeriveKek(key, header.Salt, header.Iterations);
        var writeCheck = CryptographicOperations.FixedTimeEquals(
            ComputeVerifier(kek, WriteLabel), header.WriteVerifier);

        if (writeCheck)
        {
            var dek = UnwrapDek(kek, header.WriteNonce, header.WriteWrappedDek);
            if (dek is null) throw new EsoKeyException("写入密钥校验通过，但数据密钥解包失败（文件可能已损坏）。");
            return new EsoUnlockedKey { Dek = dek, Role = EsoKeyRole.Write };
        }

        var readCheck = CryptographicOperations.FixedTimeEquals(
            ComputeVerifier(kek, ReadLabel), header.ReadVerifier);

        if (readCheck)
        {
            var dek = UnwrapDek(kek, header.ReadNonce, header.ReadWrappedDek);
            if (dek is null) throw new EsoKeyException("只读密钥校验通过，但数据密钥解包失败（文件可能已损坏）。");
            return new EsoUnlockedKey { Dek = dek, Role = EsoKeyRole.Read };
        }

        if (header.HasRecovery)
        {
            var recoveryCheck = CryptographicOperations.FixedTimeEquals(
                ComputeVerifier(kek, RecoveryLabel), header.RecoveryVerifier);
            if (recoveryCheck)
            {
                var dek = UnwrapDek(kek, header.RecoveryNonce, header.RecoveryWrappedDek);
                if (dek is null) throw new EsoKeyException("恢复密钥校验通过，但数据密钥解包失败（文件可能已损坏）。");
                return new EsoUnlockedKey { Dek = dek, Role = EsoKeyRole.Recovery };
            }
        }

        throw new EsoKeyException("密钥不正确，或不属于此 ESO 文件。");
    }

    public static byte[] BuildChunkNonce(byte[] nonceBase, uint index)
    {
        var nonce = new byte[NonceSize];
        Buffer.BlockCopy(nonceBase, 0, nonce, 0, 8);
        BitConverter.TryWriteBytes(nonce.AsSpan(8), index);
        if (!BitConverter.IsLittleEndian)
        {
            var tmp = nonce[8..];
            tmp.Reverse();
        }
        return nonce;
    }

    public static byte[] EncryptChunk(byte[] dek, byte[] nonceBase, uint index, ReadOnlySpan<byte> plain)
    {
        var nonce = BuildChunkNonce(nonceBase, index);
        var output = new byte[plain.Length + TagSize];
        Span<byte> aad = stackalloc byte[8];
        BitConverter.TryWriteBytes(aad, (int)index);
        BitConverter.TryWriteBytes(aad[4..], plain.Length);
        using var aes = new AesGcm(dek, TagSize);
        aes.Encrypt(nonce, plain, output.AsSpan(0, plain.Length), output.AsSpan(plain.Length, TagSize), aad);
        return output;
    }

    /// <summary>解密一个分块；返回明文字节（长度由 plainLength 指定）。</summary>
    public static byte[] DecryptChunk(byte[] dek, byte[] nonceBase, uint index, ReadOnlySpan<byte> cipher, int plainLength)
    {
        if (plainLength < 0 || cipher.Length != plainLength + TagSize)
            throw new EsoFormatException("分块长度与头信息不一致。");
        var nonce = BuildChunkNonce(nonceBase, index);
        var plain = new byte[plainLength];
        Span<byte> aad = stackalloc byte[8];
        BitConverter.TryWriteBytes(aad, (int)index);
        BitConverter.TryWriteBytes(aad[4..], plainLength);
        using var aes = new AesGcm(dek, TagSize);
        aes.Decrypt(nonce, cipher[..plainLength], cipher.Slice(plainLength, TagSize), plain, aad);
        return plain;
    }

    public static byte[] DeriveSessionKey(byte[] secret, byte[] salt, string info, int length = 32)
        => HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, length, salt, Encoding.UTF8.GetBytes(info));
}
