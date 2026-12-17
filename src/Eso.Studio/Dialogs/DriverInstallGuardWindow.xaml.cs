using System;
using System.Threading.Tasks;
using System.Windows;
using Eso.Studio.Services;

namespace Eso.Studio.Dialogs;

/// <summary>
/// 安装自签名驱动前的阻断页。这里既说明蓝屏/0xC0000428 风险，也给出
/// 已经蓝屏后的恢复步骤；条件不满足时绝不继续安装。
/// </summary>
public partial class DriverInstallGuardWindow : Window
{
    private readonly EsoKernelDriver.DriverInspection _info;

    public DriverInstallGuardWindow(EsoKernelDriver.DriverInspection info)
    {
        InitializeComponent();
        _info = info;
        UpdateUi();
    }

    private void UpdateUi()
    {
        if (_info.SecureBootEnabled)
        {
            ReasonText.Text =
                "Secure Boot 已开启。开启 Secure Boot 时，Windows 不接受本机自签/测试签名驱动。"
                + "你必须先在 UEFI 中关闭 Secure Boot（仅限测试机），或改用正式签名驱动。";
            OpenTestSigningButton.Visibility = Visibility.Collapsed;
            return;
        }

        if (!_info.TestSigningEnabled)
        {
            ReasonText.Text =
                "当前启动配置没有启用测试签名（bcdedit testsigning=off）。"
                + "未开启测试模式时安装本机自签驱动，内核会拒绝加载；可能直接蓝屏或出现 0xC0000428。"
                + "请先写入测试签名并重启，重启后再安装。";
            OpenTestSigningButton.Visibility = Visibility.Visible;
            return;
        }

        if (!_info.TestSigningActive)
        {
            ReasonText.Text =
                "testsigning 已写入，但当前这次启动还没有生效。必须重启电脑，让测试签名模式真正生效后再安装。"
                + "现在安装仍可能蓝屏或 0xC0000428。";
            OpenTestSigningButton.Visibility = Visibility.Collapsed;
            return;
        }

        ReasonText.Text = "当前测试签名模式已生效，Secure Boot 未开启，可以继续安装本机自签驱动。";
    }

    private async void OnOpenTestSigning(object sender, RoutedEventArgs e)
    {
        OpenTestSigningButton.IsEnabled = false;
        var result = await Task.Run(() =>
        {
            bool ok = EsoKernelDriver.SetTestSigning(true, out string error);
            return (ok, error);
        });

        if (result.ok)
        {
            ReasonText.Text =
                "testsigning 已写入。请重启电脑；重启后回到驱动管理再安装。"
                + "重启前不要继续安装，否则仍可能蓝屏或 0xC0000428。";
        }
        else
        {
            ReasonText.Text = "写入测试签名失败：" + result.error;
            OpenTestSigningButton.IsEnabled = true;
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}

public static class DriverInstallGuard
{
    /// <summary>
    /// 只有当前启动真的处于测试签名模式、且 Secure Boot 关闭时才允许安装。
    /// 否则弹出带蓝屏恢复步骤的阻断页，并返回 false。
    /// </summary>
    public static bool Confirm(Window owner, EsoKernelDriver.DriverInspection info)
    {
        if (info.TestSigningActive && !info.SecureBootEnabled) return true;
        new DriverInstallGuardWindow(info) { Owner = owner }.ShowDialog();
        return false;
    }
}
