using System.Collections.ObjectModel;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Eso.Core.Packing;
using Eso.Core.Protocol;
using Eso.Studio.Dialogs;
using Eso.Studio.Services;
using Eso.Studio.Xts;
using Microsoft.Win32;

namespace Eso.Studio;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<NodeVm> _roots = new();
    private readonly string? _startupPath;
    private StudioSession? _session;
    private EsoApiServer? _apiServer;
    private NodeVm? _selected;
    private string? _currentPath;
    private string? _homePath;
    private string? _markdownSource;
    private string? _csvText;
    private string? _localTempPath;
    private PreviewKind _currentKind = PreviewKind.Binary;
    private bool _editing;
    private bool _dirty;
    private bool _mediaPlaying;
    private bool _suppressEditorChange;
    private bool _webReady;
    private bool _webInitFailed;
    private Task<bool>? _webInitTask;
    private Action? _messageAction;
    private EsoVirtualDisk? _standaloneVhd;
    private string? _standaloneVhdPath;
    private int _externalNodeBudget;
    private IVirtualMount? _externalMount;
    private string? _currentKey;
    private string? _externalMountError;

    public MainWindow(string? startupPath)
    {
        InitializeComponent();
        _startupPath = startupPath;
        StatusRight.Text = EsoKernelDriver.StatusText();
        Tree.ItemsSource = _roots;
        Loaded += OnLoaded;
        MediaPlayer.MediaFailed += (_, e) => ShowMessage("无法播放", e.ErrorException?.Message ?? "媒体格式不受支持。");
    }

    private bool CanWrite => !IsExternalVhdPreview && _session?.CanWrite == true;

    private bool IsExternalVhdPreview =>
        _externalMount is not null &&
        (_standaloneVhd is not null ||
         (_session is { } session &&
          (string.Equals(session.Info.PayloadKind, "vhd", StringComparison.OrdinalIgnoreCase) ||
           string.Equals(session.Info.PayloadKind, "vhdx", StringComparison.OrdinalIgnoreCase))));

    private string ContainerDisplayName =>
        _standaloneVhdPath is not null
            ? Path.GetFileName(_standaloneVhdPath)
            : _session?.Info.ContainerName ?? "VHD 预览";

    private long CurrentVolumeLength()
    {
        if (_session is not null) return _session.Info.PlainLength;
        string? root = _standaloneVhd?.VolumeRoot;
        if (string.IsNullOrEmpty(root)) root = _externalMount?.MountPath;
        if (!string.IsNullOrEmpty(root) &&
            GetDiskFreeSpaceEx(root, out _, out ulong total, out _))
        {
            return total > (ulong)long.MaxValue ? long.MaxValue : (long)total;
        }
        return 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(
        string directoryName, out ulong freeBytesAvailable,
        out ulong totalBytes, out ulong totalFreeBytes);

    private void RefreshDriverStatus()
    {
        StatusRight.Text = EsoKernelDriver.StatusText();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _ = EnsureWebViewAsync();
        if (!string.IsNullOrWhiteSpace(_startupPath) && File.Exists(_startupPath))
        {
            if (TryGetPersistentMountRoot(_startupPath, out string? startupRoot))
            {
                if (!string.IsNullOrWhiteSpace(startupRoot))
                {
                    SetStatus($"已由登录任务挂载为 {startupRoot}；未重复打开 ESOX 解锁窗口。");
                    return;
                }
                // 已附加但未格式化/没有盘符：仍打开 ESOX 窗口，让用户能
                // 查看状态、打开磁盘管理或卸载 PDO。
            }
            await OpenContainerAsync(_startupPath);
            return;
        }
        var last = ReadLastContainer();
        if (!string.IsNullOrWhiteSpace(last) && File.Exists(last))
        {
            if (TryGetPersistentMountRoot(last, out string? persistentRoot))
            {
                if (!string.IsNullOrWhiteSpace(persistentRoot))
                {
                    SetStatus($"已由登录任务挂载为 {persistentRoot}；未重复打开 ESOX 解锁窗口。");
                    return;
                }
                // 已附加但未格式化/没有盘符：继续打开 ESOX 窗口。
            }
            await OpenContainerAsync(last);
        }
    }

    private static bool TryGetPersistentMountRoot(string path, out string? mountRoot)
    {
        try
        {
            return new PersistentMountStore().TryFindMounted(path, out mountRoot);
        }
        catch
        {
            mountRoot = null;
            return false;
        }
    }

    private static string LastContainerPathFile => EsoStudioPaths.LastContainerFile;

    private static void SaveLastContainer(string path)
    {
        try
        {
            var file = LastContainerPathFile;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, Path.GetFullPath(path), new UTF8Encoding(false));
        }
        catch { }
    }

    private static string? ReadLastContainer()
    {
        try
        {
            var file = LastContainerPathFile;
            return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }
        catch { return null; }
    }

    private async Task<bool> EnsureWebViewAsync()
    {
        if (_webReady) return true;
        if (_webInitFailed) return false;
        _webInitTask ??= InitWebViewAsync();
        return await _webInitTask;
    }

    private async Task<bool> InitWebViewAsync()
    {
        try
        {
            await WebView.EnsureCoreWebView2Async();
            var core = WebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.WebMessageReceived += OnWebMessage;
            core.NavigationStarting += OnWebNavigationStarting;
            _webReady = true;
            return true;
        }
        catch
        {
            _webInitFailed = true;
            return false;
        }
    }

    private void OnWebNavigationStarting(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationStartingEventArgs e)
    {
        const string prefix = "eso-open:";
        if (e.Uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
            var tail = e.Uri[prefix.Length..].TrimStart('/');
            try { tail = Uri.UnescapeDataString(tail); } catch { }
            if (!string.IsNullOrWhiteSpace(tail)) Dispatcher.BeginInvoke(() => _ = OpenPathAsync(tail));
            return;
        }
        if (e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            e.Uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            e.Cancel = true;
            try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }
        }
    }

    private void OnWebMessage(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            var type = document.RootElement.GetProperty("type").GetString();
            if (string.Equals(type, "open", StringComparison.Ordinal))
            {
                var path = document.RootElement.GetProperty("path").GetString();
                if (!string.IsNullOrWhiteSpace(path)) _ = OpenPathAsync(path);
            }
            else if (string.Equals(type, "external", StringComparison.Ordinal))
            {
                var url = document.RootElement.GetProperty("url").GetString();
                if (!string.IsNullOrWhiteSpace(url) &&
                    (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                     url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)))
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
        }
        catch { }
    }

    // ── 打开 / 新建容器 ─────────────────────────────────────────────

    private async void OnOpenContainer(object sender, RoutedEventArgs e) => await PickAndOpenAsync();

    private async Task PickAndOpenAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "打开 ESO / ESOX 容器",
            Filter = "ESO 家族 (*.eso;*.eso2;*.eso3;*.esox)|*.eso;*.eso2;*.eso3;*.esox|" +
                     "虚拟磁盘 (*.vhd;*.vhdx)|*.vhd;*.vhdx|" +
                     "ESO 容器 (*.eso)|*.eso|ESO2 磁盘 (*.eso2)|*.eso2|ESO3 磁盘 (*.eso3)|*.eso3|" +
                     "加密密钥 (*.esokey)|*.esokey|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() == true) await OpenContainerAsync(dialog.FileName);
    }

    private async Task OpenContainerAsync(string path)
    {
        if (!File.Exists(path))
        {
            UiMessageBox.Show(this, "文件不存在：" + path, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var xtsFormat = EsoXtsFormatDetector.Detect(path);
        string extension = Path.GetExtension(path);
        if (extension.Equals(".vhd", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".vhdx", StringComparison.OrdinalIgnoreCase))
        {
            await OpenStandaloneVhdAsync(path);
            return;
        }
        if (extension.Equals(".esokey", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var envelope = Esokey.Load(path);
                UiMessageBox.Show(this,
                    $"ESO 加密密钥文件\n\nkey_id：{envelope.KeyId}\n" +
                    $"KDF：Argon2id，m={envelope.MemoryKiB} KiB，t={envelope.Iterations}，p={envelope.Parallelism}\n" +
                    $"文件：{path}\n\n在“打开 ESO2/ESO3 磁盘”窗口选择“密钥文件…”即可用它解锁容器。",
                    "ESO 加密密钥", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                UiMessageBox.Show(this, "无法读取密钥文件：\n" + ex.Message,
                    "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return;
        }
        if (xtsFormat is not null ||
            (extension.Equals(".eso2", StringComparison.OrdinalIgnoreCase) ||
             extension.Equals(".eso3", StringComparison.OrdinalIgnoreCase)))
        {
            await OpenEsoXtsDiskAsync(path);
            return;
        }

        if (!await ConfirmDiscardOrSaveAsync()) return;

        SetBusy(true, "正在启动容器内的宿主…");
        StudioSession? session = null;
        try
        {
            await CloseSessionAsync();
            session = await StudioSession.StartAsync(path);
        }
        catch (Exception ex)
        {
            SetBusy(false, "就绪");
            UiMessageBox.Show(this, "无法打开容器：\n" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        string? error = null;
        UiSpecDto uiSpec;
        try
        {
            uiSpec = await session.DescribeUiAsync();
        }
        catch
        {
            uiSpec = new UiSpecDto { Mode = "safe" };
        }

        if (uiSpec.Mode == "host" && uiSpec.Windows is { Count: > 0 })
        {
            while (true)
            {
                var values = UiRunner.Run(this, uiSpec, error);
                if (values is null)
                {
                    await session.DisposeAsync();
                    SetBusy(false, "已取消");
                    return;
                }
                var key = UiRunner.GetKey(uiSpec, values);
                if (key is null)
                {
                    await session.DisposeAsync();
                    SetBusy(false, "容器界面无效");
                    UiMessageBox.Show(this,
                        "容器声明的界面没有可用的密钥输入框，已拒绝解锁。",
                        "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                try
                {
                    SetBusy(true, "正在解密卷…");
                    var info = await session.UnlockAsync(key, values);
                    _session = session;
                    _homePath = info.HomePath;
                    MountVirtualDirectory(path, key);
                    SaveLastContainer(path);
                    await AfterUnlockAsync(info);
                    SetBusy(false, "已解锁");
                    return;
                }
                catch (EsoRemoteException ex)
                {
                    error = ex.Message;
                    SetBusy(false, "密钥不正确");
                }
                catch (Exception ex)
                {
                    await session.DisposeAsync();
                    SetBusy(false, "就绪");
                    UiMessageBox.Show(this, "解锁失败：\n" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
            }
        }

        while (true)
        {
            var key = KeyPromptWindow.Prompt(this, Path.GetFileName(path), error);
            if (key is null)
            {
                await session.DisposeAsync();
                SetBusy(false, "已取消");
                return;
            }
            try
            {
                SetBusy(true, "正在解密卷…");
                var info = await session.UnlockAsync(key);
                _session = session;
                _homePath = info.HomePath;
                MountVirtualDirectory(path, key);
                SaveLastContainer(path);
                await AfterUnlockAsync(info);
                SetBusy(false, "已解锁");
                return;
            }
            catch (EsoRemoteException ex)
            {
                error = ex.Message;
                SetBusy(false, "密钥不正确");
            }
            catch (Exception ex)
            {
                await session.DisposeAsync();
                SetBusy(false, "就绪");
                UiMessageBox.Show(this, "解锁失败：\n" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }
    }

    private async Task OpenEsoXtsDiskAsync(string path)
    {
        if (!await ConfirmDiscardOrSaveAsync()) return;

        try
        {
            var info = EsoXtsFormatDetector.ReadInfo(path);
            await CloseSessionAsync();
            SaveLastContainer(path);
            SetStatus($"ESOX 磁盘：{info.FormatLabel} · {info.SizeLabel}");
            var window = new EsoXtsDiskWindow(path, info) { Owner = this };
            window.ShowDialog();
            SetStatus("就绪");
        }
        catch (Exception ex)
        {
            UiMessageBox.Show(this, "无法打开 ESO2/ESO3 磁盘：\n" + ex.Message,
                "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task OpenStandaloneVhdAsync(string path)
    {
        if (!await ConfirmDiscardOrSaveAsync()) return;
        SetBusy(true, "正在只读附加 VHD/VHDX…");
        try
        {
            await CloseSessionAsync();
            string mountFolder = Path.Combine(
                EsoStudioPaths.EnsureRuntimeDirectory(),
                "vhd-preview-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(mountFolder);
            EsoVirtualDisk? disk = null;
            try
            {
                disk = await Task.Run(() => EsoVirtualDisk.Attach(path, writable: false, mountFolder));
                if (disk.NeedsFormat || string.IsNullOrWhiteSpace(disk.VolumeRoot) ||
                    !Directory.Exists(disk.VolumeRoot))
                {
                    string message = disk.StatusMessage;
                    disk.Dispose();
                    disk = null;
                    try { Directory.Delete(mountFolder, true); } catch { }
                    UiMessageBox.Show(this,
                        "该 VHD/VHDX 已附加，但内部卷尚未格式化或无法识别。\n" +
                        (message.Length > 0 ? message : "请先在磁盘管理中把它格式化为 NTFS 或 exFAT。"),
                        "VHD/VHDX 预览", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                _standaloneVhd = disk;
                _standaloneVhdPath = path;
                _externalMount = EsoImageMount.Open(disk.VolumeRoot, writable: false);
                _session = null;
                _currentKey = null;
                _homePath = "";
                _dirty = false;

                WelcomePanel.Visibility = Visibility.Collapsed;
                RoleText.Text = "只读预览";
                RoleBadge.Background = new SolidColorBrush(Color.FromRgb(0xE7, 0xF0, 0xF8));
                RoleText.Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xB2));
                Title = ContainerDisplayName + " — VHD 预览 — ESO Studio";
                StatusRight.Text = "只读 · Windows 原生 VHD/VHDX 挂载";
                StatusRight.ToolTip = disk.VolumeRoot;
                TreeHint.Text = "只读镜像：" + _externalMount.MountPath;
                TreeHint.ToolTip = _externalMount.MountPath;
                VirtualPathButton.Content = "打开虚拟目录";
                VirtualPathButton.IsEnabled = true;
                VirtualPathButton.ToolTip = _externalMount.MountPath;
                HomeButton.IsEnabled = true;
                RefreshButton.IsEnabled = true;
                SaveButton.IsEnabled = false;
                NewFileButton.IsEnabled = false;
                NewFolderButton.IsEnabled = false;
                ImportButton.IsEnabled = false;
                ExportButton.IsEnabled = false;
                await RebuildTreeAsync();
                await ShowFolderAsync("");
                SetBusy(false, "VHD/VHDX 只读预览");
            }
            catch
            {
                disk?.Dispose();
                _standaloneVhd = null;
                _standaloneVhdPath = null;
                _externalMount = null;
                try { Directory.Delete(mountFolder, true); } catch { }
                throw;
            }
        }
        catch (Exception ex)
        {
            SetBusy(false, "就绪");
            UiMessageBox.Show(this, "无法预览 VHD/VHDX：\n" + ex.Message,
                "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnNewEsoXtsDisk(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardOrSaveAsync()) return;
        var dialog = new NewEsoXtsDiskWindow { Owner = this };
        if (dialog.ShowDialog() == true && !string.IsNullOrEmpty(dialog.CreatedPath))
            await OpenEsoXtsDiskAsync(dialog.CreatedPath);
    }

    private void MountVirtualDirectory(string esoPath, string key)
    {
        UnmountVirtualDirectory();
        _currentKey = key;
        _externalMountError = null;
        try
        {
            if (_session is null)
                throw new InvalidOperationException("会话尚未解锁。");

            string kind = _session.Info.PayloadKind ?? "iso";
            if (string.Equals(kind, "vhd", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(kind, "vhdx", StringComparison.OrdinalIgnoreCase))
            {
                if (_session.Info.ImageNeedsFormat || string.IsNullOrWhiteSpace(_session.Info.VolumeRoot))
                {
                    _externalMount = null;
                    SaveButton.IsEnabled = false;
                    TreeHint.Text = "虚拟磁盘尚未格式化";
                    TreeHint.ToolTip = "打开磁盘管理，把该虚拟磁盘格式化为 NTFS 或 exFAT，然后按 F5 刷新。";
                    VirtualPathButton.Content = "打开磁盘管理";
                    VirtualPathButton.IsEnabled = true;
                    VirtualPathButton.ToolTip = TreeHint.ToolTip;
                    return;
                }
                _externalMount = EsoImageMount.Open(_session.Info.VolumeRoot, _session.CanWrite);
                SaveButton.IsEnabled = _session.CanWrite;
                TreeHint.Text = (_externalMount.IsWritable ? "可写镜像：" : "只读镜像：") + _externalMount.MountPath;
                VirtualPathButton.Content = "打开虚拟目录";
            }
            else
            {
                // ISO：写入层由容器头 FlagIsoWriteLayer 决定；没有写入层时即使持写入密钥也只读。
                bool enableOverlay = _session.Info.IsoWriteLayer && _session.CanWrite;
                _externalMount = EsoWinFspMount.Open(esoPath, key, enableOverlay);
                TreeHint.Text = (_externalMount.IsWritable ? "可写虚拟目录（COW）：" : "只读虚拟目录：") + _externalMount.MountPath;
                VirtualPathButton.Content = "打开虚拟目录";
            }

            TreeHint.ToolTip = _externalMount.MountPath;
            VirtualPathButton.IsEnabled = true;
            VirtualPathButton.ToolTip = _externalMount.MountPath;
        }
        catch (Exception ex)
        {
            _externalMount = null;
            _externalMountError = ex.Message;
            TreeHint.Text = "未挂载虚拟目录（需要 WinFsp 2.x）";
            TreeHint.ToolTip = ex.Message;
            VirtualPathButton.IsEnabled = false;
            VirtualPathButton.ToolTip = ex.Message;
        }
    }

    private void UnmountVirtualDirectory()
    {
        if (_externalMount is null) return;
        try { _externalMount.Dispose(); } catch { }
        _externalMount = null;
        VirtualPathButton.IsEnabled = false;
    }

    private async Task AfterUnlockAsync(UnlockResultDto info)
    {
        WelcomePanel.Visibility = Visibility.Collapsed;
        RoleText.Text = info.Role switch
        {
            "write" => "写入权限",
            "recovery" => "恢复密钥（只读）",
            _ => "只读权限",
        };
        RoleBadge.Background = info.Role == "write"
            ? new SolidColorBrush(Color.FromRgb(0xE3, 0xF5, 0xE9))
            : new SolidColorBrush(Color.FromRgb(0xE7, 0xF0, 0xF8));
        RoleText.Foreground = info.Role == "write"
            ? new SolidColorBrush(Color.FromRgb(0x1B, 0x6B, 0x3A))
            : new SolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xB2));

        SaveButton.IsEnabled = CanWrite;
        NewFileButton.IsEnabled = CanWrite;
        NewFolderButton.IsEnabled = CanWrite;
        ImportButton.IsEnabled = CanWrite;
        HomeButton.IsEnabled = true;
        RefreshButton.IsEnabled = true;

        Title = $"{info.ContainerName} — ESO Studio";
        StatusRight.Text = (CanWrite ? "写入" : "只读") + " · ESO-SC/1" +
                           (EsoKernelDriver.IsRunning()
                               ? ""
                               : EsoKernelDriver.IsInstalled()
                                   ? " · 内核驱动未运行（功能受限）"
                                   : " · 内核驱动未安装（功能受限）");
        TreeSummary.Text = $"共 {info.EntryCount} 个文件 · 卷大小 {FormatBytes(info.PlainLength)}";
        await RestartApiAsync();

        if ((string.Equals(info.PayloadKind, "vhd", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(info.PayloadKind, "vhdx", StringComparison.OrdinalIgnoreCase)) &&
            info.ImageNeedsFormat)
        {
            SaveButton.IsEnabled = false;
            SetStatus("虚拟磁盘尚未格式化。请打开磁盘管理格式化为 NTFS/exFAT，然后按 F5 刷新。");
            return;
        }
        await RebuildTreeAsync();
        if (!string.IsNullOrEmpty(_homePath)) await OpenPathAsync(_homePath);
        else await ShowFolderAsync("");
    }

    private async void OnNewContainer(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardOrSaveAsync()) return;
        var dialog = new NewContainerWindow { Owner = this };
        if (dialog.ShowDialog() == true && !string.IsNullOrEmpty(dialog.CreatedPath))
            await OpenContainerAsync(dialog.CreatedPath);
    }

    // ── 目录树 ─────────────────────────────────────────────────────

    private async Task RebuildTreeAsync()
    {
        if (_session is null && _standaloneVhd is null) return;
        try
        {
            var root = new NodeVm
            {
                Name = ContainerDisplayName,
                Path = "",
                IsDirectory = true,
                IsExpanded = true,
                Glyph = "\uE8B7",
            };
            if (IsExternalVhdPreview)
            {
                _externalNodeBudget = 12_000;
                FillExternalChildren(root, 0);
                _roots.Clear();
                _roots.Add(root);
                TreeSummary.Text = $"共 {CountExternalNodes(root)} 个条目 · 卷大小 {FormatBytes(CurrentVolumeLength())}" +
                    (_externalNodeBudget <= 0 ? "（目录过大，已截断）" : "");
                return;
            }
            await FillChildrenAsync(root);
            _roots.Clear();
            _roots.Add(root);
            TreeSummary.Text = $"共 {_session!.Info.EntryCount} 个文件 · 卷大小 {FormatBytes(_session!.Info.PlainLength)}";
        }
        catch (Exception ex)
        {
            SetStatus("刷新目录失败：" + ex.Message);
        }
    }

    private async Task FillChildrenAsync(NodeVm node)
    {
        if (_session is null) return;
        var entries = await _session.ListAsync(node.Path);
        var ordered = entries
            .OrderByDescending(x => x.IsDirectory)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);
        foreach (var entry in ordered)
        {
            var child = NodeVm.FromEntry(entry);
            node.Children.Add(child);
            if (child.IsDirectory) await FillChildrenAsync(child);
        }
    }

    private void FillExternalChildren(NodeVm node, int depth)
    {
        if (depth > 10 || _externalNodeBudget <= 0) return;
        string directory = ExternalFullPath(node.Path);
        if (!Directory.Exists(directory)) return;
        try
        {
            var directories = Directory.EnumerateDirectories(directory)
                .Take(2000)
                .OrderBy(x => Path.GetFileName(x), StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            var files = Directory.EnumerateFiles(directory)
                .Take(3000)
                .OrderBy(x => Path.GetFileName(x), StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            foreach (string childDirectory in directories)
            {
                if (_externalNodeBudget <= 0) return;
                _externalNodeBudget--;
                string name = Path.GetFileName(childDirectory);
                var child = new NodeVm
                {
                    Name = name,
                    Path = CombineRelative(node.Path, name),
                    IsDirectory = true,
                    Modified = File.GetLastWriteTimeUtc(childDirectory).Ticks,
                    Glyph = FileTypes.GlyphFor(name, true),
                };
                node.Children.Add(child);
                FillExternalChildren(child, depth + 1);
            }
            foreach (string file in files)
            {
                if (_externalNodeBudget <= 0) return;
                _externalNodeBudget--;
                string name = Path.GetFileName(file);
                var info = new FileInfo(file);
                node.Children.Add(new NodeVm
                {
                    Name = name,
                    Path = CombineRelative(node.Path, name),
                    IsDirectory = false,
                    Size = info.Length,
                    Modified = info.LastWriteTimeUtc.Ticks,
                    Glyph = FileTypes.GlyphFor(name, false),
                });
            }
        }
        catch
        {
            // 权限/损坏目录跳过；仍保留父节点，避免整棵树失败。
        }
    }

    private static string CombineRelative(string parent, string name)
        => parent.Length == 0 ? name : parent + "/" + name;

    private static int CountExternalNodes(NodeVm node)
    {
        int count = 0;
        foreach (var child in node.Children)
        {
            count++;
            if (child.IsDirectory) count += CountExternalNodes(child);
        }
        return count;
    }

    private string ExternalFullPath(string relative)
    {
        if (_externalMount is null) throw new InvalidOperationException("VHD 预览尚未挂载。");
        string root = Path.GetFullPath(_externalMount.MountPath);
        string combined = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!combined.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) && !string.Equals(combined, root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("VHD 预览路径越界。");
        return combined;
    }

    private void OnTreeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is NodeVm node)
        {
            _selected = node;
            ExportButton.IsEnabled = !node.IsDirectory;
            if (node.IsDirectory) _ = ShowFolderAsync(node.Path);
            else _ = OpenPathAsync(node.Path);
        }
    }

    private void OnTreeRightClick(object sender, MouseButtonEventArgs e)
    {
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (item is null) return;
        item.IsSelected = true;
        if (item.DataContext is NodeVm node) _selected = node;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private async Task ShowFolderAsync(string path)
    {
        if (_session is null && _standaloneVhd is null) return;
        if (IsExternalVhdPreview)
        {
            await ShowExternalFolderAsync(path);
            return;
        }
        try
        {
            var entries = await _session!.ListAsync(path);
            _currentPath = null;
            _currentKind = PreviewKind.Binary;
            _localTempPath = null;
            _dirty = false;
            PathText.Text = path.Length == 0 ? ContainerDisplayName + " /" : "/" + path;
            StatsText.Text = $"{entries.Count} 个条目 · 文件夹";
            ResetFileButtons();
            ExportButton.IsEnabled = false;
            OpenExternalButton.Visibility = Visibility.Collapsed;
            var html = new MarkdownRenderer(_session!).RenderFolder(entries, path);
            if (!await NavigateHtmlAsync(html)) ShowMessage("目录", $"该文件夹包含 {entries.Count} 个条目（WebView2 不可用，无法显示富文本目录）。");
        }
        catch (Exception ex)
        {
            ShowMessage("无法打开文件夹", ex.Message);
        }
    }

    // ── 打开文件与内置预览 ─────────────────────────────────────────

    private async Task OpenPathAsync(string path)
    {
        if (_session is null && _standaloneVhd is null) return;
        if (!await ConfirmDiscardOrSaveAsync()) return;
        if (IsExternalVhdPreview)
        {
            await OpenExternalPathAsync(path);
            return;
        }
        try
        {
            var entry = await _session!.StatAsync(path);
            if (entry.IsDirectory) { await ShowFolderAsync(path); return; }

            _currentPath = path;
            _currentKind = FileTypes.Detect(entry.Name);
            _localTempPath = null;
            _editing = false;
            _dirty = false;
            PathText.Text = "/" + path;
            StatsText.Text = $"{FileTypes.KindLabel(_currentKind)} · {FormatBytes(entry.Size)} · 修改于 {FormatTime(entry.Modified)}";
            ResetFileButtons();

            switch (_currentKind)
            {
                case PreviewKind.Markdown:
                    await ShowMarkdownAsync(path);
                    break;
                case PreviewKind.Text:
                    await ShowTextFileAsync(path, entry.Size);
                    break;
                case PreviewKind.Csv:
                    await ShowCsvAsync(path, entry.Size);
                    break;
                case PreviewKind.Image:
                    await ShowImageAsync(path);
                    break;
                case PreviewKind.Audio:
                case PreviewKind.Video:
                    await ShowMediaAsync(path);
                    break;
                case PreviewKind.Pdf:
                    await ShowPdfAsync(path);
                    break;
                case PreviewKind.Html:
                    await ShowHtmlAsync(path, entry.Size);
                    break;
                default:
                    await ShowBinaryAsync(path, entry.Size);
                    break;
            }
        }
        catch (Exception ex)
        {
            ShowMessage("无法打开文件", ex.Message);
        }
    }

    private async Task ShowExternalFolderAsync(string path)
    {
        string full = ExternalFullPath(path);
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException("VHD 内目录不存在：" + path);
        var directories = Directory.EnumerateDirectories(full)
            .OrderBy(x => Path.GetFileName(x), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var files = Directory.EnumerateFiles(full)
            .OrderBy(x => Path.GetFileName(x), StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        _currentPath = null;
        _currentKind = PreviewKind.Binary;
        _localTempPath = null;
        _dirty = false;
        _editing = false;
        PathText.Text = path.Length == 0
            ? ContainerDisplayName + " /"
            : "/" + path;
        StatsText.Text = $"{directories.Count + files.Count} 个条目 · VHD 目录";
        ResetFileButtons();
        ExportButton.IsEnabled = false;

        var lines = new List<string>();
        foreach (string directory in directories.Take(80))
            lines.Add("[目录] " + Path.GetFileName(directory));
        foreach (string file in files.Take(120))
            lines.Add("[文件] " + Path.GetFileName(file));
        if (directories.Count + files.Count > lines.Count)
            lines.Add($"… 另有 {directories.Count + files.Count - lines.Count} 个条目");
        ShowMessage("VHD 目录", lines.Count == 0 ? "这个目录是空的。" : string.Join("\n", lines));
        await Task.CompletedTask;
    }

    private async Task OpenExternalPathAsync(string path)
    {
        string full = ExternalFullPath(path);
        if (Directory.Exists(full))
        {
            await ShowExternalFolderAsync(path);
            return;
        }
        if (!File.Exists(full))
            throw new FileNotFoundException("VHD 内文件不存在：" + path);

        var info = new FileInfo(full);
        _currentPath = path;
        _currentKind = FileTypes.Detect(info.Name);
        _localTempPath = full;
        _editing = false;
        _dirty = false;
        PathText.Text = "/" + path;
        StatsText.Text = $"{FileTypes.KindLabel(_currentKind)} · {FormatBytes(info.Length)} · 修改于 {info.LastWriteTime:yyyy-MM-dd HH:mm}";
        ResetFileButtons();
        ExportButton.IsEnabled = true;

        switch (_currentKind)
        {
            case PreviewKind.Markdown:
            case PreviewKind.Text:
                await ShowExternalTextAsync(info, markdown: _currentKind == PreviewKind.Markdown);
                break;
            case PreviewKind.Csv:
                await ShowExternalCsvAsync(info);
                break;
            case PreviewKind.Image:
                await ShowExternalImageAsync(info);
                break;
            case PreviewKind.Audio:
            case PreviewKind.Video:
                ShowExternalMedia(info);
                break;
            case PreviewKind.Pdf:
                await ShowExternalPdfAsync(info);
                break;
            case PreviewKind.Html:
                await ShowExternalHtmlAsync(info);
                break;
            default:
                ShowMessage("二进制文件",
                    $"“{info.Name}”为二进制文件（{FormatBytes(info.Length)}）。\nVHD 预览为只读，可用“用系统程序打开”。",
                    "用系统程序打开", OpenLocalExternal);
                OpenExternalButton.Visibility = Visibility.Visible;
                EditButton.Visibility = Visibility.Collapsed;
                SaveFileButton.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private async Task ShowExternalTextAsync(FileInfo info, bool markdown)
    {
        if (info.Length > 8 * 1024 * 1024)
        {
            ShowMessage("文件过大", $"该文本文件为 {FormatBytes(info.Length)}，超过 8MB 的预览上限。",
                "用系统程序打开", OpenLocalExternal);
            return;
        }
        string text = await File.ReadAllTextAsync(info.FullName, Encoding.UTF8);
        _markdownSource = markdown ? text : null;
        ShowEditor(text, readOnly: true);
        EditButton.Visibility = Visibility.Collapsed;
        SaveFileButton.Visibility = Visibility.Collapsed;
        OpenExternalButton.Visibility = Visibility.Visible;
    }

    private async Task ShowExternalCsvAsync(FileInfo info)
    {
        if (info.Length > 8 * 1024 * 1024)
        {
            ShowMessage("文件过大", $"该表格为 {FormatBytes(info.Length)}，超过 8MB 的预览上限。",
                "用系统程序打开", OpenLocalExternal);
            return;
        }
        string text = await File.ReadAllTextAsync(info.FullName, Encoding.UTF8);
        _csvText = text;
        try
        {
            var table = BuildCsvTable(text, info.Extension.Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : ',');
            CsvGrid.ItemsSource = table.DefaultView;
            CsvPanel.Visibility = Visibility.Visible;
            ShowOnly(CsvPanel);
            EditButton.Visibility = Visibility.Collapsed;
            SaveFileButton.Visibility = Visibility.Collapsed;
            OpenExternalButton.Visibility = Visibility.Visible;
        }
        catch
        {
            ShowEditor(text, readOnly: true);
            OpenExternalButton.Visibility = Visibility.Visible;
        }
    }

    private async Task ShowExternalImageAsync(FileInfo info)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(info.FullName);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = new MemoryStream(bytes);
            bitmap.EndInit();
            bitmap.Freeze();
            ImageViewer.Source = bitmap;
            ImagePanel.Visibility = Visibility.Visible;
            ShowOnly(ImagePanel);
            StatsText.Text = $"图片 · {bitmap.PixelWidth}×{bitmap.PixelHeight} · {FormatBytes(bytes.LongLength)}";
            OpenExternalButton.Visibility = Visibility.Visible;
            EditButton.Visibility = Visibility.Collapsed;
            SaveFileButton.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ShowMessage("无法显示图片", ex.Message + "\n可使用“用系统程序打开”。",
                "用系统程序打开", OpenLocalExternal);
        }
    }

    private void ShowExternalMedia(FileInfo info)
    {
        MediaPlayer.Stop();
        MediaPlayer.Source = new Uri(info.FullName, UriKind.Absolute);
        MediaInfo.Text = info.Name + " · " + FormatBytes(info.Length);
        MediaPanel.Visibility = Visibility.Visible;
        ShowOnly(MediaPanel);
        MediaPlayer.Play();
        OpenExternalButton.Visibility = Visibility.Visible;
        EditButton.Visibility = Visibility.Collapsed;
        SaveFileButton.Visibility = Visibility.Collapsed;
    }

    private async Task ShowExternalPdfAsync(FileInfo info)
    {
        if (!await EnsureWebViewAsync())
        {
            ShowMessage("无法预览 PDF", "当前环境缺少 WebView2 运行时，无法内嵌 PDF 阅读器。",
                "用系统程序打开", OpenLocalExternal);
            return;
        }
        ShowOnly(WebView);
        WebView.Visibility = Visibility.Visible;
        WebView.CoreWebView2.Navigate(new Uri(info.FullName, UriKind.Absolute).AbsoluteUri);
        EditButton.Visibility = Visibility.Collapsed;
        SaveFileButton.Visibility = Visibility.Collapsed;
        OpenExternalButton.Visibility = Visibility.Visible;
    }

    private async Task ShowMarkdownAsync(string path)
    {
        var bytes = await _session!.ReadAsync(path);
        _markdownSource = Encoding.UTF8.GetString(bytes);
        _editing = false;
        var html = await new MarkdownRenderer(_session!).RenderAsync(_markdownSource, path);
        if (await NavigateHtmlAsync(html))
        {
            EditButton.Visibility = CanWrite ? Visibility.Visible : Visibility.Collapsed;
            EditButton.Content = "编辑";
            SaveFileButton.Visibility = CanWrite ? Visibility.Visible : Visibility.Collapsed;
            OpenExternalButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            await ShowTextFileAsync(path, bytes.Length);
        }
    }

    private async Task ShowTextFileAsync(string path, long size)
    {
        if (size > 8 * 1024 * 1024)
        {
            ShowMessage("文件过大", $"该文本文件为 {FormatBytes(size)}，超过 8MB 的在线读取上限。可以先导出到本地再编辑。",
                "导出到本地", () => _ = ExportCurrentAsync());
            return;
        }
        var bytes = await _session!.ReadAsync(path);
        var text = Encoding.UTF8.GetString(bytes);
        _markdownSource = null;
        _editing = true;
        ShowEditor(text, readOnly: !CanWrite);
        EditButton.Visibility = Visibility.Collapsed;
        SaveFileButton.Visibility = CanWrite ? Visibility.Visible : Visibility.Collapsed;
        OpenExternalButton.Visibility = Visibility.Collapsed;
    }

    private async Task ShowCsvAsync(string path, long size)
    {
        if (size > 8 * 1024 * 1024)
        {
            ShowMessage("文件过大", $"该表格为 {FormatBytes(size)}，超过 8MB 的在线读取上限。", "导出到本地", () => _ = ExportCurrentAsync());
            return;
        }
        var bytes = await _session!.ReadAsync(path);
        _csvText = Encoding.UTF8.GetString(bytes);
        try
        {
            var table = BuildCsvTable(_csvText, path.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : ',');
            CsvGrid.ItemsSource = table.DefaultView;
            CsvPanel.Visibility = Visibility.Visible;
            ShowOnly(CsvPanel);
            EditButton.Visibility = Visibility.Collapsed;
            SaveFileButton.Visibility = CanWrite ? Visibility.Visible : Visibility.Collapsed;
            OpenExternalButton.Visibility = Visibility.Collapsed;
        }
        catch
        {
            ShowEditor(_csvText, readOnly: !CanWrite);
            SaveFileButton.Visibility = CanWrite ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async Task ShowImageAsync(string path)
    {
        var materialized = await _session!.MaterializeAsync(path);
        _localTempPath = materialized.Path;
        if (!File.Exists(_localTempPath))
        {
            ShowMessage("无法预览", "图片未能物化到本地临时目录。", "用系统程序打开", OpenLocalExternal);
            return;
        }
        try
        {
            var bytes = await File.ReadAllBytesAsync(_localTempPath);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = new MemoryStream(bytes);
            bitmap.EndInit();
            bitmap.Freeze();
            ImageViewer.Source = bitmap;
            ImagePanel.Visibility = Visibility.Visible;
            ShowOnly(ImagePanel);
            StatsText.Text = $"图片 · {bitmap.PixelWidth}×{bitmap.PixelHeight} · {FormatBytes(bytes.LongLength)}";
            OpenExternalButton.Visibility = Visibility.Visible;
            EditButton.Visibility = Visibility.Collapsed;
            SaveFileButton.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ShowMessage("无法显示图片", ex.Message + "\n可使用“用系统程序打开”。", "用系统程序打开", OpenLocalExternal);
        }
    }

    private async Task ShowMediaAsync(string path)
    {
        var materialized = await _session!.MaterializeAsync(path);
        _localTempPath = materialized.Path;
        if (!File.Exists(_localTempPath))
        {
            ShowMessage("无法播放", "媒体文件未能物化到本地临时目录。", "用系统程序打开", OpenLocalExternal);
            return;
        }
        MediaPlayer.Stop();
        MediaPlayer.Source = new Uri(_localTempPath, UriKind.Absolute);
        MediaInfo.Text = Path.GetFileName(path) + " · " + FormatBytes(materialized.Size);
        MediaPanel.Visibility = Visibility.Visible;
        ShowOnly(MediaPanel);
        MediaPlayer.Play();
        OpenExternalButton.Visibility = Visibility.Visible;
        EditButton.Visibility = Visibility.Collapsed;
        SaveFileButton.Visibility = Visibility.Collapsed;
    }

    private async Task ShowPdfAsync(string path)
    {
        if (!await EnsureWebViewAsync())
        {
            ShowMessage("无法预览 PDF", "当前环境缺少 WebView2 运行时，无法内嵌 PDF 阅读器。", "用系统程序打开", OpenLocalExternal);
            return;
        }
        var materialized = await _session!.MaterializeAsync(path);
        _localTempPath = materialized.Path;
        ShowOnly(WebView);
        WebView.Visibility = Visibility.Visible;
        WebView.CoreWebView2.Navigate(new Uri(_localTempPath, UriKind.Absolute).AbsoluteUri);
        EditButton.Visibility = Visibility.Collapsed;
        SaveFileButton.Visibility = Visibility.Collapsed;
        OpenExternalButton.Visibility = Visibility.Visible;
    }

    private async Task ShowHtmlAsync(string path, long size)
    {
        if (size > 16 * 1024 * 1024)
        {
            ShowMessage("文件过大", $"该 HTML 文件为 {FormatBytes(size)}，超过 16MB 的预览上限。",
                "用系统程序打开", OpenLocalExternal);
            return;
        }
        try
        {
            byte[] bytes = await _session!.ReadAsync(path);
            string html = Encoding.UTF8.GetString(bytes);
            html = await PrepareHtmlPreviewAsync(html, path,
                async assetPath => await _session!.ReadAsync(assetPath));
            if (!await NavigateHtmlAsync(html))
            {
                ShowMessage("无法预览 HTML", "当前环境缺少 WebView2 运行时，无法渲染网页。",
                    "用系统程序打开", OpenLocalExternal);
                return;
            }
            OpenExternalButton.Visibility = Visibility.Visible;
            EditButton.Visibility = Visibility.Collapsed;
            SaveFileButton.Visibility = Visibility.Collapsed;
            StatsText.Text = $"HTML 网页 · {FormatBytes(size)} · 脚本/外部网络已被预览沙箱拦截";
        }
        catch (Exception ex)
        {
            ShowMessage("无法预览 HTML", ex.Message, "用系统程序打开", OpenLocalExternal);
        }
    }

    private async Task ShowExternalHtmlAsync(FileInfo info)
    {
        if (info.Length > 16 * 1024 * 1024)
        {
            ShowMessage("文件过大", $"该 HTML 文件为 {FormatBytes(info.Length)}，超过 16MB 的预览上限。",
                "用系统程序打开", OpenLocalExternal);
            return;
        }
        try
        {
            string html = await File.ReadAllTextAsync(info.FullName, Encoding.UTF8);
            html = await PrepareHtmlPreviewAsync(html, "", _ => Task.FromResult(Array.Empty<byte>()), info.DirectoryName);
            if (!await NavigateHtmlAsync(html))
            {
                ShowMessage("无法预览 HTML", "当前环境缺少 WebView2 运行时，无法渲染网页。",
                    "用系统程序打开", OpenLocalExternal);
                return;
            }
            OpenExternalButton.Visibility = Visibility.Visible;
            EditButton.Visibility = Visibility.Collapsed;
            SaveFileButton.Visibility = Visibility.Collapsed;
            StatsText.Text = $"HTML 网页 · {FormatBytes(info.Length)} · 脚本/外部网络已被预览沙箱拦截";
        }
        catch (Exception ex)
        {
            ShowMessage("无法预览 HTML", ex.Message, "用系统程序打开", OpenLocalExternal);
        }
    }

    private const string HtmlPreviewCsp =
        "<meta http-equiv=\"Content-Security-Policy\" " +
        "content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline' data:; " +
        "font-src data:; media-src data:; frame-src 'none'; script-src 'none'; " +
        "connect-src 'none'; object-src 'none';\">";

    private static readonly Regex HtmlImgTagRegex =
        new(@"<img\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HtmlLinkTagRegex =
        new(@"<link\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HtmlAnchorTagRegex =
        new(@"<a\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HtmlAttrRegex =
        new(@"\b(?<name>src|href)\s*=\s*(?<q>[""'])(?<value>.*?)\k<q>",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static async Task<string> PrepareHtmlPreviewAsync(
        string html,
        string containerPath,
        Func<string, Task<byte[]>> readVfs,
        string? localBaseDirectory = null)
    {
        string baseDirectory = localBaseDirectory is null ? ParentDirectory(containerPath) : "";
        string ResolveAsset(string relative)
        {
            if (localBaseDirectory is not null)
            {
                string full = Path.GetFullPath(Path.Combine(localBaseDirectory,
                    relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!full.StartsWith(Path.GetFullPath(localBaseDirectory), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("HTML 相对资源越界。");
                return full;
            }
            string clean = relative.TrimStart('/');
            return clean.StartsWith("../", StringComparison.Ordinal) || clean.Contains("/../")
                ? throw new InvalidOperationException("HTML 相对资源越界。")
                : Combine(baseDirectory, clean.Replace('\\', '/'));
        }

        async Task<byte[]?> TryReadAsync(string relative)
        {
            try
            {
                string asset = ResolveAsset(relative);
                if (localBaseDirectory is not null)
                    return File.Exists(asset) ? await File.ReadAllBytesAsync(asset) : null;
                return await readVfs(asset);
            }
            catch
            {
                return null;
            }
        }

        // 1) 内联 <img src>，避免容器内相对图片在 WebView 中 404。
        var imgTasks = new List<(string Tag, string Relative, Task<byte[]?>)>();
        foreach (Match tag in HtmlImgTagRegex.Matches(html))
        {
            var attr = HtmlAttrRegex.Match(tag.Value);
            if (!attr.Success || !attr.Groups["name"].Value.Equals("src", StringComparison.OrdinalIgnoreCase))
                continue;
            string src = attr.Groups["value"].Value;
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                src.StartsWith("http:", StringComparison.OrdinalIgnoreCase) ||
                src.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
                continue;
            imgTasks.Add((tag.Value, src, TryReadAsync(src)));
        }
        foreach (var (tagText, relative, task) in imgTasks)
        {
            byte[]? data = await task;
            if (data is null || data.Length > 8 * 1024 * 1024) continue;
            string mime = FileTypes.MimeFor(relative);
            string dataUri = $"data:{mime};base64,{Convert.ToBase64String(data)}";
            string replaced = HtmlAttrRegex.Replace(tagText,
                m => m.Groups["name"].Value.Equals("src", StringComparison.OrdinalIgnoreCase)
                    ? $"src=\"{dataUri}\""
                    : m.Value, 1);
            html = html.Replace(tagText, replaced, StringComparison.Ordinal);
        }

        // 2) 内联样式表，保留内联 style；CSP 禁止脚本与外部网络。
        var linkTasks = new List<(string Tag, Task<byte[]?>)>();
        foreach (Match tag in HtmlLinkTagRegex.Matches(html))
        {
            if (!Regex.IsMatch(tag.Value, @"\brel\s*=\s*[""']stylesheet[""']", RegexOptions.IgnoreCase))
                continue;
            var href = HtmlAttrRegex.Match(tag.Value);
            if (!href.Success || !href.Groups["name"].Value.Equals("href", StringComparison.OrdinalIgnoreCase))
                continue;
            string value = href.Groups["value"].Value;
            if (value.StartsWith("http:", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("https:", StringComparison.OrdinalIgnoreCase)) continue;
            linkTasks.Add((tag.Value, TryReadAsync(value)));
        }
        foreach (var (tagText, task) in linkTasks)
        {
            byte[]? data = await task;
            if (data is null || data.Length > 2 * 1024 * 1024) continue;
            string css = Encoding.UTF8.GetString(data).Replace("</style", "<\\/style", StringComparison.OrdinalIgnoreCase);
            html = html.Replace(tagText, "<style>" + css + "</style>", StringComparison.Ordinal);
        }

        // 3) 相对链接改写成 eso-open:，由 Studio 在容器内打开；外部链接由导航拦截交给系统浏览器。
        html = HtmlAnchorTagRegex.Replace(html, match =>
        {
            return HtmlAttrRegex.Replace(match.Value, attr =>
            {
                if (!attr.Groups["name"].Value.Equals("href", StringComparison.OrdinalIgnoreCase))
                    return attr.Value;
                string href = attr.Groups["value"].Value;
                if (href.StartsWith("#", StringComparison.Ordinal) ||
                    href.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                    href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                    href.StartsWith("http:", StringComparison.OrdinalIgnoreCase) ||
                    href.StartsWith("https:", StringComparison.OrdinalIgnoreCase) ||
                    href.StartsWith("eso-open:", StringComparison.OrdinalIgnoreCase))
                    return attr.Value;
                string target = href.StartsWith("/", StringComparison.Ordinal)
                    ? href.TrimStart('/')
                    : Combine(baseDirectory, href.Replace('\\', '/'));
                return $"href=\"eso-open:{Uri.EscapeDataString(target)}\"";
            }, 1);
        });

        // 4) 注入 CSP：不执行脚本、不加载 iframe/外部网络。
        if (Regex.IsMatch(html, @"<head\b", RegexOptions.IgnoreCase))
            html = Regex.Replace(html, @"<head\b[^>]*>", m => m.Value + HtmlPreviewCsp, RegexOptions.IgnoreCase);
        else
            html = HtmlPreviewCsp + html;
        return html;
    }

    private async Task ShowBinaryAsync(string path, long size)
    {
        await Task.CompletedTask;
        ShowMessage("二进制文件", $"“{Path.GetFileName(path)}”为二进制文件（{FormatBytes(size)}）。\n本软件没有内置该格式的阅读器，可导出后用系统程序打开。",
            "导出到本地", () => _ = ExportCurrentAsync());
        OpenExternalButton.Visibility = Visibility.Collapsed;
        EditButton.Visibility = Visibility.Collapsed;
        SaveFileButton.Visibility = Visibility.Collapsed;
    }

    private async Task<bool> NavigateHtmlAsync(string html)
    {
        if (!await EnsureWebViewAsync()) return false;
        try
        {
            ShowOnly(WebView);
            if (html.Length > 1_500_000)
            {
                var cache = CacheDirectory();
                Directory.CreateDirectory(cache);
                var file = Path.Combine(cache, "page-" + Guid.NewGuid().ToString("N") + ".html");
                await File.WriteAllTextAsync(file, html, Encoding.UTF8);
                WebView.CoreWebView2.Navigate(new Uri(file, UriKind.Absolute).AbsoluteUri);
            }
            else
            {
                WebView.CoreWebView2.NavigateToString(html);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void ShowEditor(string text, bool readOnly)
    {
        _suppressEditorChange = true;
        Editor.Text = text;
        Editor.IsReadOnly = readOnly;
        Editor.CaretIndex = 0;
        Editor.ScrollToHome();
        _suppressEditorChange = false;
        ShowOnly(EditorPanel);
    }

    private void ShowOnly(FrameworkElement panel)
    {
        WelcomePanel.Visibility = Visibility.Collapsed;
        WebView.Visibility = Visibility.Collapsed;
        EditorPanel.Visibility = Visibility.Collapsed;
        ImagePanel.Visibility = Visibility.Collapsed;
        MediaPanel.Visibility = Visibility.Collapsed;
        CsvPanel.Visibility = Visibility.Collapsed;
        MessagePanel.Visibility = Visibility.Collapsed;
        panel.Visibility = Visibility.Visible;
        if (panel == MessagePanel) MessagePanel.Visibility = Visibility.Visible;
    }

    private void ShowMessage(string title, string text, string? actionLabel = null, Action? action = null)
    {
        MessageTitle.Text = title;
        MessageText.Text = text;
        _messageAction = action;
        MessageAction.Content = actionLabel ?? "导出到本地";
        MessageAction.Visibility = action is null ? Visibility.Collapsed : Visibility.Visible;
        ShowOnly(MessagePanel);
    }

    private void OnMessageAction(object sender, RoutedEventArgs e) => _messageAction?.Invoke();

    private void ResetFileButtons()
    {
        EditButton.Visibility = Visibility.Collapsed;
        SaveFileButton.Visibility = Visibility.Collapsed;
        OpenExternalButton.Visibility = Visibility.Collapsed;
        ExportButton.IsEnabled = _currentPath is not null || (_selected is not null && !_selected.IsDirectory);
    }

    // ── 编辑 / 保存 ────────────────────────────────────────────────

    private async void OnToggleEdit(object sender, RoutedEventArgs e)
    {
        if (_session is null || _currentPath is null || _currentKind != PreviewKind.Markdown) return;
        if (!_editing)
        {
            _editing = true;
            ShowEditor(_markdownSource ?? "", readOnly: false);
            EditButton.Content = "预览";
            SaveFileButton.Visibility = Visibility.Visible;
            return;
        }

        _markdownSource = Editor.Text;
        _editing = false;
        var html = await new MarkdownRenderer(_session).RenderAsync(_markdownSource, _currentPath);
        if (await NavigateHtmlAsync(html))
        {
            EditButton.Content = "编辑";
            SaveFileButton.Visibility = CanWrite ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async void OnSaveFile(object sender, RoutedEventArgs e) => await SaveCurrentFileAsync();

    private async Task SaveCurrentFileAsync()
    {
        if (_session is null || _currentPath is null || !CanWrite)
        {
            ShowStatus(CanWrite ? "没有可保存的文件" : "当前为只读权限，无法保存文件");
            return;
        }
        try
        {
            var text = Editor.Text;
            var bytes = Encoding.UTF8.GetBytes(text);
            if (bytes.Length > 16 * 1024 * 1024)
            {
                UiMessageBox.Show(this, "单个文件超过 16MB 写入上限。", "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SetBusy(true, "正在写入卷…");
            await _session.WriteAsync(_currentPath, bytes);
            _dirty = false;
            _markdownSource = _currentKind == PreviewKind.Markdown ? text : _markdownSource;
            _csvText = _currentKind == PreviewKind.Csv ? text : _csvText;
            SetStatus($"已写入 /{_currentPath}（{FormatBytes(bytes.Length)}）");
            if (_currentKind == PreviewKind.Markdown)
            {
                _editing = false;
                await OpenPathAsync(_currentPath);
            }
        }
        catch (Exception ex)
        {
            UiMessageBox.Show(this, "保存文件失败：\n" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false, StatusText.Text);
        }
    }

    private void OnProtectionSettings(object sender, RoutedEventArgs e)
    {
        var window = new ProtectionWindow { Owner = this };
        window.ShowDialog();
    }

    private void OnBackgroundStatus(object sender, RoutedEventArgs e)
    {
        if (Application.Current is App app)
            app.ShowBackgroundStatus();
    }

    private void OnDriverManager(object sender, RoutedEventArgs e)
    {
        var window = new DriverManagerWindow { Owner = this };
        window.ShowDialog();
        RefreshDriverStatus();
    }

    private void OnOpenVirtualMount(object sender, RoutedEventArgs e)
    {
        if (_externalMount is null)
        {
            if ((_session?.Info.PayloadKind == "vhd" || _session?.Info.PayloadKind == "vhdx") &&
                _session.Info.ImageNeedsFormat)
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "diskmgmt.msc",
                        UseShellExecute = true,
                    });
                }
                catch (Exception ex)
                {
                    ShowMessage("无法打开磁盘管理", ex.Message);
                }
            }
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _externalMount.MountPath,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowMessage("无法打开虚拟目录", ex.Message);
        }
    }

    private async void OnSaveContainer(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        if (!CanWrite)
        {
            UiMessageBox.Show(this, "只读密钥不能保存到容器。", "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_dirty)
        {
            var result = UiMessageBox.Show(this, "当前文件有未保存的修改，是否先写入卷？", "ESO Studio",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (result == MessageBoxResult.Cancel) return;
            if (result == MessageBoxResult.Yes) await SaveCurrentFileAsync();
        }

        try
        {
            SetBusy(true,
                (_session.Info.PayloadKind == "vhd" || _session.Info.PayloadKind == "vhdx")
                    ? "正在回写虚拟磁盘镜像…"
                    : "正在合并虚拟目录并重新生成 ISO…");
            string? overlayPath = _externalMount?.OverlayPath;
            UnmountVirtualDirectory();
            if (overlayPath is not null)
                await _session.SyncOverlayAsync(overlayPath);
            var save = await _session.SaveAsync();
            _session.Info.EntryCount = save.EntryCount;
            _session.Info.PlainLength = save.PlainLength;
            if (overlayPath is not null) EsoCowOverlay.Clear(overlayPath);
            SetStatus($"已保存到 {Path.GetFileName(_session.ContainerPath)}（{FormatBytes(save.FileSize)}，{save.EntryCount} 个文件）");
            StatsText.Text = $"容器已保存 · {FormatBytes(save.FileSize)}";
            await RebuildTreeAsync();
        }
        catch (Exception ex)
        {
            UiMessageBox.Show(this, "保存容器失败：\n" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (_currentKey is not null && _session is not null)
                MountVirtualDirectory(_session.ContainerPath, _currentKey);
            SetBusy(false, "就绪");
        }
    }

    private void OnEditorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEditorChange) return;
        if (Editor.IsReadOnly) return;
        _dirty = true;
        if (_session is not null && _currentPath is not null)
            StatsText.Text = $"已修改 · 未保存 · {FileTypes.KindLabel(_currentKind)}";
    }

    private async void OnCsvToText(object sender, RoutedEventArgs e)
    {
        if (_csvText is null) return;
        ShowEditor(_csvText, readOnly: !CanWrite);
        SaveFileButton.Visibility = CanWrite ? Visibility.Visible : Visibility.Collapsed;
    }

    // ── 写入操作 ──────────────────────────────────────────────────

    private async void OnNewFile(object sender, RoutedEventArgs e) => await NewFileAsync();

    private async Task NewFileAsync()
    {
        if (_session is null || !CanWrite) return;
        var dir = TargetDirectory();
        var name = InputDialog.Prompt(this, "新建文件", "输入文件名（可带扩展名，例如 notes.md）：");
        if (name is null) return;
        var path = Combine(dir, name);
        try
        {
            SetBusy(true, "正在创建文件…");
            await _session.CreateFileAsync(path, Array.Empty<byte>(), overwrite: false);
            await RebuildTreeAsync();
            await OpenPathAsync(path);
            SetStatus("已创建 /" + path);
        }
        catch (Exception ex)
        {
            UiMessageBox.Show(this, "创建文件失败：\n" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SetBusy(false, StatusText.Text); }
    }

    private async void OnNewFolder(object sender, RoutedEventArgs e) => await NewFolderAsync();

    private async Task NewFolderAsync()
    {
        if (_session is null || !CanWrite) return;
        var dir = TargetDirectory();
        var name = InputDialog.Prompt(this, "新建文件夹", "输入文件夹名称：");
        if (name is null) return;
        var path = Combine(dir, name);
        try
        {
            SetBusy(true, "正在创建文件夹…");
            await _session.CreateDirectoryAsync(path);
            await RebuildTreeAsync();
            SetStatus("已创建文件夹 /" + path);
        }
        catch (Exception ex)
        {
            UiMessageBox.Show(this, "创建文件夹失败：\n" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SetBusy(false, StatusText.Text); }
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        if (_session is null || !CanWrite) return;
        var dialog = new OpenFileDialog
        {
            Title = "导入本地文件到 ESO 卷",
            Multiselect = true,
            Filter = "所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;
        var dir = TargetDirectory();
        var imported = 0;
        var skipped = new List<string>();
        try
        {
            SetBusy(true, "正在导入…");
            foreach (var file in dialog.FileNames)
            {
                var info = new FileInfo(file);
                if (info.Length > 16 * 1024 * 1024)
                {
                    skipped.Add(info.Name + "（超过16MB）");
                    continue;
                }
                var bytes = await File.ReadAllBytesAsync(file);
                await _session.WriteAsync(Combine(dir, info.Name), bytes);
                imported++;
            }
            await RebuildTreeAsync();
            SetStatus($"已导入 {imported} 个文件" + (skipped.Count > 0 ? "，跳过：" + string.Join("、", skipped) : ""));
        }
        catch (Exception ex)
        {
            UiMessageBox.Show(this, "导入失败：\n" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SetBusy(false, StatusText.Text); }
    }

    private async void OnExport(object sender, RoutedEventArgs e) => await ExportCurrentAsync();

    private async Task ExportCurrentAsync()
    {
        if (_session is null && _standaloneVhd is null) return;
        var path = _currentPath ?? _selected?.Path;
        if (string.IsNullOrEmpty(path) || _selected?.IsDirectory == true)
        {
            ShowStatus("请选择一个文件再导出");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "导出文件",
            FileName = Path.GetFileName(path),
            Filter = "所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            SetBusy(true, "正在导出…");
            if (IsExternalVhdPreview)
            {
                File.Copy(ExternalFullPath(path), dialog.FileName, overwrite: true);
            }
            else
            {
                var materialized = await _session!.MaterializeAsync(path);
                File.Copy(materialized.Path, dialog.FileName, overwrite: true);
            }
            SetStatus("已导出到 " + dialog.FileName);
        }
        catch (Exception ex)
        {
            UiMessageBox.Show(this, "导出失败：\n" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SetBusy(false, StatusText.Text); }
    }

    private async void OnCtxRename(object sender, RoutedEventArgs e) => await RenameSelectedAsync();

    private async Task RenameSelectedAsync()
    {
        if (_session is null || !CanWrite || _selected is null || _selected.Path.Length == 0) return;
        var name = InputDialog.Prompt(this, "重命名", "输入新的名称：", _selected.Name);
        if (name is null) return;
        var parent = ParentDirectory(_selected.Path);
        var newPath = Combine(parent, name);
        try
        {
            SetBusy(true, "正在重命名…");
            await _session.RenameAsync(_selected.Path, newPath);
            var oldPath = _selected.Path;
            await RebuildTreeAsync();
            if (_currentPath == oldPath) await OpenPathAsync(newPath);
            SetStatus($"已重命名为 /{newPath}");
        }
        catch (Exception ex)
        {
            UiMessageBox.Show(this, "重命名失败：\n" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SetBusy(false, StatusText.Text); }
    }

    private async void OnCtxDelete(object sender, RoutedEventArgs e) => await DeleteSelectedAsync();

    private async Task DeleteSelectedAsync()
    {
        if (_session is null || !CanWrite || _selected is null || _selected.Path.Length == 0) return;
        var message = _selected.IsDirectory
            ? $"确定要删除文件夹 /{_selected.Path} 及其全部内容吗？"
            : $"确定要删除 /{_selected.Path} 吗？";
        if (UiMessageBox.Show(this, message, "ESO Studio", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        try
        {
            SetBusy(true, "正在删除…");
            await _session.DeleteAsync(_selected.Path, recursive: _selected.IsDirectory);
            var deleted = _selected.Path;
            _selected = null;
            if (_currentPath != null && (_currentPath == deleted || _currentPath.StartsWith(deleted + "/", StringComparison.Ordinal)))
            {
                _currentPath = null;
                await ShowFolderAsync("");
            }
            await RebuildTreeAsync();
            SetStatus("已删除 /" + deleted);
        }
        catch (Exception ex)
        {
            UiMessageBox.Show(this, "删除失败：\n" + ex.Message, "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SetBusy(false, StatusText.Text); }
    }

    // ── 菜单命令与快捷键 ──────────────────────────────────────────

    private async void OnGoHome(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        if (!string.IsNullOrEmpty(_homePath)) await OpenPathAsync(_homePath);
        else await ShowFolderAsync("");
    }

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        if ((_session?.Info.PayloadKind == "vhd" || _session?.Info.PayloadKind == "vhdx") &&
            _session.Info.ImageNeedsFormat)
        {
            await RefreshImageMountAsync();
            return;
        }
        await RebuildTreeAsync();
        if (_currentPath is not null) await OpenPathAsync(_currentPath);
    }

    private async Task RefreshImageMountAsync()
    {
        if (_session is null) return;
        try
        {
            SetBusy(true, "正在重新探测 VHD 卷…");
            var result = await _session.RefreshImageAsync();
            if (result.NeedsFormat)
            {
                SaveButton.IsEnabled = false;
                SetStatus("镜像尚未格式化。请在磁盘管理中格式化为 NTFS 或 exFAT，然后按 F5 刷新。");
                MountVirtualDirectory(_session.ContainerPath, _currentKey ?? "");
                return;
            }
            SaveButton.IsEnabled = _session.CanWrite;
            MountVirtualDirectory(_session.ContainerPath, _currentKey ?? "");
            SetStatus("镜像已挂载：" + result.VolumeRoot);
            await RebuildTreeAsync();
            if (!string.IsNullOrEmpty(_homePath)) await OpenPathAsync(_homePath);
            else await ShowFolderAsync("");
        }
        catch (Exception ex)
        {
            ShowMessage("刷新 VHD 镜像失败", ex.Message);
        }
        finally
        {
            SetBusy(false, StatusText.Text);
        }
    }

    private async void OnCtxOpen(object sender, RoutedEventArgs e)
    {
        if (_selected is not null) await OpenPathAsync(_selected.Path);
    }

    private void OnCtxNewFile(object sender, RoutedEventArgs e) => _ = NewFileAsync();
    private void OnCtxNewFolder(object sender, RoutedEventArgs e) => _ = NewFolderAsync();
    private void OnCtxExport(object sender, RoutedEventArgs e) => _ = ExportCurrentAsync();
    private void OnCtxRefresh(object sender, RoutedEventArgs e) => _ = RebuildTreeAsync();

    private async void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            if ((_session?.Info.PayloadKind == "vhd" || _session?.Info.PayloadKind == "vhdx") &&
                _session.Info.ImageNeedsFormat)
                await RefreshImageMountAsync();
            else
                await RebuildTreeAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { await PickAndOpenAsync(); e.Handled = true; }
        else if (e.Key == Key.S && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            OnSaveContainer(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (_currentPath is not null && CanWrite) await SaveCurrentFileAsync();
            else OnSaveContainer(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0 &&
            EsoXtsFormatDetector.IsKnownExtension(files[0]))
            _ = OpenContainerAsync(files[0]);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnMediaPlayPause(object sender, RoutedEventArgs e)
    {
        if (MediaPlayer.Source is null) return;
        if (_mediaPlaying) { MediaPlayer.Pause(); _mediaPlaying = false; }
        else { MediaPlayer.Play(); _mediaPlaying = true; }
    }

    private void OnMediaStop(object sender, RoutedEventArgs e)
    {
        MediaPlayer.Stop();
        _mediaPlaying = false;
    }

    private void OnOpenExternal(object sender, RoutedEventArgs e) => OpenLocalExternal();

    private void OpenLocalExternal()
    {
        if (string.IsNullOrEmpty(_localTempPath) || !File.Exists(_localTempPath))
        {
            ShowStatus("没有可打开的外部文件");
            return;
        }
        Process.Start(new ProcessStartInfo(_localTempPath) { UseShellExecute = true });
    }

    // ── 关闭与状态 ────────────────────────────────────────────────

    private async void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        App.LogLifecycle($"main closing enter dirty={_dirty} canWrite={CanWrite} session={_session is not null}");
        // GUI 与后台授权合并后：驱动运行时关闭主窗口不结束进程，而是缩到托盘继续处理授权。
        if (Application.Current is App app && app.TryHideMainWindowToTray(this))
        {
            e.Cancel = true;
            App.LogLifecycle("main closing cancelled for tray");
            return;
        }

        if (_dirty && CanWrite)
        {
            var result = UiMessageBox.Show(this, "当前文件有未保存的修改。\n\n“是”=保存到卷，“否”=放弃修改，“取消”=返回。",
                "ESO Studio", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (result == MessageBoxResult.Cancel) { e.Cancel = true; App.LogLifecycle("main closing cancelled by save prompt"); return; }
            if (result == MessageBoxResult.Yes)
            {
                e.Cancel = true;
                await SaveCurrentFileAsync();
                if (_dirty) return;
                Close();
                return;
            }
        }
        await CloseSessionAsync();
        App.LogLifecycle("main closing allowed");
    }

    private async Task<bool> ConfirmDiscardOrSaveAsync()
    {
        if (!_dirty || !CanWrite) return true;
        var result = UiMessageBox.Show(this, "当前文件有未保存的修改，是否先保存？", "ESO Studio",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (result == MessageBoxResult.Cancel) return false;
        if (result == MessageBoxResult.Yes) await SaveCurrentFileAsync();
        return true;
    }

    private async Task CloseSessionAsync()
    {
        UnmountVirtualDirectory();
        _currentKey = null;
        _externalMountError = null;
        if (_standaloneVhd is not null)
        {
            var disk = _standaloneVhd;
            _standaloneVhd = null;
            _standaloneVhdPath = null;
            try { disk.Dispose(); } catch { }
        }
        if (_session is not null)
        {
            await StopApiAsync();
            var session = _session;
            _session = null;
            try { await session.DisposeAsync(); } catch { }
        }
        ResetContainerUi();
    }

    private void ResetContainerUi()
    {
        _roots.Clear();
        _currentPath = null;
        _homePath = null;
        _dirty = false;
        WelcomePanel.Visibility = Visibility.Visible;
        RoleText.Text = "未打开";
        StatusRight.ToolTip = null;
        TreeHint.Text = "NTFS 风格文件夹索引";
        TreeHint.ToolTip = null;
        Title = "ESO Studio";
        SaveButton.IsEnabled = false;
        NewFileButton.IsEnabled = false;
        NewFolderButton.IsEnabled = false;
        ImportButton.IsEnabled = false;
        ExportButton.IsEnabled = false;
        HomeButton.IsEnabled = false;
        RefreshButton.IsEnabled = false;
        ResetFileButtons();
    }

    private async Task RestartApiAsync()
    {
        await StopApiAsync();
        if (_session is null) return;
        try
        {
            _apiServer = EsoApiServer.Start(_session);
            StatusRight.Text = $"{(CanWrite ? "写入" : "只读")} · ESO-SC/1 · API {_apiServer.Port}";
            StatusRight.ToolTip = "本地 API 密钥文件：" + _apiServer.ApiKeyPath;
        }
        catch (Exception ex)
        {
            _apiServer = null;
            SetStatus("本地 API 未开启：" + ex.Message);
        }
    }

    private async Task StopApiAsync()
    {
        if (_apiServer is null) return;
        var server = _apiServer;
        _apiServer = null;
        try { await server.DisposeAsync(); } catch { }
    }

    private void SetBusy(bool busy, string message)
    {
        Cursor = busy ? Cursors.Wait : Cursors.Arrow;
        StatusText.Text = message;
        if (busy) StatusRight.Text = "处理中…";
        else if (_session is not null) StatusRight.Text = (CanWrite ? "写入" : "只读") + " · ESO-SC/1";
        else if (_standaloneVhd is not null) StatusRight.Text = "只读 · Windows 原生 VHD/VHDX 挂载";
        CommandManager.InvalidateRequerySuggested();
    }

    private void SetStatus(string message) => StatusText.Text = message;

    private void ShowStatus(string message) => StatusText.Text = message;

    private string TargetDirectory()
    {
        if (_selected is null) return "";
        if (_selected.IsDirectory) return _selected.Path;
        return ParentDirectory(_selected.Path);
    }

    private static string ParentDirectory(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }

    private static string Combine(string dir, string name) => string.IsNullOrEmpty(dir) ? name : dir + "/" + name;

    private static string CacheDirectory() => EsoStudioPaths.CacheDirectory;

    private static string FormatBytes(long bytes)
    {
        if (bytes < 0) return "—";
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("0.0") + " MB";
        return (bytes / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";
    }

    private static string FormatTime(long ticks)
    {
        if (ticks <= 0) return "—";
        try { return new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm"); }
        catch { return "—"; }
    }

    private static DataTable BuildCsvTable(string text, char separator)
    {
        var rows = ParseDelimited(text, separator);
        var table = new DataTable();
        if (rows.Count == 0) return table;
        var width = rows.Max(r => r.Count);
        for (var i = 0; i < width; i++) table.Columns.Add("列" + (i + 1), typeof(string));
        foreach (var row in rows)
        {
            var values = new object[width];
            for (var i = 0; i < width; i++) values[i] = i < row.Count ? row[i] : "";
            table.Rows.Add(values);
        }
        return table;
    }

    private static List<List<string>> ParseDelimited(string text, char separator)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else field.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == separator) { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString());
                field.Clear();
                if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
                row = new List<string>();
            }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows;
    }
}
