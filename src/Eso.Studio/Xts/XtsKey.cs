using System.Security.Cryptography;
using System.Text;

namespace Eso.Studio.Xts;

/// <summary>
/// Key schedule for ESO format v2. The 32-byte DEK stays the user-facing key;
/// the 64-byte XTS key is derived with HKDF-SHA256 and a per-volume random salt
/// (the 16-byte VolumeId stored in the header). This keeps the existing DEK
/// contract while giving XTS its required K1 || K2 key material.
/// </summary>
public static class XtsKey
{
    public const int DekSize = 32;
    public const int XtsKeySize = 64;
    public const int VolumeIdSize = 16;
    public const int KeyCheckSize = 32;

    private static readonly byte[] KdfInfo = Encoding.UTF8.GetBytes("ESO/XTS/v2");
    private static readonly byte[] KeyCheckLabel = Encoding.UTF8.GetBytes("ESO2 key check");
    private static readonly byte[] V3KdfInfo = Encoding.UTF8.GetBytes("ESO/XTS/v3");
    private static readonly byte[] V3KeyCheckLabel = Encoding.UTF8.GetBytes("ESO3 key check");

    public static byte[] DeriveXtsKey(ReadOnlySpan<byte> dek, ReadOnlySpan<byte> volumeId)
    {
        if (dek.Length != DekSize)
        {
            throw new ArgumentException("ESO DEK must be 32 bytes.", nameof(dek));
        }
        if (volumeId.Length != VolumeIdSize)
        {
            throw new ArgumentException("VolumeId must be 16 bytes.", nameof(volumeId));
        }

        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            dek.ToArray(),
            XtsKeySize,
            salt: volumeId.ToArray(),
            info: KdfInfo);
    }

    public static byte[] ComputeKeyCheck(ReadOnlySpan<byte> dek, ReadOnlySpan<byte> volumeId)
    {
        if (dek.Length != DekSize)
        {
            throw new ArgumentException("ESO DEK must be 32 bytes.", nameof(dek));
        }
        if (volumeId.Length != VolumeIdSize)
        {
            throw new ArgumentException("VolumeId must be 16 bytes.", nameof(volumeId));
        }

        byte[] message = new byte[KeyCheckLabel.Length + VolumeIdSize];
        KeyCheckLabel.CopyTo(message, 0);
        volumeId.CopyTo(message.AsSpan(KeyCheckLabel.Length));

        using var hmac = new HMACSHA256(dek.ToArray());
        return hmac.ComputeHash(message);
    }

    /// <summary>ESO3 使用独立的 KDF info 和 key-check 标签，避免与 v2 派生冲突。</summary>
    public static byte[] DeriveXtsKeyV3(ReadOnlySpan<byte> dek, ReadOnlySpan<byte> volumeId)
    {
        if (dek.Length != DekSize)
        {
            throw new ArgumentException("ESO DEK must be 32 bytes.", nameof(dek));
        }
        if (volumeId.Length != VolumeIdSize)
        {
            throw new ArgumentException("VolumeId must be 16 bytes.", nameof(volumeId));
        }

        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            dek.ToArray(),
            XtsKeySize,
            salt: volumeId.ToArray(),
            info: V3KdfInfo);
    }

    public static byte[] ComputeKeyCheckV3(ReadOnlySpan<byte> dek, ReadOnlySpan<byte> volumeId)
    {
        if (dek.Length != DekSize)
        {
            throw new ArgumentException("ESO DEK must be 32 bytes.", nameof(dek));
        }
        if (volumeId.Length != VolumeIdSize)
        {
            throw new ArgumentException("VolumeId must be 16 bytes.", nameof(volumeId));
        }

        byte[] message = new byte[V3KeyCheckLabel.Length + VolumeIdSize];
        V3KeyCheckLabel.CopyTo(message, 0);
        volumeId.CopyTo(message.AsSpan(V3KeyCheckLabel.Length));

        using var hmac = new HMACSHA256(dek.ToArray());
        return hmac.ComputeHash(message);
    }
}
