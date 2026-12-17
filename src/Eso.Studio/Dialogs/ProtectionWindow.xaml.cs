using System.Windows;
using System.Windows.Controls;
using Eso.Studio.Services;

namespace Eso.Studio.Dialogs;

public partial class ProtectionWindow : Window
{
    private sealed record DeviceChoice(string Label, string Path)
    {
        public override string ToString() => Label;
    }

    private readonly AuthPolicyStore _store = new();

    public ProtectionWindow()
    {
        InitializeComponent();
        DeviceBox.ItemsSource = AuthProtocol.DevicePaths
            .Select(path => new DeviceChoice(path.Replace(@"\\.\", ""), path))
            .ToArray();
        DeviceBox.SelectedIndex = 0;
    }

    private void OnDeviceChanged(object sender, SelectionChangedEventArgs e)
        => Query();

    private void Query_Click(object sender, RoutedEventArgs e)
        => Query();

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceBox.SelectedItem is not DeviceChoice device)
            return;
        uint level = (uint)(LevelBox.SelectedIndex + 1);
        if (!AuthProtocol.SetProtection(device.Path, level, out string? error))
        {
            StatusText.Text = error ?? "应用失败：设备未连接。";
            return;
        }
        StatusText.Text = $"已设置 {device.Label} 为 L{level}。";
        Query();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceBox.SelectedItem is not DeviceChoice device)
            return;
        if (!AuthProtocol.ClearPolicy(device.Path, out string? error))
        {
            StatusText.Text = error ?? "清空失败：设备未连接。";
            return;
        }
        _store.ClearDevice(device.Path);
        StatusText.Text = $"已清空 {device.Label} 的驱动白名单和 Studio 持久化项。";
        Query();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
        => Close();

    private void Query()
    {
        if (DeviceBox.SelectedItem is not DeviceChoice device)
            return;

        var info = AuthProtocol.GetProtection(device.Path, out string? error);
        if (info is null)
        {
            StatusText.Text = error is null
                ? $"{device.Label} 未连接或驱动未运行。"
                : error;
            return;
        }

        if (info.Level is >= 1 and <= 4)
            LevelBox.SelectedIndex = (int)info.Level - 1;

        StatusText.Text =
            $"{device.Label} 当前 L{info.Level} · 白名单 {info.WhitelistCount} 项 · " +
            $"拒绝读 {info.DeniedReads} / 拒绝写 {info.DeniedWrites}";
    }
}
