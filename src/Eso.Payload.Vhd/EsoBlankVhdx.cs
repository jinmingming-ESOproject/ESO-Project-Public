using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Eso.Core.Format;

/// <summary>
/// 通过 Windows virtdisk API 生成动态 VHDX。
/// 不自写 VHDX 的 BAT/元数据（VHDX 结构比 VHD 复杂得多），
/// 由系统虚拟磁盘服务创建，生成后可直接 Attach 并由用户格式化。
/// </summary>
public static class EsoBlankVhdx
{
    public const int MinimumSizeMb = 64;
    /// <summary>VHDX 规范最大 64TB；这里留出 1TB 余量，避免边界值。</summary>
    public const long MaximumSizeMb = 63L * 1024 * 1024;

    private const uint VirtualStorageDeviceVhdx = 3;
    private const uint VirtualDiskAccessCreate = 0x00100000;
    private const uint CreateVirtualDiskFlagNone = 0;
    private static readonly Guid MicrosoftVendorId = new("EC984AEC-A0F9-47e9-901F-71415A66345B");

    public static long CreateDynamic(string path, long sizeMb)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("VHDX 仅支持 Windows。");
        long virtualSize = ValidateSize(sizeMb);
        PreparePath(path);

        var storage = new VirtualStorageType
        {
            DeviceId = VirtualStorageDeviceVhdx,
            VendorId = MicrosoftVendorId,
        };
        var parameters = new CreateVirtualDiskParameters
        {
            Version = 1,
            UniqueId = Guid.Empty,
            MaximumSize = (ulong)virtualSize,
            BlockSizeInBytes = 0, // 由系统选择默认块大小
            SectorSizeInBytes = 512,
            ParentPath = IntPtr.Zero,
            SourcePath = IntPtr.Zero,
        };

        IntPtr handle = IntPtr.Zero;
        int result = CreateVirtualDisk(ref storage, path, VirtualDiskAccessCreate, IntPtr.Zero,
            CreateVirtualDiskFlagNone, 0, ref parameters, IntPtr.Zero, out handle);
        if (handle != IntPtr.Zero)
        {
            try { CloseHandle(handle); } catch { }
        }
        if (result != 0)
        {
            int error = Marshal.GetLastWin32Error();
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            throw new IOException(
                $"无法创建 VHDX（返回 {result}，Win32 {error}：{new Win32Exception(error).Message}）。" +
                (error is 5 or 1300 ? " 创建 VHDX 需要管理员权限。" : ""));
        }

        if (!File.Exists(path))
            throw new IOException("VHDX 创建接口返回成功，但文件不存在：" + path);
        return virtualSize;
    }

    private static long ValidateSize(long sizeMb)
    {
        if (sizeMb < MinimumSizeMb || sizeMb > MaximumSizeMb)
            throw new EsoFormatException($"VHDX 大小必须在 {MinimumSizeMb}–{MaximumSizeMb} MB 之间。");
        long virtualSize = sizeMb * 1024L * 1024L;
        if (virtualSize % (1024L * 1024L) != 0)
            throw new EsoFormatException("VHDX 虚拟大小必须是 1MB 的整数倍。");
        return virtualSize;
    }

    private static void PreparePath(string path)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        if (File.Exists(path)) File.Delete(path);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VirtualStorageType
    {
        public uint DeviceId;
        public Guid VendorId;
    }

    /// <summary>
    /// CREATE_VIRTUAL_DISK_PARAMETERS 的 Version1 联合体。
    /// Version1 的布局与 Version2 不同：没有 PhysicalSectorSizeInBytes /
    /// ParentVirtualStorageType / SourceVirtualStorageType / ResiliencyGuid。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct CreateVirtualDiskParameters
    {
        [FieldOffset(0)] public uint Version;
        [FieldOffset(8)] public Guid UniqueId;
        [FieldOffset(24)] public ulong MaximumSize;
        [FieldOffset(32)] public uint BlockSizeInBytes;
        [FieldOffset(36)] public uint SectorSizeInBytes;
        [FieldOffset(40)] public IntPtr ParentPath;
        [FieldOffset(48)] public IntPtr SourcePath;
    }

    [DllImport("virtdisk.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int CreateVirtualDisk(
        ref VirtualStorageType virtualStorageType,
        string path,
        uint virtualDiskAccessMask,
        IntPtr securityDescriptor,
        uint flags,
        uint providerSpecificFlags,
        ref CreateVirtualDiskParameters parameters,
        IntPtr overlapped,
        out IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
