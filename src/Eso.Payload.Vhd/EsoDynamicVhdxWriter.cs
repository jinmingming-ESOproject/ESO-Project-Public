using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using Eso.Payload.Vhd;

namespace Eso.Core.Format;

/// <summary>
/// 纯用户态动态 VHDX 写入器。只写 VHDX 的固定元数据、BAT 和实际用到的
/// 1 MiB 数据块，不调用 virtdisk.dll，也不需要管理员权限。
///
/// 布局与 MS-VHDX 一致：
///   0x00000  文件标识
///   0x10000  主文件头（4 KiB，64 KiB 对齐）
///   0x20000  备用文件头
///   0x30000  主区域表（64 KiB）
///   0x40000  备用区域表
///   0x100000 日志区（1 MiB，全零，LogGuid=0）
///   0x200000 元数据区（1 MiB）
///   0x300000 BAT 区（按 1 MiB 向上取整）
///   之后     1 MiB 对齐的数据块区
/// </summary>
public sealed class EsoDynamicVhdxWriter : IDisposable
{
    public const uint DefaultBlockSize = 1u << 20;
    public const uint MinimumBlockSize = 1u << 20;
    public const uint MaximumBlockSize = 256u << 20;
    public const ulong MaximumVirtualSize = 64UL * 1024UL * 1024UL * 1024UL * 1024UL;

    private const int HeaderAreaSize = 1 << 20;
    private const ulong Header1Offset = 64UL << 10;
    private const ulong Header2Offset = 128UL << 10;
    private const ulong RegionTableOffset = 192UL << 10;
    private const ulong AltRegionTableOffset = 256UL << 10;
    private const int RegionTableSize = 64 << 10;
    private const ulong LogOffset = 1UL << 20;
    private const int LogLength = 1 << 20;
    private const ulong MetadataOffset = 2UL << 20;
    private const int MetadataLength = 1 << 20;
    private const ulong BatOffset = 3UL << 20;
    private const int HeaderSize = 4096;
    private const ulong MaximumBatSize = 513UL << 20;
    private const ulong SectorBitmapSectorsPerChunk = 8UL * 1024UL * 1024UL;

    private static readonly Guid BatRegionGuid = new("2DC27766-F623-4200-9D64-115E9BFD4A08");
    private static readonly Guid MetadataRegionGuid = new("8B7CA206-4790-4B9A-B8FE-575F050F886E");
    private static readonly Guid FileParametersGuid = new("CAA16737-FA36-4D43-B3B6-33F0AA44E76B");
    private static readonly Guid VirtualDiskSizeGuid = new("2FA54224-CD1B-4876-B211-5DBED83BF4B8");
    private static readonly Guid Page83Guid = new("BECA12AB-B2E6-4523-93EF-C309E000C746");
    private static readonly Guid LogicalSectorSizeGuid = new("8141BF1D-A96F-4709-BA47-F233A8FAAB5F");
    private static readonly Guid PhysicalSectorSizeGuid = new("CDA348C7-445D-4471-9CC9-E9885251C556");

    private readonly FileStream _stream;
    private readonly string _finalPath;
    private readonly string _partialPath;
    private readonly byte[] _bat;
    private readonly uint _blockSize;
    private readonly uint _logicalSectorSize;
    private readonly ulong _virtualSize;
    private readonly ulong _blockCount;
    private readonly uint _chunkRatio;
    private readonly ulong _batOffset;
    private readonly ulong _dataStart;
    private ulong _nextDataOffset;
    private ulong _writtenBlocks;
    private bool _completed;
    private bool _preservePartial;
    private bool _disposed;

    private EsoDynamicVhdxWriter(
        FileStream stream,
        string finalPath,
        string partialPath,
        byte[] bat,
        uint blockSize,
        uint logicalSectorSize,
        ulong virtualSize,
        ulong blockCount,
        uint chunkRatio,
        ulong batOffset,
        ulong dataStart)
    {
        _stream = stream;
        _finalPath = finalPath;
        _partialPath = partialPath;
        _bat = bat;
        _blockSize = blockSize;
        _logicalSectorSize = logicalSectorSize;
        _virtualSize = virtualSize;
        _blockCount = blockCount;
        _chunkRatio = chunkRatio;
        _batOffset = batOffset;
        _dataStart = dataStart;
        _nextDataOffset = dataStart;
    }

    public uint BlockSize => _blockSize;
    public uint LogicalSectorSize => _logicalSectorSize;
    public ulong VirtualSize => _virtualSize;
    public ulong BlockCount => _blockCount;
    public ulong WrittenBlocks => _writtenBlocks;
    public ulong PhysicalLength => _nextDataOffset;
    public string PartialPath => _partialPath;

    /// <summary>预计算 VHDX 固定结构（头、日志、元数据、BAT）占用的字节数。</summary>
    public static ulong EstimateDataStart(
        ulong virtualSize, uint logicalSectorSize, uint blockSize = DefaultBlockSize)
        => CalculateLayout(virtualSize, logicalSectorSize, blockSize).DataStart;

    private readonly record struct Layout(
        ulong BlockCount, uint ChunkRatio, ulong BatBytes, ulong BatLength, ulong DataStart);

    private static Layout CalculateLayout(ulong virtualSize, uint logicalSectorSize, uint blockSize)
    {
        if (virtualSize == 0 || virtualSize > MaximumVirtualSize)
            throw new ArgumentOutOfRangeException(
                nameof(virtualSize),
                $"VHDX 虚拟容量必须在 1 字节到 {MaximumVirtualSize / (1024UL * 1024UL * 1024UL * 1024UL)} TiB 之间。");
        if (logicalSectorSize is not (512 or 4096))
            throw new ArgumentOutOfRangeException(nameof(logicalSectorSize), "VHDX 逻辑扇区必须是 512 或 4096 字节。");
        if (virtualSize % logicalSectorSize != 0)
            throw new ArgumentException("VHDX 虚拟容量必须是逻辑扇区大小的整数倍。", nameof(virtualSize));
        ValidateBlockSize(blockSize);

        ulong blockCount = AlignUp(virtualSize, blockSize) / blockSize;
        if (blockCount == 0 || blockCount > (1UL << 30))
            throw new ArgumentOutOfRangeException(nameof(virtualSize), "VHDX 数据块数量超出规范上限。");

        uint sectorsPerBlock = blockSize / logicalSectorSize;
        uint chunkRatio = checked((uint)(SectorBitmapSectorsPerChunk / sectorsPerBlock));
        if (chunkRatio == 0)
            throw new ArgumentException("VHDX 块/扇区组合产生的 chunk ratio 为 0。", nameof(blockSize));

        ulong batEntryCount = checked(blockCount + (blockCount - 1) / chunkRatio);
        ulong batBytes = checked(batEntryCount * 8UL);
        ulong batLength = AlignUp(batBytes, 1UL << 20);
        if (batLength > MaximumBatSize)
            throw new ArgumentOutOfRangeException(nameof(virtualSize), "VHDX BAT 超过 513 MiB 上限。");

        ulong dataStart = AlignUp(BatOffset + batLength, 1UL << 20);
        if (dataStart > (ulong)long.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(virtualSize), "VHDX 数据区超出 FileStream 寻址上限。");
        return new Layout(blockCount, chunkRatio, batBytes, batLength, dataStart);
    }

    /// <summary>
    /// 创建一个空的动态 VHDX。返回的对象只持有临时 .partial 文件，
    /// 全部 WriteBlock 完成后调用 <see cref="Complete"/> 才会原子改名为最终路径。
    /// </summary>
    public static EsoDynamicVhdxWriter Create(
        string path,
        ulong virtualSize,
        uint logicalSectorSize,
        uint blockSize = DefaultBlockSize)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("VHDX 路径不能为空。", nameof(path));
        Layout layout = CalculateLayout(virtualSize, logicalSectorSize, blockSize);
        ulong blockCount = layout.BlockCount;
        uint chunkRatio = layout.ChunkRatio;
        ulong batBytes = layout.BatBytes;
        ulong batLength = layout.BatLength;
        ulong dataStart = layout.DataStart;

        string finalPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(finalPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string partialPath = finalPath + ".partial";
        try
        {
            if (File.Exists(partialPath)) File.Delete(partialPath);
        }
        catch (Exception ex)
        {
            throw new IOException("无法清理旧的 VHDX 临时文件：" + partialPath, ex);
        }

        FileStream? stream = null;
        try
        {
            stream = new FileStream(
                partialPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 0,
                FileOptions.SequentialScan);
            stream.SetLength(checked((long)dataStart));

            byte[] headerArea = BuildHeaderArea(batOffset: BatOffset, batLength, MetadataOffset, MetadataLength);
            stream.Position = 0;
            stream.Write(headerArea, 0, headerArea.Length);

            // 日志区必须存在且全零；LogGuid=0 表示没有待重放的日志。
            byte[] zeroLog = new byte[LogLength];
            stream.Position = (long)LogOffset;
            stream.Write(zeroLog, 0, zeroLog.Length);

            byte[] metadata = BuildMetadata(blockSize, logicalSectorSize, virtualSize);
            stream.Position = (long)MetadataOffset;
            stream.Write(metadata, 0, metadata.Length);

            // BAT 区先写全零；数据块写完后 Complete() 再把真正表项写入。
            byte[] zeroBat = new byte[checked((int)batLength)];
            stream.Position = (long)BatOffset;
            stream.Write(zeroBat, 0, zeroBat.Length);

            byte[] bat = new byte[checked((int)batBytes)];
            var writer = new EsoDynamicVhdxWriter(
                stream, finalPath, partialPath, bat, blockSize, logicalSectorSize,
                virtualSize, blockCount, chunkRatio, BatOffset, dataStart);
            stream = null;
            return writer;
        }
        catch
        {
            stream?.Dispose();
            try { if (File.Exists(partialPath)) File.Delete(partialPath); } catch { }
            throw;
        }
    }

    /// <summary>
    /// 写入一个完整的 VHDX 数据块。调用方必须按任意顺序、每块最多调用一次；
    /// 未调用过的块在 VHDX 中保持 NOT_PRESENT，读取为全零。
    /// </summary>
    public void WriteBlock(ulong blockIndex, ReadOnlySpan<byte> data)
    {
        ThrowIfDisposed();
        if (_completed) throw new InvalidOperationException("VHDX 已完成，不能再写入数据块。");
        if (blockIndex >= _blockCount)
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        if (data.Length != (int)_blockSize)
            throw new ArgumentException($"VHDX 数据块必须正好 {_blockSize} 字节。", nameof(data));

        int batIndex = checked((int)(blockIndex + blockIndex / _chunkRatio));
        if (batIndex >= _bat.Length / 8)
            throw new InvalidOperationException("VHDX BAT 索引越界。");
        if (BinaryPrimitives.ReadUInt64LittleEndian(_bat.AsSpan(batIndex * 8, 8)) != 0)
            throw new InvalidOperationException("该 VHDX 数据块已经写入过。");

        ulong dataOffset = _nextDataOffset;
        if (dataOffset > ((1UL << 44) - 1UL) << 20)
            throw new InvalidOperationException("VHDX 数据块偏移超出 44 位 MiB 表示范围。");

        _stream.Position = checked((long)dataOffset);
        _stream.Write(data);
        _nextDataOffset = checked(dataOffset + _blockSize);
        _writtenBlocks++;

        ulong entry = ((dataOffset >> 20) << 20) | 6UL; // PAYLOAD_BLOCK_FULLY_PRESENT
        BinaryPrimitives.WriteUInt64LittleEndian(_bat.AsSpan(batIndex * 8, 8), entry);
    }

    /// <summary>写入 BAT、刷盘，并把 .partial 原子改名为最终 .vhdx。</summary>
    public void Complete()
    {
        ThrowIfDisposed();
        if (_completed) return;
        if (_stream.Length < (long)(_dataStart))
            throw new InvalidDataException("VHDX 文件短于数据区起点。");

        try
        {
            _stream.Position = (long)_batOffset;
            _stream.Write(_bat, 0, _bat.Length);
            _stream.Flush(flushToDisk: true);
            _stream.Dispose();

            // 目标已存在时 File.Move(overwrite:true) 可能先删除旧文件；
            // 用同目录 File.Replace，失败则保留 .partial 供恢复。
            EsoAtomicFile.CommitPartial(_partialPath, _finalPath);
            _completed = true;
        }
        catch
        {
            _preservePartial = true;
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _stream.Dispose(); } catch { }
        if (!_completed && !_preservePartial)
        {
            try { if (File.Exists(_partialPath)) File.Delete(_partialPath); } catch { }
        }
    }

    private static void ValidateBlockSize(uint blockSize)
    {
        if (blockSize < MinimumBlockSize || blockSize > MaximumBlockSize)
            throw new ArgumentOutOfRangeException(nameof(blockSize), "VHDX 块大小必须在 1 MiB 到 256 MiB 之间。");
        if ((blockSize & (blockSize - 1)) != 0)
            throw new ArgumentException("VHDX 块大小必须是 2 的幂。", nameof(blockSize));
    }

    private static byte[] BuildHeaderArea(ulong batOffset, ulong batLength, ulong metadataOffset, ulong metadataLength)
    {
        byte[] area = new byte[HeaderAreaSize];
        Encoding.ASCII.GetBytes("vhdxfile").CopyTo(area, 0);
        Encoding.Unicode.GetBytes("ESO Studio Dynamic VHDX").CopyTo(area, 8);

        Guid fileWriteGuid = Guid.NewGuid();
        Guid dataWriteGuid = Guid.NewGuid();
        WriteHeader(area, Header1Offset, sequenceNumber: 0, fileWriteGuid, dataWriteGuid);
        WriteHeader(area, Header2Offset, sequenceNumber: 1, fileWriteGuid, dataWriteGuid);

        byte[] regionTable = BuildRegionTable(batOffset, batLength, metadataOffset, metadataLength);
        regionTable.CopyTo(area, (int)RegionTableOffset);
        regionTable.CopyTo(area, (int)AltRegionTableOffset);
        return area;
    }

    private static void WriteHeader(
        byte[] area, ulong offset, ulong sequenceNumber, Guid fileWriteGuid, Guid dataWriteGuid)
    {
        byte[] header = new byte[HeaderSize];
        Encoding.ASCII.GetBytes("head").CopyTo(header, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8, 8), sequenceNumber);
        fileWriteGuid.ToByteArray().CopyTo(header, 16);
        dataWriteGuid.ToByteArray().CopyTo(header, 32);
        // LogGuid = 0（无日志）
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(64, 2), 0); // LogVersion
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(66, 2), 1); // Version
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(68, 4), LogLength);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(72, 8), LogOffset);

        uint checksum = Crc32C.Compute(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), checksum);
        header.CopyTo(area, (int)offset);
    }

    private static byte[] BuildRegionTable(ulong batOffset, ulong batLength, ulong metadataOffset, ulong metadataLength)
    {
        byte[] table = new byte[RegionTableSize];
        Encoding.ASCII.GetBytes("regi").CopyTo(table, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(8, 4), 2); // EntryCount
        WriteRegionEntry(table, entryOffset: 16, BatRegionGuid, batOffset, batLength);
        WriteRegionEntry(table, entryOffset: 48, MetadataRegionGuid, metadataOffset, metadataLength);

        uint checksum = Crc32C.Compute(table);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(4, 4), checksum);
        return table;
    }

    private static void WriteRegionEntry(
        byte[] table, int entryOffset, Guid regionGuid, ulong fileOffset, ulong length)
    {
        regionGuid.ToByteArray().CopyTo(table, entryOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(table.AsSpan(entryOffset + 16, 8), fileOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(entryOffset + 24, 4), checked((uint)length));
        BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(entryOffset + 28, 4), 1); // Required
    }

    private static byte[] BuildMetadata(uint blockSize, uint logicalSectorSize, ulong virtualSize)
    {
        byte[] metadata = new byte[MetadataLength];
        Encoding.ASCII.GetBytes("metadata").CopyTo(metadata, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(metadata.AsSpan(10, 2), 5); // EntryCount

        const int entriesStart = 32;
        const int itemDataStart = 64 << 10;
        int entryOffset = entriesStart;
        int dataOffset = itemDataStart;

        WriteMetadataEntry(metadata, ref entryOffset, FileParametersGuid, dataOffset, 8,
            isVirtualDisk: false, isRequired: true);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(dataOffset, 4), blockSize);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(dataOffset + 4, 4), 0); // dynamic, no parent
        dataOffset += 8;

        WriteMetadataEntry(metadata, ref entryOffset, VirtualDiskSizeGuid, dataOffset, 8,
            isVirtualDisk: true, isRequired: true);
        BinaryPrimitives.WriteUInt64LittleEndian(metadata.AsSpan(dataOffset, 8), virtualSize);
        dataOffset += 8;

        WriteMetadataEntry(metadata, ref entryOffset, LogicalSectorSizeGuid, dataOffset, 4,
            isVirtualDisk: true, isRequired: true);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(dataOffset, 4), logicalSectorSize);
        dataOffset += 4;

        WriteMetadataEntry(metadata, ref entryOffset, PhysicalSectorSizeGuid, dataOffset, 4,
            isVirtualDisk: true, isRequired: true);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(dataOffset, 4), logicalSectorSize);
        dataOffset += 4;

        WriteMetadataEntry(metadata, ref entryOffset, Page83Guid, dataOffset, 16,
            isVirtualDisk: true, isRequired: true);
        Guid.NewGuid().ToByteArray().CopyTo(metadata, dataOffset);
        dataOffset += 16;

        return metadata;
    }

    private static void WriteMetadataEntry(
        byte[] metadata, ref int entryOffset, Guid itemId, int dataOffset, uint length,
        bool isVirtualDisk, bool isRequired)
    {
        itemId.ToByteArray().CopyTo(metadata, entryOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(entryOffset + 16, 4), checked((uint)dataOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(entryOffset + 20, 4), length);
        uint flags = (isVirtualDisk ? 1u << 1 : 0u) | (isRequired ? 1u << 2 : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(entryOffset + 24, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(entryOffset + 28, 4), 0);
        entryOffset += 32;
    }

    private static ulong AlignUp(ulong value, ulong alignment)
    {
        if (alignment == 0 || (alignment & (alignment - 1)) != 0)
            throw new ArgumentException("对齐值必须是 2 的幂。", nameof(alignment));
        if (value > ulong.MaxValue - (alignment - 1))
            throw new OverflowException("对齐计算溢出。");
        return (value + alignment - 1) & ~(alignment - 1);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public override string ToString()
        => string.Format(
            CultureInfo.InvariantCulture,
            "VHDX {0} bytes, {1} MiB blocks, {2} blocks written, {3} bytes physical",
            _virtualSize, _blockSize / (1024U * 1024U), _writtenBlocks, _nextDataOffset);
}

public static class Crc32C
{
    private static readonly uint[] Table = BuildTable();

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte value in data)
            crc = Table[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }

    private static uint[] BuildTable()
    {
        uint[] table = new uint[256];
        const uint polynomial = 0x82F63B78u; // CRC-32C Castagnoli, reflected
        for (uint i = 0; i < 256; i++)
        {
            uint value = i;
            for (int bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? (value >> 1) ^ polynomial : value >> 1;
            table[i] = value;
        }
        return table;
    }
}
