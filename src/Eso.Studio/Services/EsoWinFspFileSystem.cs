using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eso.Core.Vfs;
using WinFsp.Native;

namespace Eso.Studio.Services;

/// <summary>
/// 把按需解密的 ESO 卷暴露成 WinFsp 文件系统。
/// 只读密钥下所有写操作返回“介质受写入保护”；写入密钥下写操作落到
/// <see cref="EsoCowOverlay"/>，基础 ISO 保持不可变，保存时再合并。
/// </summary>
public sealed class EsoWinFspFileSystem : IFileSystem
{
    private static readonly DateTime FallbackTime = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Local);

    private readonly EsoRandomAccessVolume _volume;
    private readonly Iso9660Index _index;
    private readonly EsoCowOverlay? _overlay;
    private readonly ConcurrentDictionary<string, long> _pendingTruncate =
        new(StringComparer.OrdinalIgnoreCase);

    public EsoWinFspFileSystem(EsoRandomAccessVolume volume, Iso9660Index index, EsoCowOverlay? overlay = null)
    {
        _volume = volume;
        _index = index;
        _overlay = overlay;
    }

    private bool Writable => _overlay is not null;

    public bool SynchronousIo => true;

    public int Init(FileSystemHost host)
    {
        host.SectorSize = 4096;
        host.SectorsPerAllocationUnit = 1;
        host.MaxComponentLength = 255;
        host.CasePreservedNames = true;
        host.UnicodeOnDisk = true;
        host.PersistentAcls = false;
        host.FileSystemName = "ESO";
        host.ReadOnlyVolume = !Writable;
        host.PassQueryDirectoryFileName = true;
        return NtStatus.Success;
    }

    public int GetVolumeInfo(out ulong totalSize, out ulong freeSize, out string volumeLabel)
    {
        totalSize = (ulong)Math.Max(0, _volume.Length);
        freeSize = 0;
        if (Writable)
        {
            try
            {
                string root = Path.GetPathRoot(_overlay!.RootPath) ?? "";
                var drive = new DriveInfo(root);
                if (drive.IsReady) freeSize = (ulong)Math.Max(0, drive.AvailableFreeSpace);
            }
            catch { }
        }
        volumeLabel = "ESO";
        return NtStatus.Success;
    }

    public ValueTask<SecurityByNameResult> GetFileSecurityByName(
        string fileName, bool getSecurityDescriptor, CancellationToken ct)
    {
        var entry = FindPath(fileName);
        return entry is null
            ? V(SecurityByNameResult.Error(NtStatus.ObjectNameNotFound))
            : V(SecurityByNameResult.Success(Attributes(entry)));
    }

    public ValueTask<CreateResult> CreateFile(
        string fileName, uint createOptions, uint grantedAccess,
        uint fileAttributes, byte[]? securityDescriptor, ulong allocationSize,
        FileOperationInfo info, CancellationToken ct)
    {
        if (!Writable) return V(CreateResult.Error(NtStatus.MediaWriteProtected));

        bool isDir = (createOptions & 1) != 0;
        string rel = Relative(fileName);
        if (rel.Length == 0) return V(CreateResult.Error(NtStatus.ObjectNameCollision));
        if (FindPath(rel) is not null) return V(CreateResult.Error(NtStatus.ObjectNameCollision));

        string? parent = ParentOf(rel);
        if (parent is not null && FindPath(parent) is not { IsDirectory: true })
            return V(CreateResult.Error(NtStatus.ObjectPathNotFound));

        try
        {
            if (isDir) _overlay!.EnsureDirectory(rel);
            else _overlay!.CreateEmptyFile(rel);
            var entry = OverlayEntry(rel);
            if (entry is null) return V(CreateResult.Error(NtStatus.ObjectNameNotFound));
            info.Context = entry;
            info.IsDirectory = isDir;
            return V(new CreateResult(NtStatus.Success, Info(entry)));
        }
        catch
        {
            return V(CreateResult.Error(NtStatus.InvalidDeviceRequest));
        }
    }

    public ValueTask<CreateResult> OpenFile(
        string fileName, uint createOptions, uint grantedAccess,
        FileOperationInfo info, CancellationToken ct)
    {
        var entry = FindPath(fileName);
        if (entry is null) return V(CreateResult.Error(NtStatus.ObjectNameNotFound));
        info.Context = entry;
        info.IsDirectory = entry.IsDirectory;
        return V(new CreateResult(NtStatus.Success, Info(entry)));
    }

    public ValueTask<FsResult> OverwriteFile(
        uint fileAttributes, bool replaceFileAttributes, ulong allocationSize,
        FileOperationInfo info, CancellationToken ct)
    {
        if (!Writable) return V(FsResult.Error(NtStatus.MediaWriteProtected));
        string rel = RelativeFromInfo(info);
        if (rel.Length == 0) return V(FsResult.Error(NtStatus.ObjectNameNotFound));
        try
        {
            _overlay!.CreateEmptyFile(rel);
            var entry = OverlayEntry(rel);
            info.Context = entry;
            return V(FsResult.Success());
        }
        catch
        {
            return V(FsResult.Error(NtStatus.InvalidDeviceRequest));
        }
    }

    public ValueTask<ReadResult> ReadFile(
        string fileName, Memory<byte> buffer, ulong offset,
        FileOperationInfo info, CancellationToken ct)
    {
        var entry = EntryOf(info, fileName);
        if (entry is null) return V(ReadResult.Error(NtStatus.ObjectNameNotFound));
        if (entry.IsDirectory) return V(ReadResult.Error(NtStatus.InvalidDeviceRequest));

        string rel = Relative(entry.FullPath);
        if (_overlay is not null && _overlay.FileExists(rel))
        {
            try
            {
                using var stream = new FileStream(_overlay.ToDiskPath(rel), FileMode.Open,
                    FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (offset >= (ulong)stream.Length) return V(ReadResult.EndOfFile());
                stream.Seek((long)offset, SeekOrigin.Begin);
                int wanted = (int)Math.Min((ulong)buffer.Length, (ulong)stream.Length - offset);
                int read = stream.Read(buffer.Span[..wanted]);
                return V(read <= 0 ? ReadResult.EndOfFile() : ReadResult.Success((uint)read));
            }
            catch
            {
                return V(ReadResult.Error(NtStatus.InvalidDeviceRequest));
            }
        }

        if (offset >= (ulong)entry.Size) return V(ReadResult.EndOfFile());

        try
        {
            long start = entry.ExtentOffset + (long)offset;
            int wanted = (int)Math.Min((ulong)buffer.Length, (ulong)entry.Size - offset);
            int read = _volume.ReadInto(start, buffer.Span[..wanted]);
            return V(read <= 0 ? ReadResult.EndOfFile() : ReadResult.Success((uint)read));
        }
        catch
        {
            return V(ReadResult.Error(NtStatus.InvalidDeviceRequest));
        }
    }

    public ValueTask<WriteResult> WriteFile(
        string fileName, ReadOnlyMemory<byte> buffer, ulong offset,
        bool writeToEndOfFile, bool constrainedIo,
        FileOperationInfo info, CancellationToken ct)
    {
        if (!Writable) return V(WriteResult.Error(NtStatus.MediaWriteProtected));
        var entry = EntryOf(info, fileName);
        if (entry is null) return V(WriteResult.Error(NtStatus.ObjectNameNotFound));
        if (entry.IsDirectory) return V(WriteResult.Error(NtStatus.InvalidDeviceRequest));

        string rel = Relative(entry.FullPath);
        try
        {
            EnsureWritableFile(rel, entry);
            using var stream = new FileStream(_overlay!.ToDiskPath(rel), FileMode.Open,
                FileAccess.Write, FileShare.Read | FileShare.Delete);
            // WinFsp 对 CREATE_ALWAYS/覆盖写可能传 writeToEndOfFile=true 且 offset=0；
            // 此时必须先截断，否则会在旧内容后面追加，造成“越写越长”。
            if (writeToEndOfFile && offset == 0) stream.SetLength(0);
            long requestedOffset = (long)offset;
            if (!writeToEndOfFile && _pendingTruncate.TryRemove(rel, out long oldLength) &&
                requestedOffset == oldLength && stream.Length == 0)
                requestedOffset = 0;
            long writeOffset = writeToEndOfFile ? stream.Length : requestedOffset;
            int writeLength = buffer.Length;
            if (constrainedIo)
            {
                if (writeOffset >= stream.Length) return V(WriteResult.Success(0, Info(entry)));
                writeLength = (int)Math.Min(writeLength, stream.Length - writeOffset);
            }

            stream.Seek(writeOffset, SeekOrigin.Begin);
            if (writeLength > 0) stream.Write(buffer.Span[..writeLength]);
            var updated = OverlayEntry(rel) ?? entry;
            info.Context = updated;
            return V(WriteResult.Success((uint)Math.Max(0, writeLength), Info(updated)));
        }
        catch
        {
            return V(WriteResult.Error(NtStatus.InvalidDeviceRequest));
        }
    }

    public ValueTask<FsResult> FlushFileBuffers(
        string? fileName, FileOperationInfo info, CancellationToken ct)
        => V(FsResult.Success());

    public ValueTask<FsResult> GetFileInformation(
        string fileName, FileOperationInfo info, CancellationToken ct)
    {
        var entry = EntryOf(info, fileName);
        return entry is null
            ? V(FsResult.Error(NtStatus.ObjectNameNotFound))
            : V(FsResult.Success(Info(entry)));
    }

    public ValueTask<FsResult> SetFileAttributes(
        string fileName, uint fileAttributes, ulong creationTime, ulong lastAccessTime,
        ulong lastWriteTime, ulong changeTime,
        FileOperationInfo info, CancellationToken ct)
    {
        if (!Writable) return V(FsResult.Error(NtStatus.MediaWriteProtected));
        var entry = FindPath(fileName);
        if (entry is null) return V(FsResult.Error(NtStatus.ObjectNameNotFound));
        try
        {
            if (lastWriteTime != 0 && lastWriteTime != ulong.MaxValue && !entry.IsDirectory)
            {
                DateTime time = DateTime.FromFileTimeUtc((long)lastWriteTime).ToLocalTime();
                File.SetLastWriteTime(_overlay!.ToDiskPath(Relative(entry.FullPath)), time);
            }
            return V(FsResult.Success());
        }
        catch
        {
            return V(FsResult.Error(NtStatus.InvalidDeviceRequest));
        }
    }

    public ValueTask<FsResult> SetFileSize(
        string fileName, ulong newSize, bool setAllocationSize,
        FileOperationInfo info, CancellationToken ct)
    {
        if (!Writable) return V(FsResult.Error(NtStatus.MediaWriteProtected));
        var entry = EntryOf(info, fileName);
        if (entry is null) return V(FsResult.Error(NtStatus.ObjectNameNotFound));
        if (entry.IsDirectory) return V(FsResult.Error(NtStatus.InvalidDeviceRequest));

        string rel = Relative(entry.FullPath);
        try
        {
            EnsureWritableFile(rel, entry);
            using var stream = new FileStream(_overlay!.ToDiskPath(rel), FileMode.Open,
                FileAccess.Write, FileShare.Read | FileShare.Delete);
            long oldLength = stream.Length;
            if (newSize == 0 || !setAllocationSize)
            {
                stream.SetLength((long)newSize);
                // Windows 的 CREATE_ALWAYS 路径会先发 SetFileSize(0, allocation=true)，
                // 再以旧 EOF 作为写偏移；记住旧长度，让紧随其后的写从 0 开始。
                if (newSize == 0) _pendingTruncate[rel] = oldLength;
            }
            return V(FsResult.Success());
        }
        catch
        {
            return V(FsResult.Error(NtStatus.InvalidDeviceRequest));
        }
    }

    public ValueTask<DirInfoByNameResult> GetDirInfoByName(
        string dirName, string entryName, FileOperationInfo info, CancellationToken ct)
    {
        string path = Combine(dirName, entryName);
        var entry = FindPath(path);
        return entry is null
            ? V(DirInfoByNameResult.Error(NtStatus.ObjectNameNotFound))
            : V(DirInfoByNameResult.Success(DirInfo(entry)));
    }

    public ValueTask<int> CanDelete(string fileName, FileOperationInfo info, CancellationToken ct)
    {
        if (!Writable) return V(NtStatus.MediaWriteProtected);
        var entry = EntryOf(info, fileName);
        if (entry is null) return V(NtStatus.ObjectNameNotFound);
        if (entry.IsDirectory && MergedChildren(Relative(entry.FullPath)).Count > 0)
            return V(NtStatus.DirectoryNotEmpty);
        return V(NtStatus.Success);
    }

    public ValueTask<int> MoveFile(
        string fileName, string newFileName, bool replaceIfExists,
        FileOperationInfo info, CancellationToken ct)
    {
        if (!Writable) return V(NtStatus.MediaWriteProtected);
        var source = EntryOf(info, fileName);
        if (source is null) return V(NtStatus.ObjectNameNotFound);

        string sourceRel = Relative(source.FullPath);
        string targetRel = Relative(newFileName);
        if (sourceRel.Length == 0 || targetRel.Length == 0) return V(NtStatus.AccessDenied);
        if (sourceRel.Equals(targetRel, StringComparison.OrdinalIgnoreCase)) return V(NtStatus.Success);

        string? targetParent = ParentOf(targetRel);
        if (targetParent is not null && FindPath(targetParent) is not { IsDirectory: true })
            return V(NtStatus.ObjectPathNotFound);

        var existing = FindPath(targetRel);
        if (existing is not null && !replaceIfExists) return V(NtStatus.ObjectNameCollision);
        if (existing is not null) _overlay!.MarkDeleted(targetRel);

        try
        {
            _overlay!.EnsureDirectory(targetParent ?? "");
            if (!source.IsDirectory) _overlay!.EnsureDirectory(targetParent ?? "");

            string sourceDisk = _overlay!.ToDiskPath(sourceRel);
            string targetDisk = _overlay!.ToDiskPath(targetRel);

            // 先把基础 ISO 里的源子树复制到目标，再合并覆盖层里的新增/修改内容。
            if (source.IsDirectory)
            {
                CopyBaseTree(sourceRel, source, targetRel);
                MergeOverlayTree(sourceRel, targetRel);
            }
            else
            {
                if (File.Exists(sourceDisk))
                {
                    File.Copy(sourceDisk, targetDisk, overwrite: true);
                }
                else
                {
                    var baseFile = _index.Find(ToVPath(sourceRel));
                    if (baseFile is null || baseFile.IsDirectory) return V(NtStatus.ObjectNameNotFound);
                    _overlay.CopyFromVolume(targetRel, baseFile, _volume);
                }
            }

            _overlay.MarkDeleted(sourceRel);
            var updated = OverlayEntry(targetRel);
            if (updated is not null) info.Context = updated;
            return V(NtStatus.Success);
        }
        catch
        {
            return V(NtStatus.InvalidDeviceRequest);
        }
    }

    public void Cleanup(string? fileName, FileOperationInfo info, CleanupFlags flags)
    {
        if (!Writable || !flags.HasFlag(CleanupFlags.Delete)) return;
        string rel = RelativeFromInfo(info);
        if (rel.Length == 0) return;
        try { _overlay!.MarkDeleted(rel); } catch { }
    }

    public void Close(FileOperationInfo info) => info.Context = null;

    public ValueTask<ReadDirectoryResult> ReadDirectory(
        string fileName, string? pattern, string? marker,
        nint buffer, uint length,
        FileOperationInfo info, CancellationToken ct)
    {
        var entry = FindPath(fileName);
        if (entry is null) return V(ReadDirectoryResult.Error(NtStatus.ObjectNameNotFound));
        if (!entry.IsDirectory) return V(ReadDirectoryResult.Error(NtStatus.InvalidDeviceRequest));

        string rel = Relative(entry.FullPath);
        var children = MergedChildren(rel)
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        uint transferred = 0;
        foreach (var child in children)
        {
            // 卷根目录的 .eso 是容器索引自身的元数据，不在虚拟目录里显示。
            if (rel.Length == 0 && child.Name.Equals(".eso", StringComparison.OrdinalIgnoreCase))
                continue;
            if (marker is not null &&
                string.Compare(child.Name, marker, StringComparison.OrdinalIgnoreCase) <= 0)
                continue;

            var di = DirInfo(child);
            unsafe
            {
                if (!WinFspFileSystem.AddDirInfo(&di, buffer, length, &transferred))
                    return V(ReadDirectoryResult.Success(transferred));
            }
        }

        unsafe { WinFspFileSystem.EndDirInfo(buffer, length, &transferred); }
        return V(ReadDirectoryResult.Success(transferred));
    }

    public ValueTask<SecurityByNameResult> GetFileSecurityByName(
        string fileName, bool getSecurityDescriptor, FileOperationInfo info, CancellationToken ct)
        => GetFileSecurityByName(fileName, getSecurityDescriptor, ct);

    private IsoEntry? EntryOf(FileOperationInfo info, string? fileName)
        => info.Context as IsoEntry ?? FindPath(fileName);

    private IsoEntry? FindPath(string? path)
        => FindRelative(Relative(path));

    private IsoEntry? FindRelative(string relative)
    {
        if (relative.Length == 0) return _index.Root;
        if (_overlay is not null)
        {
            if (_overlay.IsDeleted(relative)) return null;
            var overlay = OverlayEntry(relative);
            if (overlay is not null) return overlay;
        }
        return _index.Find(ToVPath(relative));
    }

    private IsoEntry? OverlayEntry(string relative)
    {
        if (_overlay is null || relative.Length == 0) return null;
        string full = _overlay.ToDiskPath(relative);
        bool isDir = Directory.Exists(full);
        if (!isDir && !File.Exists(full)) return null;

        DateTime modified;
        long size = 0;
        try
        {
            if (isDir) modified = Directory.GetLastWriteTime(full);
            else
            {
                var info = new FileInfo(full);
                size = info.Length;
                modified = info.LastWriteTime;
            }
        }
        catch
        {
            modified = DateTime.Now;
        }

        return new IsoEntry
        {
            Name = Path.GetFileName(relative.Replace('/', Path.DirectorySeparatorChar)),
            FullPath = ToVPath(relative),
            IsDirectory = isDir,
            Size = isDir ? 0 : size,
            ExtentOffset = -1,
            Modified = modified,
        };
    }

    private List<IsoEntry> MergedChildren(string relative)
    {
        var result = new Dictionary<string, IsoEntry>(StringComparer.OrdinalIgnoreCase);
        var baseDir = _index.Find(ToVPath(relative));
        if (baseDir is { IsDirectory: true })
        {
            foreach (var child in baseDir.Children)
            {
                string childRel = relative.Length == 0 ? child.Name : relative + "/" + child.Name;
                if (_overlay?.IsDeleted(childRel) == true) continue;
                result[child.Name] = child;
            }
        }

        if (_overlay is not null)
        {
            string overlayDir = relative.Length == 0
                ? _overlay.FilesRoot
                : _overlay.ToDiskPath(relative);
            if (Directory.Exists(overlayDir))
            {
                foreach (string childPath in Directory.EnumerateFileSystemEntries(overlayDir))
                {
                    string name = Path.GetFileName(childPath);
                    string childRel = relative.Length == 0 ? name : relative + "/" + name;
                    if (_overlay.IsDeleted(childRel)) continue;
                    var entry = OverlayEntry(childRel);
                    if (entry is not null) result[name] = entry;
                }
            }
        }

        return result.Values.ToList();
    }

    private int ChildCount(string relative) => MergedChildren(relative).Count;

    private void EnsureWritableFile(string relative, IsoEntry entry)
    {
        if (_overlay!.FileExists(relative)) return;
        string? parent = ParentOf(relative);
        if (parent is not null) _overlay.EnsureDirectory(parent);

        var baseEntry = _index.Find(ToVPath(relative));
        if (baseEntry is { IsDirectory: false })
            _overlay.CopyFromVolume(relative, baseEntry, _volume);
        else if (entry.IsDirectory)
            throw new IOException("目标是目录。");
        else
            _overlay.CreateEmptyFile(relative);
    }

    private void CopyBaseTree(string sourceRel, IsoEntry sourceEntry, string targetRel)
    {
        if (sourceEntry.IsDirectory)
        {
            _overlay!.EnsureDirectory(targetRel);
            foreach (var child in sourceEntry.Children)
            {
                string childRel = sourceRel + "/" + child.Name;
                string childTarget = targetRel + "/" + child.Name;
                CopyBaseTree(childRel, child, childTarget);
            }
        }
        else
        {
            var baseEntry = _index.Find(ToVPath(sourceRel));
            if (baseEntry is { IsDirectory: false })
                _overlay!.CopyFromVolume(targetRel, baseEntry, _volume);
        }
    }

    private void MergeOverlayTree(string sourceRel, string targetRel)
    {
        string sourceDir = _overlay!.ToDiskPath(sourceRel);
        if (!Directory.Exists(sourceDir)) return;

        foreach (string sourceChildDir in Directory.EnumerateDirectories(sourceDir))
        {
            string name = Path.GetFileName(sourceChildDir);
            _overlay.EnsureDirectory(targetRel + "/" + name);
            MergeOverlayTree(sourceRel + "/" + name, targetRel + "/" + name);
        }

        foreach (string sourceFile in Directory.EnumerateFiles(sourceDir))
        {
            string name = Path.GetFileName(sourceFile);
            string targetFile = _overlay.ToDiskPath(targetRel + "/" + name);
            string? parent = Path.GetDirectoryName(targetFile);
            if (parent is not null) Directory.CreateDirectory(parent);
            File.Copy(sourceFile, targetFile, overwrite: true);
        }
    }

    private static string Relative(string? path)
    {
        if (path is null) return "";
        try { return PathUtil.NormalizeVolumePath(path); }
        catch { return ""; }
    }

    private static string RelativeFromInfo(FileOperationInfo info)
    {
        if (info.Context is IsoEntry entry) return Relative(entry.FullPath);
        return "";
    }

    private static string? ParentOf(string relative)
    {
        int slash = relative.LastIndexOf('/');
        return slash < 0 ? null : relative[..slash];
    }

    private static string ToVPath(string relative)
        => relative.Length == 0 ? "\\" : "\\" + relative.Replace('/', '\\');

    private static string Combine(string dirName, string entryName)
    {
        string parent = (dirName ?? "\\").Replace('/', '\\').TrimEnd('\\');
        return parent.Length == 0 || parent == "\\" ? "\\" + entryName : parent + "\\" + entryName;
    }

    private static uint Attributes(IsoEntry entry)
        => entry.IsDirectory ? 0x10u : 0x80u;

    private static FspFileInfo Info(IsoEntry entry)
    {
        var time = entry.Modified < FallbackTime ? FallbackTime : entry.Modified;
        ulong ft = (ulong)time.ToFileTimeUtc();
        return new FspFileInfo
        {
            FileAttributes = Attributes(entry),
            FileSize = (ulong)Math.Max(0, entry.Size),
            AllocationSize = (ulong)(entry.IsDirectory ? 0 : Math.Max(4096, ((entry.Size + 4095) / 4096) * 4096)),
            CreationTime = ft,
            LastAccessTime = ft,
            LastWriteTime = ft,
            ChangeTime = ft,
            IndexNumber = (ulong)(entry.FullPath.GetHashCode() & 0x7FFFFFFF),
            HardLinks = 1,
        };
    }

    private static FspDirInfo DirInfo(IsoEntry entry)
    {
        var di = new FspDirInfo { FileInfo = Info(entry) };
        di.SetFileName(entry.IsDirectory ? entry.Name : entry.Name);
        return di;
    }

    private static ValueTask<T> V<T>(T value) => new(value);
}
