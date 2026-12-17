using System.Diagnostics;
using System.IO;
using Eso.Payload.Vhd;
using Eso.Studio.Xts;

namespace Eso.Studio.Services;

public sealed record Qcow2ExportResult(
    ulong VirtualSize,
    ulong RawPhysicalBytes,
    ulong Qcow2PhysicalBytes,
    ulong TotalBlocks,
    ulong WrittenBlocks,
    ulong SkippedContainerBlocks,
    ulong SkippedZeroBlocks,
    TimeSpan RawElapsed,
    TimeSpan Elapsed);

/// <summary>
/// 路径 A：先写稀疏 RAW 临时文件，再调用内置 qemu-img 转为 QCOW2。
/// QCOW2 的 header/L1/L2/refcount 由 QEMU 生成，避免自写编码器。
/// 成功后原子提交 .qcow2，并删除临时 RAW。
/// </summary>
public static class Qcow2PlaintextExporter
{
    public static async Task<Qcow2ExportResult> ExportAsync(
        IDisposable device,
        EsoXtsDiskInfo info,
        RawExportPlan plan,
        string outputPath,
        IProgress<RawExportProgress>? rawProgress = null,
        IProgress<string>? stageProgress = null,
        string? qemuImgPath = null,
        Action<string>? qemuLog = null,
        CancellationToken cancellationToken = default)
    {
        string fullOutput = Path.GetFullPath(outputPath);
        string qemu = qemuImgPath ?? QemuImgLocator.Resolve()
            ?? throw new InvalidOperationException(UiLanguage.T(
                "找不到 qemu-img.exe。请确认安装目录 redist\\qemu-img.exe 存在，或设置 ESO_QEMU_IMG 环境变量。",
                "qemu-img.exe was not found. Check that redist\\qemu-img.exe exists in the install directory, " +
                "or set the ESO_QEMU_IMG environment variable."));
        string rawPath = fullOutput + ".raw.partial";
        string qcowPartial = fullOutput + ".partial";
        Stopwatch stopwatch = Stopwatch.StartNew();
        bool preserveQcowPartial = false;
        bool rawCompleted = false;

        try
        {
            DeleteIfExists(rawPath);
            DeleteIfExists(qcowPartial);

            stageProgress?.Report(UiLanguage.T(
                "阶段 1/2：正在导出稀疏 RAW 临时文件…",
                "Stage 1/2: exporting sparse RAW temporary file..."));
            RawExportResult raw = await Task.Run(
                () => RawPlaintextExporter.Export(
                    device, info, plan, rawPath, rawProgress,
                    atomicCommit: false,
                    cancellationToken: cancellationToken),
                cancellationToken).ConfigureAwait(false);
            rawCompleted = true;
            cancellationToken.ThrowIfCancellationRequested();

            stageProgress?.Report(UiLanguage.T(
                "阶段 2/2：正在用 qemu-img 转换为 QCOW2…",
                "Stage 2/2: converting to QCOW2 with qemu-img..."));
            await QemuImgRunner.ConvertRawToQcow2Async(
                qemu, rawPath, qcowPartial, cancellationToken, qemuLog).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            await QemuImgRunner.CheckAsync(
                qemu, qcowPartial, cancellationToken, qemuLog).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            EsoAtomicFile.CommitPartial(qcowPartial, fullOutput);
            stopwatch.Stop();
            ulong qcow2Physical = 0;
            if (File.Exists(fullOutput))
            {
                // FileInfo.Length 只是逻辑长度；QCOW2 可能是稀疏文件，审计必须报告实际分配字节。
                try { qcow2Physical = SparseFile.GetPhysicalBytes(fullOutput); }
                catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
                {
                    qcow2Physical = checked((ulong)new FileInfo(fullOutput).Length);
                }
            }
            return new Qcow2ExportResult(
                plan.VirtualSize,
                raw.PhysicalBytes,
                qcow2Physical,
                raw.TotalBlocks,
                raw.WrittenBlocks,
                raw.SkippedContainerBlocks,
                raw.SkippedZeroBlocks,
                raw.Elapsed,
                stopwatch.Elapsed);
        }
        catch (EsoAtomicFileException)
        {
            preserveQcowPartial = true;
            throw;
        }
        finally
        {
            if (rawCompleted || File.Exists(rawPath))
            {
                try { if (File.Exists(rawPath)) File.Delete(rawPath); }
                catch { }
            }
            if (!preserveQcowPartial)
            {
                try { if (File.Exists(qcowPartial)) File.Delete(qcowPartial); }
                catch { }
            }
        }
    }

    private static void DeleteIfExists(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex)
        {
            throw new IOException($"无法清理旧的临时文件：{path}", ex);
        }
    }
}
