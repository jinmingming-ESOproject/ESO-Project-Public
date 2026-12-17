using System.Text;
using Eso.Core.Format;

namespace Eso.Core.Vfs;

/// <summary>磁盘目录 ↔ VfsNode 的转换。打包时读取，挂载时写出。</summary>
public static class DiskTree
{
    public const string ReservedDirectory = ".eso";

    public static VfsNode FromDirectory(string root, IProgress<double>? progress = null)
    {
        var info = new DirectoryInfo(root);
        if (!info.Exists) throw new DirectoryNotFoundException($"源目录不存在：{root}");
        var node = VfsNode.NewDirectory(info.Name);
        node.Created = info.CreationTime;
        node.Modified = info.LastWriteTime;
        node.Accessed = info.LastAccessTime;
        node.Attributes = info.Attributes;
        Fill(node, info, progress);
        return node;
    }

    private static void Fill(VfsNode node, DirectoryInfo directory, IProgress<double>? progress)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if (entry.Name.StartsWith('.') && entry.Name.Equals(ReservedDirectory, StringComparison.OrdinalIgnoreCase))
                continue;
            if (entry.LinkTarget is not null) continue; // 跳过符号链接/联接点，避免环
            try
            {
                if (entry is DirectoryInfo dir)
                {
                    var child = VfsNode.NewDirectory(dir.Name);
                    child.Created = dir.CreationTime;
                    child.Modified = dir.LastWriteTime;
                    child.Accessed = dir.LastAccessTime;
                    child.Attributes = dir.Attributes;
                    child.Parent = node;
                    node.Children.Add(child);
                    Fill(child, dir, progress);
                }
                else if (entry is FileInfo file)
                {
                    if (file.Length > int.MaxValue)
                        throw new EsoFormatException($"文件过大（超过 2GB）：{file.FullName}");
                    var child = new VfsNode
                    {
                        Name = file.Name,
                        Content = File.ReadAllBytes(file.FullName),
                        Created = file.CreationTime,
                        Modified = file.LastWriteTime,
                        Accessed = file.LastAccessTime,
                        Attributes = file.Attributes,
                        Parent = node,
                    };
                    node.Children.Add(child);
                }
            }
            catch (UnauthorizedAccessException)
            {
                // 无权限的条目跳过，避免整个打包失败。
            }
        }
    }

    /// <summary>把节点树写出到磁盘（用于宿主挂载工作副本）。</summary>
    public static void Extract(VfsNode root, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var child in root.Children)
            ExtractNode(child, destination);
    }

    private static void ExtractNode(VfsNode node, string parentDirectory)
    {
        var safeName = PathUtil.SanitizeFileName(node.Name);
        var target = Path.Combine(parentDirectory, safeName);
        if (node.IsDirectory)
        {
            Directory.CreateDirectory(target);
            foreach (var child in node.Children) ExtractNode(child, target);
            SetDirectoryMetadata(target, node);
        }
        else
        {
            File.WriteAllBytes(target, node.Content ?? Array.Empty<byte>());
            File.SetCreationTime(target, node.Created);
            File.SetLastWriteTime(target, node.Modified);
            File.SetLastAccessTime(target, node.Accessed);
            try { File.SetAttributes(target, node.Attributes & ~FileAttributes.Directory); }
            catch { /* 某些属性在特定文件系统上不可设置 */ }
        }
    }

    private static void SetDirectoryMetadata(string path, VfsNode node)
    {
        try
        {
            Directory.SetCreationTime(path, node.Created);
            Directory.SetLastWriteTime(path, node.Modified);
            Directory.SetLastAccessTime(path, node.Accessed);
        }
        catch { }
    }
}

public static class PathUtil
{
    private static readonly char[] Invalid = "<>:\"/\\|?*".ToCharArray();

    /// <summary>把卷内路径规范化为 / 分隔、无前导斜杠、拒绝 .. 与盘符。</summary>
    public static string NormalizeVolumePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var replaced = path.Replace('\\', '/').Trim();
        var parts = replaced.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var builder = new StringBuilder();
        foreach (var part in parts)
        {
            if (part == ".") continue;
            if (part == "..") throw new EsoFormatException("路径不能包含 ..。");
            if (part.IndexOf(':') >= 0) throw new EsoFormatException("路径不能包含盘符或冒号。");
            if (builder.Length > 0) builder.Append('/');
            builder.Append(part);
        }
        return builder.ToString().TrimEnd('/');
    }

    /// <summary>把卷内路径解析为磁盘绝对路径，并确保仍位于根目录内。</summary>
    public static string ResolveUnderRoot(string root, string volumePath)
    {
        var normalized = NormalizeVolumePath(volumePath);
        var combined = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootFull = Path.GetFullPath(root);
        if (!combined.Equals(rootFull, StringComparison.OrdinalIgnoreCase) &&
            !combined.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new EsoFormatException("路径越界。");
        return combined;
    }

    public static string SanitizeFileName(string name)
    {
        var cleaned = new string(name.Select(c => Invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim();
        cleaned = cleaned.TrimEnd('.', ' ');
        if (cleaned.Length == 0) cleaned = "_";
        if (cleaned == "." || cleaned == "..") cleaned = "_";
        return cleaned;
    }

    public static string DisplayPath(string volumePath)
        => "\\" + (volumePath ?? "").Replace('/', '\\').TrimStart('\\');

    public static string GetExtension(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot >= 0 ? name[dot..].ToLowerInvariant() : "";
    }
}
