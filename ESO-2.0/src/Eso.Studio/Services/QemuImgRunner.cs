using System.Diagnostics;
using System.IO;

namespace Eso.Studio.Services;

public sealed record QemuImgResult(
    int ExitCode,
    string StandardOutput,
    string StandardError,
    TimeSpan Elapsed);

public sealed class QemuImgException : IOException
{
    public QemuImgException(string message, int exitCode, string standardError)
        : base(message)
    {
        ExitCode = exitCode;
        StandardError = standardError;
    }

    public int ExitCode { get; }
    public string StandardError { get; }
}

/// <summary>
/// 运行内置 qemu-img 的无窗口封装。调用方负责准备输入文件和原子提交输出文件；
/// 本类只负责进程生命周期、取消、退出码与输出捕获。
/// </summary>
public static class QemuImgRunner
{
    public static async Task<QemuImgResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken = default,
        Action<string>? log = null)
    {
        string fullExecutable = Path.GetFullPath(executable);
        if (!File.Exists(fullExecutable))
            throw new FileNotFoundException("找不到 qemu-img.exe。", fullExecutable);

        var startInfo = new ProcessStartInfo
        {
            FileName = fullExecutable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        Stopwatch stopwatch = Stopwatch.StartNew();
        if (!process.Start())
            throw new IOException("无法启动 qemu-img 进程。");

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        using var registration = cancellationToken.Register(() => TryKill(process));

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            try { await process.WaitForExitAsync().ConfigureAwait(false); }
            catch { }
            throw;
        }

        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        stopwatch.Stop();
        var result = new QemuImgResult(process.ExitCode, stdout, stderr, stopwatch.Elapsed);

        if (log is not null)
        {
            if (stdout.Length > 0) log("[stdout] " + stdout.TrimEnd());
            if (stderr.Length > 0) log("[stderr] " + stderr.TrimEnd());
        }

        if (process.ExitCode != 0)
        {
            string detail = FirstNonEmpty(stderr, stdout);
            if (detail.Length > 600) detail = detail[..600] + "…";
            throw new QemuImgException(
                $"qemu-img 失败（退出码 {process.ExitCode}）：{detail}",
                process.ExitCode,
                stderr);
        }
        return result;
    }

    public static Task<QemuImgResult> ConvertRawToQcow2Async(
        string executable,
        string rawPath,
        string qcow2Path,
        CancellationToken cancellationToken = default,
        Action<string>? log = null)
        => RunAsync(
            executable,
            new[]
            {
                "convert",
                "-f", "raw",
                "-O", "qcow2",
                "-o", "cluster_size=64K",
                rawPath,
                qcow2Path,
            },
            cancellationToken,
            log);

    public static Task<QemuImgResult> CheckAsync(
        string executable,
        string qcow2Path,
        CancellationToken cancellationToken = default,
        Action<string>? log = null)
        => RunAsync(
            executable,
            new[] { "check", "-f", "qcow2", qcow2Path },
            cancellationToken,
            log);

    public static Task<QemuImgResult> CompareAsync(
        string executable,
        string rawPath,
        string qcow2Path,
        CancellationToken cancellationToken = default,
        Action<string>? log = null)
        => RunAsync(
            executable,
            new[] { "compare", "-f", "raw", "-F", "qcow2", rawPath, qcow2Path },
            cancellationToken,
            log);

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // 进程可能已退出或句柄已释放；取消路径不覆盖原始异常。
        }
    }

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (string value in values)
        {
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        }
        return "无输出";
    }
}
