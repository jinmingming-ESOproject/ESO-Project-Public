using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Eso.Studio.Xts;

namespace Eso.Studio.Services;

/// <summary>
/// `Eso.Studio.exe --persist-mount` 的无窗口入口：登录任务启动后启动驱动、
/// 逐条读取 DPAPI 保护的 DEK，并通过 EsoXtsDisk 重新附加容器。
/// 卷一旦附加，进程即可退出；驱动会继续持有子磁盘。
/// </summary>
public static class PersistentMountRunner
{
    public const string Switch = "--persist-mount";

    public static bool IsMode(string[] args)
    {
        return args.Length > 0 &&
            string.Equals(args[0], Switch, StringComparison.OrdinalIgnoreCase);
    }

    public static int Run()
    {
        PersistentMountLog.Write(
            $"persist-mount start user={Environment.UserName} exe={Environment.ProcessPath}");
        try
        {
            var store = new PersistentMountStore();
            var entries = store.Entries.ToList();
            if (entries.Count == 0)
            {
                PersistentMountLog.Write("persist-mount no entries");
                return 0;
            }

            if (!EnsureDriverRunning())
                return 2;

            // 登录时驱动槽可能仍报告 Attached=1，但根总线在之前的 PDO
            // 移除后处于 CM_PROB_DISABLED_SERVICE。若不先恢复总线，
            // TryFindMounted 会把所有条目都当成 already mounted，最终一个
            // 磁盘也不会重新枚举。先修复总线，再做去重判断。
            var bus = EsoXtsBus.EnsureHealthy();
            PersistentMountLog.Write($"persist-mount bus state={bus.State}: {bus.Detail}");
            if (!bus.Usable)
                return 4;

            using var mutex = new Mutex(false, @"Local\EsoStudioPersistentMount");
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(10)))
                {
                    PersistentMountLog.Write("persist-mount another instance is running");
                    return 3;
                }
            }
            catch (AbandonedMutexException)
            {
                // 上一个进程异常退出；当前进程已取得所有权，继续。
            }

            try
            {
                int failures = 0;
                foreach (var entry in entries)
                {
                    try
                    {
                        if (!File.Exists(entry.ContainerPath))
                        {
                            failures++;
                            string message = "容器不存在：" + entry.ContainerPath;
                            store.UpdateError(entry.ContainerPath, message);
                            PersistentMountLog.Write("persist-mount missing " + message);
                            continue;
                        }

                        if (store.TryFindMounted(entry, out string? existingRoot))
                        {
                            PersistentMountLog.Write(
                                $"persist-mount already mounted path={entry.ContainerPath} root={existingRoot}");
                            continue;
                        }

                        var info = EsoXtsFormatDetector.ReadInfo(entry.ContainerPath);
                        byte[] dek = store.UnprotectDek(entry);
                        try
                        {
                            var result = EsoXtsDiskClient.AttachAsync(
                                entry.ContainerPath,
                                info,
                                dek,
                                entry.ReadOnly,
                                CancellationToken.None).GetAwaiter().GetResult();

                            uint serial = 0;
                            if (!string.IsNullOrWhiteSpace(result.MountRoot))
                                PersistentMountStore.TryGetVolumeSerial(result.MountRoot, out serial);
                            store.UpdateRuntime(
                                entry.ContainerPath,
                                result.DevicePath,
                                result.MountRoot,
                                serial,
                                out _);
                            PersistentMountLog.Write(
                                $"persist-mount attached path={entry.ContainerPath} slot={result.DevicePath} " +
                                $"root={result.MountRoot ?? "<none>"} readOnly={(entry.ReadOnly ? 1 : 0)} " +
                                $"serial={serial:X8}");
                            if (string.IsNullOrWhiteSpace(result.MountRoot))
                            {
                                PersistentMountLog.Write(
                                    "persist-mount attached but no formatted volume; " +
                                    "initialize/format the disk in Disk Management");
                            }
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(dek);
                        }
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        store.UpdateError(entry.ContainerPath, ex.Message);
                        PersistentMountLog.Write(
                            $"persist-mount failed path={entry.ContainerPath}: {ex.Message}");
                    }
                }

                PersistentMountLog.Write($"persist-mount done failures={failures}");
                return failures == 0 ? 0 : 1;
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }
        catch (Exception ex)
        {
            PersistentMountLog.Write("persist-mount fatal: " + ex);
            return 9;
        }
    }

    private static bool EnsureDriverRunning()
    {
        if (!EsoKernelDriver.IsInstalled())
        {
            PersistentMountLog.Write("persist-mount driver not installed");
            return false;
        }
        if (EsoKernelDriver.IsRunning())
        {
            PersistentMountLog.Write("persist-mount driver already running");
            return true;
        }

        PersistentMountLog.Write("persist-mount starting driver");
        if (!EsoKernelDriver.StartDriver(out string error))
        {
            PersistentMountLog.Write("persist-mount driver start failed: " + error);
            return false;
        }

        for (int i = 0; i < 20; i++)
        {
            Thread.Sleep(1000);
            if (EsoKernelDriver.IsRunning())
            {
                PersistentMountLog.Write("persist-mount driver running");
                return true;
            }
        }

        PersistentMountLog.Write("persist-mount driver did not reach RUNNING within 20s");
        return false;
    }
}
