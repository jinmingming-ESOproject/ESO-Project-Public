using System.IO;

namespace Eso.Studio.Services;

internal static class PersistentMountLog
{
    public static void Write(string message)
    {
        try
        {
            EsoStudioPaths.EnsureLogDirectory();
            string path = EsoStudioPaths.PersistentMountLogFile;
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                File.Move(path, path + ".1", overwrite: true);
            File.AppendAllText(
                path,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 登录恢复失败时不能再因为日志失败抛出异常。
        }
    }
}
