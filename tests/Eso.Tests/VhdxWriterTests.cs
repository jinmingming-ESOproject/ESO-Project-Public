using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Eso.Core.Format;
using Eso.Payload.Vhd;
using Xunit;

namespace Eso.Tests;

public sealed class VhdxWriterTests
{
    [Fact]
    public void Crc32C_KnownVector()
    {
        uint actual = Crc32C.Compute(Encoding.ASCII.GetBytes("123456789"));
        Assert.Equal(0xE3069283u, actual);
    }

    [Fact]
    public void EstimateDataStart_2TiB_IsTwentyMiB()
    {
        ulong dataStart = EsoDynamicVhdxWriter.EstimateDataStart(
            2UL * 1024 * 1024 * 1024 * 1024, 4096, 1u << 20);
        Assert.Equal(20UL * 1024 * 1024, dataStart);
    }

    [Fact]
    public void DynamicVhdx_WritesHeadersBatAndPayload()
    {
        string root = Path.Combine(Path.GetTempPath(), "eso-vhdx-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "test.vhdx");
        const uint blockSize = 1u << 20;
        byte[] block0 = RandomNumberGenerator.GetBytes((int)blockSize);
        byte[] block2 = RandomNumberGenerator.GetBytes((int)blockSize);

        try
        {
            using (var writer = EsoDynamicVhdxWriter.Create(path, 64UL << 20, 4096, blockSize))
            {
                writer.WriteBlock(0, block0);
                writer.WriteBlock(2, block2);
                writer.Complete();
            }

            byte[] file = File.ReadAllBytes(path);
            Assert.Equal(6L << 20, file.Length);

            Assert.Equal("vhdxfile", Encoding.ASCII.GetString(file, 0, 8));
            Assert.Equal("head", Encoding.ASCII.GetString(file, 64 << 10, 4));
            Assert.Equal("head", Encoding.ASCII.GetString(file, 128 << 10, 4));
            Assert.Equal("regi", Encoding.ASCII.GetString(file, 192 << 10, 4));
            Assert.Equal("regi", Encoding.ASCII.GetString(file, 256 << 10, 4));

            const int batOffset = 3 << 20;
            ulong entry0 = BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(batOffset, 8));
            ulong entry2 = BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(batOffset + 16, 8));
            Assert.Equal(6UL, entry0 & 7);
            Assert.Equal(6UL, entry2 & 7);

            int data0 = (int)((entry0 >> 20) << 20);
            int data2 = (int)((entry2 >> 20) << 20);
            Assert.True(file.AsSpan(data0, (int)blockSize).SequenceEqual(block0));
            Assert.True(file.AsSpan(data2, (int)blockSize).SequenceEqual(block2));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DynamicVhdx_DisposeWithoutComplete_RemovesPartial()
    {
        string root = Path.Combine(Path.GetTempPath(), "eso-vhdx-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "cancel.vhdx");
        try
        {
            var writer = EsoDynamicVhdxWriter.Create(path, 64UL << 20, 4096, 1u << 20);
            writer.Dispose();
            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + ".partial"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DynamicVhd_WritesHeadersBatPayloadAndGaps()
    {
        string root = Path.Combine(Path.GetTempPath(), "eso-vhd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "test.vhd");
        const uint blockSize = EsoDynamicVhdWriter.DefaultBlockSize;
        byte[] block0 = RandomNumberGenerator.GetBytes((int)blockSize);
        byte[] block2 = RandomNumberGenerator.GetBytes((int)blockSize);

        try
        {
            using (var writer = EsoDynamicVhdWriter.Create(path, 64UL << 20, blockSize))
            {
                writer.WriteBlock(0, block0);
                writer.WriteBlock(2, block2);
                writer.Complete();
            }

            byte[] file = File.ReadAllBytes(path);
            ulong dataStart = EsoDynamicVhdWriter.EstimateDataStart(64UL << 20, blockSize);
            long expectedLength = (long)(dataStart + 2 * ((ulong)blockSize + EsoDynamicVhdWriter.BlockGap) + EsoDynamicVhdWriter.FooterSize);
            Assert.Equal(expectedLength, file.Length);
            Assert.Equal("conectix", Encoding.ASCII.GetString(file, 0, 8));
            Assert.Equal("cxsparse", Encoding.ASCII.GetString(file, 512, 8));
            Assert.Equal("conectix", Encoding.ASCII.GetString(file, file.Length - 512, 8));
            Assert.Equal(64L << 20, ReadVhdCapacity(file));

            Assert.Equal((uint)(dataStart / 512), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(1536, 4)));
            ulong block2Offset = dataStart + blockSize + EsoDynamicVhdWriter.BlockGap;
            Assert.Equal((uint)(block2Offset / 512), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(1544, 4)));
            Assert.Equal(0xFFFFFFFFu, BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(1540, 4)));

            Assert.True(file.AsSpan((int)dataStart, (int)blockSize).SequenceEqual(block0));
            Assert.True(file.AsSpan((int)block2Offset, (int)blockSize).SequenceEqual(block2));
            Assert.True(file.AsSpan((int)(dataStart + blockSize), (int)EsoDynamicVhdWriter.BlockGap)
                .IndexOfAnyExcept((byte)0) < 0);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DynamicVhd_DisposeWithoutComplete_RemovesPartial()
    {
        string root = Path.Combine(Path.GetTempPath(), "eso-vhd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "cancel.vhd");
        try
        {
            var writer = EsoDynamicVhdWriter.Create(path, 64UL << 20);
            writer.Dispose();
            Assert.False(File.Exists(path));
            Assert.False(File.Exists(path + ".partial"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DynamicVhd_CompleteReplacesExistingTargetWithoutLosingOldFileOnFailure()
    {
        string root = Path.Combine(Path.GetTempPath(), "eso-vhd-replace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "replace.vhd");
        File.WriteAllText(path, "old-target");
        byte[] payload = RandomNumberGenerator.GetBytes((int)EsoDynamicVhdWriter.DefaultBlockSize);
        try
        {
            using (var writer = EsoDynamicVhdWriter.Create(path, 64UL << 20))
            {
                writer.WriteBlock(0, payload);
                writer.Complete();
            }

            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".partial"));
            byte[] file = File.ReadAllBytes(path);
            ulong dataStart = EsoDynamicVhdWriter.EstimateDataStart(64UL << 20);
            Assert.True(file.AsSpan((int)dataStart, payload.Length).SequenceEqual(payload));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DynamicVhd_CompleteFailurePreservesPartial()
    {
        string root = Path.Combine(Path.GetTempPath(), "eso-vhd-preserve-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "target.vhd");
        Directory.CreateDirectory(path); // 目标路径被目录占用，提交必然失败
        byte[] payload = RandomNumberGenerator.GetBytes((int)EsoDynamicVhdWriter.DefaultBlockSize);
        try
        {
            var writer = EsoDynamicVhdWriter.Create(path, 64UL << 20);
            writer.WriteBlock(0, payload);
            Assert.Throws<EsoAtomicFileException>(() => writer.Complete());
            writer.Dispose();

            Assert.True(File.Exists(path + ".partial"));
            Assert.True(Directory.Exists(path));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DynamicVhdx_CompleteReplacesExistingTargetAndFailurePreservesPartial()
    {
        string root = Path.Combine(Path.GetTempPath(), "eso-vhdx-replace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "replace.vhdx");
        File.WriteAllText(path, "old-target");
        const uint blockSize = 1u << 20;
        byte[] payload = RandomNumberGenerator.GetBytes((int)blockSize);
        try
        {
            using (var writer = EsoDynamicVhdxWriter.Create(path, 64UL << 20, 4096, blockSize))
            {
                writer.WriteBlock(0, payload);
                writer.Complete();
            }

            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".partial"));
            byte[] file = File.ReadAllBytes(path);
            int data0 = (int)EsoDynamicVhdxWriter.EstimateDataStart(64UL << 20, 4096, blockSize);
            Assert.True(file.AsSpan(data0, payload.Length).SequenceEqual(payload));

            string blocked = Path.Combine(root, "blocked.vhdx");
            Directory.CreateDirectory(blocked);
            var failed = EsoDynamicVhdxWriter.Create(blocked, 64UL << 20, 4096, blockSize);
            failed.WriteBlock(0, payload);
            Assert.Throws<EsoAtomicFileException>(() => failed.Complete());
            failed.Dispose();
            Assert.True(File.Exists(blocked + ".partial"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static long ReadVhdCapacity(byte[] file)
    {
        int footer = file.Length - 512;
        Assert.Equal("conectix", Encoding.ASCII.GetString(file, footer, 8));
        return BinaryPrimitives.ReadInt64BigEndian(file.AsSpan(footer + 48, 8));
    }
}
