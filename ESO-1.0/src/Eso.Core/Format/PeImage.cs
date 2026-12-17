using System.Buffers.Binary;

namespace Eso.Core.Format;

/// <summary>最小的 PE 解析工具：用于确认宿主确实是可执行的 PE 文件。</summary>
public static class PeImage
{
    public static bool IsPeFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var header = new byte[0x1000];
            int read = stream.Read(header, 0, header.Length);
            return read >= 0x40 &&
                   header[0] == (byte)'M' && header[1] == (byte)'Z' &&
                   BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0x3C)) > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>返回映射镜像结束位置（最后一个节的原始数据末尾）。</summary>
    public static long GetImageEnd(string path)
    {
        using var stream = File.OpenRead(path);
        var head = new byte[0x1000];
        int read = stream.Read(head, 0, head.Length);
        if (read < 0x40 || head[0] != (byte)'M' || head[1] != (byte)'Z')
            throw new EsoFormatException("宿主文件不是有效的 PE 文件。");

        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(0x3C));
        if (peOffset <= 0 || peOffset + 24 > read)
            throw new EsoFormatException("PE 头偏移异常。");

        ushort sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(peOffset + 6));
        ushort optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(peOffset + 20));
        int sectionTable = peOffset + 24 + optionalSize;
        int needed = sectionTable + sectionCount * 40;
        byte[] buffer = head;
        if (needed > read)
        {
            buffer = new byte[needed];
            stream.Seek(0, SeekOrigin.Begin);
            stream.ReadExactly(buffer, 0, needed);
        }

        uint sizeOfHeaders = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(peOffset + 24 + 60));
        long end = sizeOfHeaders;
        for (int i = 0; i < sectionCount; i++)
        {
            int at = sectionTable + i * 40;
            if (at + 40 > buffer.Length) break;
            uint rawSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at + 16));
            uint rawPointer = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at + 20));
            long sectionEnd = (long)rawPointer + rawSize;
            if (sectionEnd > end) end = sectionEnd;
        }

        return end;
    }
}
