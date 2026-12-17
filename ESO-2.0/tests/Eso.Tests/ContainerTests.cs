using Eso.Core.Crypto;
using Eso.Core.Format;
using Eso.Core.Iso;
using Eso.Core.Packing;
using Eso.Core.Vfs;
using Xunit;

namespace Eso.Tests;

public sealed class ContainerTests
{
    private static string TempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "eso-test-" + Guid.NewGuid().ToString("N"));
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
    public void Key_roles_and_wrong_key_rejection()
    {
        var dir = TempDir();
        try
        {
            var root = VfsNode.NewDirectory("root");
            root.AddFile("a.md", System.Text.Encoding.UTF8.GetBytes("# hi"));
            var iso = Iso9660Writer.Build(root);
            var eso = Path.Combine(dir, "t.eso");
            EsoWriter.CreateNew(Stub(), eso, iso, "read-key-123", "write-key-456", "TEST", 60_000);

            using var container = EsoContainer.Open(eso);
            var read = EsoCrypto.Unlock(container.Header, "read-key-123");
            Assert.Equal(EsoKeyRole.Read, read.Role);
            var write = EsoCrypto.Unlock(container.Header, "write-key-456");
            Assert.Equal(EsoKeyRole.Write, write.Role);
            Assert.Throws<EsoKeyException>(() => EsoCrypto.Unlock(container.Header, "bad-key"));
            container.VerifySample(read.Dek);
            container.VerifySample(write.Dek);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Ui_manifest_is_stored_outside_payload()
    {
        var dir = TempDir();
        try
        {
            var root = VfsNode.NewDirectory("root");
            root.AddFile("README.md", System.Text.Encoding.UTF8.GetBytes("# 首页"));
            var iso = Iso9660Writer.Build(root);
            var eso = Path.Combine(dir, "ui.eso");
            var ui = System.Text.Encoding.UTF8.GetBytes("{\"mode\":\"host\",\"windows\":[]}");
            EsoWriter.CreateNew(Stub(), eso, iso, "read-key-123", "write-key-456", "TEST", 60_000, null, ui);

            using var container = EsoContainer.Open(eso);
            Assert.Equal(ui.Length, container.UiManifest?.Length);
            Assert.Equal(ui, container.UiManifest);
            Assert.True(container.PayloadLength > 0);
            var read = EsoCrypto.Unlock(container.Header, "read-key-123");
            container.VerifySample(read.Dek);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Iso_roundtrip_preserves_names_and_content()
    {
        var dir = TempDir();
        try
        {
            var root = VfsNode.NewDirectory("root");
            root.AddFile("README.md", System.Text.Encoding.UTF8.GetBytes("# 首页"));
            var docs = root.AddDirectory("文档");
            docs.AddFile("说明 文档.md", System.Text.Encoding.UTF8.GetBytes("正文内容"));
            var data = root.AddDirectory("data");
            data.AddFile("table.csv", System.Text.Encoding.UTF8.GetBytes("a,b\r\n1,2"));

            var iso = Iso9660Writer.Build(root);
            var isoPath = Path.Combine(dir, "x.iso");
            File.WriteAllBytes(isoPath, iso);
            var output = Path.Combine(dir, "out");
            Iso9660Reader.Extract(isoPath, output);

            Assert.Equal("# 首页", File.ReadAllText(Path.Combine(output, "README.md")));
            Assert.Equal("正文内容", File.ReadAllText(Path.Combine(output, "文档", "说明 文档.md")));
            Assert.Equal("a,b\r\n1,2", File.ReadAllText(Path.Combine(output, "data", "table.csv")));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Packer_streaming_iso_sets_flag_and_roundtrips()
    {
        var dir = TempDir();
        try
        {
            var source = Path.Combine(dir, "source");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "large.txt"), "流式 ISO 测试内容", System.Text.Encoding.UTF8);
            var eso = Path.Combine(dir, "stream.eso");
            var result = EsoPacker.Create(new EsoPackOptions
            {
                SourceDirectory = source,
                OutputPath = eso,
                ReadKey = "read-key-123",
                WriteKey = "write-key-456",
                HostStubPath = Stub(),
                EnableIsoWriteLayer = true,
                EnableIsoStreaming = true,
            });

            Assert.True(result.Header.HasIsoStreaming);
            Assert.True(result.Writable);
            using var container = EsoContainer.Open(eso);
            var read = EsoCrypto.Unlock(container.Header, "read-key-123");
            container.VerifySample(read.Dek);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Iso_streaming_writer_roundtrip_preserves_names_and_content()
    {
        var dir = TempDir();
        try
        {
            var root = VfsNode.NewDirectory("root");
            root.AddFile("README.md", System.Text.Encoding.UTF8.GetBytes("# 首页"));
            var docs = root.AddDirectory("文档");
            docs.AddFile("说明 文档.md", System.Text.Encoding.UTF8.GetBytes("正文内容"));
            var data = root.AddDirectory("data");
            data.AddFile("table.csv", System.Text.Encoding.UTF8.GetBytes("a,b\r\n1,2"));

            var isoPath = Path.Combine(dir, "stream.iso");
            Iso9660Writer.BuildToFile(root, isoPath);
            Assert.True(new FileInfo(isoPath).Length >= 19 * 2048);

            var output = Path.Combine(dir, "out");
            Iso9660Reader.Extract(isoPath, output);
            Assert.Equal("# 首页", File.ReadAllText(Path.Combine(output, "README.md")));
            Assert.Equal("正文内容", File.ReadAllText(Path.Combine(output, "文档", "说明 文档.md")));
            Assert.Equal("a,b\r\n1,2", File.ReadAllText(Path.Combine(output, "data", "table.csv")));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
