using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Eso.Core.Format;

namespace Eso.Core.Protocol;

/// <summary>
/// 启动 .eso 内的宿主 EXE 并建立加密连接。
/// 只把 .eso 开头的宿主前缀复制到运行时目录再从副本启动，不复制加密载荷；
/// 原文件保持可写并作为数据容器通过 --eso 交给宿主按偏移读取，保存仍写回原路径。
/// 这样 Windows 只需加载十几 MB 的小副本，超过 4 GiB 的原 .eso 也能正常打开。
/// </summary>
public sealed class EsoSessionHost : IAsyncDisposable
{
    public EsoClient Client { get; }
    public Process Process { get; }
    public string RuntimeDirectory { get; }
    public string OriginalPath { get; }
    public string HostCopyPath { get; }

    private EsoSessionHost(EsoClient client, Process process, string runtimeDirectory, string originalPath, string hostCopyPath)
    {
        Client = client;
        Process = process;
        RuntimeDirectory = runtimeDirectory;
        OriginalPath = originalPath;
        HostCopyPath = hostCopyPath;
    }

    public static async Task<EsoSessionHost> StartAsync(
        string esoPath,
        string? runtimeRoot = null,
        CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(esoPath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("ESO 文件不存在。", fullPath);

        var root = string.IsNullOrWhiteSpace(runtimeRoot)
            ? Path.Combine(AppContext.BaseDirectory, "runtime")
            : Path.GetFullPath(runtimeRoot);
        Directory.CreateDirectory(root);
        string runtime = Path.Combine(root, "r-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runtime);
        string copyPath = Path.Combine(runtime, "host.eso");
        string token = Base64Url(RandomNumberGenerator.GetBytes(32));
        string sessionDir = Path.Combine(runtime, "session");
        Process? process = null;

        try
        {
            await Task.Run(() => CopyHostPrefix(fullPath, copyPath, cancellationToken), cancellationToken);

            var startInfo = new ProcessStartInfo
            {
                FileName = copyPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = runtime,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            startInfo.ArgumentList.Add("--eso-host");
            startInfo.ArgumentList.Add("--eso");
            startInfo.ArgumentList.Add(fullPath);
            startInfo.ArgumentList.Add("--target");
            startInfo.ArgumentList.Add(fullPath);
            startInfo.ArgumentList.Add("--token");
            startInfo.ArgumentList.Add(token);
            startInfo.ArgumentList.Add("--parent");
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
            startInfo.ArgumentList.Add("--session");
            startInfo.ArgumentList.Add(sessionDir);

            process = Process.Start(startInfo) ?? throw new EsoProtocolException("无法启动 ESO 宿主进程。");

            var stderrBuffer = new StringBuilder();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var text = await process.StandardError.ReadLineAsync();
                        if (text is null) break;
                        lock (stderrBuffer)
                        {
                            if (stderrBuffer.Length < 16_384) stderrBuffer.AppendLine(text);
                        }
                    }
                }
                catch { }
            });

            var readyTask = process.StandardOutput.ReadLineAsync(cancellationToken).AsTask();
            var exitTask = process.WaitForExitAsync(cancellationToken);
            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(25), cancellationToken);
            var finished = await Task.WhenAny(readyTask, exitTask, timeoutTask);

            if (finished == exitTask || finished == timeoutTask)
            {
                await Task.Delay(200);
                string diagnostics;
                lock (stderrBuffer) diagnostics = stderrBuffer.ToString();
                if (!process.HasExited) process.Kill(true);
                throw new EsoProtocolException(
                    finished == timeoutTask
                        ? "宿主启动超时（未在 25 秒内就绪）。" + diagnostics
                        : $"宿主启动失败（退出码 {process.ExitCode}）。{diagnostics}");
            }

            var line = await readyTask;
            if (string.IsNullOrWhiteSpace(line))
                throw new EsoProtocolException("宿主没有返回就绪信息。");

            var ready = EsoJson.Deserialize<ReadyDto>(Encoding.UTF8.GetBytes(line));
            if (ready.Port <= 0 || string.IsNullOrEmpty(ready.Pin))
                throw new EsoProtocolException("宿主就绪信息不完整。");
            if (ready.Pid != 0 && ready.Pid != process.Id)
                throw new EsoProtocolException("宿主进程标识不匹配。");

            EsoClient client;
            try
            {
                client = await EsoClient.ConnectAsync("127.0.0.1", ready.Port, ready.Pin, token,
                    "Eso.Studio/2.0", TimeSpan.FromSeconds(20), cancellationToken);
            }
            catch (Exception ex)
            {
                await Task.Delay(300);
                string diagnostics;
                lock (stderrBuffer) diagnostics = stderrBuffer.ToString();
                throw new EsoProtocolException($"无法与宿主建立加密连接：{ex.Message}{diagnostics}", ex);
            }
            return new EsoSessionHost(client, process, runtime, fullPath, copyPath);
        }
        catch
        {
            try { if (process is not null && !process.HasExited) process.Kill(true); } catch { }
            try { if (Directory.Exists(runtime)) Directory.Delete(runtime, true); } catch { }
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { await Client.ShutdownAsync(); } catch { }
        Client.Dispose();
        try
        {
            if (!Process.HasExited)
            {
                bool exited = Process.WaitForExit(3000);
                if (!exited) Process.Kill(true);
            }
        }
        catch
        {
            try { if (!Process.HasExited) Process.Kill(true); } catch { }
        }
        try { Process.Dispose(); } catch { }
        for (int i = 0; i < 5; i++)
        {
            try
            {
                if (Directory.Exists(RuntimeDirectory)) Directory.Delete(RuntimeDirectory, true);
                break;
            }
            catch { await Task.Delay(250); }
        }
    }

    /// <summary>
    /// 只复制 .eso 开头的宿主镜像（载荷头/恢复块之前的部分），不复制分块表与加密载荷。
    /// 副本是完整的 Eso.Host.exe（约十几 MB），可被 Windows 正常加载；
    /// 原 .eso 由命令行 --eso 指向，宿主只把它当数据文件按偏移读取。
    /// </summary>
    private static void CopyHostPrefix(string sourcePath, string destinationPath, CancellationToken cancellationToken)
    {
        using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (!PeImage.IsPeFile(sourcePath))
            throw new EsoFormatException("该文件不是可执行的 PE 宿主，无法启动 ESO 会话。");
        var footer = EsoFooter.TryRead(source, source.Length)
            ?? throw new EsoFormatException("文件中没有 ESO 载荷定位器，无法定位宿主前缀。");
        if (footer.PayloadOffset <= 0 || footer.PayloadOffset > source.Length)
            throw new EsoFormatException("ESO 载荷偏移无效，无法定位宿主前缀。");
        if (footer.PayloadOffset + EsoHeader.Size > source.Length)
            throw new EsoFormatException("ESO 载荷头超出文件范围，文件可能已损坏。");

        source.Seek(footer.PayloadOffset, SeekOrigin.Begin);
        var headerBytes = new byte[EsoHeader.Size];
        source.ReadExactly(headerBytes, 0, headerBytes.Length);
        var header = EsoHeader.Parse(headerBytes);

        // 与 EsoWriter.SaveCore 的前缀长度保持一致：有恢复块时截止到恢复块之前。
        long prefixLength = header.HasRecovery
            ? footer.PayloadOffset - EsoHeader.RecoveryExtensionSize
            : footer.PayloadOffset;
        if (prefixLength <= 0)
            throw new EsoFormatException("ESO 宿主前缀长度无效。");

        source.Seek(0, SeekOrigin.Begin);
        using var copy = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[64 * 1024];
        long remaining = prefixLength;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int wanted = (int)Math.Min(buffer.Length, remaining);
            int read = source.Read(buffer, 0, wanted);
            if (read <= 0)
                throw new EsoFormatException("读取 ESO 宿主前缀时意外到达文件末尾。");
            copy.Write(buffer, 0, read);
            remaining -= read;
        }
        copy.Flush();
    }

    private static string Base64Url(byte[] data)
        => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
