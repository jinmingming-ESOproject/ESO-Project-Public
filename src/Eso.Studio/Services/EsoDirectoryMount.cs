using System;
using System.IO;
using System.Linq;
using WinFsp.Native;

namespace Eso.Studio.Services;

/// <summary>
/// “完整物化版”的虚拟目录挂载：宿主已把卷解包到本地目录，
/// 这里用可写直通文件系统把该目录挂到 .eso 同级的空文件夹。
/// </summary>
public sealed class EsoDirectoryMount : IVirtualMount
{
    private FileSystemHost? _host;
    private bool _disposed;

    private EsoDirectoryMount(string mountPath, FileSystemHost host, bool writable)
    {
        MountPath = mountPath;
        _host = host;
        IsWritable = writable;
    }

    public string MountPath { get; }
    public bool IsMounted => _host is not null;
    public bool IsWritable { get; }
    public string? OverlayPath => null;

    public static EsoDirectoryMount Open(string esoPath, string volumeRoot, bool writable)
    {
        if (!EsoWinFspMount.IsDriverInstalled())
            throw new InvalidOperationException("未检测到 WinFsp 驱动。请先安装 WinFsp 2.x，再重新打开容器。");
        if (!Directory.Exists(volumeRoot))
            throw new DirectoryNotFoundException("宿主卷目录不存在：" + volumeRoot);

        string mountPath = EsoWinFspMount.ResolveMountPath(esoPath);
        if (Directory.Exists(mountPath))
        {
            if (Directory.EnumerateFileSystemEntries(mountPath).Any())
                throw new IOException("挂载点目录不是空的：" + mountPath);
            Directory.Delete(mountPath);
        }

        var host = new FileSystemHost(new EsoDirectoryFileSystem(volumeRoot, writable));
        int result = host.Mount(mountPath);
        if (result < 0)
        {
            host.Dispose();
            throw new IOException($"WinFsp 挂载失败（NTSTATUS 0x{result:X8}）。");
        }
        return new EsoDirectoryMount(mountPath, host, writable);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var host = _host;
        _host = null;
        try { host?.Unmount(); } catch { }
        try { host?.Dispose(); } catch { }
        try
        {
            if (Directory.Exists(MountPath) && !Directory.EnumerateFileSystemEntries(MountPath).Any())
                Directory.Delete(MountPath);
        }
        catch { }
    }
}
