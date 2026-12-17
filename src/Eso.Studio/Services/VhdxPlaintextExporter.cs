using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using Eso.Core.Format;
using Eso.Studio.Xts;

namespace Eso.Studio.Services;

public sealed record VhdxExportPlan(
    ulong VirtualSize,
    uint LogicalSectorSize,
    uint VhdxBlockSize,
    ulong ContainerBlockSize,
    ulong ContainerBlockCount,
    ulong AllocatedContainerBlocks,
    ulong EstimatedPhysicalBytes,
    ulong DataStart);

public sealed record VhdxExportProgress(
    ulong ProcessedBlocks,
    ulong TotalBlocks,
    ulong WrittenBlocks,
    ulong SkippedContainerBlocks,
    ulong SkippedZeroOutputBlocks,
    ulong PhysicalBytes)
{
    public double Percent => TotalBlocks == 0 ? 0 : ProcessedBlocks * 100.0 / TotalBlocks;
}

public sealed record VhdxExportResult(
    ulong TotalBlocks,
    ulong WrittenBlocks,
    ulong SkippedContainerBlocks,
    ulong SkippedZeroOutputBlocks,
    ulong PhysicalBytes,
    TimeSpan Elapsed);

/// <summary>
/// 把 ESO2/ESO3 的无驱动用户态块流写成动态 VHDX：
/// 只读取 BAT 中已分配的 1 MiB 块，解密后跳过全零块，未写块在 VHDX 中保持 NOT_PRESENT。
/// 整个流程不加载 EsoXtsDisk，也不调用 virtdisk.dll。
/// </summary>
public static class VhdxPlaintextExporter
{
    public const uint MinimumVhdxBlockSize = 1u << 20;
    public const uint MaximumVhdxBlockSize = 256u << 20;

    public static VhdxExportPlan CreatePlan(
        IDisposable device, EsoXtsDiskInfo info, string outputPath,
        CancellationToken cancellationToken = default)
    {
        if (info.SectorSize is not (512 or 4096))
            throw new NotSupportedException(
                $"VHDX 只支持 512 或 4096 字节逻辑扇区；该容器为 {info.SectorSize} 字节。请改用扇区范围导出。");
        if (info.PlainLength == 0)
            throw new InvalidDataException("容器逻辑容量为 0。");
        if (info.PlainLength > EsoDynamicVhdxWriter.MaximumVirtualSize)
            throw new NotSupportedException(
                $"VHDX 最大支持 {EsoDynamicVhdxWriter.MaximumVirtualSize / (1024UL * 1024UL * 1024UL * 1024UL)} TiB；" +
                "当前容器超过上限，请改用扇区范围或 IMG/QCOW2 导出。");

        ulong containerBlockSize = GetBlockSize(device);
        ulong containerBlockCount = GetBlockCount(device);
        uint vhdxBlockSize = ChooseVhdxBlockSize(containerBlockSize);
        if (vhdxBlockSize < containerBlockSize)
            throw new NotSupportedException(
                $"容器块大小 {containerBlockSize} 超过 VHDX 256 MiB 上限，暂不支持拆分导出。");

        ulong allocated = CountAllocatedBlocks(device, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ulong dataStart = EsoDynamicVhdxWriter.EstimateDataStart(
            info.PlainLength, info.SectorSize, vhdxBlockSize);
        // 每个已分配容器块最多让一个 VHDX 输出块非零；因此
        // min(已分配容器块数, VHDX 块总数) 是不低估的上界。
        // 容器块小于 VHDX 块时（如 4 KiB），不能按“VHDX 块总数”全盘估算。
        ulong ratio = vhdxBlockSize / containerBlockSize;
        ulong vhdxBlockCount = (containerBlockCount + ratio - 1) / ratio;
        ulong estimatedDataBlocks = Math.Min(allocated, vhdxBlockCount);
        ulong estimated = checked(dataStart + estimatedDataBlocks * vhdxBlockSize);
        _ = outputPath; // 路径只用于调用方预检，计划本身不打开文件
        return new VhdxExportPlan(
            info.PlainLength,
            info.SectorSize,
            vhdxBlockSize,
            containerBlockSize,
            containerBlockCount,
            allocated,
            estimated,
            dataStart);
    }

    public static VhdxExportResult Export(
        IDisposable device,
        EsoXtsDiskInfo info,
        VhdxExportPlan plan,
        string outputPath,
        IProgress<VhdxExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string fullOutput = Path.GetFullPath(outputPath);
        Stopwatch stopwatch = Stopwatch.StartNew();
        using var writer = EsoDynamicVhdxWriter.Create(
            fullOutput, plan.VirtualSize, plan.LogicalSectorSize, plan.VhdxBlockSize);

        ulong written = 0;
        ulong skippedUnallocated = 0;
        ulong skippedZero = 0;
        ulong processed = 0;
        ulong progressStep = Math.Max(1, plan.ContainerBlockCount / 200);

        if (plan.VhdxBlockSize == plan.ContainerBlockSize)
        {
            return ExportPipelined(
                writer, device, plan, progress, cancellationToken, stopwatch);
        }

        byte[] block = new byte[checked((int)plan.VhdxBlockSize)];
        byte[] small = new byte[checked((int)plan.ContainerBlockSize)];
        try
        {
            // 容器块小于 VHDX 块（如 4 KiB），把多个容器块拼成一个 VHDX 块。
            ulong ratio = plan.VhdxBlockSize / plan.ContainerBlockSize;
            ulong vhdxBlockCount = (plan.ContainerBlockCount + ratio - 1) / ratio;
            progressStep = Math.Max(1, vhdxBlockCount / 200);
            for (ulong vhdxBlock = 0; vhdxBlock < vhdxBlockCount; vhdxBlock++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Array.Clear(block);
                bool anyAllocated = false;
                ulong firstContainerBlock = vhdxBlock * ratio;
                ulong end = Math.Min(firstContainerBlock + ratio, plan.ContainerBlockCount);
                for (ulong c = firstContainerBlock; c < end; c++)
                {
                    if (!IsBlockAllocated(device, c))
                    {
                        skippedUnallocated++;
                        continue;
                    }
                    int validBytes = ReadBlock(device, c, small);
                    if (validBytes == 0)
                    {
                        skippedUnallocated++;
                        continue;
                    }
                    anyAllocated = true;
                    int offset = checked((int)((c - firstContainerBlock) * plan.ContainerBlockSize));
                    Buffer.BlockCopy(small, 0, block, offset, validBytes);
                }

                if (!anyAllocated)
                {
                    processed++;
                    Report(progress, processed, vhdxBlockCount, written,
                        skippedUnallocated, skippedZero, writer.PhysicalLength, progressStep);
                    continue;
                }
                if (!HasNonZero(block, block.Length))
                {
                    skippedZero++;
                }
                else
                {
                    writer.WriteBlock(vhdxBlock, block);
                    written++;
                }

                processed++;
                Report(progress, processed, vhdxBlockCount, written,
                    skippedUnallocated, skippedZero, writer.PhysicalLength, progressStep);
            }

            writer.Complete();
            stopwatch.Stop();
            return new VhdxExportResult(
                processed, written, skippedUnallocated, skippedZero, writer.PhysicalLength, stopwatch.Elapsed);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(block);
            CryptographicOperations.ZeroMemory(small);
        }
    }

    /// <summary>
    /// 1 MiB 容器块直接对应 1 MiB VHDX 块时，读解密与写盘用双线程流水线：
    /// 主线程按 BAT 读取并 XTS 解密，写线程只负责顺序 WriteBlock。
    /// </summary>
    private static VhdxExportResult ExportPipelined(
        EsoDynamicVhdxWriter writer,
        IDisposable device,
        VhdxExportPlan plan,
        IProgress<VhdxExportProgress>? progress,
        CancellationToken cancellationToken,
        Stopwatch stopwatch)
    {
        int blockSize = checked((int)plan.VhdxBlockSize);
        using var queue = new BlockingCollection<BlockJob>(8);
        Exception? writerError = null;
        Exception? producerError = null;
        long written = 0;
        long physical = 0;

        var writerThread = new Thread(() =>
        {
            try
            {
                foreach (BlockJob job in queue.GetConsumingEnumerable())
                {
                    try
                    {
                        writer.WriteBlock(job.Index, job.Buffer.AsSpan(0, blockSize));
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(job.Buffer);
                        ArrayPool<byte>.Shared.Return(job.Buffer);
                    }
                    Interlocked.Increment(ref written);
                    Interlocked.Exchange(ref physical, (long)writer.PhysicalLength);
                }
            }
            catch (Exception ex)
            {
                writerError = ex;
                try { queue.CompleteAdding(); } catch { }
                while (queue.TryTake(out BlockJob leftover))
                {
                    CryptographicOperations.ZeroMemory(leftover.Buffer);
                    ArrayPool<byte>.Shared.Return(leftover.Buffer);
                }
            }
        });
        writerThread.Name = "EsoVhdxWrite";
        writerThread.IsBackground = true;
        writerThread.Start();

        ulong processed = 0;
        ulong skippedUnallocated = 0;
        ulong skippedZero = 0;
        ulong progressStep = Math.Max(1, plan.ContainerBlockCount / 200);

        try
        {
            for (ulong i = 0; i < plan.ContainerBlockCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsBlockAllocated(device, i))
                {
                    skippedUnallocated++;
                    processed++;
                    Report(progress, processed, plan.ContainerBlockCount, (ulong)Interlocked.Read(ref written),
                        skippedUnallocated, skippedZero, (ulong)Interlocked.Read(ref physical), progressStep);
                    continue;
                }

                byte[] buffer = ArrayPool<byte>.Shared.Rent(blockSize);
                int validBytes;
                try
                {
                    validBytes = ReadBlock(device, i, buffer);
                }
                catch
                {
                    ReturnPlainBuffer(buffer);
                    throw;
                }

                if (validBytes == 0)
                {
                    skippedUnallocated++;
                    ReturnPlainBuffer(buffer);
                }
                else if (!HasNonZero(buffer, validBytes))
                {
                    skippedZero++;
                    ReturnPlainBuffer(buffer);
                }
                else
                {
                    try
                    {
                        queue.Add(new BlockJob(i, buffer), cancellationToken);
                    }
                    catch
                    {
                        ReturnPlainBuffer(buffer);
                        throw;
                    }
                }

                processed++;
                Report(progress, processed, plan.ContainerBlockCount, (ulong)Interlocked.Read(ref written),
                    skippedUnallocated, skippedZero, (ulong)Interlocked.Read(ref physical), progressStep);
            }
        }
        catch (Exception ex)
        {
            producerError = ex;
        }
        finally
        {
            try { queue.CompleteAdding(); } catch { }
            writerThread.Join();
        }

        if (writerError is not null)
            throw new IOException("VHDX 数据写入线程失败。", writerError);
        if (producerError is not null)
            ExceptionDispatchInfo.Capture(producerError).Throw();

        writer.Complete();
        stopwatch.Stop();
        return new VhdxExportResult(
            processed, (ulong)written, skippedUnallocated, skippedZero, writer.PhysicalLength, stopwatch.Elapsed);
    }

    private readonly struct BlockJob
    {
        public BlockJob(ulong index, byte[] buffer)
        {
            Index = index;
            Buffer = buffer;
        }

        public ulong Index { get; }
        public byte[] Buffer { get; }
    }

    public static bool HasNonZero(byte[] buffer, int count)
        => buffer.AsSpan(0, count).IndexOfAnyExcept((byte)0) >= 0;

    private static void ReturnPlainBuffer(byte[] buffer)
    {
        CryptographicOperations.ZeroMemory(buffer);
        ArrayPool<byte>.Shared.Return(buffer);
    }

    private static void Report(
        IProgress<VhdxExportProgress>? progress,
        ulong processed,
        ulong total,
        ulong written,
        ulong skippedUnallocated,
        ulong skippedZero,
        ulong physicalBytes,
        ulong progressStep)
    {
        if (progress is null) return;
        if (processed == total || processed % progressStep == 0)
        {
            progress.Report(new VhdxExportProgress(
                processed, total, written, skippedUnallocated, skippedZero, physicalBytes));
        }
    }

    private static uint ChooseVhdxBlockSize(ulong containerBlockSize)
    {
        if (containerBlockSize == 0 || (containerBlockSize & (containerBlockSize - 1)) != 0)
            throw new InvalidDataException($"容器块大小 {containerBlockSize} 不是 2 的幂。");
        if (containerBlockSize < MinimumVhdxBlockSize)
            return MinimumVhdxBlockSize;
        if (containerBlockSize <= MaximumVhdxBlockSize)
            return checked((uint)containerBlockSize);
        throw new NotSupportedException(
            $"容器块大小 {containerBlockSize} 超过 VHDX 上限 {MaximumVhdxBlockSize}。");
    }

    private static ulong GetBlockSize(IDisposable device) => device switch
    {
        XtsBlockDevice eso2 => eso2.Header.BlockSize,
        Eso3BlockDevice eso3 => eso3.Header.BlockSize,
        _ => throw new InvalidOperationException("未知的 ESO 块设备类型。"),
    };

    private static ulong GetBlockCount(IDisposable device) => device switch
    {
        XtsBlockDevice eso2 => eso2.Header.BatEntryCount,
        Eso3BlockDevice eso3 => eso3.Header.BatEntryCount,
        _ => throw new InvalidOperationException("未知的 ESO 块设备类型。"),
    };

    private static ulong CountAllocatedBlocks(
        IDisposable device, CancellationToken cancellationToken) => device switch
    {
        XtsBlockDevice eso2 => eso2.CountAllocatedBlocks(cancellationToken),
        Eso3BlockDevice eso3 => eso3.CountAllocatedBlocks(cancellationToken),
        _ => throw new InvalidOperationException("未知的 ESO 块设备类型。"),
    };

    private static bool IsBlockAllocated(IDisposable device, ulong blockIndex) => device switch
    {
        XtsBlockDevice eso2 => eso2.IsBlockAllocated(blockIndex),
        Eso3BlockDevice eso3 => eso3.IsBlockAllocated(blockIndex),
        _ => throw new InvalidOperationException("未知的 ESO 块设备类型。"),
    };

    private static int ReadBlock(IDisposable device, ulong blockIndex, byte[] buffer) => device switch
    {
        XtsBlockDevice eso2 => eso2.ReadBlock(blockIndex, buffer),
        Eso3BlockDevice eso3 => eso3.ReadBlock(blockIndex, buffer),
        _ => throw new InvalidOperationException("未知的 ESO 块设备类型。"),
    };
}
