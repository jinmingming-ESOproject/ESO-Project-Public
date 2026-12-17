using System;
using System.Collections.Generic;
using System.IO;

namespace Eso.Studio.Services;

/// <summary>
/// 定位 qemu-img。安装包把 qemu-img.exe 和 WinFsp MSI 一同放在 &lt;安装目录&gt;\redist，
/// 因此默认优先使用内置副本，不需要用户安装 QEMU 或修改 PATH。
/// 查找顺序：显式配置 → ESO_QEMU_IMG → 安装目录 redist → PATH。
/// </summary>
public static class QemuImgLocator
{
    public const string BundledFileName = "qemu-img.exe";
    public const string EnvironmentVariable = "ESO_QEMU_IMG";

    public static string BundledPath =>
        Path.Combine(EsoStudioPaths.RedistDirectory, BundledFileName);

    public static bool IsBundled(string? path, string? baseDirectory = null) =>
        !string.IsNullOrWhiteSpace(path) &&
        PathsEqual(
            Path.GetFullPath(path),
            Path.GetFullPath(Path.Combine(
                string.IsNullOrWhiteSpace(baseDirectory) ? EsoStudioPaths.BaseDirectory : baseDirectory,
                "redist",
                BundledFileName)));

    public static string? Resolve(
        string? configuredPath = null,
        string? baseDirectory = null,
        string? environmentValue = null,
        string? pathValue = null)
    {
        string bundled = Path.Combine(
            string.IsNullOrWhiteSpace(baseDirectory) ? EsoStudioPaths.BaseDirectory : baseDirectory,
            "redist",
            BundledFileName);

        foreach (string? candidate in new[]
        {
            configuredPath,
            environmentValue ?? Environment.GetEnvironmentVariable(EnvironmentVariable),
            bundled,
        })
        {
            string? normalized = NormalizeExecutable(candidate);
            if (normalized is not null) return normalized;
        }

        foreach (string directory in EnumeratePathDirectories(pathValue ?? Environment.GetEnvironmentVariable("PATH")))
        {
            string candidate = Path.Combine(directory, BundledFileName);
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }

        return null;
    }

    public static IReadOnlyList<string> Candidates(string? baseDirectory = null)
    {
        string bundled = Path.Combine(
            string.IsNullOrWhiteSpace(baseDirectory) ? EsoStudioPaths.BaseDirectory : baseDirectory,
            "redist",
            BundledFileName);
        return new[] { bundled };
    }

    private static string? NormalizeExecutable(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        try
        {
            string full = Path.GetFullPath(candidate.Trim().Trim('"'));
            return File.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static IEnumerable<string> EnumeratePathDirectories(string? pathValue)
    {
        if (string.IsNullOrWhiteSpace(pathValue)) yield break;
        foreach (string raw in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string directory = raw.Trim().Trim('"');
            if (directory.Length == 0) continue;
            yield return directory;
        }
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
