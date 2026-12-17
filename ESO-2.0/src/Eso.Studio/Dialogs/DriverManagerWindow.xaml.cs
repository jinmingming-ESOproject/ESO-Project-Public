using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Eso.Studio.Services;

namespace Eso.Studio.Dialogs;

/// <summary>
/// 驱动管理：识别驱动状态、启动/停止、启动类型、测试签名与调试模式。
/// 自签名风险在这里常驻显示，不依赖小问号提示。
/// </summary>
public partial class DriverManagerWindow : Window
{
    private EsoKernelDriver.DriverInspection? _last;
    private bool _busy;

    public DriverManagerWindow()
    {
        InitializeComponent();
        DriverRiskCheck.IsChecked = DriverRiskAck.IsAcknowledged;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!DriverRiskAck.Ensure(this))
        {
            Close();
            return;
        }
        DriverRiskCheck.IsChecked = true;
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            Cursor = System.Windows.Input.Cursors.Wait;
            var info = await Task.Run(EsoKernelDriver.Inspect);
            _last = info;
            UpdateUi(info);
        }
        catch (Exception ex)
        {
            MessageText.Text = "读取驱动状态失败：" + ex.Message;
        }
        finally
        {
            Cursor = System.Windows.Input.Cursors.Arrow;
            _busy = false;
        }
    }

    private void UpdateUi(EsoKernelDriver.DriverInspection info)
    {
        StateText.Text = info.StatusText;
        var lines = new List<string>
        {
            $"服务名：{info.ServiceName}（{(info.ServiceRegistered ? "已注册" : "未注册")}）",
            $"驱动文件：{info.DriverPath ?? "(无)"}（{(info.FileExists ? "存在" : "缺失")}）",
            $"驱动版本：{info.FileVersion}",
            $"启动类型：{info.StartTypeLabel}（Start={info.StartType}）",
            $"签名状态：{info.Signature.StatusLabel}；签名者：{Display(info.Signature.Subject)}",
            $"签名类型：{(info.Signature.SelfSigned ? "自签名证书" : info.Signature.TestCertificate ? "测试证书" : "非自签/未知")}；指纹：{Display(info.Signature.Thumbprint)}",
            $"测试签名模式：{(info.TestSigningEnabled ? (info.TestSigningActive ? "已开启并生效" : "已配置，当前启动未生效") : "关闭")}",
            $"Secure Boot：{(info.SecureBootEnabled ? "已开启" : "关闭或未启用")}",
            $"内核调试模式：{(info.DebugModeEnabled ? "已启用" : "未检测到")}",
            $"当前权限：{(info.Elevated ? "管理员" : "非管理员（不能修改服务/启动项）")}",
        };
        if (!string.IsNullOrWhiteSpace(info.BcdEditError))
            lines.Add("bcdedit 读取失败：" + info.BcdEditError);
        if (info.ServiceRegistered && info.StartType == 4)
            lines.Add(info.MarkedForDeletion
                ? "注意：服务已标记删除（DeleteFlag=1）。当前驱动只是本轮开机残留的运行实例；重启后服务会消失，必须重新安装驱动。"
                : "注意：启动类型是“禁用”。当前驱动的运行状态只在本轮开机有效；重启后不会自动加载，需要先改为手动/自动/系统启动。");
        if (info.MarkedForDeletion)
            lines.Add("启动类型/服务控制当前不可修改；请重启后重新运行驱动安装脚本。");
        if (!string.IsNullOrWhiteSpace(info.Error))
            lines.Add("错误：" + info.Error);
        DetailText.Text = string.Join(Environment.NewLine, lines);

        StartButton.IsEnabled = info.Installed && !info.Running && !info.MarkedForDeletion;
        StopButton.IsEnabled = info.Running && !info.MarkedForDeletion;
        InstallButton.IsEnabled = !info.Running && !info.MarkedForDeletion;
        StartTypeBox.IsEnabled = info.ServiceRegistered && info.Elevated && !info.MarkedForDeletion;
        ApplyRiskGate();
        SetStartTypeIndex(info.StartType);
        if (!string.IsNullOrWhiteSpace(info.Signature.Message) &&
            info.Signature.Status != "Valid")
        {
            MessageText.Text = "签名校验信息：" + info.Signature.Message;
        }
        else
        {
            MessageText.Text = "";
        }
    }

    private void SetStartTypeIndex(int startType)
    {
        int index = startType switch
        {
            1 => 2,
            2 => 1,
            3 => 0,
            4 => 3,
            _ => 0,
        };
        if (StartTypeBox.SelectedIndex != index) StartTypeBox.SelectedIndex = index;
    }

    private static string Display(string? value)
        => string.IsNullOrWhiteSpace(value) ? "（未知）" : value;

    private void OnDriverRiskCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_last is not null) ApplyRiskGate();
    }

    private void ApplyRiskGate(EsoKernelDriver.DriverInspection? info = null)
    {
        info ??= _last;
        if (info is null) return;
        bool acknowledged = DriverRiskCheck.IsChecked == true;
        StartButton.IsEnabled = acknowledged && info.Installed && !info.Running && !info.MarkedForDeletion;
        StopButton.IsEnabled = acknowledged && info.Running && !info.MarkedForDeletion;
        InstallButton.IsEnabled = acknowledged && !info.Running && !info.MarkedForDeletion;
        StartTypeBox.IsEnabled = acknowledged && info.ServiceRegistered && info.Elevated && !info.MarkedForDeletion;
        if (!acknowledged)
            MessageText.Text = "请先勾选风险确认；风险提示会一直保留，不会因勾选而消失。";
        else if (MessageText.Text.StartsWith("请先勾选风险确认", StringComparison.Ordinal))
            MessageText.Text = "";
    }

    private async void OnRefresh(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void OnStartDriver(object sender, RoutedEventArgs e)
    {
        if (_last is null) return;
        var result = await Task.Run(() =>
        {
            bool ok = EsoKernelDriver.StartDriver(out string error);
            return (ok, error);
        });
        if (!result.ok)
        {
            UiMessageBox.Show(this, "启动驱动失败：\n" + result.error, "ESO Studio",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        else
        {
            UiMessageBox.Show(this, "已请求启动 EsoXtsDisk 驱动。", "ESO Studio",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        await RefreshAsync();
    }

    private async void OnStopDriver(object sender, RoutedEventArgs e)
    {
        if (_last is null) return;
        if (UiMessageBox.Show(this,
                "停止驱动会断开当前已挂载的 ESO2/ESO3 磁盘，并让内核级读写暂时不可用。继续吗？",
                "停止驱动", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var result = await Task.Run(() =>
        {
            bool ok = EsoKernelDriver.StopDriver(out string error);
            return (ok, error);
        });
        if (!result.ok)
        {
            UiMessageBox.Show(this,
                "停止驱动失败：\n" + result.error +
                "\n\n本驱动没有提供热停止控制（1052），无法在运行中停止。" +
                "请把启动类型改为“禁用”，重启系统后再卸载或安装/修复；已挂载磁盘会随重启断开。",
                "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        await RefreshAsync();
    }

    private async void OnInstallDriver(object sender, RoutedEventArgs e)
    {
        if (_last is null) return;
        if (_last.Running)
        {
            UiMessageBox.Show(this,
                "驱动正在运行，不能在运行中替换文件。本驱动不支持热停止；请先把启动类型改为“禁用”，重启系统，再执行安装/修复。",
                "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_last.MarkedForDeletion)
        {
            UiMessageBox.Show(this,
                "当前 EsoXtsDisk 服务已标记删除（DeleteFlag=1），不能再修改或启动它。\n" +
                "请重启系统让旧服务消失，然后重新运行驱动安装脚本。",
                "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!EsoKernelDriver.IsElevated)
        {
            UiMessageBox.Show(this, "安装/修复驱动需要管理员权限。", "ESO Studio",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!DriverInstallGuard.Confirm(this, _last))
        {
            MessageText.Text = "安装已阻断：请先按警告页处理测试签名或 Secure Boot。";
            return;
        }

        MessageText.Text = "正在请求 UAC 并运行驱动安装脚本…";
        var ok = await Task.Run(() =>
        {
            bool succeeded = EsoKernelDriver.TryInstallDriver(out string error);
            return (succeeded, error);
        });
        MessageText.Text = ok.succeeded
            ? "驱动安装脚本已完成。"
            : "驱动安装失败：" + ok.error;
        await RefreshAsync();
    }

    private async void OnApplyStartType(object sender, RoutedEventArgs e)
    {
        if (_last is null) return;
        if (StartTypeBox.SelectedItem is not ComboBoxItem item ||
            item.Tag is not string tag ||
            !int.TryParse(tag, out int startType))
            return;

        string warning = startType switch
        {
            1 => "系统启动会让 EsoXtsDisk 在系统启动较早阶段加载，影响面更大。",
            2 => "自动启动会让 EsoXtsDisk 每次开机随系统加载。",
            4 => "禁用后驱动不会在开机时加载；已挂载的磁盘会在下次重启后消失。",
            _ => "",
        };
        if (warning.Length > 0 &&
            UiMessageBox.Show(this, warning + "\n\n继续修改启动类型吗？", "启动类型",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var result = await Task.Run(() =>
        {
            bool ok = EsoKernelDriver.SetStartType(startType, out string error);
            return (ok, error);
        });
        if (!result.ok)
        {
            UiMessageBox.Show(this, "修改启动类型失败：\n" + result.error, "ESO Studio",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        else
        {
            MessageText.Text = "启动类型已修改，重启后按新设置加载。";
        }
        await RefreshAsync();
    }

    private async void OnApplyDebugOptions(object sender, RoutedEventArgs e)
    {
        if (_last is null) return;
        bool wantTestSigning = TestSigningCheck.IsChecked == true;
        bool wantDebug = DebugModeCheck.IsChecked == true;
        bool changeTestSigning = wantTestSigning != _last.TestSigningEnabled;
        bool changeDebug = wantDebug != _last.DebugModeEnabled;

        if (!changeTestSigning && !changeDebug)
        {
            MessageText.Text = "调试选项没有变化。";
            return;
        }

        string warning = "这些选项会修改启动配置（bcdedit），必须重启后生效。\n";
        if (changeTestSigning && !wantTestSigning && _last.Signature.SelfSigned)
            warning += "关闭测试签名后，当前自签名驱动在下次重启后将无法加载。\n";
        if (changeDebug) warning += "内核调试模式会改变 Windows 启动调试设置。\n";
        if (UiMessageBox.Show(this, warning + "\n继续应用吗？", "系统调试选项",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var errors = new List<string>();
        if (changeTestSigning)
        {
            var ok = await Task.Run(() =>
            {
                bool succeeded = EsoKernelDriver.SetTestSigning(wantTestSigning, out string error);
                return (succeeded, error);
            });
            if (!ok.succeeded) errors.Add("测试签名：" + ok.error);
        }
        if (changeDebug)
        {
            var ok = await Task.Run(() =>
            {
                bool succeeded = EsoKernelDriver.SetDebugMode(wantDebug, out string error);
                return (succeeded, error);
            });
            if (!ok.succeeded) errors.Add("调试模式：" + ok.error);
        }

        MessageText.Text = errors.Count == 0
            ? "调试选项已写入，重启后生效。"
            : "部分选项修改失败：" + string.Join("；", errors);
        await RefreshAsync();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
