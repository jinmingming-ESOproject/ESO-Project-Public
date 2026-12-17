using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using WinFsp.Native;

namespace Eso.Studio.Services;

/// <summary>
/// 把宿主已经物化到本地目录的 ESO 卷暴露成可写 WinFsp 文件系统。
/// 这是“完整物化版”的实现：所有 Explorer 写入直接落到宿主会话目录，
/// 保存时仍由宿主重新打包 ISO。
/// </summary>
public sealed class EsoDirectoryFileSystem : IFileSystem
{
    private static readonly DateTime FallbackTime = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Local);

    private readonly string _root;
    private readonly string _rootWithSeparator;
    private readonly bool _writable;

    public EsoDirectoryFileSystem(string root, bool writable)
    {
        _root = Path.GetFullPath(root);
        _rootWithSeparator = _root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        _writable = writable;
    }

    public bool SynchronousIo => true;

    public int Init(FileSystemHost host)
    {
        host.SectorSize = 4096;
        host.SectorsPerAllocationUnit = 1;
        host.MaxComponentLength = 255;
        host.CasePreservedNames = true;
        host.UnicodeOnDisk = true;
        host.PersistentAcls = false;
        host.FileSystemName = "ESO-W";
        host.ReadOnlyVolume = !_writable;
        host.PassQueryDirectoryFileName = true;
        return NtStatus.Success;
    }

    public int GetVolumeInfo(out ulong totalSize, out ulong freeSize, out string volumeLabel)
    {
        totalSize = 0;
        freeSize = 0;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(_root) ?? "");
            if (drive.IsReady)
            {
                totalSize = (ulong)drive.TotalSize;
                freeSize = (ulong)Math.Max(0, drive.AvailableFreeSpace);
            }
        }
        catch { }
        volumeLabel = "ESO-W";
        return NtStatus.Success;
    }

    public ValueTask<SecurityByNameResult> GetFileSecurityByName(
        string fileName, bool getSecurityDescriptor, CancellationToken ct)
    {
        string? full = Resolve(fileName);
        if (full is null || !Exists(full))
            return V(SecurityByNameResult.Error(NtStatus.ObjectNameNotFound));
        return V(SecurityByNameResult.Success(Attributes(full)));
    }

    public ValueTask<CreateResult> CreateFile(
        string fileName, uint createOptions, uint grantedAccess,
        uint fileAttributes, byte[]? securityDescriptor, ulong allocationSize,
        FileOperationInfo info, CancellationToken ct)
    {
        if (!_writable) return V(CreateResult.Error(NtStatus.MediaWriteProtected));
        string? full = Resolve(fileName);
        if (full is null) return V(CreateResult.Error(NtStatus.AccessDenied));
        if (Exists(full)) return V(CreateResult.Error(NtStatus.ObjectNameCollision));

        string? parent = Path.GetDirectoryName(full);
        if (parent is null || !Directory.Exists(parent))
            return V(CreateResult.Error(NtStatus.ObjectPathNotFound));

        bool isDir = (createOptions & 1) != 0;
        try
        {
            if (isDir) Directory.CreateDirectory(full);
            else using (new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite)) { }
            var entry = FullInfo(full);
            info.Context = full;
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
        string? full = Resolve(fileName);
        if (full is null || !Exists(full))
            return V(CreateResult.Error(NtStatus.ObjectNameNotFound));
        info.Context = full;
        info.IsDirectory = Directory.Exists(full);
        return V(new CreateResult(NtStatus.Success, Info(FullInfo(full))));
    }

    public ValueTask<FsResult> OverwriteFile(
        uint fileAttributes, bool replaceFileAttributes, ulong allocationSize,
        FileOperationInfo info, CancellationToken ct)
    {
        if (!_writable) return V(FsResult.Error(NtStatus.MediaWriteProtected));
        string? full = ContextPath(info);
        if (full is null || !File.Exists(full))
            return V(FsResult.Error(NtStatus.ObjectNameNotFound));
        try
        {
            using (new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { }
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
        string? full = ContextPath(info) ?? Resolve(fileName);
        if (full is null || !File.Exists(full))
            return V(ReadResult.Error(NtStatus.ObjectNameNotFound));
        try
        {
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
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

    public ValueTask<WriteResult> WriteFile(
        string fileName, ReadOnlyMemory<byte> buffer, ulong offset,
        bool writeToEndOfFile, bool constrainedIo,
        FileOperationInfo info, CancellationToken ct)
    {
        if (!_writable) return V(WriteResult.Error(NtStatus.MediaWriteProtected));
        string? full = ContextPath(info) ?? Resolve(fileName);
        if (full is null || !File.Exists(full))
            return V(WriteResult.Error(NtStatus.ObjectNameNotFound));
        try
        {
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Write,
                FileShare.Read | FileShare.Delete);
            long writeOffset = writeToEndOfFile ? stream.Length : (long)offset;
            int writeLength = buffer.Length;
            if (constrainedIo)
            {
                if (writeOffset >= stream.Length) return V(WriteResult.Success(0, Info(FullInfo(full))));
                writeLength = (int)Math.Min(writeLength, stream.Length - writeOffset);
            }

            stream.Seek(writeOffset, SeekOrigin.Begin);
            if (writeLength > 0) stream.Write(buffer.Span[..writeLength]);
            return V(WriteResult.Success((uint)Math.Max(0, writeLength), Info(FullInfo(full))));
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
        string? full = ContextPath(info) ?? Resolve(fileName);
        if (full is null || !Exists(full))
            return V(FsResult.Error(NtStatus.ObjectNameNotFound));
        return V(FsResult.Success(Info(FullInfo(full))));
    }

    public ValueTask<FsResult> SetFileAttributes(
        string fileName, uint fileAttributes, ulong creationTime, ulong lastAccessTime,
        ulong lastWriteTime, ulong changeTime,
        FileOperationInfo info, CancellationToken ct)
    {
        if (!_writable) return V(FsResult.Error(NtStatus.MediaWriteProtected));
        string? full = ContextPath(info) ?? Resolve(fileName);
        if (full is null || !Exists(full))
            return V(FsResult.Error(NtStatus.ObjectNameNotFound));
        try
        {
            if (fileAttributes != 0 && fileAttributes != uint.MaxValue)
                File.SetAttributes(full, (FileAttributes)fileAttributes);
            if (lastWriteTime != 0 && lastWriteTime != ulong.MaxValue)
                File.SetLastWriteTimeUtc(full, DateTime.FromFileTimeUtc((long)lastWriteTime));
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
        if (!_writable) return V(FsResult.Error(NtStatus.MediaWriteProtected));
        string? full = ContextPath(info) ?? Resolve(fileName);
        if (full is null || !File.Exists(full))
            return V(FsResult.Error(NtStatus.ObjectNameNotFound));
        try
        {
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Write,
                FileShare.Read | FileShare.Delete);
            if (!setAllocationSize) stream.SetLength((long)newSize);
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
        string combined = Combine(dirName, entryName);
        string? full = Resolve(combined);
        if (full is null || !Exists(full))
            return V(DirInfoByNameResult.Error(NtStatus.ObjectNameNotFound));
        var di = new FspDirInfo { FileInfo = Info(FullInfo(full)) };
        di.SetFileName(entryName);
        return V(DirInfoByNameResult.Success(di));
    }

    public ValueTask<int> CanDelete(string fileName, FileOperationInfo info, CancellationToken ct)
    {
        if (!_writable) return V(NtStatus.MediaWriteProtected);
        string? full = ContextPath(info) ?? Resolve(fileName);
        if (full is null || !Exists(full)) return V(NtStatus.ObjectNameNotFound);
        if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any())
            return V(NtStatus.DirectoryNotEmpty);
        return V(NtStatus.Success);
    }

    public ValueTask<int> MoveFile(
        string fileName, string newFileName, bool replaceIfExists,
        FileOperationInfo info, CancellationToken ct)
    {
        if (!_writable) return V(NtStatus.MediaWriteProtected);
        string? source = ContextPath(info) ?? Resolve(fileName);
        string? target = Resolve(newFileName);
        if (source is null || target is null || !Exists(source))
            return V(NtStatus.ObjectNameNotFound);
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            return V(NtStatus.Success);

        string? targetParent = Path.GetDirectoryName(target);
        if (targetParent is null || !Directory.Exists(targetParent))
            return V(NtStatus.ObjectPathNotFound);
        if (Exists(target) && !replaceIfExists) return V(NtStatus.ObjectNameCollision);

        try
        {
            if (Directory.Exists(source)) Directory.Move(source, target);
            else File.Move(source, target, overwrite: replaceIfExists);
            info.Context = target;
            return V(NtStatus.Success);
        }
        catch
        {
            return V(NtStatus.InvalidDeviceRequest);
        }
    }

    public void Cleanup(string? fileName, FileOperationInfo info, CleanupFlags flags)
    {
        if (!_writable) return;
        if (!flags.HasFlag(CleanupFlags.Delete)) return;
        string? full = ContextPath(info) ?? Resolve(fileName);
        if (full is null || !Exists(full)) return;
        try
        {
            if (Directory.Exists(full)) Directory.Delete(full, recursive: false);
            else File.Delete(full);
        }
        catch { }
    }

    public void Close(FileOperationInfo info) => info.Context = null;

    public ValueTask<ReadDirectoryResult> ReadDirectory(
        string fileName, string? pattern, string? marker,
        nint buffer, uint length,
        FileOperationInfo info, CancellationToken ct)
    {
        string? full = Resolve(fileName);
        if (full is null || !Directory.Exists(full))
            return V(ReadDirectoryResult.Error(NtStatus.ObjectNameNotFound));

        bool atRoot = string.Equals(full, _root, StringComparison.OrdinalIgnoreCase);
        var children = Directory.EnumerateFileSystemEntries(full)
            .Select(path => Path.GetFileName(path) ?? "")
            .Where(name => name.Length > 0)
            .Where(name => !(atRoot && name.Equals(".eso", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        uint transferred = 0;
        foreach (string name in children)
        {
            if (marker is not null &&
                string.Compare(name, marker, StringComparison.OrdinalIgnoreCase) <= 0)
                continue;

            string child = Path.Combine(full, name);
            var di = new FspDirInfo { FileInfo = Info(FullInfo(child)) };
            di.SetFileName(name);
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

    private string? ContextPath(FileOperationInfo info)
        => info.Context as string;

    private string? Resolve(string? path)
    {
        try
        {
            string relative = (path ?? "").Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
            if (relative.Length > 0 &&
                !relative.Contains(Path.DirectorySeparatorChar) &&
                relative.Equals(".eso", StringComparison.OrdinalIgnoreCase))
                return null;
            string full = Path.GetFullPath(Path.Combine(_root, relative));
            string normalized = full.TrimEnd(Path.DirectorySeparatorChar);
            if (!string.Equals(normalized, _root, StringComparison.OrdinalIgnoreCase) &&
                !normalized.StartsWith(_rootWithSeparator, StringComparison.OrdinalIgnoreCase))
                return null;
            return normalized;
        }
        catch
        {
            return null;
        }
    }

    private static bool Exists(string full)
        => File.Exists(full) || Directory.Exists(full);

    private static string Combine(string dirName, string entryName)
    {
        string parent = (dirName ?? "\\").Replace('/', '\\').TrimEnd('\\');
        return parent.Length == 0 || parent == "\\" ? "\\" + entryName : parent + "\\" + entryName;
    }

    private static FileSystemInfo FullInfo(string full)
        => Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);

    private static uint Attributes(string full)
    {
        try
        {
            var attributes = File.GetAttributes(full);
            return (uint)attributes;
        }
        catch
        {
            return Directory.Exists(full) ? 0x10u : 0x80u;
        }
    }

    private static FspFileInfo Info(FileSystemInfo entry)
    {
        DateTime modified = entry.LastWriteTime;
        if (modified < FallbackTime) modified = FallbackTime;
        ulong ft = (ulong)modified.ToFileTimeUtc();
        bool isDir = entry is DirectoryInfo;
        long size = isDir ? 0 : ((FileInfo)entry).Length;
        return new FspFileInfo
        {
            FileAttributes = (uint)entry.Attributes,
            FileSize = (ulong)Math.Max(0, size),
            AllocationSize = (ulong)(isDir ? 0 : Math.Max(4096, ((size + 4095) / 4096) * 4096)),
            CreationTime = (ulong)entry.CreationTime.ToFileTimeUtc(),
            LastAccessTime = (ulong)entry.LastAccessTime.ToFileTimeUtc(),
            LastWriteTime = ft,
            ChangeTime = ft,
            IndexNumber = (ulong)(entry.FullName.GetHashCode() & 0x7FFFFFFF),
            HardLinks = 1,
        };
    }

    private static ValueTask<T> V<T>(T value) => new(value);
}
