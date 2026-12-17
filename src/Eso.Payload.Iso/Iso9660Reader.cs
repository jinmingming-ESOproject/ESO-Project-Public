using System.Buffers.Binary;
using System.Text;
using Eso.Core.Format;
using Eso.Core.Vfs;

namespace Eso.Core.Iso;

/// <summary>纯托管 ISO9660/Joliet 读取器，按目录树递归解包到磁盘。</summary>
public static class Iso9660Reader
{
    private const int SectorSize = 2048;

    public static void Extract(string isoPath, string destination, IProgress<double>? progress = null)
    {
        using var stream = new FileStream(isoPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var descriptor = FindDescriptor(stream);
        Directory.CreateDirectory(destination);
        ExtractDirectory(stream, descriptor.RootLba, descriptor.RootSize, destination,
            descriptor.Joliet, 0, progress);
    }

    private sealed record VolumeDescriptor(long RootLba, int RootSize, bool Joliet);

    private static VolumeDescriptor FindDescriptor(FileStream stream)
    {
        VolumeDescriptor? primary = null;
        VolumeDescriptor? joliet = null;
        for (int sector = 16; sector < 16 + 32; sector++)
        {
            var data = ReadSector(stream, sector);
            if (data[0] == 0 || data[0] == 255) break;
            if (data[0] != 1 && data[0] != 2) continue;
            if (!data.AsSpan(1, 5).SequenceEqual(Encoding.ASCII.GetBytes("CD001"))) continue;

            bool isJoliet = data[0] == 2 &&
                            data[88] == (byte)'%' && data[89] == (byte)'/' && data[90] == (byte)'E';
            var root = data.AsSpan(156, 34);
            long lba = BinaryPrimitives.ReadUInt32LittleEndian(root[2..6]);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(root[10..14]);
            if (isJoliet) joliet = new VolumeDescriptor(lba, size, true);
            else if (data[0] == 1) primary = new VolumeDescriptor(lba, size, false);
        }

        return joliet ?? primary ?? throw new EsoFormatException("ISO 镜像没有可用的卷描述符。");
    }

    private static void ExtractDirectory(FileStream stream, long lba, int size, string destination,
        bool joliet, int depth, IProgress<double>? progress)
    {
        if (depth > 64) throw new EsoFormatException("ISO 目录层级过深。");
        var data = ReadBytes(stream, lba * SectorSize, size);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int position = 0;

        while (position < data.Length)
        {
            int recordLength = data[position];
            if (recordLength == 0)
            {
                position = ((position / SectorSize) + 1) * SectorSize;
                continue;
            }
            if (recordLength < 34 || position + recordLength > data.Length)
                throw new EsoFormatException("ISO 目录记录损坏。");

            int nameLength = data[position + 32];
            if (nameLength <= 0 || position + 33 + nameLength > position + recordLength)
            {
                position = Align(position + 1, SectorSize);
                continue;
            }

            var nameBytes = data.AsSpan(position + 33, nameLength);
            bool isDot = nameLength == 1 && (nameBytes[0] == 0 || nameBytes[0] == 1);
            if (!isDot)
            {
                byte flags = data[position + 25];
                bool isDirectory = (flags & 0x02) != 0;
                if ((flags & 0x80) != 0)
                    throw new EsoFormatException("不支持多重扩展记录（>4GB 文件）。");

                long extent = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 2, 4));
                int entrySize = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 10, 4));
                var rawName = DecodeName(nameBytes, joliet, isDirectory);
                var safeName = UniqueName(PathUtil.SanitizeFileName(rawName), usedNames);
                var target = Path.Combine(destination, safeName);

                if (isDirectory)
                {
                    Directory.CreateDirectory(target);
                    ExtractDirectory(stream, extent, entrySize, target, joliet, depth + 1, progress);
                    ApplyRecordTime(target, data.AsSpan(position + 18, 7), isDirectory: true);
                }
                else
                {
                    using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        CopyExtent(stream, extent, entrySize, output);
                    }
                    ApplyRecordTime(target, data.AsSpan(position + 18, 7), isDirectory: false);
                    if ((flags & 0x01) != 0)
                    {
                        try { File.SetAttributes(target, File.GetAttributes(target) | FileAttributes.Hidden); }
                        catch { }
                    }
                }
                progress?.Report(Math.Min(1d, stream.Position / (double)stream.Length));
            }

            position += recordLength;
        }
    }

    private static string DecodeName(ReadOnlySpan<byte> bytes, bool joliet, bool isDirectory)
    {
        string name;
        if (joliet)
        {
            var chars = new char[(bytes.Length + 1) / 2];
            for (int i = 0; i < chars.Length; i++)
                chars[i] = (char)BinaryPrimitives.ReadUInt16BigEndian(bytes[(i * 2)..]);
            name = new string(chars);
        }
        else
        {
            name = Encoding.ASCII.GetString(bytes);
        }
        int semicolon = name.IndexOf(';');
        if (semicolon >= 0) name = name[..semicolon];
        if (!isDirectory) name = name.TrimEnd('.');
        return name;
    }

    private static string UniqueName(string name, HashSet<string> used)
    {
        if (used.Add(name)) return name;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        int counter = 1;
        while (true)
        {
            var candidate = $"{stem} ({counter}){ext}";
            if (used.Add(candidate)) return candidate;
            counter++;
        }
    }

    private static void CopyExtent(FileStream stream, long lba, int size, FileStream output)
    {
        if (size <= 0) return;
        stream.Seek(lba * SectorSize, SeekOrigin.Begin);
        var buffer = new byte[64 * 1024];
        int remaining = size;
        while (remaining > 0)
        {
            int wanted = Math.Min(buffer.Length, remaining);
            int read = stream.Read(buffer, 0, wanted);
            if (read <= 0) throw new EsoFormatException("ISO 文件数据不完整。");
            output.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    private static byte[] ReadSector(FileStream stream, int sector) => ReadBytes(stream, sector * SectorSize, SectorSize);

    private static byte[] ReadBytes(FileStream stream, long offset, int length)
    {
        var buffer = new byte[length];
        stream.Seek(offset, SeekOrigin.Begin);
        stream.ReadExactly(buffer, 0, length);
        return buffer;
    }

    private static void ApplyRecordTime(string path, ReadOnlySpan<byte> date, bool isDirectory)
    {
        try
        {
            int year = 1900 + date[0];
            var time = new DateTime(Math.Clamp(year, 1900, 2155), Math.Clamp((int)date[1], 1, 12),
                Math.Clamp((int)date[2], 1, 28), Math.Clamp((int)date[3], 0, 23),
                Math.Clamp((int)date[4], 0, 59), Math.Clamp((int)date[5], 0, 59));
            if (isDirectory) Directory.SetLastWriteTime(path, time);
            else File.SetLastWriteTime(path, time);
        }
        catch { }
    }

    private static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
