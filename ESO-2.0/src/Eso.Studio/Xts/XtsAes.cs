using System.Buffers.Binary;
using System.Runtime.Intrinsics;
using System.Security.Cryptography;

namespace Eso.Studio.Xts;

/// <summary>
/// Pure managed XTS-AES implementation for the offline lab.
/// Supports XTS-AES-128 (32-byte key material) and XTS-AES-256 (64-byte key material).
/// The key is always K1 || K2, each half being a valid AES key (16 or 32 bytes).
/// </summary>
public sealed class XtsAes : IDisposable
{
    private readonly Aes _dataAes;
    private readonly Aes _tweakAes;
    private readonly ICryptoTransform _dataEncryptor;
    private readonly ICryptoTransform _dataDecryptor;
    private readonly ICryptoTransform _tweakEncryptor;
    private readonly byte[] _tweak = new byte[16];
    private byte[] _tweakSchedule = new byte[64 << 10];

    public XtsAes(ReadOnlySpan<byte> keyMaterial)
    {
        if (keyMaterial.Length != 32 && keyMaterial.Length != 64)
        {
            throw new ArgumentException(
                "XTS key material must be 32 bytes (XTS-AES-128) or 64 bytes (XTS-AES-256).",
                nameof(keyMaterial));
        }

        int half = keyMaterial.Length / 2;
        _dataAes = CreateAes(keyMaterial[..half].ToArray());
        _tweakAes = CreateAes(keyMaterial[half..].ToArray());
        _dataEncryptor = _dataAes.CreateEncryptor();
        _dataDecryptor = _dataAes.CreateDecryptor();
        _tweakEncryptor = _tweakAes.CreateEncryptor();
    }

    private static Aes CreateAes(byte[] key)
    {
        Aes aes = Aes.Create();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        aes.KeySize = key.Length * 8;
        aes.Key = key;
        return aes;
    }

    /// <summary>Encrypt one XTS data unit (a sector, or any length >= 16 bytes).</summary>
    public byte[] EncryptDataUnit(ReadOnlySpan<byte> data, ReadOnlySpan<byte> tweak)
    {
        ValidateDataUnit(data, tweak);
        if (data.Length == 0)
        {
            return Array.Empty<byte>();
        }

        byte[] t = EncryptTweakBlock(tweak);
        int fullBlocks = data.Length / 16;
        int remainder = data.Length % 16;
        byte[] output = new byte[data.Length];

        if (remainder == 0)
        {
            for (int i = 0; i < fullBlocks; i++)
            {
                ReadOnlySpan<byte> plainBlock = data.Slice(i * 16, 16);
                byte[] cipherBlock = XexEncrypt(plainBlock, t);
                cipherBlock.CopyTo(output, i * 16);
                if (i + 1 < fullBlocks)
                {
                    MultiplyByAlpha(t);
                }
            }
            return output;
        }

        // Process all full blocks except the last full one normally.
        for (int i = 0; i < fullBlocks - 1; i++)
        {
            ReadOnlySpan<byte> plainBlock = data.Slice(i * 16, 16);
            byte[] cipherBlock = XexEncrypt(plainBlock, t);
            cipherBlock.CopyTo(output, i * 16);
            MultiplyByAlpha(t);
        }

        // t is now T_(fullBlocks-1).
        byte[] cLastFull = XexEncrypt(data.Slice((fullBlocks - 1) * 16, 16), t);
        MultiplyByAlpha(t); // T_fullBlocks, used for the stolen-ciphertext block.

        byte[] merged = new byte[16];
        data.Slice(fullBlocks * 16, remainder).CopyTo(merged);
        cLastFull.AsSpan(remainder).CopyTo(merged.AsSpan(remainder));

        byte[] cMerged = XexEncrypt(merged, t);
        cMerged.CopyTo(output, (fullBlocks - 1) * 16);
        cLastFull.AsSpan(0, remainder).CopyTo(output.AsSpan(fullBlocks * 16, remainder));
        return output;
    }

    /// <summary>Decrypt one XTS data unit produced by <see cref="EncryptDataUnit"/>.</summary>
    public byte[] DecryptDataUnit(ReadOnlySpan<byte> data, ReadOnlySpan<byte> tweak)
    {
        ValidateDataUnit(data, tweak);
        if (data.Length == 0)
        {
            return Array.Empty<byte>();
        }

        byte[] t = EncryptTweakBlock(tweak);
        int fullBlocks = data.Length / 16;
        int remainder = data.Length % 16;
        byte[] output = new byte[data.Length];

        if (remainder == 0)
        {
            for (int i = 0; i < fullBlocks; i++)
            {
                ReadOnlySpan<byte> cipherBlock = data.Slice(i * 16, 16);
                byte[] plainBlock = XexDecrypt(cipherBlock, t);
                plainBlock.CopyTo(output, i * 16);
                if (i + 1 < fullBlocks)
                {
                    MultiplyByAlpha(t);
                }
            }
            return output;
        }

        for (int i = 0; i < fullBlocks - 1; i++)
        {
            ReadOnlySpan<byte> cipherBlock = data.Slice(i * 16, 16);
            byte[] plainBlock = XexDecrypt(cipherBlock, t);
            plainBlock.CopyTo(output, i * 16);
            MultiplyByAlpha(t);
        }

        // t is T_(fullBlocks-1); keep it for the final stolen block.
        byte[] tLastFull = (byte[])t.Clone();
        byte[] cLastFull = data.Slice((fullBlocks - 1) * 16, 16).ToArray();
        byte[] cPartial = data.Slice(fullBlocks * 16, remainder).ToArray();

        MultiplyByAlpha(t); // T_fullBlocks
        byte[] pp = XexDecrypt(cLastFull, t); // P_m || C_(m-1)[r..15]

        byte[] merged = new byte[16];
        cPartial.CopyTo(merged);
        pp.AsSpan(remainder).CopyTo(merged.AsSpan(remainder));

        byte[] pLastFull = XexDecrypt(merged, tLastFull);
        pLastFull.CopyTo(output, (fullBlocks - 1) * 16);
        pp.AsSpan(0, remainder).CopyTo(output.AsSpan(fullBlocks * 16, remainder));
        return output;
    }

    /// <summary>Encrypt a fixed-size sector using the 64-bit little-endian sector index as tweak.</summary>
    public byte[] EncryptSector(ReadOnlySpan<byte> sector, ulong sectorIndex)
    {
        return EncryptDataUnit(sector, TweakFromSector(sectorIndex));
    }

    /// <summary>Decrypt a fixed-size sector using the 64-bit little-endian sector index as tweak.</summary>
    public byte[] DecryptSector(ReadOnlySpan<byte> sector, ulong sectorIndex)
    {
        return DecryptDataUnit(sector, TweakFromSector(sectorIndex));
    }

    /// <summary>
    /// 批量解密连续的完整扇区，全部在原缓冲区就地完成。相比逐个扇区调用
    /// <see cref="DecryptSector"/>，这里把整个范围先做 XTS tweak XOR，再用
    /// 一次 ECB TransformBlock 解密，最后再 XOR 一次；每次调用只产生常数级
    /// 分配，适合 1 MiB 块级导出。
    /// </summary>
    public void DecryptSectorsInPlace(
        byte[] buffer, int offset, int count, ulong firstSectorIndex, uint sectorSize)
    {
        ValidateSectorRange(buffer, offset, count, firstSectorIndex, sectorSize);
        int sectors = count / (int)sectorSize;
        BuildTweakSchedule(firstSectorIndex, sectors);

        for (int sector = 0; sector < sectors; sector++)
        {
            XorSectorWithTweak(buffer, offset + sector * (int)sectorSize, (int)sectorSize,
                _tweakSchedule.AsSpan(sector * 16, 16));
        }

        _dataDecryptor.TransformBlock(buffer, offset, count, buffer, offset);

        for (int sector = 0; sector < sectors; sector++)
        {
            XorSectorWithTweak(buffer, offset + sector * (int)sectorSize, (int)sectorSize,
                _tweakSchedule.AsSpan(sector * 16, 16));
        }
    }

    /// <summary>批量加密连续的完整扇区，语义与 <see cref="DecryptSectorsInPlace"/> 对称。</summary>
    public void EncryptSectorsInPlace(
        byte[] buffer, int offset, int count, ulong firstSectorIndex, uint sectorSize)
    {
        ValidateSectorRange(buffer, offset, count, firstSectorIndex, sectorSize);
        int sectors = count / (int)sectorSize;
        BuildTweakSchedule(firstSectorIndex, sectors);

        for (int sector = 0; sector < sectors; sector++)
        {
            XorSectorWithTweak(buffer, offset + sector * (int)sectorSize, (int)sectorSize,
                _tweakSchedule.AsSpan(sector * 16, 16));
        }

        _dataEncryptor.TransformBlock(buffer, offset, count, buffer, offset);

        for (int sector = 0; sector < sectors; sector++)
        {
            XorSectorWithTweak(buffer, offset + sector * (int)sectorSize, (int)sectorSize,
                _tweakSchedule.AsSpan(sector * 16, 16));
        }
    }

    private static void ValidateSectorRange(
        byte[] buffer, int offset, int count, ulong firstSectorIndex, uint sectorSize)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (sectorSize == 0 || sectorSize % 16 != 0)
            throw new ArgumentException("XTS sector size must be a non-zero multiple of 16.", nameof(sectorSize));
        if (count <= 0 || count % (int)sectorSize != 0)
            throw new ArgumentException("XTS range must contain whole sectors.", nameof(count));
        if (offset < 0 || offset > buffer.Length - count)
            throw new ArgumentOutOfRangeException(nameof(offset));
        int sectors = count / (int)sectorSize;
        if (firstSectorIndex > ulong.MaxValue - (ulong)sectors)
            throw new ArgumentOutOfRangeException(nameof(firstSectorIndex), "XTS sector index overflows.");
    }

    /// <summary>
    /// 一次性为连续扇区生成起始 tweak 表：把 sector index 的 128 位 IV 排成一个
    /// ECB 输入缓冲，只调用一次 tweak AES，而不是每 4 KiB 调一次。
    /// </summary>
    private void BuildTweakSchedule(ulong firstSectorIndex, int sectors)
    {
        int bytes = checked(sectors * 16);
        if (_tweakSchedule.Length < bytes)
            _tweakSchedule = new byte[bytes];

        for (int sector = 0; sector < sectors; sector++)
        {
            Span<byte> iv = _tweakSchedule.AsSpan(sector * 16, 16);
            BinaryPrimitives.WriteUInt64LittleEndian(iv, checked(firstSectorIndex + (ulong)sector));
            iv.Slice(8, 8).Clear();
        }

        _tweakEncryptor.TransformBlock(_tweakSchedule, 0, bytes, _tweakSchedule, 0);
    }

    /// <summary>把一个扇区的每个 16 字节块与 tweak 链 XOR；tweak 链按 alpha 递进。</summary>
    private void XorSectorWithTweak(
        byte[] buffer, int sectorOffset, int sectorSize, ReadOnlySpan<byte> startTweak)
    {
        startTweak[..16].CopyTo(_tweak.AsSpan());
        int blocks = sectorSize / 16;
        Vector128<byte> tweakVector = Vector128.LoadUnsafe(ref _tweak[0]);
        for (int block = 0; block < blocks; block++)
        {
            int offset = sectorOffset + block * 16;
            Vector128<byte> data = Vector128.LoadUnsafe(ref buffer[offset]);
            (data ^ tweakVector).StoreUnsafe(ref buffer[offset]);
            if (block + 1 < blocks)
                MultiplyByAlpha(_tweak);
            tweakVector = Vector128.LoadUnsafe(ref _tweak[0]);
        }
    }

    /// <summary>
    /// Build the 128-bit XTS tweak for a sector. Bytes 0..7 are the little-endian
    /// sector index; bytes 8..15 are zero. This is the storage-data-unit convention
    /// used by the P1619 vectors (the IV is the full 128-bit tweak).
    /// </summary>
    public static byte[] TweakFromSector(ulong sectorIndex)
    {
        byte[] tweak = new byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(tweak, sectorIndex);
        return tweak;
    }

    private static void ValidateDataUnit(ReadOnlySpan<byte> data, ReadOnlySpan<byte> tweak)
    {
        if (tweak.Length != 16)
        {
            throw new ArgumentException("XTS tweak must be exactly 16 bytes.", nameof(tweak));
        }
        if (data.Length > 0 && data.Length < 16)
        {
            throw new ArgumentException("An XTS data unit must contain at least one 16-byte block.", nameof(data));
        }
    }

    private byte[] EncryptTweakBlock(ReadOnlySpan<byte> tweak)
    {
        byte[] input = tweak.ToArray();
        byte[] output = new byte[16];
        _tweakEncryptor.TransformBlock(input, 0, 16, output, 0);
        return output;
    }

    private byte[] XexEncrypt(ReadOnlySpan<byte> block, byte[] tweak)
    {
        byte[] input = Xor(block, tweak);
        byte[] encrypted = new byte[16];
        _dataEncryptor.TransformBlock(input, 0, 16, encrypted, 0);
        return Xor(encrypted, tweak);
    }

    private byte[] XexDecrypt(ReadOnlySpan<byte> block, byte[] tweak)
    {
        byte[] input = Xor(block, tweak);
        byte[] decrypted = new byte[16];
        _dataDecryptor.TransformBlock(input, 0, 16, decrypted, 0);
        return Xor(decrypted, tweak);
    }

    private static byte[] Xor(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.Length != right.Length)
        {
            throw new ArgumentException("XOR operands must have the same length.");
        }
        byte[] result = new byte[left.Length];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = (byte)(left[i] ^ right[i]);
        }
        return result;
    }

    /// <summary>
    /// Multiply the 128-bit little-endian tweak by the primitive element alpha
    /// in GF(2^128), reducing with x^128 + x^7 + x^2 + x + 1 (0x87).
    /// </summary>
    private static void MultiplyByAlpha(byte[] tweak)
    {
        ulong low = BinaryPrimitives.ReadUInt64LittleEndian(tweak.AsSpan(0, 8));
        ulong high = BinaryPrimitives.ReadUInt64LittleEndian(tweak.AsSpan(8, 8));
        bool carry = (high & 0x8000000000000000UL) != 0;
        high = (high << 1) | (low >> 63);
        low <<= 1;
        if (carry)
            low ^= 0x87;
        BinaryPrimitives.WriteUInt64LittleEndian(tweak.AsSpan(0, 8), low);
        BinaryPrimitives.WriteUInt64LittleEndian(tweak.AsSpan(8, 8), high);
    }

    public void Dispose()
    {
        _dataEncryptor.Dispose();
        _dataDecryptor.Dispose();
        _tweakEncryptor.Dispose();
        _dataAes.Dispose();
        _tweakAes.Dispose();
    }
}
