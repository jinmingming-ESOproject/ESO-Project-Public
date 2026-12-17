using System.Buffers.Binary;
using System.Text;

namespace Eso.Core.Format;

/// <summary>
/// 生成一个空的动态 VHD（没有文件系统）。虚拟磁盘驱动附加后，
/// 由用户在磁盘管理/资源管理器里自行格式化为 NTFS 或 exFAT。
/// 动态 VHD 初始只写页脚、动态头和全未分配的 BAT，物理文件很小；
/// 卷内写入时由 Windows 按块扩展。这里只写 VHD 结构，不调用任何分区、
/// 格式化或挂载接口。
/// </summary>
public static class EsoBlankVhd
{
    public const int SectorSize = 512;
    public const int FooterSize = 512;
    public const int DynamicHeaderSize = 1024;
    public const int DynamicBlockSize = 2 * 1024 * 1024;
    public const int MinimumSizeMb = 64;
    /// <summary>VHD 格式上限 2TB（32 位扇区数限制）。</summary>
    public const long MaximumSizeMb = 2_048_000;
    private const long DynamicTableOffset = FooterSize + DynamicHeaderSize;

    /// <summary>生成固定 VHD（物理大小等于虚拟容量），保留给特殊场景使用。</summary>
    public static long Create(string path, long sizeMb)
    {
        long virtualSize = ValidateSize(sizeMb);
        PreparePath(path);

        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        stream.SetLength(virtualSize + FooterSize);
        stream.Seek(virtualSize, SeekOrigin.Begin);
        stream.Write(BuildFooter(virtualSize, 2, -1L));
        stream.Flush(true);
        return virtualSize;
    }

    /// <summary>
    /// 生成动态 VHD：文件开头是页脚副本，随后是动态头、BAT，末尾是正式页脚。
    /// BAT 全部为 0xFFFFFFFF（未分配），物理文件只有几 KB；最大容量由虚拟大小决定。
    /// </summary>
    public static long CreateDynamic(string path, long sizeMb)
    {
        long virtualSize = ValidateSize(sizeMb);
        PreparePath(path);

        long tableEntries = virtualSize / DynamicBlockSize;
        long batBytes = Align(tableEntries * 4, SectorSize);
        long footerOffset = DynamicTableOffset + batBytes;
        long fileLength = footerOffset + FooterSize;

        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        stream.SetLength(fileLength);

        var footer = BuildFooter(virtualSize, 3, FooterSize); // 动态头紧跟在 512B 页脚副本之后
        stream.Seek(0, SeekOrigin.Begin);
        stream.Write(footer); // 动态 VHD 规范要求的页脚副本

        stream.Seek(FooterSize, SeekOrigin.Begin);
        stream.Write(BuildDynamicHeader(tableEntries));

        var bat = new byte[(int)batBytes];
        for (int i = 0; i < tableEntries; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(bat.AsSpan(i * 4), 0xFFFFFFFF);
        stream.Seek(DynamicTableOffset, SeekOrigin.Begin);
        stream.Write(bat);

        stream.Seek(footerOffset, SeekOrigin.Begin);
        stream.Write(footer); // 文件末尾的正式页脚
        stream.Flush(true);
        return virtualSize;
    }

    private static long ValidateSize(long sizeMb)
    {
        if (sizeMb < MinimumSizeMb || sizeMb > MaximumSizeMb)
            throw new EsoFormatException($"镜像大小必须在 {MinimumSizeMb}–{MaximumSizeMb} MB 之间。");
        long virtualSize = sizeMb * 1024L * 1024L;
        return Align(virtualSize, 1024 * 1024);
    }

    private static void PreparePath(string path)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        if (File.Exists(path)) File.Delete(path);
    }

    public static byte[] BuildFooter(long virtualSize)
        => BuildFooter(virtualSize, 2, -1L);

    private static byte[] BuildFooter(long virtualSize, uint diskType, long dataOffset)
    {
        if (virtualSize <= 0 || virtualSize % SectorSize != 0)
            throw new EsoFormatException("VHD 虚拟大小必须是 512 字节的整数倍。");

        var footer = new byte[FooterSize];
        WriteAscii(footer, 0, "conectix", 8);
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(8), 0x00000002); // features
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(12), 0x00010000); // file format version
        BinaryPrimitives.WriteInt64BigEndian(footer.AsSpan(16), dataOffset); // 固定盘 -1；动态盘指向动态头
        uint stamp = (uint)Math.Max(0, (DateTime.UtcNow - new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds);
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(24), stamp);
        WriteAscii(footer, 28, "eso ", 4); // creator application
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(32), 0x00050003);
        WriteAscii(footer, 36, "Wi2k", 4); // creator host OS

        long rounded = Align(virtualSize, 1024 * 1024);
        BinaryPrimitives.WriteInt64BigEndian(footer.AsSpan(40), rounded); // original size
        BinaryPrimitives.WriteInt64BigEndian(footer.AsSpan(48), rounded); // current size

        ushort cylinders = (ushort)Math.Clamp((rounded + 16L * 63 * SectorSize - 1) / (16L * 63 * SectorSize), 1, 65535);
        footer[56] = (byte)((cylinders >> 8) & 0xFF);
        footer[57] = (byte)(cylinders & 0xFF);
        footer[58] = 16; // heads
        footer[59] = 63; // sectors per track
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(60), diskType); // 2=fixed, 3=dynamic

        var id = Guid.NewGuid().ToByteArray();
        id.CopyTo(footer, 68);
        footer[84] = 0; // saved state

        // 校验和必须最后计算：唯一 ID 和 saved state 也参与校验。
        uint sum = 0;
        for (int i = 0; i < FooterSize; i++) sum += footer[i];
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(64), ~sum);
        return footer;
    }

    private static byte[] BuildDynamicHeader(long tableEntries)
    {
        var header = new byte[DynamicHeaderSize];
        WriteAscii(header, 0, "cxsparse", 8);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(8), ulong.MaxValue); // 动态头不使用 data offset
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(16), DynamicTableOffset);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(24), 0x00010000); // header version
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(28), (uint)tableEntries);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(32), (uint)DynamicBlockSize);
        // 36..39 checksum，先留零，最后计算。
        uint sum = 0;
        for (int i = 0; i < DynamicHeaderSize; i++) sum += header[i];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(36), ~sum);
        return header;
    }

    private static void WriteAscii(byte[] buffer, int offset, string value, int length)
    {
        var bytes = Encoding.ASCII.GetBytes(value);
        for (int i = 0; i < length; i++)
            buffer[offset + i] = i < bytes.Length ? bytes[i] : (byte)0;
    }

    private static long Align(long value, long alignment)
        => (value + alignment - 1) / alignment * alignment;
}
