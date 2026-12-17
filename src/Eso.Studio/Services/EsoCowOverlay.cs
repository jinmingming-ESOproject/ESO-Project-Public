using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Eso.Core.Vfs;

namespace Eso.Studio.Services;

/// <summary>
/// WinFsp 虚拟目录的写时复制覆盖层。
///
/// 覆盖层只保存“新增/修改后的完整文件”和“被删除的路径”，基础 ISO 始终不动。
/// 保存容器时由 Studio 把覆盖层同步进宿主卷，再由宿主重建 ISO。
/// 这样即使 Explorer 写入失败或 Studio 崩溃，原 .eso 也不会被破坏。
/// </summary>
public sealed class EsoCowOverlay
{
    private const string FilesFolder = "files";
    private const string DeletedFile = "deleted.txt";

    private readonly HashSet<string> _deleted = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _deletedPath;

    private EsoCowOverlay(string rootPath)
    {
        RootPath = rootPath;
        FilesRoot = Path.Combine(rootPath, FilesFolder);
        _deletedPath = Path.Combine(rootPath, DeletedFile);
        LoadDeleted();
    }

    public string RootPath { get; }
    public string FilesRoot { get; }

    public static EsoCowOverlay Open(string esoPath)
    {
        string root = ResolveRoot(esoPath);
        Directory.CreateDirectory(root);
        var overlay = new EsoCowOverlay(root);
        Directory.CreateDirectory(overlay.FilesRoot);
        return overlay;
    }

    public static string ResolveRoot(string esoPath)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(esoPath)) ?? Environment.CurrentDirectory;
        string stem = Path.GetFileNameWithoutExtension(esoPath);
        if (string.IsNullOrWhiteSpace(stem)) stem = "container";

        string preferred = Path.Combine(directory, stem + ".eso.cow");
        try
        {
            Directory.CreateDirectory(preferred);
            return preferred;
        }
        catch
        {
            string fallbackRoot = EsoStudioPaths.CowFallbackDirectory;
            Directory.CreateDirectory(fallbackRoot);
            string hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    Encoding.UTF8.GetBytes(Path.GetFullPath(esoPath)))).Substring(0, 12);
            string fallback = Path.Combine(fallbackRoot, "eso-" + hash);
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    public bool HasChanges
    {
        get
        {
            if (_deleted.Count > 0) return true;
            if (!Directory.Exists(FilesRoot)) return false;
            return Directory.EnumerateFileSystemEntries(FilesRoot).Any();
        }
    }

    public static void Clear(string rootPath)
    {
        if (!Directory.Exists(rootPath)) return;
        try { Directory.Delete(rootPath, recursive: true); } catch { }
    }

    public string ToDiskPath(string volumePath)
    {
        string relative = PathUtil.NormalizeVolumePath(volumePath);
        return Path.Combine(FilesRoot, relative.Replace('/', Path.DirectorySeparatorChar));
    }

    public bool FileExists(string volumePath) => File.Exists(ToDiskPath(volumePath));
    public bool DirectoryExists(string volumePath) => Directory.Exists(ToDiskPath(volumePath));

    public bool IsDeleted(string volumePath)
    {
        if (_deleted.Count == 0) return false;
        string relative = PathUtil.NormalizeVolumePath(volumePath);
        if (relative.Length == 0) return false;
        foreach (string deleted in _deleted)
        {
            if (relative.Equals(deleted, StringComparison.OrdinalIgnoreCase)) return true;
            if (relative.StartsWith(deleted + "/", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    public void EnsureDirectory(string volumePath)
    {
        string relative = PathUtil.NormalizeVolumePath(volumePath);
        if (relative.Length == 0) return;
        Directory.CreateDirectory(ToDiskPath(relative));
    }

    public void CreateEmptyFile(string volumePath)
    {
        string relative = PathUtil.NormalizeVolumePath(volumePath);
        string full = ToDiskPath(relative);
        string? parent = Path.GetDirectoryName(full);
        if (parent is not null) Directory.CreateDirectory(parent);
        using var stream = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
    }

    public void CopyFromVolume(string volumePath, IsoEntry entry, EsoRandomAccessVolume volume)
    {
        if (entry.IsDirectory)
        {
            EnsureDirectory(volumePath);
            return;
        }

        string relative = PathUtil.NormalizeVolumePath(volumePath);
        string full = ToDiskPath(relative);
        string? parent = Path.GetDirectoryName(full);
        if (parent is not null) Directory.CreateDirectory(parent);

        long remaining = Math.Max(0, entry.Size);
        long position = entry.ExtentOffset;
        using var output = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        var buffer = new byte[(int)Math.Min(4 * 1024 * 1024, Math.Max(1, remaining))];
        while (remaining > 0)
        {
            int wanted = (int)Math.Min(buffer.Length, remaining);
            int read = volume.ReadInto(position, buffer.AsSpan(0, wanted));
            if (read <= 0) break;
            output.Write(buffer, 0, read);
            position += read;
            remaining -= read;
        }
    }

    public void MarkDeleted(string volumePath)
    {
        string relative = PathUtil.NormalizeVolumePath(volumePath);
        if (relative.Length == 0) return;

        string full = ToDiskPath(relative);
        try
        {
            if (Directory.Exists(full)) Directory.Delete(full, recursive: true);
            else if (File.Exists(full)) File.Delete(full);
        }
        catch { }

        if (_deleted.Add(relative)) SaveDeleted();
    }

    public void SaveDeleted()
    {
        Directory.CreateDirectory(RootPath);
        File.WriteAllLines(_deletedPath, _deleted.OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public IEnumerable<string> DeletedPaths => _deleted;

    private void LoadDeleted()
    {
        _deleted.Clear();
        if (!File.Exists(_deletedPath)) return;
        try
        {
            foreach (string line in File.ReadAllLines(_deletedPath, Encoding.UTF8))
            {
                string relative;
                try { relative = PathUtil.NormalizeVolumePath(line); }
                catch { continue; }
                if (relative.Length > 0) _deleted.Add(relative);
            }
        }
        catch { }
    }
}
