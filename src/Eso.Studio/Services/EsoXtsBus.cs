using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Eso.Studio.Services;

public enum EsoXtsBusState
{
    Healthy,
    Repaired,
    Missing,
    Unhealthy,
    RepairFailed,
}

public sealed record EsoXtsBusResult(EsoXtsBusState State, string Detail)
{
    public bool Usable => State is EsoXtsBusState.Healthy or EsoXtsBusState.Repaired;
}

/// <summary>
/// ESO 的根总线设备 ROOT\SYSTEM\0001 由 Root\EsoXtsPdo 枚举。PnP 可以在
/// CM_Reenumerate_DevNode 或异常卸载后把它留在 CM_PROB_DISABLED_SERVICE
/// （0x20）；此时驱动控制设备仍能 attach，但总线不会枚举任何子 PDO，
/// 因而“挂载成功”却没有任何磁盘。这里在 attach 前检查并恢复该总线。
/// </summary>
public static class EsoXtsBus
{
    public const string InstanceId = @"ROOT\SYSTEM\0001";

    private const uint CmProbDisabledService = 0x00000020;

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

    public static EsoXtsBusResult EnsureHealthy()
    {
        if (!TryGetProblem(out uint problem, out string error))
            return new EsoXtsBusResult(EsoXtsBusState.Missing, error);

        if (problem == 0)
            return new EsoXtsBusResult(EsoXtsBusState.Healthy, "ESO 总线状态正常。");

        if (problem != CmProbDisabledService)
        {
            return new EsoXtsBusResult(
                EsoXtsBusState.Unhealthy,
                $"ESO 总线 {InstanceId} 存在问题 0x{problem:X2}，不是可由本程序自动恢复的 CM_PROB_DISABLED_SERVICE。");
        }

        if (!RestartDevice(out string restartError))
        {
            return new EsoXtsBusResult(
                EsoXtsBusState.RepairFailed,
                "ESO 总线处于 CM_PROB_DISABLED_SERVICE，自动重启失败：" + restartError);
        }

        // pnputil 返回成功并不代表 devnode 已恢复；必须重新查询 problem。
        if (!TryGetProblem(out uint problemAfter, out string recheckError))
        {
            return new EsoXtsBusResult(
                EsoXtsBusState.RepairFailed,
                "ESO 总线重启后无法重新查询状态：" + recheckError);
        }

        if (problemAfter == 0)
        {
            return new EsoXtsBusResult(
                EsoXtsBusState.Repaired,
                "ESO 总线曾处于 CM_PROB_DISABLED_SERVICE，已通过 pnputil /restart-device 恢复。");
        }

        return new EsoXtsBusResult(
            EsoXtsBusState.RepairFailed,
            $"ESO 总线重启后仍存在问题 0x{problemAfter:X2}。");
    }

    private static bool TryGetProblem(out uint problem, out string error)
    {
        problem = 0;
        error = string.Empty;

        int locate = CM_Locate_DevNodeW(out uint devInst, InstanceId, 0);
        if (locate != 0)
        {
            error = $"找不到 ESO 总线 {InstanceId}（CR={locate}）。请重新安装 EsoXtsDisk 驱动。";
            return false;
        }

        int status = CM_Get_DevNode_Status(out _, out problem, devInst, 0);
        if (status != 0)
        {
            error = $"无法查询 ESO 总线 {InstanceId} 状态（CR={status}）。";
            return false;
        }

        return true;
    }

    private static bool RestartDevice(out string error)
    {
        error = string.Empty;
        string pnputil = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
        if (!File.Exists(pnputil))
        {
            error = "找不到 pnputil.exe。";
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo(pnputil, $"/restart-device \"{InstanceId}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                error = "无法启动 pnputil.exe。";
                return false;
            }

            string output = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(30_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                error = "pnputil /restart-device 超时。";
                return false;
            }

            if (process.ExitCode != 0)
            {
                string detail = string.IsNullOrWhiteSpace(stderr) ? output : stderr;
                detail = detail.Trim();
                if (detail.Length > 300)
                    detail = detail[..300];
                error = $"pnputil 退出码 {process.ExitCode}" +
                    (detail.Length == 0 ? "。" : "：" + detail);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
