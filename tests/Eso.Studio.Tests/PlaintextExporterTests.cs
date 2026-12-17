using System.IO;
using System.Security.Cryptography;
using Eso.Core.Format;
using Eso.Studio.Services;
using Eso.Studio.Xts;
using Xunit;

namespace Eso.Studio.Tests;

public sealed class PlaintextExporterTests
{
    private const long MiB = 1024L * 1024L;

    private static byte[] Dek()
    {
        byte[] dek = new byte[32];
        for (int i = 0; i < dek.Length; i++) dek[i] = 0x11;
        return dek;
    }

    private static EsoXtsDiskInfo Info(XtsBlockDevice device) => new()
    {
        Format = EsoXtsFormat.Eso2,
        HeaderSize = 128,
        SectorSize = device.Header.SectorSize,
        PlainLength = (ulong)device.Header.PlainLength,
        SectorCount = device.Header.SectorCount,
        BlockSize = device.Header.BlockSize,
        ThinProvisioned = device.Header.IsThinProvisioned,
        VolumeId = device.Header.VolumeId,
        KeyCheck = device.Header.KeyCheck,
    };

    private static EsoXtsDiskInfo WithSectorSize(EsoXtsDiskInfo info, uint sectorSize) => new()
    {
        Format = info.Format,
        HeaderSize = info.HeaderSize,
        SectorSize = sectorSize,
        PlainLength = info.PlainLength,
        SectorCount = info.SectorCount,
        BlockSize = info.BlockSize,
        ThinProvisioned = info.ThinProvisioned,
        VolumeId = info.VolumeId,
        KeyCheck = info.KeyCheck,
    };

    private static EsoXtsDiskInfo WithPlainLength(EsoXtsDiskInfo info, ulong plainLength) => new()
    {
        Format = info.Format,
        HeaderSize = info.HeaderSize,
        SectorSize = info.SectorSize,
        PlainLength = plainLength,
        SectorCount = info.SectorCount,
        BlockSize = info.BlockSize,
        ThinProvisioned = info.ThinProvisioned,
        VolumeId = info.VolumeId,
        KeyCheck = info.KeyCheck,
    };

    private static string TempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "eso-export-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void VhdPlan_RejectsContainerBelow64MiB()
    {
        string root = TempDir();
        string path = Path.Combine(root, "small.eso2");
        try
        {
            using var device = XtsBlockDevice.Create(path, MiB, Dek(), 512, 1u << 20);
            var info = Info(device);
            Assert.Throws<NotSupportedException>(() =>
                VhdPlaintextExporter.CreatePlan(device, info, Path.Combine(root, "small.vhd")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CountAllocatedBlocks_HonorsCancellation()
    {
        string root = TempDir();
        string path = Path.Combine(root, "cancel.eso2");
        try
        {
            using var device = XtsBlockDevice.Create(path, 64L * MiB, Dek(), 512, 4096);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                device.CountAllocatedBlocks(cts.Token));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void VhdxPlanAndExport_MergeSmallContainerBlocksWithoutFullDiskEstimate()
    {
        string root = TempDir();
        string path = Path.Combine(root, "merge.eso2");
        string output = Path.Combine(root, "merge.vhdx");
        byte[] data0 = RandomNumberGenerator.GetBytes(512);
        byte[] data1 = RandomNumberGenerator.GetBytes(512);
        try
        {
            using var device = XtsBlockDevice.Create(path, 64L * MiB, Dek(), 512, 4096);
            device.WriteSector(0, data0);
            device.WriteSector(2048, data1); // 1 MiB 之后的容器块 256
            var info = Info(device);

            VhdxExportPlan plan = VhdxPlaintextExporter.CreatePlan(device, info, output);
            Assert.Equal(2UL, plan.AllocatedContainerBlocks);
            Assert.Equal(16384UL, plan.ContainerBlockCount);
            Assert.Equal(plan.DataStart + 2UL * (ulong)MiB, plan.EstimatedPhysicalBytes);

            VhdxExportResult result = VhdxPlaintextExporter.Export(device, info, plan, output);
            Assert.Equal(64UL, result.TotalBlocks);
            Assert.Equal(2UL, result.WrittenBlocks);
            Assert.Equal(16382UL, result.SkippedContainerBlocks);
            Assert.Equal(0UL, result.SkippedZeroOutputBlocks);

            byte[] file = File.ReadAllBytes(output);
            Assert.True(file.AsSpan((int)plan.DataStart, 512).SequenceEqual(data0));
            Assert.True(file.AsSpan((int)(plan.DataStart + (ulong)MiB), 512).SequenceEqual(data1));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void VhdPlanAndExport_MergeTwoContainerBlocksIntoOneVhdBlock()
    {
        string root = TempDir();
        string path = Path.Combine(root, "merge.eso2");
        string output = Path.Combine(root, "merge.vhd");
        byte[] data0 = RandomNumberGenerator.GetBytes(512);
        byte[] data1 = RandomNumberGenerator.GetBytes(512);
        try
        {
            using var device = XtsBlockDevice.Create(path, 64L * MiB, Dek(), 512, 1u << 20);
            device.WriteSector(0, data0);
            device.WriteSector(2048, data1); // 1 MiB 之后的容器块 1
            var info = Info(device);

            VhdExportPlan plan = VhdPlaintextExporter.CreatePlan(device, info, output);
            Assert.Equal(2UL, plan.AllocatedContainerBlocks);
            Assert.Equal(64UL, plan.ContainerBlockCount);

            VhdxExportResult result = VhdPlaintextExporter.Export(device, info, plan, output);
            Assert.Equal(32UL, result.TotalBlocks);
            Assert.Equal(1UL, result.WrittenBlocks);
            Assert.Equal(62UL, result.SkippedContainerBlocks);
            Assert.Equal(0UL, result.SkippedZeroOutputBlocks);

            byte[] file = File.ReadAllBytes(output);
            Assert.True(file.AsSpan((int)plan.DataStart, 512).SequenceEqual(data0));
            Assert.True(file.AsSpan((int)(plan.DataStart + (ulong)MiB), 512).SequenceEqual(data1));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Exporters_RejectEightKilobyteSectorContainer()
    {
        string root = TempDir();
        string path = Path.Combine(root, "8k.eso2");
        try
        {
            using var device = XtsBlockDevice.Create(path, 64L * MiB, Dek(), 512, 1u << 20);
            var info = WithSectorSize(Info(device), 8192);
            Assert.Throws<NotSupportedException>(() =>
                VhdPlaintextExporter.CreatePlan(device, info, Path.Combine(root, "8k.vhd")));
            Assert.Throws<NotSupportedException>(() =>
                VhdxPlaintextExporter.CreatePlan(device, info, Path.Combine(root, "8k.vhdx")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void VhdxPlan_RejectsContainerAboveSixtyFourTib()
    {
        string root = TempDir();
        string path = Path.Combine(root, "huge.eso2");
        try
        {
            using var device = XtsBlockDevice.Create(path, 64L * MiB, Dek(), 512, 1u << 20);
            var info = WithPlainLength(Info(device), EsoDynamicVhdxWriter.MaximumVirtualSize + 512);
            Assert.Throws<NotSupportedException>(() =>
                VhdxPlaintextExporter.CreatePlan(device, info, Path.Combine(root, "huge.vhdx")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void VhdExport_SkipsAllocatedZeroBlock()
    {
        string root = TempDir();
        string path = Path.Combine(root, "zero.eso2");
        string output = Path.Combine(root, "zero.vhd");
        try
        {
            using var device = XtsBlockDevice.Create(path, 64L * MiB, Dek(), 512, 1u << 20);
            device.WriteSector(0, new byte[512]); // 已分配但全零
            var info = Info(device);

            VhdExportPlan plan = VhdPlaintextExporter.CreatePlan(device, info, output);
            VhdxExportResult result = VhdPlaintextExporter.Export(device, info, plan, output);
            Assert.Equal(0UL, result.WrittenBlocks);
            Assert.Equal(1UL, result.SkippedZeroOutputBlocks);
            Assert.Equal(63UL, result.SkippedContainerBlocks);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void RawPlanAndExport_WritesSparseImageAndSidecar()
    {
        string root = TempDir();
        string path = Path.Combine(root, "raw.eso2");
        string output = Path.Combine(root, "raw.img");
        byte[] data0 = RandomNumberGenerator.GetBytes(512);
        byte[] data1 = RandomNumberGenerator.GetBytes(512);
        try
        {
            using var device = XtsBlockDevice.Create(path, 64L * MiB, Dek(), 512, 1u << 20);
            device.WriteSector(0, data0);
            device.WriteSector(2048, data1); // 1 MiB 之后的容器块 1
            var info = Info(device);

            RawExportPlan plan = RawPlaintextExporter.CreatePlan(device, info, output);
            Assert.Equal(2UL, plan.AllocatedContainerBlocks);
            Assert.Equal(64UL, plan.ContainerBlockCount);
            Assert.Equal(2UL * (ulong)MiB, plan.EstimatedPhysicalBytes);

            RawExportResult result = RawPlaintextExporter.Export(device, info, plan, output);
            Assert.Equal(plan.VirtualSize, result.VirtualSize);
            Assert.Equal(64UL, result.TotalBlocks);
            Assert.Equal(2UL, result.WrittenBlocks);
            Assert.Equal(62UL, result.SkippedContainerBlocks);
            Assert.Equal(0UL, result.SkippedZeroBlocks);
            Assert.True(result.PhysicalBytes < 16UL * (ulong)MiB,
                $"稀疏 IMG 物理大小 {result.PhysicalBytes} 不应接近逻辑容量。");

            using (var raw = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.Equal(64L * MiB, raw.Length);
                byte[] read = new byte[512];
                raw.Position = 0;
                raw.ReadExactly(read);
                Assert.True(read.AsSpan().SequenceEqual(data0));
                raw.Position = MiB;
                raw.ReadExactly(read);
                Assert.True(read.AsSpan().SequenceEqual(data1));
            }

            ExportSidecar.Write(output, "img", info, path);
            string sidecar = ExportSidecar.MetaPath(output);
            Assert.True(File.Exists(sidecar));
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(sidecar));
            Assert.Equal("eso-export-meta-v1", doc.RootElement.GetProperty("schema").GetString());
            Assert.Equal("img", doc.RootElement.GetProperty("format").GetString());
            Assert.Equal(512u, doc.RootElement.GetProperty("logical_sector_size").GetUInt32());
            Assert.Equal((ulong)(64L * MiB), doc.RootElement.GetProperty("virtual_size").GetUInt64());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void RawExport_AllowsEightKilobyteSectorMetadata()
    {
        string root = TempDir();
        string path = Path.Combine(root, "8k.eso2");
        string output = Path.Combine(root, "8k.img");
        try
        {
            using var device = XtsBlockDevice.Create(path, 64L * MiB, Dek(), 512, 1u << 20);
            var info = WithSectorSize(Info(device), 8192);

            RawExportPlan plan = RawPlaintextExporter.CreatePlan(device, info, output);
            Assert.Equal(8192u, plan.LogicalSectorSize);
            RawExportResult result = RawPlaintextExporter.Export(device, info, plan, output);
            Assert.Equal(plan.VirtualSize, result.VirtualSize);
            Assert.Equal(64L * MiB, new FileInfo(output).Length);

            ExportSidecar.Write(output, "img", info, path);
            using var doc = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(ExportSidecar.MetaPath(output)));
            Assert.Equal(8192u, doc.RootElement.GetProperty("logical_sector_size").GetUInt32());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void RawExport_CancelRemovesPartial()
    {
        string root = TempDir();
        string path = Path.Combine(root, "cancel-raw.eso2");
        string output = Path.Combine(root, "cancel-raw.img");
        try
        {
            using var device = XtsBlockDevice.Create(path, 64L * MiB, Dek(), 512, 1u << 20);
            var info = Info(device);
            RawExportPlan plan = RawPlaintextExporter.CreatePlan(device, info, output);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                RawPlaintextExporter.Export(device, info, plan, output, cancellationToken: cts.Token));
            Assert.False(File.Exists(output));
            Assert.False(File.Exists(output + ".partial"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Qcow2Export_ConvertsAndChecksAgainstRaw()
    {
        string? qemu = FindQemu();
        if (qemu is null)
            throw new InvalidOperationException(
                "qemu-img not found; expected build\\Unified\\redist\\qemu-img.exe or ESO_QEMU_IMG.");

        string root = TempDir();
        string path = Path.Combine(root, "qcow.eso2");
        string qcow2 = Path.Combine(root, "qcow.qcow2");
        string compareRaw = Path.Combine(root, "compare.img");
        byte[] data0 = RandomNumberGenerator.GetBytes(512);
        byte[] data1 = RandomNumberGenerator.GetBytes(512);
        try
        {
            using var device = XtsBlockDevice.Create(path, 64L * MiB, Dek(), 512, 1u << 20);
            device.WriteSector(0, data0);
            device.WriteSector(2048, data1);
            var info = Info(device);
            RawExportPlan plan = RawPlaintextExporter.CreatePlan(device, info, qcow2);

            Qcow2ExportResult result = await Qcow2PlaintextExporter.ExportAsync(
                device, info, plan, qcow2, qemuImgPath: qemu);
            Assert.Equal(plan.VirtualSize, result.VirtualSize);
            Assert.Equal(2UL, result.WrittenBlocks);
            Assert.True(result.Qcow2PhysicalBytes > 0);
            Assert.False(File.Exists(qcow2 + ".raw.partial"));
            Assert.False(File.Exists(qcow2 + ".partial"));

            RawPlaintextExporter.Export(device, info, plan, compareRaw);
            await QemuImgRunner.CompareAsync(qemu, compareRaw, qcow2);

            QemuImgResult infoResult = await QemuImgRunner.RunAsync(
                qemu, new[] { "info", "-f", "qcow2", qcow2 });
            Assert.Contains("virtual size", infoResult.StandardOutput.ToLowerInvariant());
            Assert.Contains("67108864", infoResult.StandardOutput);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Qcow2Export_CancellationCleansPartials()
    {
        string root = TempDir();
        string path = Path.Combine(root, "cancel.eso2");
        string qcow2 = Path.Combine(root, "cancel.qcow2");
        try
        {
            using var device = XtsBlockDevice.Create(path, 64L * MiB, Dek(), 512, 1u << 20);
            var info = Info(device);
            RawExportPlan plan = RawPlaintextExporter.CreatePlan(device, info, qcow2);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Qcow2PlaintextExporter.ExportAsync(
                    device, info, plan, qcow2,
                    qemuImgPath: Path.Combine(root, "qemu-img.exe"),
                    cancellationToken: cts.Token));

            Assert.False(File.Exists(qcow2));
            Assert.False(File.Exists(qcow2 + ".raw.partial"));
            Assert.False(File.Exists(qcow2 + ".partial"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Qcow2Export_QemuFailureCleansPartials()
    {
        string fakeQemu = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "where.exe");
        Assert.True(File.Exists(fakeQemu), "where.exe not available; this test requires Windows.");

        string root = TempDir();
        string path = Path.Combine(root, "fail.eso2");
        string qcow2 = Path.Combine(root, "fail.qcow2");
        try
        {
            using var device = XtsBlockDevice.Create(path, 64L * MiB, Dek(), 512, 1u << 20);
            var info = Info(device);
            RawExportPlan plan = RawPlaintextExporter.CreatePlan(device, info, qcow2);

            await Assert.ThrowsAsync<QemuImgException>(() =>
                Qcow2PlaintextExporter.ExportAsync(
                    device, info, plan, qcow2, qemuImgPath: fakeQemu));

            Assert.False(File.Exists(qcow2));
            Assert.False(File.Exists(qcow2 + ".raw.partial"));
            Assert.False(File.Exists(qcow2 + ".partial"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static string? FindQemu()
    {
        string? resolved = QemuImgLocator.Resolve();
        if (resolved is not null) return resolved;

        string? directory = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && directory is not null; i++)
        {
            foreach (string candidate in new[]
            {
                Path.Combine(directory, "installer", "redist", "qemu", QemuImgLocator.BundledFileName),
                Path.Combine(directory, "build", "Unified", "redist", QemuImgLocator.BundledFileName),
            })
            {
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            directory = Path.GetDirectoryName(directory);
        }
        return null;
    }
}
