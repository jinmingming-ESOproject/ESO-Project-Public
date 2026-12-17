using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Eso.Studio.Xts;

/// <summary>
/// ESO2 是独立的 32 位 LBA 设计。头部仍为 128 字节，固定 flag bit0 表示
/// XTS 数据；新增 flag bit1 表示动态块表（thin provisioned）。动态块的
/// BAT 表项是 4 字节物理块号，块号 0 表示未分配。ESO2 的逻辑容量可达
/// 2 TiB（4K 扇区时 536,870,912 个 LBA，仍完全落在 32 位 LBA 范围）。
/// </summary>
public sealed class EsoV2Header
{
    public const string Magic = "ESO2";
    public const int Size = 128;
    public const ushort VersionValue = 2;
    public const uint FlagXtsBlockPayload = 0x00000001;
    public const uint FlagThinProvisioned = 0x00000002;
    public const uint AddressBits = 32;
    public const uint BatEntryBytes = 4;

    private static readonly byte[] MagicBytes = Encoding.ASCII.GetBytes(Magic);

    public ushort Version { get; init; } = VersionValue;
    public uint SectorSize { get; init; } = 4096;
    public uint Flags { get; init; } = FlagXtsBlockPayload;
    public long PlainLength { get; init; }
    public long PayloadOffset { get; init; } = Size;
    public byte[] VolumeId { get; init; } = new byte[XtsKey.VolumeIdSize];
    public byte[] KeyCheck { get; init; } = new byte[XtsKey.KeyCheckSize];
    public byte[] Reserved { get; init; } = new byte[48];

    /// <summary>动态 ESO2 的 BAT 表项数；固定 ESO2 为 0。</summary>
    public uint BatEntryCount { get; init; }

    /// <summary>动态 ESO2 的块大小（字节）；固定 ESO2 为 0。</summary>
    public uint BlockSize { get; init; }

    /// <summary>动态 ESO2 的第一个数据块文件偏移；固定 ESO2 为 0。</summary>
    public ulong DataStart { get; init; }

    public uint LbaBits { get; init; } = AddressBits;

    public bool IsThinProvisioned => (Flags & FlagThinProvisioned) != 0;
    public ulong SectorCount => (ulong)((PlainLength + SectorSize - 1) / SectorSize);
    public ulong SectorsPerBlock => BlockSize == 0 ? 0 : BlockSize / SectorSize;

    public static bool IsValidSectorSize(uint sectorSize)
    {
        return sectorSize >= 512
            && sectorSize <= 65536
            && (sectorSize & (sectorSize - 1)) == 0;
    }

    public static ulong AlignUp(ulong value, ulong alignment)
    {
        if (alignment == 0 || (alignment & (alignment - 1)) != 0)
        {
            throw new ArgumentException("Alignment must be a non-zero power of two.", nameof(alignment));
        }
        return checked((value + alignment - 1) & ~(alignment - 1));
    }

    public byte[] ToBytes()
    {
        if (VolumeId.Length != XtsKey.VolumeIdSize)
        {
            throw new InvalidOperationException("VolumeId must be 16 bytes.");
        }
        if (KeyCheck.Length != XtsKey.KeyCheckSize)
        {
            throw new InvalidOperationException("KeyCheck must be 32 bytes.");
        }
        if (Reserved.Length != 48)
        {
            throw new InvalidOperationException("Reserved must be 48 bytes.");
        }
        if (PayloadOffset < Size)
        {
            throw new InvalidOperationException("PayloadOffset/BatOffset must be at least the header size.");
        }
        if (PlainLength <= 0 || PlainLength % SectorSize != 0)
        {
            throw new InvalidOperationException("PlainLength must be positive and sector-aligned.");
        }
        if (SectorCount > uint.MaxValue)
        {
            throw new InvalidOperationException("ESO2 is a 32-bit LBA format; SectorCount exceeds 2^32-1.");
        }

        if (IsThinProvisioned)
        {
            if (BlockSize == 0 || BlockSize % SectorSize != 0 || (BlockSize & (BlockSize - 1)) != 0)
            {
                throw new InvalidOperationException("ESO2 block size must be a power of two and sector-aligned.");
            }
            ulong expectedEntryCount = checked(((ulong)PlainLength + BlockSize - 1) / BlockSize);
            if (expectedEntryCount > uint.MaxValue)
            {
                throw new InvalidOperationException("ESO2 BAT entry count exceeds 32 bits.");
            }
            if (BatEntryCount != (uint)expectedEntryCount)
            {
                throw new InvalidOperationException("ESO2 BatEntryCount does not match PlainLength and BlockSize.");
            }
            ulong expectedDataStart = AlignUp((ulong)PayloadOffset + (ulong)BatEntryCount * BatEntryBytes, (ulong)BlockSize);
            if (DataStart != expectedDataStart)
            {
                throw new InvalidOperationException("ESO2 DataStart does not match the BAT layout.");
            }
        }
        else if (BatEntryCount != 0 || BlockSize != 0 || DataStart != 0)
        {
            throw new InvalidOperationException("Fixed ESO2 must not carry a BAT layout.");
        }

        byte[] bytes = new byte[Size];
        MagicBytes.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), (ushort)Size);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), SectorSize);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), Flags);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16), PlainLength);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(24), PayloadOffset);
        VolumeId.CopyTo(bytes, 32);
        KeyCheck.CopyTo(bytes, 48);
        Reserved.CopyTo(bytes, 80);

        if (IsThinProvisioned)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(80), BatEntryCount);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(84), BlockSize);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(88), DataStart);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(96), LbaBits);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(100), BatEntryBytes);
        }
        return bytes;
    }

    public static EsoV2Header Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < Size)
        {
            throw new InvalidDataException($"ESO2 header is truncated: {bytes.Length} < {Size} bytes.");
        }
        if (!bytes[..4].SequenceEqual(MagicBytes))
        {
            throw new InvalidDataException("Not an ESO2 container (bad magic).");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]);
        ushort headerSize = BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]);
        uint sectorSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]);
        long plainLength = BinaryPrimitives.ReadInt64LittleEndian(bytes[16..]);
        long payloadOffset = BinaryPrimitives.ReadInt64LittleEndian(bytes[24..]);

        if (version != VersionValue)
        {
            throw new InvalidDataException($"Unsupported ESO2 version: {version}.");
        }
        if (headerSize != Size)
        {
            throw new InvalidDataException($"Unsupported ESO2 header size: {headerSize}.");
        }
        if (!IsValidSectorSize(sectorSize))
        {
            throw new InvalidDataException($"Invalid ESO2 sector size: {sectorSize}.");
        }
        if ((flags & ~(FlagXtsBlockPayload | FlagThinProvisioned)) != 0)
        {
            throw new InvalidDataException($"Unsupported ESO2 flags: 0x{flags:X8}.");
        }
        if ((flags & FlagXtsBlockPayload) == 0)
        {
            throw new InvalidDataException("ESO2 container does not declare an XTS block payload.");
        }
        if (plainLength < 0)
        {
            throw new InvalidDataException("ESO2 plaintext length is negative.");
        }
        if (payloadOffset < Size)
        {
            throw new InvalidDataException("ESO2 payload/BAT offset overlaps the header.");
        }

        EsoV2Header header = new()
        {
            Version = version,
            SectorSize = sectorSize,
            Flags = flags,
            PlainLength = plainLength,
            PayloadOffset = payloadOffset,
        };
        bytes.Slice(32, XtsKey.VolumeIdSize).CopyTo(header.VolumeId);
        bytes.Slice(48, XtsKey.KeyCheckSize).CopyTo(header.KeyCheck);
        bytes.Slice(80, 48).CopyTo(header.Reserved);

        if (header.IsThinProvisioned)
        {
            uint batEntryCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes[80..]);
            uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[84..]);
            ulong dataStart = BinaryPrimitives.ReadUInt64LittleEndian(bytes[88..]);
            uint lbaBits = BinaryPrimitives.ReadUInt32LittleEndian(bytes[96..]);
            uint batEntryBytes = BinaryPrimitives.ReadUInt32LittleEndian(bytes[100..]);

            if (plainLength <= 0 || plainLength % sectorSize != 0)
            {
                throw new InvalidDataException("ESO2 plaintext length must be positive and sector-aligned.");
            }
            if (header.SectorCount > uint.MaxValue)
            {
                throw new InvalidDataException("ESO2 SectorCount exceeds its 32-bit LBA limit.");
            }
            if (blockSize == 0 || blockSize % sectorSize != 0 || (blockSize & (blockSize - 1)) != 0)
            {
                throw new InvalidDataException("Invalid ESO2 block size.");
            }
            ulong expectedEntryCount = checked(((ulong)plainLength + blockSize - 1) / blockSize);
            if (expectedEntryCount > uint.MaxValue || batEntryCount != (uint)expectedEntryCount)
            {
                throw new InvalidDataException("ESO2 BAT entry count does not match the logical length.");
            }
            if (lbaBits != AddressBits || batEntryBytes != BatEntryBytes)
            {
                throw new InvalidDataException("ESO2 dynamic layout must use 32-bit LBA and 4-byte BAT entries.");
            }
            ulong expectedDataStart = AlignUp((ulong)payloadOffset + (ulong)batEntryCount * BatEntryBytes, blockSize);
            if (dataStart != expectedDataStart)
            {
                throw new InvalidDataException("ESO2 DataStart does not match the BAT layout.");
            }

            header = new()
            {
                Version = version,
                SectorSize = sectorSize,
                Flags = flags,
                PlainLength = plainLength,
                PayloadOffset = payloadOffset,
                BatEntryCount = batEntryCount,
                BlockSize = blockSize,
                DataStart = dataStart,
                LbaBits = lbaBits,
                VolumeId = header.VolumeId,
                KeyCheck = header.KeyCheck,
                Reserved = header.Reserved,
            };
        }
        return header;
    }
}
