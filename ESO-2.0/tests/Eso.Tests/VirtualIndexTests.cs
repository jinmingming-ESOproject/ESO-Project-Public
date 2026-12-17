using System.Text;
using Eso.Core.Iso;
using Eso.Core.Packing;
using Eso.Core.Vfs;
using Xunit;

namespace Eso.Tests;

public sealed class VirtualIndexTests
{
    private static string TempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "eso-vfs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Stub()
    {
        var fromEnv = Environment.GetEnvironmentVariable("ESO_HOST_STUB");
        if (!string.IsNullOrEmpty(fromEnv) && File.Exists(fromEnv)) return fromEnv;
        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
        if (File.Exists(notepad)) return notepad;
        throw new InvalidOperationException("找不到可用于测试的 PE 存根。");
    }

    [Fact]
    public void Random_access_volume_indexes_and_reads_without_extracting()
    {
        var dir = TempDir();
        try
        {
            var root = VfsNode.NewDirectory("root");
            var readme = Encoding.UTF8.GetBytes("# 首页\n\n按需解密读取。");
            root.AddFile("README.md", readme);
            var docs = root.AddDirectory("文档");
            docs.AddFile("说明.md", Encoding.UTF8.GetBytes("正文"));

            var iso = Iso9660Writer.Build(root);
            var eso = Path.Combine(dir, "vfs.eso");
            EsoWriter.CreateNew(Stub(), eso, iso, "read-key-123", "write-key-456", "TEST", 60_000);

            using var volume = EsoRandomAccessVolume.Open(eso, "read-key-123");
            var index = Iso9660Index.Build(volume);

            var entry = index.Find("README.md");
            Assert.NotNull(entry);
            Assert.False(entry!.IsDirectory);
            Assert.Equal(readme.Length, entry.Size);

            var bytes = volume.ReadBytes(entry.ExtentOffset, (int)entry.Size);
            Assert.Equal(readme, bytes);

            var folder = index.Find("文档");
            Assert.NotNull(folder);
            Assert.True(folder!.IsDirectory);
            Assert.Single(folder.Children);
            Assert.Equal("说明.md", folder.Children[0].Name);

            // 随机跨块读取：从描述符之后读到镜像末尾（不超过 40KB）。
            int crossLength = (int)Math.Min(40 * 1024, volume.Length - 16L * 2048);
            var cross = volume.ReadBytes(16L * 2048, crossLength);
            Assert.Equal(crossLength, cross.Length);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Random_access_volume_rejects_read_key_when_written_with_same_key()
    {
        // 只验证错误密钥不会建立视图，避免在无宿主环境下误读。
        var dir = TempDir();
        try
        {
            var root = VfsNode.NewDirectory("root");
            root.AddFile("README.md", Encoding.UTF8.GetBytes("# hi"));
            var iso = Iso9660Writer.Build(root);
            var eso = Path.Combine(dir, "bad.eso");
            EsoWriter.CreateNew(Stub(), eso, iso, "read-key-123", "write-key-456", "TEST", 60_000);
            Assert.ThrowsAny<Exception>(() =>
            {
                using var _ = EsoRandomAccessVolume.Open(eso, "not-a-key");
            });
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
