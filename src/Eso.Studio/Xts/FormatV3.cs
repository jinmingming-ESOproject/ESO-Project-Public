using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Eso.Studio.Xts;

/// <summary>
/// ESO3 动态容器头。所有长度、块号、BAT 偏移和 BAT 表项都是 64 位。
/// </summary>
public sealed class Eso3Header
{
    public const string Magic = "ESO3";
    public const int Size = 256;
    public const uint VersionValue = 3;
    public const ulong FlagXtsBlockPayload = 0x0000000000000001UL;
    public const ulong FlagThinProvisioned = 0x0000000000000002UL;
    public const ulong DefaultBlockSize = 1UL * 1024 * 1024;

    private static readonly byte[] MagicBytes = Encoding.ASCII.GetBytes(Magic);

    public uint Version { get; init; } = VersionValue;
    public uint SectorSize { get; init; } = 4096;
    public ulong Flags { get; init; } = FlagXtsBlockPayload | FlagThinProvisioned;
    public ulong PlainLength { get; init; }
    public ulong BatOffset { get; init; } = Size;
    public ulong BatEntryCount { get; init; }
    public ulong BlockSize { get; init; } = DefaultBlockSize;
    public byte[] VolumeId { get; init; } = new byte[XtsKey.VolumeIdSize];
    public byte[] KeyCheck { get; init; } = new byte[XtsKey.KeyCheckSize];
    public byte[] Reserved { get; init; } = new byte[152];

    public ulong SectorCount => PlainLength / SectorSize;
    public ulong SectorsPerBlock => BlockSize / SectorSize;

    public ulong BatByteLength
    {
        get
        {
            checked
            {
                return BatEntryCount * 8UL;
            }
        }
    }

    /// <summary>第一个数据块偏移；保证按 BlockSize 对齐。</summary>
    public ulong DataStart
    {
        get
        {
            checked
            {
                return AlignUp(BatOffset + BatByteLength, BlockSize);
            }
        }
    }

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
        if (Reserved.Length != 152)
        {
            throw new InvalidOperationException("Reserved must be 152 bytes.");
        }
        if (PlainLength == 0 || PlainLength % SectorSize != 0)
        {
            throw new InvalidOperationException("PlainLength must be positive and sector-aligned.");
        }
        if (BlockSize == 0 || BlockSize % SectorSize != 0 || (BlockSize & (BlockSize - 1)) != 0)
        {
            throw new InvalidOperationException("BlockSize must be a power of two and a multiple of SectorSize.");
        }
        ulong expectedEntryCount = (PlainLength + BlockSize - 1) / BlockSize;
        if (BatEntryCount != expectedEntryCount)
        {
            throw new InvalidOperationException("BatEntryCount does not match PlainLength and BlockSize.");
        }
        if (BatOffset < Size)
        {
            throw new InvalidOperationException("BatOffset must be at least the header size.");
        }

        byte[] bytes = new byte[Size];
        MagicBytes.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), (uint)Size);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), SectorSize);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(16), PlainLength);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(24), BatOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(32), BatEntryCount);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(40), BlockSize);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(48), Flags);
        VolumeId.CopyTo(bytes, 56);
        KeyCheck.CopyTo(bytes, 72);
        Reserved.CopyTo(bytes, 104);
        return bytes;
    }

    public static Eso3Header Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < Size)
        {
            throw new InvalidDataException($"ESO3 header is truncated: {bytes.Length} < {Size} bytes.");
        }
        if (!bytes[..4].SequenceEqual(MagicBytes))
        {
            throw new InvalidDataException("Not an ESO3 container (bad magic).");
        }

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        uint sectorSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]);
        ulong plainLength = BinaryPrimitives.ReadUInt64LittleEndian(bytes[16..]);
        ulong batOffset = BinaryPrimitives.ReadUInt64LittleEndian(bytes[24..]);
        ulong batEntryCount = BinaryPrimitives.ReadUInt64LittleEndian(bytes[32..]);
        ulong blockSize = BinaryPrimitives.ReadUInt64LittleEndian(bytes[40..]);
        ulong flags = BinaryPrimitives.ReadUInt64LittleEndian(bytes[48..]);

        if (version != VersionValue)
        {
            throw new InvalidDataException($"Unsupported ESO3 version: {version}.");
        }
        if (headerSize != Size)
        {
            throw new InvalidDataException($"Unsupported ESO3 header size: {headerSize}.");
        }
        if (!IsValidSectorSize(sectorSize))
        {
            throw new InvalidDataException($"Invalid ESO3 sector size: {sectorSize}.");
        }
        if (plainLength == 0 || plainLength % sectorSize != 0)
        {
            throw new InvalidDataException("ESO3 plaintext length must be positive and sector-aligned.");
        }
        if (blockSize == 0 || blockSize % sectorSize != 0 || (blockSize & (blockSize - 1)) != 0)
        {
            throw new InvalidDataException("Invalid ESO3 block size.");
        }
        ulong expectedEntryCount = (plainLength + blockSize - 1) / blockSize;
        if (batEntryCount != expectedEntryCount)
        {
            throw new InvalidDataException("ESO3 BAT entry count does not match the logical length.");
        }
        if (batOffset < Size)
        {
            throw new InvalidDataException("ESO3 BAT overlaps the header.");
        }
        if ((flags & ~(FlagXtsBlockPayload | FlagThinProvisioned)) != 0)
        {
            throw new InvalidDataException($"Unsupported ESO3 flags: 0x{flags:X16}.");
        }
        if ((flags & FlagXtsBlockPayload) == 0)
        {
            throw new InvalidDataException("ESO3 container does not declare an XTS block payload.");
        }

        Eso3Header header = new()
        {
            Version = version,
            SectorSize = sectorSize,
            Flags = flags,
            PlainLength = plainLength,
            BatOffset = batOffset,
            BatEntryCount = batEntryCount,
            BlockSize = blockSize,
        };
        bytes.Slice(56, XtsKey.VolumeIdSize).CopyTo(header.VolumeId);
        bytes.Slice(72, XtsKey.KeyCheckSize).CopyTo(header.KeyCheck);
        bytes.Slice(104, 152).CopyTo(header.Reserved);
        return header;
    }
}
