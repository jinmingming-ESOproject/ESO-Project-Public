using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using Eso.Core.Format;
using Eso.Studio.Xts;

namespace Eso.Studio.Services;

public sealed record VhdExportPlan(
    ulong VirtualSize,
    uint LogicalSectorSize,
    uint VhdBlockSize,
    ulong ContainerBlockSize,
    ulong ContainerBlockCount,
    ulong AllocatedContainerBlocks,
    ulong EstimatedPhysicalBytes,
    ulong DataStart);

/// <summary>
/// 把 ESO2（32 位 LBA，≤2 TB）的裸块卷写成纯用户态动态 VHD；
/// 不加载 EsoXtsDisk，不调用 virtdisk.dll。ESO3 只能走 VHDX。
/// VHD 的 2 MiB 块会把相邻的 1 MiB ESO2 块合并；未分配/全零的半块保持零。
/// </summary>
public static class VhdPlaintextExporter
{
    public const uint VhdBlockSize = EsoDynamicVhdWriter.DefaultBlockSize;

    public static VhdExportPlan CreatePlan(
        IDisposable device, EsoXtsDiskInfo info, string outputPath,
        CancellationToken cancellationToken = default)
    {
        if (info.Format != EsoXtsFormat.Eso2)
            throw new NotSupportedException("ESO3 只支持 VHDX 导出；VHD 导出仅用于 ESO2。");
        if (info.SectorSize != 512)
            throw new NotSupportedException(
                $"VHD 仅支持 512 字节逻辑扇区；该容器为 {info.SectorSize} 字节。4096 扇区请改用 VHDX，其余扇区请用扇区范围导出。");
        if (info.PlainLength == 0)
            throw new InvalidDataException("容器逻辑容量为 0。");
        if (info.PlainLength < (ulong)EsoDynamicVhdWriter.MinimumVirtualSize)
            throw new NotSupportedException(
                $"容器容量 {info.PlainLength:N0} B 小于 VHD 最低 {EsoDynamicVhdWriter.MinimumVirtualSize:N0} B（64 MiB）；请改用扇区范围导出。");
        if (info.PlainLength > (ulong)EsoDynamicVhdWriter.MaximumVirtualSize)
            throw new NotSupportedException(
                $"该容器 {info.PlainLength:N0} B 超过 VHD 上限 {EsoDynamicVhdWriter.MaximumVirtualSize:N0} B，请改用 VHDX。");

        ulong containerBlockSize = GetBlockSize(device);
        ulong containerBlockCount = GetBlockCount(device);
        if (containerBlockSize == 0 || VhdBlockSize % containerBlockSize != 0)
            throw new NotSupportedException(
                $"VHD 2 MiB 块无法整除容器块大小 {containerBlockSize}；请改用 VHDX。");

        ulong allocated = CountAllocatedBlocks(device, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ulong dataStart = EsoDynamicVhdWriter.EstimateDataStart(info.PlainLength, VhdBlockSize);
        ulong ratio = VhdBlockSize / containerBlockSize;
        ulong vhdBlockCount = (containerBlockCount + ratio - 1) / ratio;
        // 每个有数据的 VHD 块至少来自一个已分配容器块；因此
        // min(已分配容器块数, VHD 块总数) 是不会低估的上界。
        ulong estimatedDataBlocks = Math.Min(allocated, vhdBlockCount);
        ulong estimated = checked(dataStart +
            estimatedDataBlocks * ((ulong)VhdBlockSize + EsoDynamicVhdWriter.BlockGap) +
            EsoDynamicVhdWriter.FooterSize);
        _ = outputPath;
        return new VhdExportPlan(
            info.PlainLength,
            info.SectorSize,
            VhdBlockSize,
            containerBlockSize,
            containerBlockCount,
            allocated,
            estimated,
            dataStart);
    }

    public static VhdxExportResult Export(
        IDisposable device,
        EsoXtsDiskInfo info,
        VhdExportPlan plan,
        string outputPath,
        IProgress<VhdxExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string fullOutput = Path.GetFullPath(outputPath);
        Stopwatch stopwatch = Stopwatch.StartNew();
        using var writer = EsoDynamicVhdWriter.Create(fullOutput, plan.VirtualSize, plan.VhdBlockSize);

        ulong ratio = plan.VhdBlockSize / plan.ContainerBlockSize;
        ulong vhdBlockCount = (plan.ContainerBlockCount + ratio - 1) / ratio;
        ulong progressStep = Math.Max(1, vhdBlockCount / 200);
        ulong processed = 0;
        ulong written = 0;
        ulong skippedUnallocated = 0;
        ulong skippedZero = 0;
        byte[] block = new byte[checked((int)plan.VhdBlockSize)];
        byte[] small = new byte[checked((int)plan.ContainerBlockSize)];
        try
        {
            for (ulong vhdBlock = 0; vhdBlock < vhdBlockCount; vhdBlock++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Array.Clear(block);
                bool anyAllocated = false;
                ulong first = vhdBlock * ratio;
                ulong end = Math.Min(first + ratio, plan.ContainerBlockCount);
                for (ulong c = first; c < end; c++)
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
                    int offset = checked((int)((c - first) * plan.ContainerBlockSize));
                    Buffer.BlockCopy(small, 0, block, offset, validBytes);
                }

                if (!anyAllocated || !VhdxPlaintextExporter.HasNonZero(block, block.Length))
                {
                    if (anyAllocated) skippedZero++;
                }
                else
                {
                    writer.WriteBlock(vhdBlock, block);
                    written++;
                }

                processed++;
                Report(progress, processed, vhdBlockCount, written,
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

    private static ulong GetBlockSize(IDisposable device) => device switch
    {
        XtsBlockDevice eso2 => eso2.Header.BlockSize,
        _ => throw new InvalidOperationException("VHD 导出只接受 ESO2 块设备。"),
    };

    private static ulong GetBlockCount(IDisposable device) => device switch
    {
        XtsBlockDevice eso2 => eso2.Header.BatEntryCount,
        _ => throw new InvalidOperationException("VHD 导出只接受 ESO2 块设备。"),
    };

    private static ulong CountAllocatedBlocks(
        IDisposable device, CancellationToken cancellationToken) => device switch
    {
        XtsBlockDevice eso2 => eso2.CountAllocatedBlocks(cancellationToken),
        _ => throw new InvalidOperationException("VHD 导出只接受 ESO2 块设备。"),
    };

    private static bool IsBlockAllocated(IDisposable device, ulong blockIndex) => device switch
    {
        XtsBlockDevice eso2 => eso2.IsBlockAllocated(blockIndex),
        _ => throw new InvalidOperationException("VHD 导出只接受 ESO2 块设备。"),
    };

    private static int ReadBlock(IDisposable device, ulong blockIndex, byte[] buffer) => device switch
    {
        XtsBlockDevice eso2 => eso2.ReadBlock(blockIndex, buffer),
        _ => throw new InvalidOperationException("VHD 导出只接受 ESO2 块设备。"),
    };
}
