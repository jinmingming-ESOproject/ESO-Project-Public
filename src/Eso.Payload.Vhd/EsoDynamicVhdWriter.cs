using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using Eso.Payload.Vhd;

namespace Eso.Core.Format;

/// <summary>
/// 纯用户态动态 VHD 写入器。不调用 virtdisk.dll，不挂载卷，不要求管理员；
/// 未写入的数据块在 BAT 中保持未分配（0xFFFFFFFF），VHD 读取为零。
/// 先写目标.vhd.partial，全部块完成后写 BAT 和尾部页脚，再原子改名为 .vhd。
/// </summary>
public sealed class EsoDynamicVhdWriter : IDisposable
{
    public const uint DefaultBlockSize = 2u * 1024u * 1024u;
    public const uint BlockGap = 4u * 1024u;
    public const uint FooterSize = 512;
    public const uint DynamicHeaderSize = 1024;
    public const uint BatEntrySize = 4;
    public const long MaximumVirtualSize = 2_048_000L * 1024L * 1024L;
    public const long MinimumVirtualSize = 64L * 1024L * 1024L;
    private const uint DynamicTableOffset = FooterSize + DynamicHeaderSize;
    private const ulong MinimumDataStart = 7680;

    private readonly FileStream _stream;
    private readonly string _partialPath;
    private readonly string _finalPath;
    private readonly byte[] _bat;
    private readonly byte[] _footer;
    private readonly uint _blockSize;
    private readonly ulong _blockCount;
    private readonly ulong _virtualSize;
    private ulong _nextDataOffset;
    private int _writtenBlocks;
    private bool _completed;
    private bool _preservePartial;
    private bool _disposed;

    private EsoDynamicVhdWriter(
        FileStream stream,
        string finalPath,
        string partialPath,
        byte[] bat,
        byte[] footer,
        uint blockSize,
        ulong blockCount,
        ulong virtualSize,
        ulong dataStart)
    {
        _stream = stream;
        _finalPath = finalPath;
        _partialPath = partialPath;
        _bat = bat;
        _footer = footer;
        _blockSize = blockSize;
        _blockCount = blockCount;
        _virtualSize = virtualSize;
        _nextDataOffset = dataStart;
    }

    public ulong VirtualSize => _virtualSize;
    public uint BlockSize => _blockSize;
    public ulong BlockCount => _blockCount;
    public ulong PhysicalLength => _nextDataOffset + FooterSize;
    public int WrittenBlocks => _writtenBlocks;
    public string PartialPath => _partialPath;

    public static ulong EstimateDataStart(ulong virtualSize, uint blockSize = DefaultBlockSize)
        => CalculateLayout(virtualSize, blockSize).DataStart;

    public static EsoDynamicVhdWriter Create(
        string path,
        ulong virtualSize,
        uint blockSize = DefaultBlockSize)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("VHD 路径不能为空。", nameof(path));
        Layout layout = CalculateLayout(virtualSize, blockSize);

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
            throw new IOException("无法清理旧的 VHD 临时文件：" + partialPath, ex);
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
            stream.SetLength(checked((long)layout.DataStart));
            byte[] footer = BuildFooter(virtualSize, layout.BlockCount);
            stream.Position = 0;
            stream.Write(footer);
            stream.Position = FooterSize;
            stream.Write(BuildDynamicHeader(layout.BlockCount, blockSize));
            byte[] bat = new byte[checked((int)layout.BatLength)];
            int batEntryCount = checked((int)layout.BlockCount);
            for (int i = 0; i < batEntryCount; i++)
                BinaryPrimitives.WriteUInt32BigEndian(bat.AsSpan(i * 4), 0xFFFFFFFF);
            stream.Position = DynamicTableOffset;
            stream.Write(bat, 0, checked((int)layout.BatBytes));

            var writer = new EsoDynamicVhdWriter(
                stream, finalPath, partialPath, bat,
                footer,
                blockSize, layout.BlockCount, virtualSize, layout.DataStart);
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

    public void WriteBlock(ulong blockIndex, ReadOnlySpan<byte> data)
    {
        ThrowIfDisposed();
        if (_completed) throw new InvalidOperationException("VHD 已完成，不能再写入数据块。");
        if (blockIndex >= _blockCount)
            throw new ArgumentOutOfRangeException(nameof(blockIndex));
        if (data.Length != (int)_blockSize)
            throw new ArgumentException($"VHD 数据块必须正好 {_blockSize} 字节。", nameof(data));

        int batIndex = checked((int)blockIndex);
        if (BinaryPrimitives.ReadUInt32BigEndian(_bat.AsSpan(batIndex * 4, 4)) != 0xFFFFFFFF)
            throw new InvalidOperationException("该 VHD 数据块已经写入过。");

        ulong dataOffset = _nextDataOffset;
        if (dataOffset % FooterSize != 0)
            throw new InvalidDataException("VHD 数据块偏移未按 512 字节对齐。");
        ulong sectorOffset = dataOffset / FooterSize;
        if (sectorOffset > uint.MaxValue)
            throw new InvalidOperationException("VHD BAT 的 32 位扇区偏移溢出。");

        _stream.Position = checked((long)dataOffset);
        _stream.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(_bat.AsSpan(batIndex * 4, 4), checked((uint)sectorOffset));
        _nextDataOffset = checked(dataOffset + _blockSize + BlockGap);
        _writtenBlocks++;
    }

    public void Complete()
    {
        ThrowIfDisposed();
        if (_completed) return;

        try
        {
            _stream.Position = DynamicTableOffset;
            _stream.Write(_bat);
            _stream.Position = checked((long)_nextDataOffset);
            _stream.Write(_footer);
            _stream.Flush(flushToDisk: true);
            _stream.Dispose();

            // 不用 File.Move(overwrite:true)：目标已存在时它可能先删除旧文件。
            // File.Replace 失败会保留 .partial，供调用方报告并可手动恢复。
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

    private static Layout CalculateLayout(ulong virtualSize, uint blockSize)
    {
        if (blockSize != DefaultBlockSize)
            throw new NotSupportedException("当前仅支持 2 MiB 块的动态 VHD。");
        if (virtualSize < (ulong)MinimumVirtualSize)
            throw new ArgumentOutOfRangeException(nameof(virtualSize), "VHD 虚拟容量小于 64 MiB。");
        if (virtualSize > (ulong)MaximumVirtualSize)
            throw new NotSupportedException(
                $"VHD 最大支持 {MaximumVirtualSize / (1024L * 1024L)} MiB；更大容量请使用 VHDX。");
        if (virtualSize % FooterSize != 0)
            throw new ArgumentOutOfRangeException(nameof(virtualSize), "VHD 虚拟容量必须是 512 字节的整数倍。");

        ulong blockCount = (virtualSize + blockSize - 1) / blockSize;
        if (blockCount == 0 || blockCount > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(virtualSize), "VHD BAT 表项数超出范围。");

        ulong batBytes = checked(blockCount * BatEntrySize);
        ulong batLength = AlignUp(batBytes, FooterSize);
        ulong metaEnd = AlignUp(checked(DynamicTableOffset + batLength), FooterSize);
        // Windows 的 VHD 驱动不接受数据紧贴 BAT/页脚：首块从 7680 起，
        // 每个数据块后留 4 KiB 间隔（与 diskpart 生成的动态 VHD 一致）。
        ulong dataStart = Math.Max(checked(metaEnd + BlockGap), MinimumDataStart);
        return new Layout(blockCount, batBytes, batLength, dataStart);
    }

    private static byte[] BuildFooter(ulong virtualSize, ulong blockCount)
    {
        _ = blockCount;
        byte[] footer = new byte[FooterSize];
        WriteAscii(footer, 0, "conectix", 8);
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(8), 0x00000002);
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(12), 0x00010000);
        BinaryPrimitives.WriteInt64BigEndian(footer.AsSpan(16), FooterSize); // 动态头偏移
        uint stamp = (uint)Math.Max(0, (DateTime.UtcNow - new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds);
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(24), stamp);
        WriteAscii(footer, 28, "eso ", 4);
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(32), 0x00050003);
        WriteAscii(footer, 36, "Wi2k", 4);

        BinaryPrimitives.WriteInt64BigEndian(footer.AsSpan(40), checked((long)virtualSize));
        BinaryPrimitives.WriteInt64BigEndian(footer.AsSpan(48), checked((long)virtualSize));

        ulong geometrySize = AlignUp(virtualSize, 1024UL * 1024UL);
        ushort cylinders = (ushort)Math.Clamp(
            (long)((geometrySize + 16UL * 63UL * FooterSize - 1) / (16UL * 63UL * FooterSize)),
            1L, 65535L);
        footer[56] = (byte)((cylinders >> 8) & 0xFF);
        footer[57] = (byte)(cylinders & 0xFF);
        footer[58] = 16;
        footer[59] = 63;
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(60), 3); // dynamic

        Guid.NewGuid().ToByteArray().CopyTo(footer, 68);
        footer[84] = 0;

        uint sum = 0;
        for (int i = 0; i < FooterSize; i++) sum += footer[i];
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(64), ~sum);
        return footer;
    }

    private static byte[] BuildDynamicHeader(ulong blockCount, uint blockSize)
    {
        byte[] header = new byte[DynamicHeaderSize];
        WriteAscii(header, 0, "cxsparse", 8);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(8), ulong.MaxValue);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(16), DynamicTableOffset);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(24), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(28), checked((uint)blockCount));
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(32), blockSize);

        uint sum = 0;
        for (int i = 0; i < DynamicHeaderSize; i++) sum += header[i];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(36), ~sum);
        return header;
    }

    private static void WriteAscii(byte[] buffer, int offset, string value, int length)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        for (int i = 0; i < length; i++)
            buffer[offset + i] = i < bytes.Length ? bytes[i] : (byte)0;
    }

    private static ulong AlignUp(ulong value, ulong alignment)
        => (value + alignment - 1) / alignment * alignment;

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(EsoDynamicVhdWriter));
    }

    public override string ToString()
        => string.Format(
            CultureInfo.InvariantCulture,
            "VHD {0} bytes, {1} MiB blocks, {2} blocks written, {3} bytes physical",
            _virtualSize, _blockSize / (1024U * 1024U), _writtenBlocks, PhysicalLength);

    private readonly record struct Layout(ulong BlockCount, ulong BatBytes, ulong BatLength, ulong DataStart);
}
