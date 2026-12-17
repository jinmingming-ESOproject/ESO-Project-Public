using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace Eso.Studio.Xts;

/// <summary>
/// ESO2 的 32 位 LBA、4K 扇区、动态块表实现。头 128 字节 + 4 字节 BAT 表项；
/// BAT 表项是物理块号（1 起始，0 表示未分配），文件只随写入块增长，不再
/// 预写满 2 TiB。逻辑容量保持 2 TiB 时，LBA 数为 536,870,912，仍在 32 位内。
/// </summary>
public sealed class XtsBlockDevice : IDisposable
{
    private const ulong MaxBatCacheBytes = 64UL * 1024 * 1024;
    private readonly object _gate = new();
    private readonly FileStream _stream;
    private readonly XtsAes _xts;
    private readonly byte[] _sectorBuffer;
    private readonly byte[]? _batCache;
    private readonly bool _readOnly;
    private bool _disposed;

    public EsoV2Header Header { get; }

    private XtsBlockDevice(
        FileStream stream, EsoV2Header header, XtsAes xts, uint sectorSize,
        bool readOnly = false, byte[]? batCache = null)
    {
        _stream = stream;
        Header = header;
        _xts = xts;
        _sectorBuffer = new byte[(int)sectorSize];
        _readOnly = readOnly;
        _batCache = batCache;
    }

    public static XtsBlockDevice Create(
        string path,
        long plainLength,
        ReadOnlySpan<byte> dek,
        uint sectorSize = 4096,
        uint blockSize = 1024 * 1024)
    {
        if (File.Exists(path))
        {
            throw new IOException($"Refusing to overwrite existing block device: {path}");
        }
        if (!EsoV2Header.IsValidSectorSize(sectorSize))
        {
            throw new ArgumentException($"Invalid sector size: {sectorSize}.", nameof(sectorSize));
        }
        if (plainLength <= 0 || plainLength % sectorSize != 0)
        {
            throw new ArgumentException(
                "Block device length must be positive and a multiple of the sector size.",
                nameof(plainLength));
        }
        if (blockSize == 0 || blockSize % sectorSize != 0 || (blockSize & (blockSize - 1)) != 0)
        {
            throw new ArgumentException(
                "Block size must be a power of two and a multiple of the sector size.",
                nameof(blockSize));
        }

        ulong batEntryCountValue = checked(((ulong)plainLength + blockSize - 1) / blockSize);
        if (batEntryCountValue > uint.MaxValue)
        {
            throw new ArgumentException("ESO2 BAT entry count exceeds its 32-bit limit.", nameof(plainLength));
        }
        EsoV2Header provisional = new()
        {
            SectorSize = sectorSize,
            Flags = EsoV2Header.FlagXtsBlockPayload | EsoV2Header.FlagThinProvisioned,
            PlainLength = plainLength,
            PayloadOffset = EsoV2Header.Size,
            BatEntryCount = (uint)batEntryCountValue,
            BlockSize = blockSize,
            LbaBits = EsoV2Header.AddressBits,
            DataStart = 0,
        };
        ulong dataStart = EsoV2Header.AlignUp(
            (ulong)provisional.PayloadOffset + batEntryCountValue * EsoV2Header.BatEntryBytes,
            blockSize);
        if (dataStart > long.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(plainLength), "ESO2 data start exceeds FileStream limits.");
        }

        byte[] volumeId = RandomNumberGenerator.GetBytes(XtsKey.VolumeIdSize);
        byte[] keyCheck = XtsKey.ComputeKeyCheck(dek, volumeId);
        byte[] xtsKey = XtsKey.DeriveXtsKey(dek, volumeId);
        EsoV2Header header = new()
        {
            SectorSize = sectorSize,
            Flags = EsoV2Header.FlagXtsBlockPayload | EsoV2Header.FlagThinProvisioned,
            PlainLength = plainLength,
            PayloadOffset = EsoV2Header.Size,
            BatEntryCount = (uint)batEntryCountValue,
            BlockSize = blockSize,
            LbaBits = EsoV2Header.AddressBits,
            DataStart = dataStart,
            VolumeId = volumeId,
            KeyCheck = keyCheck,
        };

        FileStream? stream = null;
        XtsAes? xts = null;
        try
        {
            stream = new FileStream(
                path,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 64 * 1024,
                FileOptions.RandomAccess);
            xts = new XtsAes(xtsKey);

            // 只分配头 + BAT + 对齐间隙；不逐扇区预写 2 TiB 密文。
            stream.SetLength((long)dataStart);
            stream.Position = 0;
            stream.Write(header.ToBytes());
            stream.Flush(flushToDisk: true);
            return new XtsBlockDevice(stream, header, xts, sectorSize);
        }
        catch
        {
            xts?.Dispose();
            stream?.Dispose();
            throw;
        }
    }

    public static XtsBlockDevice Open(string path, ReadOnlySpan<byte> dek)
    {
        FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 64 * 1024,
            FileOptions.RandomAccess);
        try
        {
            byte[] headerBytes = new byte[EsoV2Header.Size];
            stream.ReadExactly(headerBytes);
            EsoV2Header header = EsoV2Header.Parse(headerBytes);
            if (!header.IsThinProvisioned)
            {
                throw new InvalidDataException(
                    "This is a fixed ESO2 container; the dynamic 32-bit ESO2 reader requires flag bit1.");
            }
            byte[] expectedKeyCheck = XtsKey.ComputeKeyCheck(dek, header.VolumeId);
            if (!CryptographicOperations.FixedTimeEquals(expectedKeyCheck, header.KeyCheck))
            {
                throw new InvalidDataException("The supplied DEK does not match this ESO2 block device.");
            }

            if ((ulong)header.PayloadOffset > (ulong)stream.Length ||
                (ulong)header.BatEntryCount * EsoV2Header.BatEntryBytes >
                    (ulong)stream.Length - (ulong)header.PayloadOffset ||
                header.DataStart > (ulong)stream.Length)
            {
                throw new InvalidDataException(
                    "ESO2 container is too short for its header/BAT layout.");
            }

            byte[] xtsKey = XtsKey.DeriveXtsKey(dek, header.VolumeId);
            XtsAes xts = new(xtsKey);
            return new XtsBlockDevice(stream, header, xts, header.SectorSize);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>无驱动应急只读打开：不申请写句柄，不触碰 BAT/数据块。</summary>
    public static XtsBlockDevice OpenReadOnly(string path, ReadOnlySpan<byte> dek)
    {
        FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024,
            FileOptions.RandomAccess);
        try
        {
            byte[] headerBytes = new byte[EsoV2Header.Size];
            stream.ReadExactly(headerBytes);
            EsoV2Header header = EsoV2Header.Parse(headerBytes);
            if (!header.IsThinProvisioned)
                throw new InvalidDataException("固定布局 ESO2 暂不支持无驱动预览，请使用 XtsBlockDevice.Open。");
            byte[] expectedKeyCheck = XtsKey.ComputeKeyCheck(dek, header.VolumeId);
            if (!CryptographicOperations.FixedTimeEquals(expectedKeyCheck, header.KeyCheck))
                throw new InvalidDataException("DEK 与该 ESO2 容器的 key check 不匹配。");
            if ((ulong)header.PayloadOffset > (ulong)stream.Length ||
                (ulong)header.BatEntryCount * EsoV2Header.BatEntryBytes >
                    (ulong)stream.Length - (ulong)header.PayloadOffset ||
                header.DataStart > (ulong)stream.Length)
                throw new InvalidDataException("ESO2 容器长度不足以容纳头部/BAT。");
            byte[] xtsKey = XtsKey.DeriveXtsKey(dek, header.VolumeId);
            XtsAes? xts = new(xtsKey);
            try
            {
                ulong batBytes = checked((ulong)header.BatEntryCount * EsoV2Header.BatEntryBytes);
                byte[]? batCache = null;
                if (batBytes <= MaxBatCacheBytes)
                {
                    batCache = new byte[(int)batBytes];
                    stream.Seek((long)header.PayloadOffset, SeekOrigin.Begin);
                    stream.ReadExactly(batCache);
                }
                return new XtsBlockDevice(
                    stream, header, xts, header.SectorSize, readOnly: true, batCache: batCache);
            }
            catch
            {
                xts.Dispose();
                throw;
            }
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>只查询 BAT，不读取数据，用于导出时跳过未分配块。</summary>
    public bool IsBlockAllocated(ulong blockIndex)
    {
        ThrowIfDisposed();
        if (blockIndex >= Header.BatEntryCount)
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        lock (_gate)
        {
            return ReadBatEntry((uint)blockIndex) != 0;
        }
    }

    /// <summary>
    /// 用户态整块读取：未分配块返回 0 并把目标缓冲区清零；已分配块一次性
    /// 读入 1 MiB 密文，批量 XTS 解密，避免原先每 4 KiB 一次 seek/read。
    /// 返回该块实际有效的明文字节数（最后一块可能小于 BlockSize）。
    /// </summary>
    public int ReadBlock(ulong blockIndex, byte[] destination)
    {
        ThrowIfDisposed();
        if (blockIndex >= Header.BatEntryCount)
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        if (destination.Length < (int)Header.BlockSize)
            throw new ArgumentException($"目标缓冲区至少需要 {Header.BlockSize} 字节。", nameof(destination));

        int blockSize = (int)Header.BlockSize;
        lock (_gate)
        {
            uint entry = ReadBatEntry((uint)blockIndex);
            if (entry == 0)
            {
                Array.Clear(destination, 0, blockSize);
                return 0;
            }

            ulong firstSector = checked(blockIndex * Header.SectorsPerBlock);
            if (firstSector >= Header.SectorCount)
                throw new ArgumentOutOfRangeException(nameof(blockIndex));
            ulong remainingSectors = Header.SectorCount - firstSector;
            int sectorCount = (int)Math.Min(Header.SectorsPerBlock, remainingSectors);
            int byteCount = checked(sectorCount * (int)Header.SectorSize);

            ulong fileOffset = checked(
                Header.DataStart + ((ulong)entry - 1UL) * Header.BlockSize);
            _stream.Seek(checked((long)fileOffset), SeekOrigin.Begin);
            _stream.ReadExactly(destination.AsSpan(0, byteCount));
            _xts.DecryptSectorsInPlace(
                destination, 0, byteCount, firstSector, Header.SectorSize);
            if (byteCount < blockSize)
                Array.Clear(destination, byteCount, blockSize - byteCount);
            return byteCount;
        }
    }

    /// <summary>顺序扫描 BAT 统计已分配块数，用于导出前的物理空间预估。</summary>
    public ulong CountAllocatedBlocks(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        lock (_gate)
        {
            ulong entryCount = Header.BatEntryCount;
            ulong count = 0;
            if (_batCache is not null)
            {
                for (ulong i = 0; i < entryCount; i++)
                {
                    if ((i & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                    if (BinaryPrimitives.ReadUInt32LittleEndian(_batCache.AsSpan((int)i * 4, 4)) != 0)
                        count++;
                }
                return count;
            }

            const int chunkBytes = 1 << 20;
            int entriesPerChunk = chunkBytes / (int)EsoV2Header.BatEntryBytes;
            byte[] chunk = new byte[chunkBytes];
            _stream.Seek((long)Header.PayloadOffset, SeekOrigin.Begin);
            ulong remaining = entryCount;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int entries = (int)Math.Min((ulong)entriesPerChunk, remaining);
                int bytes = entries * (int)EsoV2Header.BatEntryBytes;
                _stream.ReadExactly(chunk.AsSpan(0, bytes));
                for (int i = 0; i < entries; i++)
                {
                    if ((i & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                    if (BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(i * 4, 4)) != 0)
                        count++;
                }
                remaining -= (ulong)entries;
            }
            return count;
        }
    }

    public byte[] ReadSector(ulong sectorIndex)
    {
        ThrowIfDisposed();
        if (sectorIndex >= Header.SectorCount)
        {
            throw new ArgumentOutOfRangeException(nameof(sectorIndex));
        }
        if (sectorIndex > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(sectorIndex), "ESO2 uses 32-bit LBA.");
        }

        lock (_gate)
        {
            uint blockIndex = (uint)(sectorIndex / Header.SectorsPerBlock);
            uint entry = ReadBatEntry(blockIndex);
            if (entry == 0)
            {
                return new byte[(int)Header.SectorSize];
            }

            ulong offsetInBlock = (sectorIndex % Header.SectorsPerBlock) * Header.SectorSize;
            ulong fileOffset = checked(
                Header.DataStart + ((ulong)entry - 1UL) * Header.BlockSize + offsetInBlock);
            _stream.Seek(checked((long)fileOffset), SeekOrigin.Begin);
            _stream.ReadExactly(_sectorBuffer);
            return _xts.DecryptSector(_sectorBuffer, sectorIndex);
        }
    }

    public void WriteSector(ulong sectorIndex, ReadOnlySpan<byte> plainSector)
    {
        ThrowIfDisposed();
        if (_readOnly)
            throw new InvalidOperationException("无驱动应急模式为只读，禁止写扇区。");
        if (sectorIndex >= Header.SectorCount)
        {
            throw new ArgumentOutOfRangeException(nameof(sectorIndex));
        }
        if (sectorIndex > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(sectorIndex), "ESO2 uses 32-bit LBA.");
        }
        if (plainSector.Length != (int)Header.SectorSize)
        {
            throw new ArgumentException(
                $"A sector write must be exactly {Header.SectorSize} bytes.",
                nameof(plainSector));
        }

        lock (_gate)
        {
            uint blockIndex = (uint)(sectorIndex / Header.SectorsPerBlock);
            uint entry = ReadBatEntry(blockIndex);
            if (entry == 0)
            {
                AllocateBlock(blockIndex, sectorIndex, plainSector);
                return;
            }

            byte[] cipher = _xts.EncryptSector(plainSector, sectorIndex);
            ulong offsetInBlock = (sectorIndex % Header.SectorsPerBlock) * Header.SectorSize;
            ulong fileOffset = checked(
                Header.DataStart + ((ulong)entry - 1UL) * Header.BlockSize + offsetInBlock);
            _stream.Seek(checked((long)fileOffset), SeekOrigin.Begin);
            _stream.Write(cipher);
            _stream.Flush(flushToDisk: true);
        }
    }

    private void AllocateBlock(uint blockIndex, ulong sectorIndex, ReadOnlySpan<byte> plainSector)
    {
        ulong appendOffset = EsoV2Header.AlignUp((ulong)_stream.Length, Header.BlockSize);
        if (appendOffset < Header.DataStart)
        {
            appendOffset = Header.DataStart;
        }
        ulong blockNumberValue = (appendOffset - Header.DataStart) / Header.BlockSize + 1UL;
        if (blockNumberValue > uint.MaxValue)
        {
            throw new InvalidOperationException("ESO2 physical block number exceeds its 32-bit BAT entry.");
        }
        if (Header.BlockSize > int.MaxValue)
        {
            throw new InvalidOperationException("ESO2 block size is too large for the user-mode buffer.");
        }

        int blockSize = (int)Header.BlockSize;
        int sectorSize = (int)Header.SectorSize;
        byte[] block = new byte[blockSize];
        byte[] zero = new byte[sectorSize];

        for (ulong i = 0; i < Header.SectorsPerBlock; i++)
        {
            ulong blockSectorIndex = checked((ulong)blockIndex * Header.SectorsPerBlock + i);
            byte[] cipher = _xts.EncryptSector(zero, blockSectorIndex);
            Buffer.BlockCopy(cipher, 0, block, checked((int)(i * (ulong)sectorSize)), sectorSize);
        }

        byte[] targetCipher = _xts.EncryptSector(plainSector, sectorIndex);
        ulong offsetInBlock = (sectorIndex % Header.SectorsPerBlock) * Header.SectorSize;
        Buffer.BlockCopy(targetCipher, 0, block, checked((int)offsetInBlock), sectorSize);

        _stream.Seek(checked((long)appendOffset), SeekOrigin.Begin);
        _stream.Write(block);
        _stream.Flush(flushToDisk: true);

        WriteBatEntry(blockIndex, (uint)blockNumberValue);
        _stream.Flush(flushToDisk: true);
    }

    private uint ReadBatEntry(uint blockIndex)
    {
        if (blockIndex >= Header.BatEntryCount)
        {
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        }
        if (_batCache is not null)
        {
            return BinaryPrimitives.ReadUInt32LittleEndian(
                _batCache.AsSpan(
                    checked((int)blockIndex * (int)EsoV2Header.BatEntryBytes),
                    (int)EsoV2Header.BatEntryBytes));
        }
        ulong batFileOffset = checked((ulong)Header.PayloadOffset + (ulong)blockIndex * EsoV2Header.BatEntryBytes);
        byte[] entryBytes = new byte[EsoV2Header.BatEntryBytes];
        _stream.Seek(checked((long)batFileOffset), SeekOrigin.Begin);
        _stream.ReadExactly(entryBytes);
        return BinaryPrimitives.ReadUInt32LittleEndian(entryBytes);
    }

    private void WriteBatEntry(uint blockIndex, uint blockNumber)
    {
        if (blockIndex >= Header.BatEntryCount)
        {
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        }
        ulong batFileOffset = checked((ulong)Header.PayloadOffset + (ulong)blockIndex * EsoV2Header.BatEntryBytes);
        byte[] entryBytes = new byte[EsoV2Header.BatEntryBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(entryBytes, blockNumber);
        _stream.Seek(checked((long)batFileOffset), SeekOrigin.Begin);
        _stream.Write(entryBytes);
    }

    public void Flush()
    {
        ThrowIfDisposed();
        lock (_gate)
        {
            _stream.Flush(flushToDisk: true);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _xts.Dispose();
        _stream.Dispose();
    }
}
