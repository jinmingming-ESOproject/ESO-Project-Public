using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Eso.Core.Format;

namespace Eso.Core.Packing;

/// <summary>
/// 把已解密的 VHD 明文镜像附加为 Windows 虚拟磁盘，并把格式化后的卷挂到
/// .eso 同级的空文件夹（无盘符）。镜像本身由用户在磁盘管理中自行格式化为 NTFS/exFAT。
/// </summary>
public sealed class EsoVirtualDisk : IDisposable
{
    private const uint VirtualDiskAccessAttachRo = 0x00010000;
    private const uint VirtualDiskAccessAttachRw = 0x00020000;
    private const uint AttachVirtualDiskFlagNone = 0x00000000;
    private const uint AttachVirtualDiskFlagReadOnly = 0x00000001;
    private const uint DetachVirtualDiskFlagNone = 0x00000000;
    private const uint OpenVirtualDiskFlagNone = 0x00000000;
    private static readonly Guid MicrosoftVendorId = new("EC984AEC-A0F9-47e9-901F-71415A66345B");

    private IntPtr _handle;
    private readonly HashSet<string> _drivesBefore;
    private bool _disposed;

    private EsoVirtualDisk(string imagePath, bool writable, string mountFolder,
        IntPtr handle, HashSet<string> drivesBefore)
    {
        ImagePath = imagePath;
        IsWritable = writable;
        MountFolder = mountFolder;
        _handle = handle;
        _drivesBefore = drivesBefore;
    }

    public string ImagePath { get; }
    public bool IsWritable { get; }
    public string MountFolder { get; }
    public string VolumeRoot { get; private set; } = "";
    public string DriveLetter { get; private set; } = "";
    public bool NeedsFormat { get; private set; }
    public string StatusMessage { get; private set; } = "";

    public static string ResolveMountFolder(string esoPath)
    {
        string full = Path.GetFullPath(esoPath);
        string directory = Path.GetDirectoryName(full) ?? throw new EsoFormatException("容器路径无效。");
        return Path.Combine(directory, Path.GetFileName(full) + ".files");
    }

    public static EsoVirtualDisk Attach(string imagePath, bool writable, string mountFolder)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("VHD 可写镜像仅支持 Windows。");
        if (!File.Exists(imagePath))
            throw new FileNotFoundException("VHD 明文镜像不存在。", imagePath);

        var drivesBefore = SnapshotDrives();
        bool isVhdx = string.Equals(Path.GetExtension(imagePath), ".vhdx", StringComparison.OrdinalIgnoreCase);
        var storage = new VirtualStorageType
        {
            DeviceId = isVhdx ? 3u : 2u, // 2=VHD, 3=VHDX
            VendorId = MicrosoftVendorId,
        };
        var openParameters = new OpenVirtualDiskParameters { Version = 1, RwDepth = 1 };
        uint access = writable ? VirtualDiskAccessAttachRw : VirtualDiskAccessAttachRo;

        int result = OpenVirtualDisk(ref storage, imagePath, access, OpenVirtualDiskFlagNone,
            ref openParameters, out IntPtr handle);
        if (result != 0)
        {
            throw new IOException(
                $"无法打开 VHD 镜像（Win32 {result}：{new Win32Exception(result).Message}）。" +
                (IsPrivilegeError(result) ? " VHD/VHDX 预览需要以管理员身份运行 ESO Studio。" : ""));
        }

        var attachParameters = new AttachVirtualDiskParameters { Version = 1, Reserved = 0 };
        result = AttachVirtualDisk(handle, IntPtr.Zero,
            writable ? AttachVirtualDiskFlagNone : AttachVirtualDiskFlagReadOnly,
            0, ref attachParameters, IntPtr.Zero);
        if (result != 0)
        {
            CloseHandle(handle);
            throw new IOException(
                $"无法附加 VHD 镜像（Win32 {result}：{new Win32Exception(result).Message}）。" +
                (IsPrivilegeError(result) ? " VHD/VHDX 预览需要以管理员身份运行 ESO Studio。" : ""));
        }

        var disk = new EsoVirtualDisk(imagePath, writable, mountFolder, handle, drivesBefore);
        try
        {
            disk.Refresh();
            return disk;
        }
        catch
        {
            disk.Detach();
            throw;
        }
    }

    /// <summary>用户完成格式化后重新探测卷并挂载文件夹；未格式化时返回 NeedsFormat。</summary>
    public void Refresh()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(EsoVirtualDisk));
        if (!string.IsNullOrEmpty(VolumeRoot) && Directory.Exists(VolumeRoot))
            return;

        string? drive = FindNewDrive();
        if (drive is null)
        {
            DriveLetter = "";
            NeedsFormat = true;
            StatusMessage = "镜像尚未格式化。请打开磁盘管理，把该虚拟磁盘格式化为 NTFS 或 exFAT，然后按 F5 刷新。";
            return;
        }

        DriveLetter = drive;
        try
        {
            var info = new DriveInfo(drive);
            if (!info.IsReady)
            {
                NeedsFormat = true;
                StatusMessage = $"卷 {drive} 尚未格式化。请在资源管理器或磁盘管理中把它格式化为 NTFS/exFAT，然后按 F5 刷新。";
                return;
            }
        }
        catch (IOException)
        {
            NeedsFormat = true;
            StatusMessage = $"卷 {drive} 尚未就绪。请完成格式化后按 F5 刷新。";
            return;
        }

        MountVolumeToFolder(drive);
        NeedsFormat = false;
    }

    private void MountVolumeToFolder(string drive)
    {
        var volumeNameBuffer = new StringBuilder(512);
        if (!GetVolumeNameForVolumeMountPoint(drive + "\\", volumeNameBuffer, 512))
        {
            int error = Marshal.GetLastWin32Error();
            throw new IOException($"无法取得卷 GUID（Win32 {error}）。");
        }
        string volumeName = volumeNameBuffer.ToString();

        if (Directory.Exists(MountFolder))
        {
            if (Directory.EnumerateFileSystemEntries(MountFolder).Any())
                throw new IOException("挂载点目录不是空的：" + MountFolder);
        }
        else
        {
            Directory.CreateDirectory(MountFolder);
        }

        string mountPoint = MountFolder.TrimEnd('\\') + "\\";
        if (!SetVolumeMountPoint(mountPoint, volumeName))
        {
            int error = Marshal.GetLastWin32Error();
            throw new IOException(
                $"无法把卷挂到文件夹（Win32 {error}：{new Win32Exception(error).Message}）。" +
                (error == 5 ? " A 版需要以管理员身份运行 ESO Studio。" : ""));
        }

        VolumeRoot = MountFolder;
        // 文件夹挂载完成后移除盘符，保持“无盘符”的使用方式；失败时保留盘符作为回退路径。
        try
        {
            if (DeleteVolumeMountPoint(drive + "\\")) DriveLetter = "";
        }
        catch { }
        StatusMessage = "已挂载到 " + MountFolder;
    }

    private string? FindNewDrive()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            string name = drive.Name;
            if (!_drivesBefore.Contains(name) && drive.DriveType is DriveType.Fixed or DriveType.Removable)
                return name;
        }
        return null;
    }

    private static HashSet<string> SnapshotDrives()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var drive in DriveInfo.GetDrives()) result.Add(drive.Name);
        }
        catch { }
        return result;
    }

    /// <summary>
    /// 保存前把卷缓存刷到镜像文件，尽量让镜像在不卸载的情况下也可读。
    /// 若底层 VHD/VHDX 驱动仍以独占方式持有文件，EsoVolume 会回退到卸载-保存-重挂。
    /// </summary>
    public void Flush()
    {
        if (string.IsNullOrEmpty(VolumeRoot) || !Directory.Exists(VolumeRoot)) return;
        var volumeNameBuffer = new StringBuilder(512);
        if (!GetVolumeNameForVolumeMountPoint(VolumeRoot.TrimEnd('\\') + "\\", volumeNameBuffer, 512))
            return;
        string volumeName = volumeNameBuffer.ToString();
        IntPtr handle = CreateFile(volumeName, GenericWrite, FileShareReadWrite, IntPtr.Zero,
            OpenExisting, 0, IntPtr.Zero);
        if (handle == IntPtr.Zero) return;
        try { FlushFileBuffers(handle); }
        finally { CloseHandle(handle); }
    }

    public void Unmount()
    {
        if (string.IsNullOrEmpty(VolumeRoot)) return;
        try
        {
            if (DeleteVolumeMountPoint(VolumeRoot.TrimEnd('\\') + "\\"))
            {
                if (Directory.Exists(VolumeRoot) && !Directory.EnumerateFileSystemEntries(VolumeRoot).Any())
                    Directory.Delete(VolumeRoot);
            }
        }
        catch { }
        VolumeRoot = "";
    }

    public void Detach()
    {
        if (_handle == IntPtr.Zero) return;
        try { DetachVirtualDisk(_handle, DetachVirtualDiskFlagNone, 0); } catch { }
        try { CloseHandle(_handle); } catch { }
        _handle = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Unmount(); } catch { }
        try { Detach(); } catch { }
    }

    private static bool IsPrivilegeError(int error) => error is 5 or 1300;

    [StructLayout(LayoutKind.Sequential)]
    private struct VirtualStorageType
    {
        public uint DeviceId;
        public Guid VendorId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenVirtualDiskParameters
    {
        public uint Version;
        public uint RwDepth;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttachVirtualDiskParameters
    {
        public uint Version;
        public uint Reserved;
    }

    [DllImport("virtdisk.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int OpenVirtualDisk(
        ref VirtualStorageType virtualStorageType,
        string path,
        uint virtualDiskAccessMask,
        uint flags,
        ref OpenVirtualDiskParameters parameters,
        out IntPtr handle);

    [DllImport("virtdisk.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int AttachVirtualDisk(
        IntPtr virtualDiskHandle,
        IntPtr securityDescriptor,
        uint flags,
        uint providerSpecificFlags,
        ref AttachVirtualDiskParameters parameters,
        IntPtr overlapped);

    [DllImport("virtdisk.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int DetachVirtualDisk(
        IntPtr virtualDiskHandle,
        uint flags,
        uint providerSpecificFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(
        string volumeMountPoint, StringBuilder volumeName, uint bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetVolumeMountPoint(string volumeMountPoint, string volumeName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteVolumeMountPoint(string volumeMountPoint);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 0x00000001 | 0x00000002;
    private const uint OpenExisting = 3;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(IntPtr handle);
}
