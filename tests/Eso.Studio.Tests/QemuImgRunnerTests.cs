using System.IO;
using Eso.Studio.Services;
using Xunit;

namespace Eso.Studio.Tests;

public sealed class QemuImgRunnerTests
{
    [Fact]
    public async Task RunAsync_NonZeroExitCodeIncludesStderr()
    {
        string cmd = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        Assert.True(File.Exists(cmd), "cmd.exe not available; this test requires Windows.");

        QemuImgException ex = await Assert.ThrowsAsync<QemuImgException>(() =>
            QemuImgRunner.RunAsync(cmd, new[] { "/c", "exit", "7" }));

        Assert.Equal(7, ex.ExitCode);
        Assert.Contains("qemu-img 失败", ex.Message);
    }

    [Fact]
    public async Task RunAsync_NonZeroExitCodePreservesRealStderr()
    {
        string cmd = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
        Assert.True(File.Exists(cmd), "cmd.exe not available; this test requires Windows.");

        QemuImgException ex = await Assert.ThrowsAsync<QemuImgException>(() =>
            QemuImgRunner.RunAsync(cmd, new[] { "/c", "echo boom-stderr 1>&2 & exit 7" }));

        Assert.Equal(7, ex.ExitCode);
        Assert.Contains("boom-stderr", ex.StandardError);
        Assert.Contains("boom-stderr", ex.Message);
    }
}
