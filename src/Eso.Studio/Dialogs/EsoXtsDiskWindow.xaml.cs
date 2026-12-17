using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using Eso.Studio.Services;
using Eso.Studio.Xts;
using Microsoft.Win32;

namespace Eso.Studio.Dialogs;

public partial class EsoXtsDiskWindow : Window
{
    private readonly string _path;
    private readonly EsoXtsDiskInfo _info;
    private readonly PersistentMountStore _mountStore = new();
    private EsoXtsAttachResult? _attached;
    private byte[]? _attachedDek;
    private bool _persistentUiLoading;
    private EsoKernelDriver.DriverInspection? _lastInspection;
    private bool _closing;
    private bool _driverDetached;

    public EsoXtsDiskWindow(string path, EsoXtsDiskInfo info)
    {
        InitializeComponent();
        _path = path;
        _info = info;
        FileNameText.Text = Path.GetFileName(path) + "  ·  " + path;
        InfoText.Text =
            $"{info.FormatLabel} · {info.AddressBitsLabel} · {info.SizeLabel}\n" +
            $"扇区 {info.SectorSize} B · 块大小 {FormatBytes(info.BlockSize)} · " +
            $"{(info.ThinProvisioned ? "动态稀疏" : "固定布局")}";
        DriverText.Text = EsoKernelDriver.StatusText();
        DriverRiskCheck.IsChecked = DriverRiskAck.IsAcknowledged;
        AttachButton.IsEnabled = false;
        EnableDriverButton.Visibility = EsoXtsDiskClient.IsDriverReady
            ? Visibility.Collapsed
            : Visibility.Visible;
        LoadPersistentState();
        Loaded += OnLoaded;
    }

    private void LoadPersistentState()
    {
        try
        {
            SetPersistentCheck(_mountStore.IsEnabled(_path));
        }
        catch
        {
            SetPersistentCheck(false);
        }
    }

    private void SetPersistentCheck(bool value)
    {
        _persistentUiLoading = true;
        try
        {
            PersistentCheck.IsChecked = value;
        }
        finally
        {
            _persistentUiLoading = false;
        }
    }

    private void TryAdoptPersistentMount()
    {
        if (_attached is not null) return;
        var entry = _mountStore.Find(_path);
        if (entry is null) return;
        if (!_mountStore.TryFindMounted(entry, out string? root))
        {
            if (PersistentCheck.IsChecked == true)
                StatusText.Text = "已登记重启后自动挂载，但当前没有检测到已挂载的卷；可输入 DEK 手动挂载。";
            return;
        }

        _attached = new EsoXtsAttachResult(entry.DevicePath ?? "", _path, root, entry.ReadOnly, _info);
        _driverDetached = false;
        OpenButton.IsEnabled = !string.IsNullOrWhiteSpace(root);
        DiskMgmtButton.IsEnabled = true;
        DetachButton.IsEnabled = true;
        DetachPdoButton.IsEnabled = true;
        AttachButton.IsEnabled = false;
        StatusText.Text = string.IsNullOrWhiteSpace(root)
            ? "已由登录任务挂载；当前卷未格式化或没有盘符，可在磁盘管理中初始化。"
            : $"已由登录任务挂载为 {root}（{(entry.ReadOnly ? "只读" : "读写")}）。关闭窗口不会卸载。";
        DriverText.Text = "已由登录任务恢复挂载。取消勾选“重启后自动挂载”可停止下次登录恢复。";
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!DriverRiskAck.Ensure(this))
        {
            Close();
            return;
        }
        DriverRiskCheck.IsChecked = true;
        await RefreshDriverInfoAsync();

        // 驱动槽可能仍报告 Attached=1，但根总线已经处于
        // CM_PROB_DISABLED_SERVICE；此时直接采用常驻挂载会显示“已挂载”
        // 却看不到任何磁盘。先恢复总线，再决定是否采用常驻挂载。
        var bus = await Task.Run(EsoXtsBus.EnsureHealthy);
        if (bus.State == EsoXtsBusState.Repaired)
        {
            DriverText.Text = "ESO 总线曾处于 CM_PROB_DISABLED_SERVICE，已自动恢复；正在重新枚举磁盘。";
        }
        else if (!bus.Usable)
        {
            StatusText.Text = "ESO 总线不可用：" + bus.Detail;
            AttachButton.IsEnabled = false;
            return;
        }

        TryAdoptPersistentMount();
    }

    private async Task RefreshDriverInfoAsync()
    {
        try
        {
            var inspection = await Task.Run(EsoKernelDriver.Inspect);
            _lastInspection = inspection;
            if (inspection.ServiceRegistered && inspection.FileExists &&
                !inspection.Running && inspection.StartType != 4 &&
                !inspection.MarkedForDeletion)
            {
                StatusText.Text = "驱动已安装但未运行，正在尝试启动…";
                var start = await Task.Run(() =>
                {
                    bool ok = EsoKernelDriver.StartDriver(out string error);
                    return (ok, error);
                });
                if (start.ok)
                {
                    inspection = await Task.Run(EsoKernelDriver.Inspect);
                    _lastInspection = inspection;
                    StatusText.Text = "驱动已启动。请输入 DEK 后点击“挂载磁盘”。";
                }
                else
                {
                    StatusText.Text = "驱动已安装但无法启动：" + start.error +
                        "。请打开“管理驱动”检查启动类型。";
                }
            }
            DriverText.Text = inspection.StatusText +
                (inspection.FileExists ? $"  ·  {inspection.FileVersion}" : "");
            // 驱动风险提示常驻显示，不随复选框或签名状态隐藏。
            DriverRiskBanner.Visibility = Visibility.Visible;
            string signer = inspection.Signature.Subject is { Length: > 0 }
                ? inspection.Signature.Subject
                : "签名信息未知";
            DriverRiskText.Text =
                UiLanguage.T(
                    $"当前 EsoXtsDisk 是本机自签名驱动（{signer}），不是微软或公共 CA 签名。签名只证明文件由对应私钥签过，不证明代码没有漏洞、后门或恶意逻辑；驱动以内核权限运行，可访问内存、进程、文件和设备。",
                    $"EsoXtsDisk is a locally self-signed driver ({signer}), not signed by Microsoft or a public CA. The signature only proves the file was signed by the corresponding private key, not that the code has no bugs, backdoors or malicious logic. Once loaded it runs with kernel privileges and can access memory, processes, files and devices.")
                + UiLanguage.T(
                    " 为了让 Windows 加载，安装时可能把该证书加入受信任的发布者/根证书，并启用测试签名；这会扩大本机信任边界、降低启动完整性。",
                    " To let Windows load it, the installer may add this certificate to Trusted Publishers/Root and enable test signing; this expands the local trust boundary and lowers boot integrity.")
                + (inspection.TestSigningActive
                    ? UiLanguage.T(
                        " 当前这次启动已处于测试签名模式，会接受其他测试签名驱动，启动完整性更低。",
                        " This boot is already in test-signing mode, so other test-signed drivers are accepted and boot integrity is lower.")
                    : inspection.TestSigningEnabled
                        ? UiLanguage.T(
                            " 测试签名已配置，但当前启动尚未生效；重启前不要安装驱动。",
                            " Test signing is configured but not active in this boot; do not install the driver before restarting.")
                        : UiLanguage.T(
                            " 如果测试签名未启用或 Secure Boot 已开启，驱动可能无法加载（常见 0xC0000428 等签名错误）。",
                            " If test signing is off or Secure Boot is on, the driver may fail to load (commonly 0xC0000428 and similar signature errors)."))
                + UiLanguage.T(
                    " 建议只在可恢复的测试机/虚拟机使用；生产机不要安装，也不要长期保留测试签名或受信任证书。",
                    " Use only on a recoverable test machine or VM; do not install on production machines and do not keep test signing or the trusted certificate long-term.");
            AttachButton.IsEnabled = _attached is null &&
                inspection.Running && DriverRiskCheck.IsChecked == true;
            EnableDriverButton.Visibility = inspection.Running
                ? Visibility.Collapsed
                : Visibility.Visible;
            ApplyRiskGate(inspection);
        }
        catch
        {
            // 识别失败不阻塞挂载；底部状态仍显示基础三态。
        }
    }

    private void OnDriverRiskCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_lastInspection is not null)
            ApplyRiskGate(_lastInspection);
        else
        {
            AttachButton.IsEnabled = false;
            EnableDriverButton.IsEnabled = false;
        }
    }

    private void ApplyRiskGate(EsoKernelDriver.DriverInspection inspection)
    {
        bool acknowledged = DriverRiskCheck.IsChecked == true;
        AttachButton.IsEnabled = acknowledged && inspection.Running && _attached is null;
        DetachButton.IsEnabled = _attached is not null;
        DetachPdoButton.IsEnabled = _attached is not null;
        EnableDriverButton.IsEnabled = acknowledged && !inspection.MarkedForDeletion;
    }

    private void OnImportEsokey(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择密码加密密钥文件",
            Filter = "ESO 密钥文件 (*.esokey)|*.esokey|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = Path.GetDirectoryName(_path),
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var envelope = Esokey.Load(dialog.FileName);
            var window = new EsokeyOpenWindow(envelope, dialog.FileName, _info) { Owner = this };
            if (window.ShowDialog() == true && window.Dek is { } dek)
            {
                KeyBox.Text = Convert.ToHexString(dek).ToLowerInvariant();
                CryptographicOperations.ZeroMemory(dek);
                StatusText.Text = $"已解锁密钥文件，key_id：{envelope.KeyId}。请点击“挂载磁盘”。";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "无法读取密钥文件：" + ex.Message;
        }
    }

    private void OnImportQr(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择二维码图片",
            Filter = "图片 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = Path.GetDirectoryName(_path),
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            string payload = EsokeyQrDecoder.DecodeFile(dialog.FileName);
            var envelope = Esokey.FromQrPayload(payload);
            var window = new EsokeyOpenWindow(envelope, "二维码：" + Path.GetFileName(dialog.FileName), _info)
            {
                Owner = this,
            };
            if (window.ShowDialog() == true && window.Dek is { } dek)
            {
                KeyBox.Text = Convert.ToHexString(dek).ToLowerInvariant();
                CryptographicOperations.ZeroMemory(dek);
                StatusText.Text = $"已从二维码解锁密钥，key_id：{envelope.KeyId}。请点击“挂载磁盘”。";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "二维码导入失败：" + ex.Message;
        }
    }


    private async void OnManageDriver(object sender, RoutedEventArgs e)
    {
        var window = new DriverManagerWindow { Owner = this };
        window.ShowDialog();
        await RefreshDriverInfoAsync();
    }

    private void OnDriverlessExport(object sender, RoutedEventArgs e)
    {
        var window = new DriverlessExportWindow(_path, _info, KeyBox.Text) { Owner = this };
        window.ShowDialog();
    }

    private async void OnEnableDriver(object sender, RoutedEventArgs e)
    {
        if (DriverRiskCheck.IsChecked != true)
        {
            StatusText.Text = "请先阅读并勾选驱动风险确认；风险提示会一直保留，不会因勾选而消失。";
            return;
        }
        var inspection = _lastInspection;
        if (inspection is null)
        {
            inspection = await Task.Run(EsoKernelDriver.Inspect);
            _lastInspection = inspection;
        }
        if (inspection.MarkedForDeletion)
        {
            StatusText.Text = "服务已标记删除（DeleteFlag=1）；请重启后再安装驱动。";
            return;
        }
        if (!DriverInstallGuard.Confirm(this, inspection))
        {
            StatusText.Text = "驱动安装已阻断：请先按警告页处理测试签名或 Secure Boot。";
            EnableDriverButton.IsEnabled = true;
            return;
        }

        EnableDriverButton.IsEnabled = false;
        StatusText.Text = "正在请求管理员权限并启用驱动…";
        var result = await Task.Run(() => EsoKernelDriver.TryInstallDriver(out string error)
            ? (true, string.Empty)
            : (false, error));

        if (result.Item1)
        {
            await RefreshDriverInfoAsync();
            StatusText.Text = EsoXtsDiskClient.IsDriverReady
                ? "驱动已运行。请输入 DEK 后点击“挂载磁盘”。"
                : "安装脚本已完成，但驱动仍未运行，请打开“管理驱动”查看识别结果。";
        }
        else
        {
            StatusText.Text = result.Item2;
            EnableDriverButton.IsEnabled = true;
        }
    }

    private async void OnAttach(object sender, RoutedEventArgs e)
    {
        if (DriverRiskCheck.IsChecked != true)
        {
            StatusText.Text = "请先阅读并勾选驱动风险确认；风险提示会一直保留，不会因勾选而消失。";
            return;
        }
        if (!EsoXtsDiskClient.IsDriverReady)
        {
            StatusText.Text = "EsoXtsDisk 驱动未运行。请打开“管理驱动”启用或查看识别结果。";
            AttachButton.IsEnabled = false;
            return;
        }
        if (_attached is not null)
        {
            StatusText.Text = "该容器已经挂载；请先点击“卸载”再重新挂载。";
            return;
        }

        byte[]? dek = null;
        AttachButton.IsEnabled = false;
        Cursor = System.Windows.Input.Cursors.Wait;
        try
        {
            dek = EsoXtsFormatDetector.ParseDek(KeyBox.Text);
            StatusText.Text = "正在通过 EsoXtsDisk 附加容器…";
            bool readOnly = ReadOnlyCheck.IsChecked == true;
            // 驱动 IOCTL 是同步调用；放到后台线程，避免驱动卡住时把 Studio 界面一起冻结。
            var attachTask = Task.Run(async () => await EsoXtsDiskClient.AttachAsync(
                _path,
                _info,
                dek,
                readOnly,
                CancellationToken.None));
            var completed = await Task.WhenAny(
                attachTask,
                Task.Delay(TimeSpan.FromSeconds(45)));
            if (!ReferenceEquals(completed, attachTask))
                throw new TimeoutException(
                    "EsoXtsDisk 在 45 秒内没有响应。驱动可能被未完成的挂载请求卡住；" +
                    "请先把驱动启动类型设为“禁用”并重启，再重新打开 Studio；本驱动不支持运行中热停止。");

            var result = await attachTask;
            _attached = result;
            _driverDetached = false;
            // DEK 由窗口持有到关闭/卸载，供“重启后自动挂载”开关在挂载后再次保存；
            // 关闭或卸载时统一清零。
            _attachedDek = dek;
            dek = null;
            DetachButton.IsEnabled = true;
            DetachPdoButton.IsEnabled = true;
            DiskMgmtButton.IsEnabled = true;

            if (result.MountRoot is { Length: > 0 })
            {
                OpenButton.IsEnabled = true;
                StatusText.Text = $"已挂载为 {result.MountRoot}（{(result.ReadOnly ? "只读" : "读写")}）。";
                DriverText.Text = PersistentCheck.IsChecked == true
                    ? "已挂载。关闭窗口不会卸载；下次登录会自动恢复。"
                    : "已挂载。关闭本窗口或点击“卸载”会断开该磁盘。";
            }
            else
            {
                OpenButton.IsEnabled = false;
                StatusText.Text = "已附加到 EsoXtsDisk，子磁盘已由 PnP 启动，但未检测到已格式化的卷。请打开磁盘管理初始化并新建卷。";
                DriverText.Text = "已附加；磁盘管理应能看到该磁盘，但当前没有可访问的卷。";
            }

            if (PersistentCheck.IsChecked == true &&
                !await EnablePersistentMountAsync())
            {
                SetPersistentCheck(false);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "挂载失败：" + ex.Message;
        }
        finally
        {
            if (dek is not null)
                CryptographicOperations.ZeroMemory(dek);
            Cursor = System.Windows.Input.Cursors.Arrow;
            AttachButton.IsEnabled = _attached is null &&
                EsoXtsDiskClient.IsDriverReady &&
                DriverRiskCheck.IsChecked == true;
            DetachPdoButton.IsEnabled = _attached is not null;
        }
    }

    private async void OnPersistentChanged(object sender, RoutedEventArgs e)
    {
        if (_persistentUiLoading) return;

        if (PersistentCheck.IsChecked == true)
        {
            if (_attached is null || _attachedDek is null)
            {
                SetPersistentCheck(false);
                StatusText.Text = "请先成功挂载磁盘，再启用“重启后自动挂载”。";
                return;
            }
            if (!await EnablePersistentMountAsync())
                SetPersistentCheck(false);
            return;
        }

        var removed = await Task.Run(() =>
        {
            string removeError;
            bool ok = _mountStore.Remove(_path, out removeError);
            return (ok, removeError);
        });
        if (!removed.ok)
        {
            StatusText.Text = "取消重启自动挂载失败：" + removed.removeError;
            return;
        }
        bool anyEntries = await Task.Run(() => _mountStore.Count > 0);
        if (!anyEntries)
            await Task.Run(() => PersistentMountTask.Unregister(out _));
        StatusText.Text = "已取消重启后自动挂载；当前挂载不会断开。";
    }

    private async Task<bool> EnablePersistentMountAsync()
    {
        if (_attachedDek is null || _attached is null)
            return false;

        var registered = await Task.Run(() =>
        {
            string error;
            bool ok = PersistentMountTask.EnsureRegistered(out error);
            return (ok, error);
        });
        if (!registered.ok)
        {
            StatusText.Text = "登录任务注册失败：" + registered.error + "。未保存自动挂载条目。";
            return false;
        }

        var saved = await Task.Run(() =>
        {
            string error;
            bool ok = _mountStore.Enable(
                _path,
                _info,
                _attachedDek,
                _attached.ReadOnly,
                _attached.MountRoot,
                _attached.DevicePath,
                out error);
            return (ok, error);
        });
        if (!saved.ok)
            StatusText.Text = "自动挂载条目保存失败：" + saved.error;
        else
            StatusText.Text =
                $"已启用重启后自动挂载；登录时会恢复到 {_attached.MountRoot ?? "同一容器"}。";

        return saved.ok;
    }

    private void OnOpenExplorer(object sender, RoutedEventArgs e)
    {
        if (_attached?.MountRoot is not { Length: > 0 } root) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + root + "\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            StatusText.Text = "无法打开资源管理器：" + ex.Message;
        }
    }

    private void OnDiskManagement(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("diskmgmt.msc") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = "无法打开磁盘管理：" + ex.Message;
        }
    }

    private void OnDetach(object sender, RoutedEventArgs e)
    {
        if (_attached is null) return;
        if (string.IsNullOrWhiteSpace(_attached.DevicePath))
        {
            StatusText.Text = "该挂载没有记录 EsoXtsDisk 设备槽，无法从这里卸载；请注销或重启。";
            return;
        }
        try
        {
            EsoXtsDiskClient.Detach(_attached.DevicePath);
            _driverDetached = true;
            // 保留 _attached/_attachedDek：驱动槽已经 detach，但子 PDO 可能仍在
            // 设备树中；保留设备槽信息，让用户可以直接点“卸载 PDO”完成 PnP 移除。
            OpenButton.IsEnabled = false;
            DiskMgmtButton.IsEnabled = true;
            DetachButton.IsEnabled = false;
            DetachPdoButton.IsEnabled = true;
            AttachButton.IsEnabled = false;
            StatusText.Text = PersistentCheck.IsChecked == true
                ? "已卸载驱动槽；PDO 可能仍在设备树中，点“卸载 PDO”可强制移除。重启或下次登录仍会自动挂载。"
                : "已卸载驱动槽；PDO 可能仍在设备树中，点“卸载 PDO”可强制移除。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "卸载失败：" + ex.Message;
        }
    }

    private async void OnDetachPdo(object sender, RoutedEventArgs e)
    {
        if (_attached is null) return;
        string? devicePath = _attached.DevicePath;
        if (string.IsNullOrWhiteSpace(devicePath))
        {
            StatusText.Text = "该挂载没有记录 EsoXtsDisk 设备槽，无法定位 PDO；请注销或重启。";
            return;
        }

        DetachButton.IsEnabled = false;
        DetachPdoButton.IsEnabled = false;
        Cursor = System.Windows.Input.Cursors.Wait;
        StatusText.Text = "正在卸载 PDO：等待 PnP 完成子设备移除…";
        try
        {
            var result = await Task.Run(() =>
                EsoXtsPdo.Remove(devicePath, TimeSpan.FromSeconds(20)));

            if (result.State is EsoXtsPdoState.Removed or EsoXtsPdoState.AlreadyRemoved)
            {
                _attached = null;
                _driverDetached = false;
                if (_attachedDek is not null)
                {
                    CryptographicOperations.ZeroMemory(_attachedDek);
                    _attachedDek = null;
                }
                OpenButton.IsEnabled = false;
                DiskMgmtButton.IsEnabled = false;
                DetachButton.IsEnabled = false;
                DetachPdoButton.IsEnabled = false;
                AttachButton.IsEnabled = EsoXtsDiskClient.IsDriverReady &&
                    DriverRiskCheck.IsChecked == true;
                StatusText.Text = PersistentCheck.IsChecked == true
                    ? "PDO 已从设备树移除；重启或下次登录仍会自动挂载。"
                    : "PDO 已从设备树移除。";
            }
            else
            {
                StatusText.Text = result.State == EsoXtsPdoState.Pending
                    ? "PDO 卸载未完成：" + result.Detail + " 可稍后重试；驱动槽已 detach。"
                    : "PDO 卸载失败：" + result.Detail;
                DetachPdoButton.IsEnabled = true;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "PDO 卸载异常：" + ex.Message;
            DetachPdoButton.IsEnabled = true;
        }
        finally
        {
            Cursor = System.Windows.Input.Cursors.Arrow;
            if (_attached is not null)
                DetachPdoButton.IsEnabled = true;
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closing) return;
        _closing = true;
        bool keepMounted = false;
        try
        {
            keepMounted = PersistentCheck.IsChecked == true && _mountStore.IsEnabled(_path);
        }
        catch { }

        if (_attached is not null && !keepMounted && !_driverDetached)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(_attached.DevicePath))
                    EsoXtsDiskClient.Detach(_attached.DevicePath);
            }
            catch { }
        }
        _attached = null;
        if (_attachedDek is not null)
        {
            CryptographicOperations.ZeroMemory(_attachedDek);
            _attachedDek = null;
        }
    }

    private static string FormatBytes(ulong value)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double number = value;
        int unit = 0;
        while (number >= 1024 && unit < units.Length - 1)
        {
            number /= 1024;
            unit++;
        }
        return unit == 0 ? $"{number:0} {units[unit]}" : $"{number:0.##} {units[unit]}";
    }
}
