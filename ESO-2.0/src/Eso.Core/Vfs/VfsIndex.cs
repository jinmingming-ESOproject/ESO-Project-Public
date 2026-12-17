using System.Text.Json;
using System.Text.Json.Serialization;

namespace Eso.Core.Vfs;

public sealed class VfsIndexEntry
{
    public string Path { get; set; } = "";
    public int Attributes { get; set; }
    public long Created { get; set; }
    public long Modified { get; set; }
    public long Accessed { get; set; }
}

/// <summary>
/// NTFS 式元数据索引：以 JSON 存放在 ISO 的 /.eso/index.json 内。
/// ISO9660 本身只记录目录结构，这里补上创建时间、修改时间、访问时间和文件属性，
/// 使 ESO 卷呈现与 NTFS 文件夹一致的语义（长文件名、大小写不敏感、隐藏/只读属性）。
/// </summary>
public static class VfsIndex
{
    public const string IndexPath = ".eso/index.json";
    public const string IndexFileName = "index.json";
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static byte[] Capture(string rootDirectory)
    {
        var entries = new List<VfsIndexEntry>();
        Walk(rootDirectory, rootDirectory, entries, 0);
        return JsonSerializer.SerializeToUtf8Bytes(entries, Options);
    }

    private static void Walk(string root, string current, List<VfsIndexEntry> entries, int depth)
    {
        if (depth > 64) return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(current))
        {
            var name = Path.GetFileName(entry);
            if (current.Equals(root, StringComparison.OrdinalIgnoreCase) && name.Equals(DiskTree.ReservedDirectory, StringComparison.OrdinalIgnoreCase))
                continue;
            var info = new FileInfo(entry);
            var dir = new DirectoryInfo(entry);
            var relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
            var attributes = dir.Exists ? dir.Attributes : info.Attributes;
            entries.Add(new VfsIndexEntry
            {
                Path = relative,
                Attributes = (int)attributes,
                Created = (dir.Exists ? dir.CreationTimeUtc : info.CreationTimeUtc).Ticks,
                Modified = (dir.Exists ? dir.LastWriteTimeUtc : info.LastWriteTimeUtc).Ticks,
                Accessed = (dir.Exists ? dir.LastAccessTimeUtc : info.LastAccessTimeUtc).Ticks,
            });
            if (dir.Exists) Walk(root, entry, entries, depth + 1);
        }
    }

    public static void Apply(string rootDirectory, byte[] json)
    {
        if (json.Length == 0) return;
        var entries = JsonSerializer.Deserialize<List<VfsIndexEntry>>(json, Options);
        if (entries is null) return;
        foreach (var entry in entries)
        {
            try
            {
                var target = PathUtil.ResolveUnderRoot(rootDirectory, entry.Path);
                if (Directory.Exists(target))
                {
                    var info = new DirectoryInfo(target);
                    info.Attributes = (FileAttributes)entry.Attributes;
                    info.CreationTimeUtc = new DateTime(entry.Created, DateTimeKind.Utc);
                    info.LastWriteTimeUtc = new DateTime(entry.Modified, DateTimeKind.Utc);
                    info.LastAccessTimeUtc = new DateTime(entry.Accessed, DateTimeKind.Utc);
                }
                else if (File.Exists(target))
                {
                    var info = new FileInfo(target);
                    if (entry.Created > 0) info.CreationTimeUtc = new DateTime(entry.Created, DateTimeKind.Utc);
                    if (entry.Modified > 0) info.LastWriteTimeUtc = new DateTime(entry.Modified, DateTimeKind.Utc);
                    if (entry.Accessed > 0) info.LastAccessTimeUtc = new DateTime(entry.Accessed, DateTimeKind.Utc);
                    info.Attributes = (FileAttributes)entry.Attributes;
                }
            }
            catch
            {
                // 元数据应用失败不应阻断挂载。
            }
        }
    }
}
