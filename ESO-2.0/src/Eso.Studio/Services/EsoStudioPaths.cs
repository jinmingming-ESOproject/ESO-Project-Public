using System.IO;

namespace Eso.Studio.Services;

/// <summary>
/// 把运行期数据固定在应用安装目录内，避免把缓存、会话副本和日志写进用户 AppData。
/// 目录布局：
///   data\   最近容器、语言等轻量状态
///   cache\  WebView 预览页等可重建缓存
///   logs\   启动错误日志
///   runtime\宿主副本和每次会话的物化文件
/// </summary>
public static class EsoStudioPaths
{
    public static string BaseDirectory => Path.GetFullPath(AppContext.BaseDirectory);

    public static string DataDirectory => Path.Combine(BaseDirectory, "data");
    public static string CacheDirectory => Path.Combine(BaseDirectory, "cache");
    public static string LogDirectory => Path.Combine(BaseDirectory, "logs");
    public static string RuntimeDirectory => Path.Combine(BaseDirectory, "runtime");
    public static string RedistDirectory => Path.Combine(BaseDirectory, "redist");
    public static string QemuImgPath => Path.Combine(RedistDirectory, "qemu-img.exe");

    public static string LanguageFile => Path.Combine(BaseDirectory, "language.txt");
    public static string LastContainerFile => Path.Combine(DataDirectory, "last-container.txt");
    public static string StartupLogFile => Path.Combine(LogDirectory, "startup-error.log");
    public static string ApiKeyFile => Path.Combine(DataDirectory, "api-key.txt");
    public static string AuthWhitelistFile => Path.Combine(DataDirectory, "auth-whitelist.json");
    public static string PersistentMountFile => Path.Combine(DataDirectory, "persistent-mounts.json");
    public static string AuthLogFile => Path.Combine(LogDirectory, "auth-agent.log");
    public static string PersistentMountLogFile => Path.Combine(LogDirectory, "persistent-mount.log");
    public static string DriverInstallLogFile => Path.Combine(LogDirectory, "driver-install.log");
    public static string DriverlessExportLogFile => Path.Combine(LogDirectory, "driverless-export.log");
    public static string QemuImgLogFile => Path.Combine(LogDirectory, "qemu-img.log");
    public static string CowFallbackDirectory => Path.Combine(RuntimeDirectory, "cow");
    public static string MountFallbackDirectory => Path.Combine(RuntimeDirectory, "mounts");

    public static string EnsureDataDirectory()
    {
        Directory.CreateDirectory(DataDirectory);
        return DataDirectory;
    }

    public static string EnsureCacheDirectory()
    {
        Directory.CreateDirectory(CacheDirectory);
        return CacheDirectory;
    }

    public static string EnsureLogDirectory()
    {
        Directory.CreateDirectory(LogDirectory);
        return LogDirectory;
    }

    public static string EnsureRuntimeDirectory()
    {
        Directory.CreateDirectory(RuntimeDirectory);
        return RuntimeDirectory;
    }
}
