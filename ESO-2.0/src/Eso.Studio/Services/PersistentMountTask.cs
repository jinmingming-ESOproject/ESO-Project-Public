using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Eso.Studio.Services;

/// <summary>
/// 管理“登录时恢复挂载”的计划任务。任务以当前用户、最高权限、交互式令牌运行，
/// 只执行 Eso.Studio.exe --persist-mount，不创建常驻服务。
/// </summary>
public static class PersistentMountTask
{
    public const string TaskName = "ESO Studio Persistent Mount";

    private static string ScriptPath => Path.Combine(
        AppContext.BaseDirectory, "tools", "persistent-mount.ps1");

    public static bool EnsureRegistered(out string error)
    {
        return RunScript("Install", out error);
    }

    public static bool Unregister(out string error)
    {
        return RunScript("Uninstall", out error);
    }

    public static bool Query(out string error)
    {
        return RunScript("Status", out error);
    }

    private static bool RunScript(string action, out string error)
    {
        error = string.Empty;
        if (!File.Exists(ScriptPath))
        {
            error = "缺少登录任务脚本：" + ScriptPath;
            return false;
        }

        try
        {
            string exePath = Path.Combine(AppContext.BaseDirectory, "Eso.Studio.exe");
            if (!File.Exists(exePath))
                exePath = Environment.ProcessPath
                    ?? Path.Combine(AppContext.BaseDirectory, "Eso.Studio.exe");
            if (!File.Exists(exePath))
            {
                error = "找不到 Eso.Studio.exe：" + exePath;
                return false;
            }

            var start = new ProcessStartInfo
            {
                FileName = Path.Combine(
                    Environment.SystemDirectory,
                    "WindowsPowerShell",
                    "v1.0",
                    "powershell.exe"),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-ExecutionPolicy");
            start.ArgumentList.Add("Bypass");
            start.ArgumentList.Add("-File");
            start.ArgumentList.Add(ScriptPath);
            start.ArgumentList.Add("-Action");
            start.ArgumentList.Add(action);
            start.ArgumentList.Add("-ExePath");
            start.ArgumentList.Add(exePath);

            using var process = Process.Start(start);
            if (process is null)
            {
                error = "无法启动登录任务脚本。";
                return false;
            }

            string stdout;
            string stderr;
            var stdoutTask = Task.Run(() => process.StandardOutput.ReadToEnd());
            var stderrTask = Task.Run(() => process.StandardError.ReadToEnd());
            if (!process.WaitForExit(30_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                error = "登录任务脚本超时（30 秒）。";
                return false;
            }
            stdout = stdoutTask.GetAwaiter().GetResult();
            stderr = stderrTask.GetAwaiter().GetResult();

            if (process.ExitCode != 0)
            {
                error = FirstNonEmpty(stderr, stdout, $"脚本退出码 {process.ExitCode}。");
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

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }
        return "登录任务脚本失败。";
    }
}
