using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace Eso.Studio.Xts;

/// <summary>
/// ESO3 的 64 位逻辑块设备。文件由 256 字节头 + 64 位 BAT + 按需追加的
/// 1 MiB 数据块组成；BAT 表项为 64 位绝对文件偏移，0 表示未分配。
/// 未分配块读取返回明文零；首次写入某块时追加一个完整加密块。
/// </summary>
public sealed class Eso3BlockDevice : IDisposable
{
    private const ulong MaxBatCacheBytes = 64UL * 1024 * 1024;
    private readonly object _gate = new();
    private readonly FileStream _stream;
    private readonly XtsAes _xts;
    private readonly byte[] _sectorBuffer;
    private readonly byte[]? _batCache;
    private readonly bool _readOnly;
    private bool _disposed;

    public Eso3Header Header { get; }

    private Eso3BlockDevice(
        FileStream stream, Eso3Header header, XtsAes xts,
        bool readOnly = false, byte[]? batCache = null)
    {
        _stream = stream;
        Header = header;
        _xts = xts;
        _sectorBuffer = new byte[(int)header.SectorSize];
        _readOnly = readOnly;
        _batCache = batCache;
    }

    public static Eso3BlockDevice Create(
        string path,
        ulong plainLength,
        ReadOnlySpan<byte> dek,
        uint sectorSize = 4096,
        ulong blockSize = Eso3Header.DefaultBlockSize)
    {
        if (File.Exists(path))
        {
            throw new IOException($"Refusing to overwrite existing ESO3 container: {path}");
        }
        if (!Eso3Header.IsValidSectorSize(sectorSize))
        {
            throw new ArgumentException($"Invalid ESO3 sector size: {sectorSize}.", nameof(sectorSize));
        }
        if (plainLength == 0 || plainLength % sectorSize != 0)
        {
            throw new ArgumentException(
                "ESO3 logical length must be positive and a multiple of the sector size.",
                nameof(plainLength));
        }
        if (blockSize == 0 || blockSize % sectorSize != 0 || (blockSize & (blockSize - 1)) != 0)
        {
            throw new ArgumentException(
                "ESO3 block size must be a power of two and a multiple of the sector size.",
                nameof(blockSize));
        }

        ulong batEntryCount = checked((plainLength + blockSize - 1) / blockSize);
        byte[] volumeId = RandomNumberGenerator.GetBytes(XtsKey.VolumeIdSize);
        byte[] keyCheck = XtsKey.ComputeKeyCheckV3(dek, volumeId);
        byte[] xtsKey = XtsKey.DeriveXtsKeyV3(dek, volumeId);
        Eso3Header header = new()
        {
            SectorSize = sectorSize,
            PlainLength = plainLength,
            BatOffset = Eso3Header.Size,
            BatEntryCount = batEntryCount,
            BlockSize = blockSize,
            VolumeId = volumeId,
            KeyCheck = keyCheck,
        };

        ulong dataStart = header.DataStart;
        if (dataStart > long.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(plainLength), "ESO3 data start exceeds FileStream limits.");
        }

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

            // 只分配头 + BAT + 对齐间隙；不逐扇区写入 2 TiB 密文。
            stream.SetLength((long)dataStart);
            stream.Position = 0;
            stream.Write(header.ToBytes());
            stream.Flush(flushToDisk: true);
            return new Eso3BlockDevice(stream, header, xts);
        }
        catch
        {
            xts?.Dispose();
            stream?.Dispose();
            throw;
        }
    }

    public static Eso3Header ReadHeader(string path)
    {
        using FileStream input = File.OpenRead(path);
        if (input.Length < Eso3Header.Size)
        {
            throw new InvalidDataException($"ESO3 container is shorter than the {Eso3Header.Size}-byte header.");
        }
        byte[] buffer = new byte[Eso3Header.Size];
        input.ReadExactly(buffer);
        return Eso3Header.Parse(buffer);
    }

    public static Eso3BlockDevice Open(string path, ReadOnlySpan<byte> dek)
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
            byte[] headerBytes = new byte[Eso3Header.Size];
            stream.ReadExactly(headerBytes);
            Eso3Header header = Eso3Header.Parse(headerBytes);
            byte[] expectedKeyCheck = XtsKey.ComputeKeyCheckV3(dek, header.VolumeId);
            if (!CryptographicOperations.FixedTimeEquals(expectedKeyCheck, header.KeyCheck))
            {
                throw new InvalidDataException("The supplied DEK does not match this ESO3 container.");
            }

            if (header.BatOffset > (ulong)stream.Length ||
                header.BatByteLength > (ulong)stream.Length - header.BatOffset ||
                header.DataStart > (ulong)stream.Length)
            {
                throw new InvalidDataException(
                    "ESO3 container is too short for its header/BAT layout.");
            }

            byte[] xtsKey = XtsKey.DeriveXtsKeyV3(dek, header.VolumeId);
            XtsAes xts = new(xtsKey);
            return new Eso3BlockDevice(stream, header, xts);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>无驱动应急只读打开：不申请写句柄，不触碰 BAT/数据块。</summary>
    public static Eso3BlockDevice OpenReadOnly(string path, ReadOnlySpan<byte> dek)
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
            byte[] headerBytes = new byte[Eso3Header.Size];
            stream.ReadExactly(headerBytes);
            Eso3Header header = Eso3Header.Parse(headerBytes);
            byte[] expectedKeyCheck = XtsKey.ComputeKeyCheckV3(dek, header.VolumeId);
            if (!CryptographicOperations.FixedTimeEquals(expectedKeyCheck, header.KeyCheck))
                throw new InvalidDataException("DEK 与该 ESO3 容器的 key check 不匹配。");
            if (header.BatOffset > (ulong)stream.Length ||
                header.BatByteLength > (ulong)stream.Length - header.BatOffset ||
                header.DataStart > (ulong)stream.Length)
                throw new InvalidDataException("ESO3 容器长度不足以容纳头部/BAT。");
            byte[] xtsKey = XtsKey.DeriveXtsKeyV3(dek, header.VolumeId);
            XtsAes? xts = new(xtsKey);
            try
            {
                ulong batBytes = checked(header.BatByteLength);
                byte[]? batCache = null;
                if (batBytes <= MaxBatCacheBytes)
                {
                    batCache = new byte[(int)batBytes];
                    stream.Seek((long)header.BatOffset, SeekOrigin.Begin);
                    stream.ReadExactly(batCache);
                }
                return new Eso3BlockDevice(
                    stream, header, xts, readOnly: true, batCache: batCache);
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
            return ReadBatEntry(blockIndex) != 0;
        }
    }

    /// <summary>
    /// 用户态整块读取：未分配块返回 0 并清零目标缓冲区；已分配块一次性
    /// 读入 BlockSize 密文并批量 XTS 解密，避免逐 4 KiB 扇区读取。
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
            ulong entry = ReadBatEntry(blockIndex);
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

            _stream.Seek(checked((long)entry), SeekOrigin.Begin);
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
                    if (BinaryPrimitives.ReadUInt64LittleEndian(_batCache.AsSpan((int)i * 8, 8)) != 0)
                        count++;
                }
                return count;
            }

            const int chunkBytes = 1 << 20;
            int entriesPerChunk = chunkBytes / 8;
            byte[] chunk = new byte[chunkBytes];
            _stream.Seek((long)Header.BatOffset, SeekOrigin.Begin);
            ulong remaining = entryCount;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int entries = (int)Math.Min((ulong)entriesPerChunk, remaining);
                int bytes = entries * 8;
                _stream.ReadExactly(chunk.AsSpan(0, bytes));
                for (int i = 0; i < entries; i++)
                {
                    if ((i & 0xFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                    if (BinaryPrimitives.ReadUInt64LittleEndian(chunk.AsSpan(i * 8, 8)) != 0)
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

        lock (_gate)
        {
            ulong blockIndex = sectorIndex / Header.SectorsPerBlock;
            ulong entry = ReadBatEntry(blockIndex);
            if (entry == 0)
            {
                // ESO3 是 thin-provisioned：未分配块读取为明文零，不读取密文占位。
                return new byte[(int)Header.SectorSize];
            }

            ulong offsetInBlock = (sectorIndex % Header.SectorsPerBlock) * Header.SectorSize;
            ulong fileOffset = checked(entry + offsetInBlock);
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
        if (plainSector.Length != (int)Header.SectorSize)
        {
            throw new ArgumentException(
                $"A sector write must be exactly {Header.SectorSize} bytes.",
                nameof(plainSector));
        }

        lock (_gate)
        {
            ulong blockIndex = sectorIndex / Header.SectorsPerBlock;
            ulong entry = ReadBatEntry(blockIndex);
            if (entry == 0)
            {
                AllocateBlock(blockIndex, sectorIndex, plainSector);
                return;
            }

            byte[] cipher = _xts.EncryptSector(plainSector, sectorIndex);
            ulong offsetInBlock = (sectorIndex % Header.SectorsPerBlock) * Header.SectorSize;
            ulong fileOffset = checked(entry + offsetInBlock);
            _stream.Seek(checked((long)fileOffset), SeekOrigin.Begin);
            _stream.Write(cipher);
            _stream.Flush(flushToDisk: true);
        }
    }

    private void AllocateBlock(ulong blockIndex, ulong sectorIndex, ReadOnlySpan<byte> plainSector)
    {
        ulong appendOffset = Eso3Header.AlignUp((ulong)_stream.Length, Header.BlockSize);
        if (appendOffset < Header.DataStart)
        {
            appendOffset = Header.DataStart;
        }
        if (Header.BlockSize > int.MaxValue)
        {
            throw new InvalidOperationException("ESO3 block size is too large for the user-mode buffer.");
        }

        int blockSize = (int)Header.BlockSize;
        int sectorSize = (int)Header.SectorSize;
        byte[] block = new byte[blockSize];
        byte[] zero = new byte[sectorSize];

        // 新块先写成完整零明文的密文；随后仅替换目标扇区。
        for (ulong i = 0; i < Header.SectorsPerBlock; i++)
        {
            ulong blockSectorIndex = checked(blockIndex * Header.SectorsPerBlock + i);
            byte[] cipher = _xts.EncryptSector(zero, blockSectorIndex);
            Buffer.BlockCopy(cipher, 0, block, checked((int)(i * (ulong)sectorSize)), sectorSize);
        }

        byte[] targetCipher = _xts.EncryptSector(plainSector, sectorIndex);
        ulong offsetInBlock = (sectorIndex % Header.SectorsPerBlock) * Header.SectorSize;
        Buffer.BlockCopy(targetCipher, 0, block, checked((int)offsetInBlock), sectorSize);

        _stream.Seek(checked((long)appendOffset), SeekOrigin.Begin);
        _stream.Write(block);
        _stream.Flush(flushToDisk: true);

        WriteBatEntry(blockIndex, appendOffset);
        _stream.Flush(flushToDisk: true);
    }

    private ulong ReadBatEntry(ulong blockIndex)
    {
        if (blockIndex >= Header.BatEntryCount)
        {
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        }
        if (_batCache is not null)
        {
            return BinaryPrimitives.ReadUInt64LittleEndian(
                _batCache.AsSpan(checked((int)blockIndex * 8), 8));
        }
        ulong batFileOffset = checked(Header.BatOffset + blockIndex * 8UL);
        byte[] entryBytes = new byte[8];
        _stream.Seek(checked((long)batFileOffset), SeekOrigin.Begin);
        _stream.ReadExactly(entryBytes);
        return BinaryPrimitives.ReadUInt64LittleEndian(entryBytes);
    }

    private void WriteBatEntry(ulong blockIndex, ulong fileOffset)
    {
        if (blockIndex >= Header.BatEntryCount)
        {
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        }
        ulong batFileOffset = checked(Header.BatOffset + blockIndex * 8UL);
        byte[] entryBytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(entryBytes, fileOffset);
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
