using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Eso.Payload.Vhd;
using Eso.Studio.Xts;

namespace Eso.Studio.Services;

public sealed record RawExportPlan(
    ulong VirtualSize,
    uint LogicalSectorSize,
    ulong ContainerBlockSize,
    ulong ContainerBlockCount,
    ulong AllocatedContainerBlocks,
    ulong EstimatedPhysicalBytes);

public sealed record RawExportProgress(
    ulong ProcessedBlocks,
    ulong TotalBlocks,
    ulong WrittenBlocks,
    ulong SkippedContainerBlocks,
    ulong SkippedZeroBlocks,
    ulong PhysicalBytes)
{
    public double Percent => TotalBlocks == 0 ? 0 : ProcessedBlocks * 100.0 / TotalBlocks;
}

public sealed record RawExportResult(
    ulong VirtualSize,
    ulong TotalBlocks,
    ulong WrittenBlocks,
    ulong SkippedContainerBlocks,
    ulong SkippedZeroBlocks,
    ulong PhysicalBytes,
    TimeSpan Elapsed);

/// <summary>
/// 把 ESO2/ESO3 的明文块流写成稀疏 RAW（.img）。未分配块和已分配全零块
/// 保持为文件空洞；文件逻辑长度等于原卷容量，字节顺序不变。
/// </summary>
public static class RawPlaintextExporter
{
    public static RawExportPlan CreatePlan(
        IDisposable device, EsoXtsDiskInfo info, string outputPath,
        CancellationToken cancellationToken = default)
    {
        if (info.PlainLength == 0)
            throw new InvalidDataException("容器逻辑容量为 0。");
        if (info.PlainLength > (ulong)long.MaxValue)
            throw new NotSupportedException(
                $"容器逻辑容量 {info.PlainLength:N0} B 超过 .NET 文件长度上限；请改用扇区范围导出。");

        ulong containerBlockSize = GetBlockSize(device);
        ulong containerBlockCount = GetBlockCount(device);
        if (containerBlockSize == 0 || containerBlockSize > int.MaxValue)
            throw new NotSupportedException(
                $"容器块大小 {containerBlockSize} 超出 RAW 导出支持范围。");
        if (containerBlockCount == 0)
            throw new InvalidDataException("容器 BAT 表为空。");

        ulong allocated = CountAllocatedBlocks(device, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ulong estimated = allocated > ulong.MaxValue / containerBlockSize
            ? ulong.MaxValue
            : allocated * containerBlockSize;
        _ = outputPath; // 路径只用于调用方预检，计划本身不打开文件
        return new RawExportPlan(
            info.PlainLength,
            info.SectorSize,
            containerBlockSize,
            containerBlockCount,
            allocated,
            estimated);
    }

    /// <summary>
    /// 写出 RAW 文件。atomicCommit=true 时先写 output.partial，再原子提交；
    /// QCOW2 第一阶段需要直接写临时 RAW，可传 false。
    /// </summary>
    public static RawExportResult Export(
        IDisposable device,
        EsoXtsDiskInfo info,
        RawExportPlan plan,
        string outputPath,
        IProgress<RawExportProgress>? progress = null,
        bool atomicCommit = true,
        CancellationToken cancellationToken = default)
    {
        string fullOutput = Path.GetFullPath(outputPath);
        string partialPath = atomicCommit ? fullOutput + ".partial" : fullOutput;
        Stopwatch stopwatch = Stopwatch.StartNew();
        bool completed = false;
        bool preservePartial = false;
        ulong written = 0;
        ulong skippedUnallocated = 0;
        ulong skippedZero = 0;
        ulong processed = 0;
        ulong progressStep = Math.Max(1, plan.ContainerBlockCount / 200);
        byte[] block = new byte[checked((int)plan.ContainerBlockSize)];

        try
        {
            using (var output = new FileStream(
                partialPath, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 1024 * 1024, FileOptions.RandomAccess))
            {
                SparseFile.MarkSparse(output);
                output.SetLength(checked((long)plan.VirtualSize));

                for (ulong blockIndex = 0; blockIndex < plan.ContainerBlockCount; blockIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsBlockAllocated(device, blockIndex))
                    {
                        skippedUnallocated++;
                        processed++;
                        Report(progress, processed, plan.ContainerBlockCount, written,
                            skippedUnallocated, skippedZero, TryGetPhysicalBytes(partialPath, written, block.Length),
                            progressStep);
                        continue;
                    }

                    int validBytes = ReadBlock(device, blockIndex, block);
                    if (validBytes < 0 || validBytes > block.Length)
                        throw new InvalidDataException($"容器块 {blockIndex} 返回了无效的明文字节数 {validBytes}。");
                    if (validBytes == 0)
                    {
                        skippedUnallocated++;
                    }
                    else if (!VhdxPlaintextExporter.HasNonZero(block, validBytes))
                    {
                        skippedZero++;
                    }
                    else
                    {
                        ulong offset = blockIndex <= ulong.MaxValue / plan.ContainerBlockSize
                            ? blockIndex * plan.ContainerBlockSize
                            : ulong.MaxValue;
                        if (offset >= plan.VirtualSize)
                            throw new InvalidDataException(
                                $"容器块 {blockIndex} 的偏移超出逻辑容量；BAT 与头部不一致。");
                        ulong remaining = plan.VirtualSize - offset;
                        int writeBytes = checked((int)Math.Min((ulong)validBytes, remaining));
                        output.Position = checked((long)offset);
                        output.Write(block, 0, writeBytes);
                        written++;
                    }

                    processed++;
                    Report(progress, processed, plan.ContainerBlockCount, written,
                        skippedUnallocated, skippedZero, TryGetPhysicalBytes(partialPath, written, block.Length),
                        progressStep);
                }

                output.Flush(true);
            }

            if (atomicCommit)
                EsoAtomicFile.CommitPartial(partialPath, fullOutput);
            completed = true;
            stopwatch.Stop();
            return new RawExportResult(
                plan.VirtualSize, processed, written, skippedUnallocated, skippedZero,
                TryGetPhysicalBytes(fullOutput, written, block.Length), stopwatch.Elapsed);
        }
        catch (EsoAtomicFileException)
        {
            preservePartial = true;
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(block);
            if (!completed && !preservePartial)
            {
                try { if (File.Exists(partialPath)) File.Delete(partialPath); }
                catch { }
            }
        }
    }

    private static ulong TryGetPhysicalBytes(string path, ulong writtenBlocks, int blockSize)
    {
        try
        {
            if (File.Exists(path)) return SparseFile.GetPhysicalBytes(path);
        }
        catch
        {
        }
        return writtenBlocks > ulong.MaxValue / (ulong)blockSize
            ? ulong.MaxValue
            : writtenBlocks * (ulong)blockSize;
    }

    private static void Report(
        IProgress<RawExportProgress>? progress,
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
            progress.Report(new RawExportProgress(
                processed, total, written, skippedUnallocated, skippedZero, physicalBytes));
        }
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

/// <summary>Windows 稀疏文件与物理占用查询。</summary>
public static class SparseFile
{
    private const uint FsctlSetSparse = 0x000900C4;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        IntPtr hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string lpFileName, out uint lpFileSizeHigh);

    public static void MarkSparse(FileStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("稀疏 RAW 导出只支持 Windows 文件系统。");

        bool ok = DeviceIoControl(
            stream.SafeFileHandle.DangerousGetHandle(),
            FsctlSetSparse,
            IntPtr.Zero, 0,
            IntPtr.Zero, 0,
            out _,
            IntPtr.Zero);
        if (!ok)
        {
            int error = Marshal.GetLastWin32Error();
            throw new IOException(
                $"目标文件系统不支持稀疏文件（Win32 {error}）。请改用 NTFS 或 ReFS 目标卷；" +
                "不要退化为全量分配，否则 2 TiB 卷会直接占满磁盘。");
        }
    }

    public static ulong GetPhysicalBytes(string path)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("物理占用查询只支持 Windows。");
        string full = Path.GetFullPath(path);
        uint low = GetCompressedFileSizeW(full, out uint high);
        if (low == uint.MaxValue)
        {
            int error = Marshal.GetLastWin32Error();
            if (error != 0)
                throw new IOException($"无法读取文件物理大小：{full}（Win32 {error}）。");
        }
        return ((ulong)high << 32) | low;
    }
}
