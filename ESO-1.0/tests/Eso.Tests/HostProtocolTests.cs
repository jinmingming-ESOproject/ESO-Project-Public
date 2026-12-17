using Eso.Core.Crypto;
using Eso.Core.Format;
using Eso.Core.Iso;
using Eso.Core.Packing;
using Eso.Core.Protocol;
using Xunit;

namespace Eso.Tests;

public sealed class HostProtocolTests
{
    private static string? Stub()
    {
        var fromEnv = Environment.GetEnvironmentVariable("ESO_HOST_STUB");
        return !string.IsNullOrEmpty(fromEnv) && File.Exists(fromEnv) ? fromEnv : null;
    }

    [Fact]
    public async Task Full_roundtrip_via_eso_host()
    {
        var stub = Stub();
        if (stub is null) return; // 未提供单文件宿主时跳过（构建脚本会提供）。

        var dir = Path.Combine(Path.GetTempPath(), "eso-host-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var source = Path.Combine(dir, "source");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "README.md"), "# Hello ESO\n\n- [说明](docs/guide.md)");
            Directory.CreateDirectory(Path.Combine(source, "docs"));
            File.WriteAllText(Path.Combine(source, "docs", "guide.md"), "# Guide\n内容");
            File.WriteAllBytes(Path.Combine(source, "blob.bin"), Enumerable.Range(0, 4096).Select(i => (byte)i).ToArray());

            var eso = Path.Combine(dir, "test.eso");
            EsoPacker.Create(new EsoPackOptions
            {
                SourceDirectory = source,
                OutputPath = eso,
                ReadKey = "read-key-123",
                WriteKey = "write-key-456",
                HostStubPath = stub,
                Iterations = 60_000,
                EnableIsoWriteLayer = true,
            });

            // 只读角色
            await using (var host = await EsoSessionHost.StartAsync(eso))
            {
                await Assert.ThrowsAsync<EsoRemoteException>(async () => await host.Client.UnlockAsync("bad-key"));
                var info = await host.Client.UnlockAsync("read-key-123");
                Assert.Equal("read", info.Role);
                var entries = await host.Client.ListAsync("");
                Assert.Contains(entries, e => e.Name == "README.md" && !e.IsDirectory);
                var readme = await host.Client.ReadAsync("README.md");
                Assert.Contains("Hello ESO", System.Text.Encoding.UTF8.GetString(readme));
                await Assert.ThrowsAsync<EsoRemoteException>(async () =>
                    await host.Client.WriteAsync("notes.txt", new byte[] { 1, 2, 3 }));
            }

            // 写入角色
            await using (var host = await EsoSessionHost.StartAsync(eso))
            {
                var info = await host.Client.UnlockAsync("write-key-456");
                Assert.Equal("write", info.Role);

                await host.Client.WriteAsync("notes.txt", System.Text.Encoding.UTF8.GetBytes("备注"));
                await host.Client.CreateDirectoryAsync("新建目录");
                await host.Client.CreateFileAsync("新建目录/新文件.md", System.Text.Encoding.UTF8.GetBytes("# 新文件"));
                await host.Client.RenameAsync("notes.txt", "改名.txt");
                var save = await host.Client.SaveAsync();
                Assert.True(save.FileSize > 0);
            }

            // 重新打开原文件验证保存结果
            using var container = EsoContainer.Open(eso);
            var unlocked = EsoCrypto.Unlock(container.Header, "write-key-456");
            var isoPath = Path.Combine(dir, "check.iso");
            container.DecryptTo(isoPath, unlocked.Dek);
            var output = Path.Combine(dir, "extracted");
            Iso9660Reader.Extract(isoPath, output);
            Assert.Equal("备注", File.ReadAllText(Path.Combine(output, "改名.txt")));
            Assert.Equal("# 新文件", File.ReadAllText(Path.Combine(output, "新建目录", "新文件.md")));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task Host_describes_ui_and_accepts_field_values()
    {
        var stub = Stub();
        if (stub is null) return;

        var dir = Path.Combine(Path.GetTempPath(), "eso-ui-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var source = Path.Combine(dir, "source");
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "README.md"), "# UI");
            var ui = System.Text.Encoding.UTF8.GetBytes("""
            {"version":"eso-ui/1","mode":"host","riskNotice":"test",
             "windows":[{"id":"unlock","title":"解锁","fields":[
               {"id":"key","label":"密钥","type":"password","required":true,"sensitive":true},
               {"id":"note","label":"备注","type":"text"}],
               "buttons":[{"id":"enter","label":"进入","default":true}]}]}
            """);
            var eso = Path.Combine(dir, "ui.eso");
            EsoPacker.Create(new EsoPackOptions
            {
                SourceDirectory = source,
                OutputPath = eso,
                ReadKey = "read-key-123",
                WriteKey = "write-key-456",
                HostStubPath = stub,
                Iterations = 60_000,
                UiManifest = ui,
                EnableIsoWriteLayer = true,
            });

            await using (var host = await EsoSessionHost.StartAsync(eso))
            {
                var spec = await host.Client.DescribeUiAsync();
                Assert.Equal("host", spec.Mode);
                Assert.Single(spec.Windows);
                Assert.Contains(spec.Windows[0].Fields, f => f.Id == "key" && f.Type == "password");
                await host.Client.SubmitUiAsync(spec.Windows[0], "enter",
                    new Dictionary<string, string> { ["key"] = "read-key-123", ["note"] = "test" });
                var info = await host.Client.UnlockAsync("read-key-123",
                    new Dictionary<string, string> { ["note"] = "test" });
                Assert.Equal("read", info.Role);
                Assert.Contains(await host.Client.ListAsync(""), e => e.Name == "README.md");
            }

            using (var container = EsoContainer.Open(eso))
            {
                Assert.Equal(ui, container.UiManifest);
            }

            // 保存后界面清单必须仍然存在，且不进入加密载荷。
            var sessionRoot = Path.Combine(dir, "session");
            using (var volume = EsoVolume.Mount(eso, "write-key-456", sessionRoot, eso, null, eso))
            {
                volume.Save();
            }
            using var saved = EsoContainer.Open(eso);
            Assert.Equal(ui, saved.UiManifest);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
