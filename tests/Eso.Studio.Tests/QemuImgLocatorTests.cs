using System.IO;
using Eso.Studio.Services;
using Xunit;

namespace Eso.Studio.Tests;

public sealed class QemuImgLocatorTests
{
    private static string TempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "eso-qemu-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void Resolve_PrefersBundledRedist()
    {
        string root = TempDir();
        try
        {
            string redist = Path.Combine(root, "redist");
            Directory.CreateDirectory(redist);
            string bundled = Path.Combine(redist, QemuImgLocator.BundledFileName);
            File.WriteAllText(bundled, "bundled");

            string? found = QemuImgLocator.Resolve(
                baseDirectory: root,
                environmentValue: string.Empty,
                pathValue: string.Empty);

            Assert.Equal(Path.GetFullPath(bundled), found);
            Assert.True(QemuImgLocator.IsBundled(found, root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Resolve_ExplicitPathWins()
    {
        string root = TempDir();
        try
        {
            string redist = Path.Combine(root, "redist");
            Directory.CreateDirectory(redist);
            File.WriteAllText(Path.Combine(redist, QemuImgLocator.BundledFileName), "bundled");
            string explicitPath = Path.Combine(root, "custom-qemu-img.exe");
            File.WriteAllText(explicitPath, "custom");

            string? found = QemuImgLocator.Resolve(
                configuredPath: explicitPath,
                baseDirectory: root,
                environmentValue: string.Empty,
                pathValue: string.Empty);

            Assert.Equal(Path.GetFullPath(explicitPath), found);
            Assert.False(QemuImgLocator.IsBundled(found, root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
