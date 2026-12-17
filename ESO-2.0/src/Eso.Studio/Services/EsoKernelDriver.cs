using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Eso.Studio.Services;

/// <summary>
/// 检测 ESO 内核驱动是否已注册、是否正在运行，并提供启动类型、签名和测试模式识别。
/// 没有驱动时软件仍可浏览/提取容器，只是内核级功能不可用，界面按受限模式提示。
/// </summary>
public static class EsoKernelDriver
{
    private const string PrimaryServiceName = "EsoXtsDisk";
    private const string LegacyServiceName = "EsoDisk";
    private const string ControlDevicePath = @"\\.\EsoXtsDisk";

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceRunning = 0x00000004;

    public static bool IsServiceRegistered => FindServiceName() is not null;

    public static bool IsInstalled()
    {
        try
        {
            var serviceName = FindServiceName();
            if (serviceName is null) return false;

            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\" + serviceName);
            if (key is null) return false;
            var imagePath = key.GetValue("ImagePath") as string;
            if (string.IsNullOrWhiteSpace(imagePath)) return false;
            var fileName = Path.GetFileName(imagePath.Replace('/', '\\'));
            if (string.IsNullOrWhiteSpace(fileName)) return false;
            return File.Exists(Path.Combine(Environment.SystemDirectory, "drivers", fileName));
        }
        catch
        {
            return false;
        }
    }

    public static bool IsRunning()
    {
        if (!IsInstalled()) return false;

        var serviceName = FindServiceName();
        if (serviceName is null) return false;

        try
        {
            var scm = OpenSCManager(null, null, ScManagerConnect);
            if (scm == IntPtr.Zero) return TryOpenControlDevice();

            try
            {
                var service = OpenService(scm, serviceName, ServiceQueryStatus);
                if (service == IntPtr.Zero) return TryOpenControlDevice();

                try
                {
                    if (!QueryServiceStatus(service, out var status)) return false;
                    return status.dwCurrentState == ServiceRunning;
                }
                finally
                {
                    CloseServiceHandle(service);
                }
            }
            finally
            {
                CloseServiceHandle(scm);
            }
        }
        catch
        {
            return TryOpenControlDevice();
        }
    }

    public static string StatusText()
    {
        if (!IsInstalled())
        {
            return IsServiceRegistered
                ? "内核驱动：服务已注册但驱动文件缺失（功能受限）"
                : "内核驱动：未安装（功能受限）";
        }
        return IsRunning()
            ? "内核驱动：运行中"
            : "内核驱动：已安装但未运行（功能受限）";
    }

    /// <summary>读取服务、文件、签名、测试模式和 Secure Boot 的状态，供驱动管理页展示。</summary>
    public static DriverInspection Inspect()
    {
        var info = new DriverInspection();
        try
        {
            info.ServiceName = FindServiceName() ?? PrimaryServiceName;
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\" + info.ServiceName);
            info.ServiceRegistered = key is not null;
            if (key is not null)
            {
                info.ImagePath = key.GetValue("ImagePath") as string ?? "";
                info.StartType = key.GetValue("Start") is int start ? start : -1;
                info.MarkedForDeletion = key.GetValue("DeleteFlag") is int deleteFlag && deleteFlag != 0;
                info.StartTypeLabel = StartTypeLabel(info.StartType);
            }

            info.DriverPath = ResolveDriverPath(info.ImagePath);
            info.FileExists = !string.IsNullOrWhiteSpace(info.DriverPath) && File.Exists(info.DriverPath);
            info.Installed = info.ServiceRegistered && info.FileExists;
            info.Running = info.Installed && IsRunning();
            if (info.FileExists)
            {
                try
                {
                    var version = FileVersionInfo.GetVersionInfo(info.DriverPath);
                    info.FileVersion = version.FileVersion ?? "未知";
                }
                catch
                {
                    info.FileVersion = "未知";
                }
                info.Signature = ReadSignature(info.DriverPath);
            }

            var bcd = RunTool(System32Tool("bcdedit.exe"), "/enum", "{current}");
            if (bcd.ExitCode == 0)
            {
                info.TestSigningEnabled = Regex.IsMatch(
                    bcd.Output,
                    @"(?im)^\s*testsigning\s+Yes\b");
                info.DebugModeEnabled = Regex.IsMatch(
                    bcd.Output,
                    @"(?im)^\s*(debug|debugtype|debugport)\s+");
            }
            else
            {
                info.BcdEditError = ShortError(bcd.Output, bcd.ExitCode);
            }

            info.TestSigningActive = ReadTestSigningActive();
            info.SecureBootEnabled = ReadSecureBoot();
            info.Elevated = IsElevated;
            info.StatusText = BuildStatusText(info);
            return info;
        }
        catch (Exception ex)
        {
            info.Error = ex.Message;
            info.StatusText = "内核驱动：无法识别（" + ex.Message + "）";
            return info;
        }
    }

    public static bool SetStartType(int startType, out string error)
    {
        error = string.Empty;
        if (startType is < 1 or > 4)
        {
            error = "启动类型必须是系统启动、自动、手动或禁用之一。";
            return false;
        }

        var serviceName = FindServiceName() ?? PrimaryServiceName;
        var result = RunTool(System32Tool("sc.exe"), "config", serviceName, "start=", StartTypeArgument(startType));
        if (result.ExitCode == 0) return true;
        error = result.Output.Contains("1072", StringComparison.Ordinal)
            ? "服务已标记删除（1072）。重启后服务会消失，请重新安装驱动；当前不能修改启动类型。"
            : ShortError(result.Output, result.ExitCode);
        return false;
    }

    public static bool StartDriver(out string error)
    {
        error = string.Empty;
        var serviceName = FindServiceName() ?? PrimaryServiceName;
        var result = RunTool(System32Tool("sc.exe"), "start", serviceName);
        if (result.ExitCode == 0 || result.ExitCode == 1056) return true;
        error = result.Output.Contains("1072", StringComparison.Ordinal)
            ? "服务已标记删除（1072）。重启后重新安装驱动；当前不能启动。"
            : ShortError(result.Output, result.ExitCode);
        return false;
    }

    public static bool StopDriver(out string error)
    {
        error = string.Empty;
        var serviceName = FindServiceName() ?? PrimaryServiceName;
        var result = RunTool(System32Tool("sc.exe"), "stop", serviceName);
        if (result.ExitCode == 0 || result.ExitCode == 1062) return true;
        error = result.Output.Contains("1052", StringComparison.Ordinal)
            ? "驱动没有提供停止控制（1052），不能热停止。请把启动类型设为“禁用”，重启后再卸载或安装/修复；已挂载磁盘会随重启断开。"
            : ShortError(result.Output, result.ExitCode);
        return false;
    }

    public static bool SetTestSigning(bool enabled, out string error)
    {
        error = string.Empty;
        var result = RunTool(
            System32Tool("bcdedit.exe"), "/set", "{current}", "testsigning", enabled ? "on" : "off");
        if (result.ExitCode == 0) return true;
        error = ShortError(result.Output, result.ExitCode);
        return false;
    }

    public static bool SetDebugMode(bool enabled, out string error)
    {
        error = string.Empty;
        var result = RunTool(
            System32Tool("bcdedit.exe"), "/set", "{current}", "debug", enabled ? "on" : "off");
        if (result.ExitCode == 0) return true;
        error = ShortError(result.Output, result.ExitCode);
        return false;
    }

    public static bool TryInstallDriver(out string error)
    {
        error = string.Empty;
        string script = DriverInstallScriptPath;
        if (!File.Exists(script))
        {
            error = "找不到驱动安装脚本：" + script;
            return false;
        }

        string powershell = PowerShellPath;
        if (!File.Exists(powershell)) powershell = "powershell.exe";

        try
        {
            EsoStudioPaths.EnsureLogDirectory();
            try { File.Delete(DriverInstallLogPath); } catch { }
            var start = new ProcessStartInfo
            {
                FileName = powershell,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" +
                    script + "\" -LogPath \"" + DriverInstallLogPath + "\"",
            };

            using var process = Process.Start(start);
            if (process is null)
            {
                error = "无法启动驱动安装程序。";
                return false;
            }
            if (!process.WaitForExit(300_000))
            {
                try { process.Kill(true); } catch { }
                error = "驱动安装脚本超过 5 分钟未结束，已终止。";
                return false;
            }
            if (process.ExitCode == 0) return true;
            error = $"驱动安装脚本退出码 {process.ExitCode}。" + ReadInstallLogTail();
            return false;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            error = "已取消 UAC 授权，驱动未安装。";
            return false;
        }
        catch (Exception ex)
        {
            error = "驱动安装失败：" + ex.Message;
            return false;
        }
    }

    public static string DriverInstallLogPath => EsoStudioPaths.DriverInstallLogFile;

    private static string ReadInstallLogTail()
    {
        try
        {
            if (!File.Exists(DriverInstallLogPath)) return string.Empty;
            var lines = File.ReadAllLines(DriverInstallLogPath);
            var tail = lines.Skip(Math.Max(0, lines.Length - 8)).ToArray();
            string text = string.Join(Environment.NewLine, tail).Trim();
            return text.Length == 0 ? string.Empty : Environment.NewLine + text;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static string DriverInstallScriptPath => Path.Combine(
        AppContext.BaseDirectory, "driver", "xts", "install-xts-driver.ps1");

    public static bool IsElevated
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity)
                    .IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    private static string BuildStatusText(DriverInspection info)
    {
        if (info.MarkedForDeletion)
        {
            return info.Running
                ? "内核驱动：运行中（服务已标记删除，重启后消失，需要重新安装）"
                : "内核驱动：服务已标记删除（重启后消失，需要重新安装）";
        }
        if (!info.ServiceRegistered) return "内核驱动：未安装（功能受限）";
        if (!info.FileExists) return "内核驱动：服务已注册但驱动文件缺失（功能受限）";
        return info.Running
            ? "内核驱动：运行中"
            : "内核驱动：已安装但未运行（功能受限）";
    }

    private static string ResolveDriverPath(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return "";
        string normalized = imagePath.Replace('/', '\\').Trim();
        if (normalized.StartsWith("\"") && normalized.EndsWith("\""))
            normalized = normalized[1..^1];
        const string systemRootPrefix = @"\SystemRoot\";
        if (normalized.StartsWith(systemRootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return Path.Combine(windows, normalized[systemRootPrefix.Length..]);
        }
        if (Path.IsPathRooted(normalized)) return normalized;
        return Path.Combine(Environment.SystemDirectory, "drivers", Path.GetFileName(normalized));
    }

    private static DriverSignatureInfo ReadSignature(string path)
    {
        var signature = new DriverSignatureInfo();
        try
        {
            string escaped = path.Replace("'", "''");
            string script =
                "$s=Get-AuthenticodeSignature -LiteralPath '" + escaped + "';" +
                "[pscustomobject]@{Status=[string]$s.Status;Message=[string]$s.StatusMessage;" +
                "Subject=[string]$s.SignerCertificate.Subject;Issuer=[string]$s.SignerCertificate.Issuer;" +
                "Thumbprint=[string]$s.SignerCertificate.Thumbprint}|ConvertTo-Json -Compress";
            var result = RunTool(
                PowerShellPath, "-NoProfile", "-NonInteractive",
                "-ExecutionPolicy", "Bypass", "-Command", script);
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output))
            {
                signature.Present = false;
                signature.Status = "Unknown";
                signature.StatusLabel = "无法验证";
                signature.Message = ShortError(result.Output, result.ExitCode);
                return signature;
            }

            using var document = JsonDocument.Parse(result.Output.Trim());
            var root = document.RootElement;
            signature.Present = TryString(root, "Status") is not "NotSigned";
            signature.Status = TryString(root, "Status");
            signature.Message = TryString(root, "Message");
            signature.Subject = TryString(root, "Subject");
            signature.Issuer = TryString(root, "Issuer");
            signature.Thumbprint = TryString(root, "Thumbprint");
            signature.SelfSigned =
                !string.IsNullOrWhiteSpace(signature.Subject) &&
                !string.IsNullOrWhiteSpace(signature.Issuer) &&
                signature.Subject.Equals(signature.Issuer, StringComparison.OrdinalIgnoreCase);
            signature.TestCertificate =
                signature.Subject.Contains("ESO XTS Lab Driver", StringComparison.OrdinalIgnoreCase) ||
                signature.Issuer.Contains("ESO XTS Lab Driver", StringComparison.OrdinalIgnoreCase) ||
                signature.Subject.Contains("ESO Studio Local Driver", StringComparison.OrdinalIgnoreCase) ||
                signature.Issuer.Contains("ESO Studio Local Driver", StringComparison.OrdinalIgnoreCase);
            signature.StatusLabel = SignatureStatusLabel(signature.Status);
            return signature;
        }
        catch (Exception ex)
        {
            signature.Present = false;
            signature.Status = "Unknown";
            signature.StatusLabel = "无法验证";
            signature.Message = ex.Message;
            return signature;
        }
    }

    private static string TryString(JsonElement element, string name)
        => element.TryGetProperty(name, out var property) &&
           property.ValueKind is JsonValueKind.String
            ? property.GetString() ?? ""
            : "";

    private static bool ReadSecureBoot()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            return key?.GetValue("UEFISecureBootEnabled") is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    private const int SystemCodeIntegrityInformationClass = 103;
    private const int CodeIntegrityOptionTestSign = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemCodeIntegrityInformation
    {
        public int Length;
        public int CodeIntegrityOptions;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(
        int informationClass,
        IntPtr information,
        int informationLength,
        out int returnLength);

    /// <summary>
    /// 读取“当前这次启动是否真的处于测试签名模式”。bcdedit 里的 testsigning Yes
    /// 只表示下一次启动的配置，设置后尚未重启时不能据此放行驱动安装。
    /// </summary>
    private static bool ReadTestSigningActive()
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            var info = new SystemCodeIntegrityInformation
            {
                Length = Marshal.SizeOf<SystemCodeIntegrityInformation>(),
            };
            buffer = Marshal.AllocHGlobal(info.Length);
            Marshal.StructureToPtr(info, buffer, false);
            int status = NtQuerySystemInformation(
                SystemCodeIntegrityInformationClass,
                buffer,
                info.Length,
                out _);
            if (status != 0) return false;
            info = Marshal.PtrToStructure<SystemCodeIntegrityInformation>(buffer);
            return (info.CodeIntegrityOptions & CodeIntegrityOptionTestSign) != 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
        }
    }

    private static string SignatureStatusLabel(string status) => status switch
    {
        "Valid" => "有效（证书链通过）",
        "NotSigned" => "未签名",
        "HashMismatch" => "哈希不匹配",
        "NotTrusted" => "证书不受信任",
        "UnknownError" => "无法验证",
        "Unknown" => "无法验证",
        _ => string.IsNullOrWhiteSpace(status) ? "未知" : status,
    };

    private static string StartTypeLabel(int startType) => startType switch
    {
        0 => "Boot（最早加载）",
        1 => "系统启动（System）",
        2 => "自动（Auto）",
        3 => "手动（Demand）",
        4 => "禁用（Disabled）",
        _ => "未知",
    };

    private static string StartTypeArgument(int startType) => startType switch
    {
        1 => "system",
        2 => "auto",
        3 => "demand",
        4 => "disabled",
        _ => "demand",
    };

    private static string ShortError(string output, int exitCode)
    {
        string trimmed = (output ?? "").Trim();
        if (trimmed.Length > 220) trimmed = trimmed[..220] + "…";
        return string.IsNullOrWhiteSpace(trimmed)
            ? "命令退出码 " + exitCode
            : trimmed;
    }

    private static string System32Tool(string fileName) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System), fileName);

    private static string PowerShellPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System),
        "WindowsPowerShell", "v1.0", "powershell.exe");

    private static (int ExitCode, string Output) RunTool(string fileName, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return (-1, "无法启动 " + fileName);
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, (stdout + Environment.NewLine + stderr).Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private static string? FindServiceName()
    {
        foreach (var name in new[] { PrimaryServiceName, LegacyServiceName })
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\" + name);
            if (key is not null) return name;
        }

        return null;
    }

    private static bool TryOpenControlDevice()
    {
        try
        {
            using var stream = File.Open(
                ControlDevicePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public sealed class DriverInspection
    {
        public string ServiceName { get; set; } = PrimaryServiceName;
        public bool ServiceRegistered { get; set; }
        public bool MarkedForDeletion { get; set; }
        public bool FileExists { get; set; }
        public bool Installed { get; set; }
        public bool Running { get; set; }
        public string ImagePath { get; set; } = "";
        public string DriverPath { get; set; } = "";
        public int StartType { get; set; } = -1;
        public string StartTypeLabel { get; set; } = "未知";
        public string FileVersion { get; set; } = "未知";
        public DriverSignatureInfo Signature { get; set; } = new();
        public bool TestSigningEnabled { get; set; }
        public bool TestSigningActive { get; set; }
        public bool SecureBootEnabled { get; set; }
        public bool DebugModeEnabled { get; set; }
        public bool Elevated { get; set; }
        public string StatusText { get; set; } = "内核驱动：未检测";
        public string BcdEditError { get; set; } = "";
        public string Error { get; set; } = "";
    }

    public sealed class DriverSignatureInfo
    {
        public bool Present { get; set; }
        public bool SelfSigned { get; set; }
        public bool TestCertificate { get; set; }
        public string Status { get; set; } = "";
        public string StatusLabel { get; set; } = "未知";
        public string Subject { get; set; } = "";
        public string Issuer { get; set; } = "";
        public string Thumbprint { get; set; } = "";
        public string Message { get; set; } = "";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(
        string? machineName,
        string? databaseName,
        uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenService(
        IntPtr serviceControlManager,
        string serviceName,
        uint desiredAccess);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(
        IntPtr service,
        out ServiceStatus status);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
