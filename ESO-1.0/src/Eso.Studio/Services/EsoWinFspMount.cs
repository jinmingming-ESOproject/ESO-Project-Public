using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Eso.Core.Vfs;
using Microsoft.Win32;
using WinFsp.Native;

namespace Eso.Studio.Services;

/// <summary>
/// ESO 虚拟目录的生命周期管理。使用 WinFsp 把按需解密卷挂到 .eso 同级的空文件夹，
/// 不分配盘符，关闭容器时卸载并清理挂载点。
/// </summary>
public sealed class EsoWinFspMount : IVirtualMount
{
    private FileSystemHost? _host;
    private EsoRandomAccessVolume? _volume;
    private EsoCowOverlay? _overlay;
    private bool _disposed;

    private EsoWinFspMount(string mountPath, FileSystemHost host, EsoRandomAccessVolume volume, EsoCowOverlay? overlay)
    {
        MountPath = mountPath;
        _host = host;
        _volume = volume;
        _overlay = overlay;
    }

    public string MountPath { get; }
    public bool IsMounted => _host is not null;
    public string? OverlayPath => _overlay?.RootPath;
    public bool IsWritable => _overlay is not null;

    public static bool IsDriverInstalled()
    {
        if (File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "WinFsp", "bin", "winfsp-x64.dll"))) return true;
        if (File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "WinFsp", "bin", "winfsp-x64.dll"))) return true;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\WinFsp")
                ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WinFsp");
            var dir = key?.GetValue("InstallDir") as string;
            return !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "bin", "winfsp-x64.dll"));
        }
        catch
        {
            return false;
        }
    }

    public static EsoWinFspMount Open(string esoPath, string key, bool enableOverlay = false)
    {
        if (!IsDriverInstalled())
            throw new InvalidOperationException("未检测到 WinFsp 驱动。请先安装 WinFsp 2.x，再重新打开容器。");

        var volume = EsoRandomAccessVolume.Open(esoPath, key);
        EsoCowOverlay? overlay = null;
        try
        {
            var index = Iso9660Index.Build(volume);
            // 是否启用覆盖层由容器头的 FlagIsoWriteLayer 决定，而不是编译期版本。
            if (enableOverlay && volume.Role == Eso.Core.Crypto.EsoKeyRole.Write)
                overlay = EsoCowOverlay.Open(esoPath);

            string mountPath = ResolveMountPath(esoPath);
            if (Directory.Exists(mountPath))
            {
                if (Directory.EnumerateFileSystemEntries(mountPath).Any())
                    throw new IOException("挂载点目录不是空的：" + mountPath);
                Directory.Delete(mountPath);
            }
            var host = new FileSystemHost(new EsoWinFspFileSystem(volume, index, overlay));
            int result = host.Mount(mountPath);
            if (result < 0)
            {
                host.Dispose();
                throw new IOException($"WinFsp 挂载失败（NTSTATUS 0x{result:X8}）。");
            }
            return new EsoWinFspMount(mountPath, host, volume, overlay);
        }
        catch
        {
            volume.Dispose();
            throw;
        }
    }

    public static string ResolveMountPath(string esoPath)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(esoPath)) ?? Environment.CurrentDirectory;
        string stem = Path.GetFileNameWithoutExtension(esoPath);
        if (string.IsNullOrWhiteSpace(stem)) stem = "container";

        for (int i = 0; i < 20; i++)
        {
            string candidate = Path.Combine(directory, stem + ".eso.files" + (i == 0 ? "" : $"-{i}"));
            if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
            if (Directory.Exists(candidate) && !Directory.EnumerateFileSystemEntries(candidate).Any())
                return candidate;
        }

        // 容器目录不可写时退到本地应用数据目录，仍不分配盘符。
        return FallbackMountPath(esoPath);
    }

    private static string FallbackMountPath(string esoPath)
    {
        string fallbackRoot = EsoStudioPaths.MountFallbackDirectory;
        Directory.CreateDirectory(fallbackRoot);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(esoPath)))).Substring(0, 12);
        return Path.Combine(fallbackRoot, "eso-" + hash);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var host = _host;
        _host = null;
        try { host?.Unmount(); } catch { }
        try { host?.Dispose(); } catch { }
        try { _volume?.Dispose(); } catch { }
        _volume = null;

        try
        {
            if (Directory.Exists(MountPath) && !Directory.EnumerateFileSystemEntries(MountPath).Any())
                Directory.Delete(MountPath);
        }
        catch { }
    }
}
