using System.Runtime.InteropServices;
using System.Text;

namespace Eso.Studio.Services;

public enum EsoXtsPdoState
{
    Removed,
    AlreadyRemoved,
    Pending,
    Failed,
}

public sealed record EsoXtsPdoResult(EsoXtsPdoState State, string Detail);

/// <param name="Present">设备树中能定位到该子 PDO。</param>
/// <param name="Started">PnP 已启动该子 PDO，磁盘栈应已可用。</param>
public sealed record EsoXtsPdoChildState(
    bool Present,
    bool Started,
    string? InstanceId,
    string Detail);

/// <summary>
/// ESO 子磁盘 PDO 的用户态辅助类。
///
/// 重要：子 PDO 的父 devnode 是根总线 ROOT\SYSTEM\0001。不要对这个父节点
/// 调用 CM_Reenumerate_DevNode；实测它会把根总线留在
/// CM_PROB_DISABLED_SERVICE，之后控制设备仍能 attach，但总线不再枚举任何
/// 子磁盘。IOCTL_XDISK_DETACH 已经会发布空 BusRelations，由 PnP 自己完成
/// QUERY_REMOVE/REMOVE；用户态只需要等待 child 消失并确认 DetachPending
/// 归零。
/// </summary>
public static class EsoXtsPdo
{
    private const uint CmLocateDevNodeNormal = 0;
    private const uint DnStarted = 0x00000008;
    private const string ChildFilter = @"ESOBUS\GenDisk\*";
    private const string ChildInstanceBase = "ESO2-273AD783-131";

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(
        out uint devInst,
        string deviceId,
        uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(
        out uint status,
        out uint problemNumber,
        uint devInst,
        uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(
        out uint length,
        string filter,
        uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(
        string filter,
        IntPtr buffer,
        uint bufferLength,
        uint flags);

    /// <summary>
    /// 等待某个设备槽的子 PDO 被 PnP 启动。返回 Started=true 才表示磁盘
    /// 真正的设备栈已经就绪；Attached=1 本身不代表 Windows 能看到盘。
    /// </summary>
    public static EsoXtsPdoChildState WaitForChild(
        string devicePath,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetSlot(devicePath, out int slot))
            return new EsoXtsPdoChildState(false, false, null, "无法从设备槽路径解析 PDO 槽号。");

        string suffix = slot == 0 ? ChildInstanceBase : $"{ChildInstanceBase}-{slot}";
        DateTime deadline = DateTime.UtcNow + timeout;
        bool present = false;
        string? instanceId = null;
        string lastProblem = "子 PDO 尚未出现在设备树。";

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryLocateChild(suffix, out instanceId, out uint childInst))
            {
                present = true;
                int cr = CM_Get_DevNode_Status(out uint status, out uint problem, childInst, 0);
                if (cr == 0 && problem == 0 && (status & DnStarted) != 0)
                    return new EsoXtsPdoChildState(true, true, instanceId, "子 PDO 已启动。");

                lastProblem = cr != 0
                    ? $"子 PDO 状态查询失败（CR={cr}）。"
                    : $"子 PDO 已存在，但尚未启动（problem=0x{problem:X2}，status=0x{status:X8}）。";
            }
            else
            {
                lastProblem = "子 PDO 尚未出现在设备树。";
            }

            cancellationToken.WaitHandle.WaitOne(250);
        }

        return new EsoXtsPdoChildState(present, false, instanceId, lastProblem);
    }

    /// <summary>
    /// 把子 PDO 从设备树移除。只做 detach + 等待 PnP 处理 BusRelations；
    /// 不再对根总线做 CM_Reenumerate_DevNode。
    /// </summary>
    public static EsoXtsPdoResult Remove(string devicePath, TimeSpan timeout)
    {
        if (!TryGetSlot(devicePath, out int slot))
            return new EsoXtsPdoResult(EsoXtsPdoState.Failed, "无法从设备槽路径解析 PDO 槽号。");

        string suffix = slot == 0 ? ChildInstanceBase : $"{ChildInstanceBase}-{slot}";
        bool presentBefore = TryLocateChild(suffix, out _, out _);
        var stateBefore = EsoXtsDiskClient.QueryState(devicePath);
        bool attachedBefore = stateBefore is { Attached: true, KeySet: true };
        bool pendingBefore = stateBefore?.DetachPending == true;

        if (!presentBefore && !attachedBefore && !pendingBefore)
            return new EsoXtsPdoResult(EsoXtsPdoState.AlreadyRemoved, "当前设备树中没有该 PDO。");

        try
        {
            if (attachedBefore && !pendingBefore)
                EsoXtsDiskClient.Detach(devicePath);
        }
        catch (Exception ex)
        {
            return new EsoXtsPdoResult(EsoXtsPdoState.Failed, "驱动 detach 失败：" + ex.Message);
        }

        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            bool childPresent = TryLocateChild(suffix, out _, out _);
            var state = EsoXtsDiskClient.QueryState(devicePath);
            bool attached = state is { Attached: true, KeySet: true };
            bool pending = state?.DetachPending == true;

            if (!childPresent && !attached && !pending)
                return new EsoXtsPdoResult(EsoXtsPdoState.Removed, "detach 后子 PDO 已从设备树移除。");

            if (!childPresent && state is null)
                return new EsoXtsPdoResult(
                    EsoXtsPdoState.Removed,
                    "子 PDO 已不在设备树，驱动槽已不可查询。");

            Thread.Sleep(250);
        }

        return new EsoXtsPdoResult(
            EsoXtsPdoState.Pending,
            "等待 PnP 完成 PDO 移除超时；驱动槽已 detach，可稍后重试。");
    }

    public static bool TryGetSlot(string devicePath, out int slot)
    {
        slot = 0;
        if (string.IsNullOrWhiteSpace(devicePath))
            return false;

        string trimmed = devicePath.TrimEnd('\\');
        int slash = trimmed.LastIndexOf('\\');
        string name = slash >= 0 && slash + 1 < trimmed.Length
            ? trimmed[(slash + 1)..]
            : trimmed;

        const string baseName = "EsoXtsDisk";
        if (name.Equals(baseName, StringComparison.OrdinalIgnoreCase))
            return true;
        if (name.Length > baseName.Length &&
            name.StartsWith(baseName, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(name[baseName.Length..], out int parsed) &&
            parsed is >= 0 and < 8)
        {
            slot = parsed;
            return true;
        }

        return false;
    }

    private static bool TryLocateChild(string suffix, out string? instanceId, out uint devInst)
    {
        instanceId = null;
        devInst = 0;
        foreach (string id in EnumerateChildIds(suffix))
        {
            if (CM_Locate_DevNodeW(out uint candidate, id, CmLocateDevNodeNormal) != 0)
                continue;

            instanceId = id;
            devInst = candidate;
            return true;
        }

        return false;
    }

    private static string[] EnumerateChildIds(string suffix)
    {
        if (CM_Get_Device_ID_List_SizeW(out uint length, ChildFilter, 0) != 0 || length == 0)
            return [];

        IntPtr buffer = Marshal.AllocHGlobal(checked((int)length * 2));
        try
        {
            if (CM_Get_Device_ID_ListW(ChildFilter, buffer, length, 0) != 0)
                return [];

            byte[] bytes = new byte[checked((int)length * 2)];
            Marshal.Copy(buffer, bytes, 0, bytes.Length);
            string target = @"ESOBUS\GenDisk\" + suffix;
            var matches = new List<string>();
            foreach (string raw in Encoding.Unicode.GetString(bytes).Split('\0'))
            {
                string id = raw.Trim();
                if (id.Equals(target, StringComparison.OrdinalIgnoreCase))
                    matches.Add(id);
            }

            return matches.ToArray();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
