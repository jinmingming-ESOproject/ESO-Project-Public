using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Eso.Studio.Xts;

namespace Eso.Studio.Services;

public sealed record EsoXtsAttachResult(
    string DevicePath,
    string ContainerPath,
    string? MountRoot,
    bool ReadOnly,
    EsoXtsDiskInfo Info);

/// <summary>
/// 控制设备当前的附加状态。DetachPending 期间子 PDO 仍在等待 PnP 移除，
/// 这个槽不能再次 attach。
/// </summary>
public sealed record EsoXtsDiskState(
    bool MagicValid,
    bool Attached,
    bool KeySet,
    bool DetachPending);

/// <summary>
/// Minimal user-mode client for the EsoXtsDisk control device.  It only
/// attaches/detaches an ESO2/ESO3 block container; file-system browsing is
/// done by Windows after the driver exposes the child disk.
/// </summary>
public static class EsoXtsDiskClient
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x80;
    private const uint FileShareReadWrite = 0x00000003;

    private const uint IoctlDiskQuery = 0x00226400;
    private const uint IoctlDiskAttach = 0x0022E404;
    private const uint IoctlDiskDetach = 0x0022A408;
    private const int QuerySize = 72;
    private const int AttachSize = 588;
    private const uint QueryMagic = 0x5844534B;
    private const uint AttachReadOnly = 1;

    public static bool IsDriverReady => EsoKernelDriver.IsRunning();

    public static async Task<EsoXtsAttachResult> AttachAsync(
        string path,
        EsoXtsDiskInfo info,
        byte[] dek,
        bool readOnly,
        CancellationToken cancellationToken)
    {
        if (!IsDriverReady)
            throw new InvalidOperationException(
                "EsoXtsDisk 内核驱动未运行。请先在“读取保护”中手动启用驱动，再打开 ESO2/ESO3 磁盘。");

        // Windows 可能在之前的 PDO 移除后把根总线留在
        // CM_PROB_DISABLED_SERVICE。此时控制设备仍能 attach，但总线不会
        // 再枚举 child PDO，表现为“挂载成功但没有任何磁盘”。先恢复总线。
        var bus = EsoXtsBus.EnsureHealthy();
        if (!bus.Usable)
            throw new InvalidOperationException(bus.Detail);

        EsoXtsFormatDetector.ValidateKey(info, dek);
        byte[] xtsKey = EsoXtsFormatDetector.DeriveXtsKey(info, dek);
        string fullPath = Path.GetFullPath(path);
        string driverPath = @"\??\" + fullPath;

        var before = GetDriveRoots();
        string devicePath = FindAvailableDevice();
        IntPtr device = OpenDevice(devicePath, GenericRead | GenericWrite);
        bool attached = false;
        try
        {
            Attach(device, driverPath, xtsKey, readOnly);
            attached = true;

            var query = Query(device);
            if (query.Attached != 1 || query.KeySet != 1)
                throw new InvalidOperationException("驱动没有报告 Attached=1 / KeySet=1。");

            // Attached=1 只代表控制设备接受了请求；真正的盘来自总线枚举出的
            // 子 PDO。等待 PnP 把 child 启动，避免把“总线未枚举”误报成
            // “没有格式化卷”。
            var child = EsoXtsPdo.WaitForChild(devicePath, TimeSpan.FromSeconds(8), cancellationToken);
            if (!child.Started)
            {
                var busAfterAttach = EsoXtsBus.EnsureHealthy();
                if (busAfterAttach.State == EsoXtsBusState.Repaired)
                {
                    child = EsoXtsPdo.WaitForChild(
                        devicePath,
                        TimeSpan.FromSeconds(8),
                        cancellationToken);
                }

                if (!child.Started)
                {
                    string busDetail = busAfterAttach.Usable
                        ? "ESO 总线状态正常，但 PnP 没有启动子磁盘。"
                        : busAfterAttach.Detail;
                    throw new InvalidOperationException(
                        (child.Present
                            ? "ESO 子磁盘已被 PnP 创建，但没有进入 Started 状态。"
                            : "驱动已附加，但 PnP 没有创建 ESO 子磁盘。") +
                        busDetail + " 请重试；如果反复失败，请关闭窗口后重启 ESO 总线。");
                }
            }
        }
        catch
        {
            // Attach 已经成功、但 PDO 没有出现时，必须把驱动槽回滚，否则
            // 用户下一次点击挂载会命中一个 Attached=1 的繁忙槽。
            if (attached)
            {
                try { Detach(device); } catch { }
            }
            throw;
        }
        finally
        {
            CloseHandle(device);
        }

        string? mountRoot = await WaitForNewDriveAsync(before, cancellationToken);
        return new EsoXtsAttachResult(devicePath, fullPath, mountRoot, readOnly, info);
    }

    public static void Detach(string devicePath)
    {
        IntPtr device = OpenDevice(devicePath, GenericRead | GenericWrite);
        try
        {
            Detach(device);
        }
        finally
        {
            CloseHandle(device);
        }
    }

    /// <summary>
    /// 查询某个设备槽当前是否仍持有子磁盘。登录任务用它识别“驱动仍在、
    /// 只是卷没有盘符/卷序列号”的已挂载状态，避免重复附加。
    /// </summary>
    public static bool IsAttached(string? devicePath)
    {
        var state = QueryState(devicePath);
        return state is { MagicValid: true, Attached: true, KeySet: true };
    }

    /// <summary>
    /// 返回控制设备状态；设备槽不可打开或 IOCTL 失败时返回 null。
    /// DetachPending 为 true 时表示该槽还在等待 PnP 移除子 PDO。
    /// </summary>
    public static EsoXtsDiskState? QueryState(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath)) return null;
        try
        {
            IntPtr device = OpenDevice(devicePath, GenericRead | GenericWrite);
            try
            {
                var query = Query(device);
                return new EsoXtsDiskState(
                    query.Magic == QueryMagic,
                    query.Attached == 1,
                    query.KeySet == 1,
                    query.DetachPending == 1);
            }
            finally
            {
                CloseHandle(device);
            }
        }
        catch
        {
            return null;
        }
    }

    private static string FindAvailableDevice()
    {
        string[] candidates =
        [
            @"\\.\EsoXtsDisk",
            @"\\.\EsoXtsDisk0",
            @"\\.\EsoXtsDisk1",
            @"\\.\EsoXtsDisk2",
            @"\\.\EsoXtsDisk3",
            @"\\.\EsoXtsDisk4",
            @"\\.\EsoXtsDisk5",
            @"\\.\EsoXtsDisk6",
            @"\\.\EsoXtsDisk7",
        ];

        // 一个槽 detach 后，驱动可能仍在等 PnP 完成子 PDO 移除。这个槽
        // 的 Attached 已经是 0，但 DetachPending 还是 1；直接 attach 会被
        // XdiskAttachLocked 以 STATUS_DEVICE_BUSY 拒绝，所以必须跳过它。
        for (int attempt = 0; attempt < 20; attempt++)
        {
            bool sawPending = false;
            foreach (var candidate in candidates)
            {
                try
                {
                    IntPtr handle = OpenDevice(candidate, GenericRead | GenericWrite);
                    try
                    {
                        var query = Query(handle);
                        if (query.Magic != QueryMagic)
                            continue;
                        if (query.DetachPending == 1)
                        {
                            sawPending = true;
                            continue;
                        }
                        if (query.Attached == 0)
                            return candidate;
                    }
                    finally
                    {
                        CloseHandle(handle);
                    }
                }
                catch
                {
                    // Try the next slot.
                }
            }

            if (!sawPending)
                break;
            Thread.Sleep(250);
        }

        throw new InvalidOperationException(
            "没有可用的 EsoXtsDisk 设备槽（可能 8 个盘都已附加，或仍有设备槽在等待 PDO 卸载）。");
    }

    private static IntPtr OpenDevice(string path, uint access)
    {
        IntPtr handle = CreateFileW(
            path,
            access,
            FileShareReadWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal,
            IntPtr.Zero);
        if (handle == new IntPtr(-1))
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(
                error,
                $"无法打开 {path}（Win32 错误 {error}）。请确认 EsoXtsDisk 驱动正在运行。");
        }
        return handle;
    }

    private static XdiskQuery Query(IntPtr handle)
    {
        byte[] output = new byte[QuerySize];
        uint bytes = 0;
        if (!DeviceIoControl(handle, IoctlDiskQuery, null, 0, output, (uint)output.Length, out bytes, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "IOCTL_XDISK_QUERY 失败。");
        if (bytes < QuerySize)
            throw new InvalidOperationException($"查询只返回 {bytes} 字节。");

        return new XdiskQuery
        {
            Magic = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(0, 4)),
            Version = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(4, 4)),
            Attached = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(8, 4)),
            KeySet = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(12, 4)),
            SectorSize = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(16, 4)),
            ReadOnly = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(20, 4)),
            SectorCount = BinaryPrimitives.ReadUInt64LittleEndian(output.AsSpan(24, 8)),
            PayloadOffset = BinaryPrimitives.ReadUInt64LittleEndian(output.AsSpan(32, 8)),
            ReadCalls = BinaryPrimitives.ReadUInt64LittleEndian(output.AsSpan(40, 8)),
            ReadBytes = BinaryPrimitives.ReadUInt64LittleEndian(output.AsSpan(48, 8)),
            LastStatus = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(56, 4)),
            BusQueries = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(60, 4)),
            DetachPending = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(64, 4)),
            BusQueryCount = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(68, 4)),
        };
    }

    private static void Attach(IntPtr handle, string path, byte[] xtsKey, bool readOnly)
    {
        if (xtsKey.Length != 64)
            throw new ArgumentException("XTS 密钥必须是 64 字节。", nameof(xtsKey));

        byte[] request = new byte[AttachSize];
        byte[] pathBytes = System.Text.Encoding.Unicode.GetBytes(path);
        if (pathBytes.Length > 260 * 2 - 2)
            throw new ArgumentException("ESO2/ESO3 文件路径过长，超过驱动 ABI 的 260 字符限制。", nameof(path));
        pathBytes.CopyTo(request, 0);
        xtsKey.CopyTo(request, 520);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(584, 4), readOnly ? AttachReadOnly : 0u);

        uint bytes = 0;
        if (!DeviceIoControl(handle, IoctlDiskAttach, request, (uint)request.Length, null, 0, out bytes, IntPtr.Zero))
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, $"IOCTL_XDISK_ATTACH 失败（Win32 错误 {error}）。");
        }
    }

    private static void Detach(IntPtr handle)
    {
        uint bytes = 0;
        if (!DeviceIoControl(handle, IoctlDiskDetach, null, 0, null, 0, out bytes, IntPtr.Zero))
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, $"IOCTL_XDISK_DETACH 失败（Win32 错误 {error}）。");
        }
    }

    private static HashSet<string> GetDriveRoots()
    {
        try
        {
            return DriveInfo.GetDrives()
                .Select(d => d.Name.TrimEnd('\\'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static async Task<string?> WaitForNewDriveAsync(
        HashSet<string> before,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 16; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    string root = drive.Name.TrimEnd('\\');
                    if (before.Contains(root)) continue;
                    if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                    if (!drive.IsReady) continue;
                    return root;
                }
            }
            catch
            {
                // The volume may still be arriving; retry.
            }
            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XdiskQuery
    {
        public uint Magic;
        public uint Version;
        public uint Attached;
        public uint KeySet;
        public uint SectorSize;
        public uint ReadOnly;
        public ulong SectorCount;
        public ulong PayloadOffset;
        public ulong ReadCalls;
        public ulong ReadBytes;
        public uint LastStatus;
        public uint BusQueries;
        public uint DetachPending;
        public uint BusQueryCount;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        IntPtr device,
        uint controlCode,
        byte[]? inputBuffer,
        uint inputBufferSize,
        byte[]? outputBuffer,
        uint outputBufferSize,
        out uint bytesReturned,
        IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
