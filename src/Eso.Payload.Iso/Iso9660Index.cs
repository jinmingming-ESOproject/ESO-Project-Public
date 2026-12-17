using System.Text;
using Eso.Core.Format;

namespace Eso.Core.Vfs;

/// <summary>ISO9660 目录项。路径统一使用反斜杠，根路径为 "\"。</summary>
public sealed class IsoEntry
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDirectory { get; init; }
    public long Size { get; init; }
    public long ExtentOffset { get; init; }
    public DateTime Modified { get; init; } = DateTime.Now;
    public IsoEntry? Parent { get; init; }
    public List<IsoEntry> Children { get; } = new();
}

/// <summary>
/// 直接从 ESO 的按需解密视图读取 ISO9660 的卷描述符与目录记录，
/// 只建立元数据索引，不把 ISO 解包到临时目录。
/// </summary>
public sealed class Iso9660Index
{
    private const int SectorSize = 2048;
    private readonly Dictionary<string, IsoEntry> _byPath = new(StringComparer.OrdinalIgnoreCase);

    private Iso9660Index(IsoEntry root) { Root = root; }

    public IsoEntry Root { get; }
    public int Count => _byPath.Count;

    public static Iso9660Index Build(EsoRandomAccessVolume volume)
    {
        if (volume.Length < 17L * SectorSize)
            throw new EsoFormatException("ISO 载荷过小，缺少卷描述符。");

        bool joliet = false;
        byte[]? descriptor = null;
        int rootOffset = 156;
        for (int sector = 16; sector < 48; sector++)
        {
            var bytes = volume.ReadBytes((long)sector * SectorSize, SectorSize);
            if (bytes.Length < SectorSize) break;
            if (bytes[0] != 1 && bytes[0] != 2 && bytes[0] != 255) continue;
            if (Encoding.ASCII.GetString(bytes, 1, 5) != "CD001") continue;
            if (bytes[0] == 255) break;
            if (bytes[0] == 2 && bytes.Length > 90 &&
                bytes[88] == 0x25 && bytes[89] == 0x2F &&
                (bytes[90] == 0x40 || bytes[90] == 0x43 || bytes[90] == 0x45))
            {
                joliet = true;
                descriptor = bytes;
                continue;
            }
            if (bytes[0] == 1 && descriptor is null)
            {
                descriptor = bytes;
                joliet = false;
            }
        }

        if (descriptor is null)
            throw new EsoFormatException("没有找到 ISO9660 主卷描述符。");

        int rootLength = descriptor[rootOffset];
        if (rootLength < 34 || rootOffset + rootLength > descriptor.Length)
            throw new EsoFormatException($"根目录记录损坏（长度={rootLength}，描述符类型={descriptor[0]}）。");

        long rootLba = ReadBothEndian32(descriptor, rootOffset + 2);
        long rootSize = ReadBothEndian32(descriptor, rootOffset + 10);
        if (rootLba <= 0 || rootSize <= 0)
            throw new EsoFormatException("根目录位置无效。");

        var root = new IsoEntry
        {
            Name = "\\",
            FullPath = "\\",
            IsDirectory = true,
            Size = rootSize,
            ExtentOffset = rootLba * SectorSize,
            Modified = ReadRecordTime(descriptor, rootOffset),
        };
        var index = new Iso9660Index(root);
        index._byPath[root.FullPath] = root;
        index.ParseDirectory(volume, root, joliet, 0);
        return index;
    }

    public IsoEntry? Find(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == "\\") return Root;
        string normalized = path.Replace('/', '\\').Trim('\\');
        return _byPath.TryGetValue("\\" + normalized, out var entry) ? entry : null;
    }

    private void ParseDirectory(EsoRandomAccessVolume volume, IsoEntry directory, bool joliet, int depth)
    {
        if (depth > 64) throw new EsoFormatException("ISO 目录层级过深，可能存在环。");
        if (directory.Size <= 0) return;
        long readSize = Math.Min(directory.Size, 64L * 1024 * 1024);
        var data = volume.ReadBytes(directory.ExtentOffset, (int)readSize);
        int pos = 0;
        while (pos < data.Length)
        {
            int length = data[pos];
            if (length == 0)
            {
                pos = (pos / SectorSize + 1) * SectorSize;
                continue;
            }
            if (length < 34 || pos + length > data.Length) break;

            int flags = data[pos + 25];
            long lba = ReadBothEndian32(data, pos + 2);
            long size = ReadBothEndian32(data, pos + 10);
            int nameLength = data[pos + 32];
            if (nameLength <= 0 || pos + 33 + nameLength > data.Length) break;
            if ((flags & 0x80) != 0)
                throw new EsoFormatException("暂不支持多重扩展记录（多段文件）。");

            string rawName = DecodeName(data.AsSpan(pos + 33, nameLength), joliet);
            int version = rawName.IndexOf(';');
            if (version >= 0) rawName = rawName[..version];
            rawName = rawName.TrimEnd('\0');
            bool isDot = (nameLength == 1 && data[pos + 33] <= 1) || rawName is "." or "..";
            bool isDir = (flags & 0x02) != 0;

            if (!isDot && rawName.Length > 0)
            {
                string fullPath = directory.FullPath == "\\"
                    ? "\\" + rawName
                    : directory.FullPath + "\\" + rawName;
                if (!_byPath.ContainsKey(fullPath))
                {
                    var entry = new IsoEntry
                    {
                        Name = rawName,
                        FullPath = fullPath,
                        IsDirectory = isDir,
                        Size = size,
                        ExtentOffset = lba * SectorSize,
                        Modified = ReadRecordTime(data, pos),
                        Parent = directory,
                    };
                    directory.Children.Add(entry);
                    _byPath[fullPath] = entry;
                    if (isDir && lba > 0 && size > 0)
                        ParseDirectory(volume, entry, joliet, depth + 1);
                }
            }
            pos += length;
        }

        directory.Children.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
    }

    private static string DecodeName(ReadOnlySpan<byte> bytes, bool joliet)
    {
        if (joliet)
            return Encoding.BigEndianUnicode.GetString(bytes);
        return Encoding.ASCII.GetString(bytes);
    }

    private static long ReadBothEndian32(byte[] data, int offset)
        => BitConverter.ToInt32(data, offset); // 小端值在两种 ISO 字节序中均可读

    private static DateTime ReadRecordTime(byte[] data, int offset)
    {
        try
        {
            int at = offset + 18;
            int year = data[at] + 1900;
            int month = data[at + 1];
            int day = data[at + 2];
            int hour = data[at + 3];
            int minute = data[at + 4];
            int second = data[at + 5];
            if (month is < 1 or > 12 || day is < 1 or > 31 ||
                hour > 23 || minute > 59 || second > 59) return DateTime.Now;
            return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local);
        }
        catch
        {
            return DateTime.Now;
        }
    }
}
