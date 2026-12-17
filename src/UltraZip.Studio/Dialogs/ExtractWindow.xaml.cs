using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using UltraZip.Core.Extraction;
using UltraZip.Core.Format;
using UltraZip.Core.KeyPackage;

namespace UltraZip.Studio.Dialogs;

public partial class ExtractWindow : Window
{
    private readonly TextBlock[] _icons = new TextBlock[6];
    private readonly TextBlock[] _names = new TextBlock[6];
    private readonly TextBlock[] _msgs = new TextBlock[6];
    private readonly string? _initialZip;
    private CancellationTokenSource? _cts;
    private bool _running;
    private UzKeyPackage? _pkg;

    public UzExtractResult? Result { get; private set; }

    public ExtractWindow(string? zipPath = null)
    {
        InitializeComponent();
        BuildStepRows();
        _initialZip = zipPath;
        if (!string.IsNullOrEmpty(_initialZip)) KeyBox.Text = _initialZip;
        Loaded += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_initialZip)) LoadZip();
        };
    }

    private void BuildStepRows()
    {
        for (int i = 0; i < 6; i++)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(196) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var icon = new TextBlock
            {
                Text = "○", FontSize = 13, Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xB6, 0xC4)),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
            };
            var name = new TextBlock
            {
                Text = UzSteps.Extract[i], FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x17, 0x21, 0x2B)),
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
            };
            var msg = new TextBlock
            {
                Text = "等待", FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x7A, 0x8C)),
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(name, 1);
            Grid.SetColumn(msg, 2);
            row.Children.Add(icon);
            row.Children.Add(name);
            row.Children.Add(msg);
            StepsHost.Children.Add(row);
            _icons[i] = icon;
            _names[i] = name;
            _msgs[i] = msg;
        }
    }

    private void LoadZip()
    {
        string zip = KeyBox.Text.Trim();
        if (!File.Exists(zip)) return;
        try
        {
            _pkg = UzKeyPackage.ReadFromFile(zip);
            TxtPairInfo.Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xB2));
            TxtPairInfo.Text = $"密钥包已读取 · keyId {_pkg.KeyIdHex[..16]}… · 目标 {_pkg.Name} · {UzSize.WithBytes(_pkg.Size)}";
            TxtTargetInfo.Text = "正在同目录查找 keyId 相同的解压器…";

            string? exe = UzExtractor.FindExeForZip(zip, _pkg);
            if (exe != null)
            {
                ExeBox.Text = exe;
                var info = UzExtractor.InspectExe(exe);
                OutBox.Text = Path.Combine(Path.GetDirectoryName(exe) ?? "", _pkg.Name);
                TxtPairInfo.Text = $"配对成功 · keyId {_pkg.KeyIdHex[..16]}… · 目标 {_pkg.Name} · {UzSize.WithBytes(_pkg.Size)}";
                TxtTargetInfo.Text = $"解压器 {Path.GetFileName(exe)} · {UzSize.WithBytes(info.FileLength)} · 载荷 @ 0x{info.PayloadOffset:X} · 定位器 UZIPFTR1 有效";
                StatusLabel.Text = "密钥包与解压器已配对，点击“开始解压”";
            }
            else
            {
                ExeBox.Text = "";
                var dir = Path.GetDirectoryName(zip) ?? "";
                OutBox.Text = Path.Combine(dir, _pkg.Name);
                TxtPairInfo.Foreground = new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B));
                TxtPairInfo.Text = $"密钥包已读取（{_pkg.Name}），但同目录没有 keyId 匹配的解压器";
                TxtTargetInfo.Text = "请点“解压器 (.exe)”的“浏览…”，选择配套的 专用解压器.exe。";
                StatusLabel.Text = "等待选择配套解压器";
            }
        }
        catch (Exception ex)
        {
            _pkg = null;
            TxtPairInfo.Foreground = new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B));
            TxtPairInfo.Text = "密钥包读取失败：" + ex.Message;
            TxtTargetInfo.Text = "";
        }
    }

    private void OnBrowseKey(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        var dlg = new OpenFileDialog { Title = "选择 UltraZip 1 KB 密钥包", Filter = "UltraZip 密钥包 (*.zip)|*.zip|所有文件 (*.*)|*.*" };
        if (File.Exists(KeyBox.Text)) dlg.InitialDirectory = Path.GetDirectoryName(KeyBox.Text);
        if (dlg.ShowDialog(this) != true) return;
        KeyBox.Text = dlg.FileName;
        LoadZip();
    }

    private void OnBrowseExe(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        var dlg = new OpenFileDialog { Title = "选择配套的 专用解压器.exe", Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*" };
        if (File.Exists(ExeBox.Text)) dlg.InitialDirectory = Path.GetDirectoryName(ExeBox.Text);
        if (dlg.ShowDialog(this) != true) return;
        ExeBox.Text = dlg.FileName;
        if (string.IsNullOrWhiteSpace(OutBox.Text) && _pkg != null)
            OutBox.Text = Path.Combine(Path.GetDirectoryName(dlg.FileName) ?? "", _pkg.Name);
    }

    private void OnBrowseOut(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        var dlg = new SaveFileDialog
        {
            Title = "选择还原文件保存位置",
            FileName = _pkg?.Name ?? "restored.bin",
            Filter = "所有文件 (*.*)|*.*",
            OverwritePrompt = false,
        };
        if (File.Exists(OutBox.Text))
        {
            dlg.InitialDirectory = Path.GetDirectoryName(OutBox.Text);
            dlg.FileName = Path.GetFileName(OutBox.Text);
        }
        else if (File.Exists(ExeBox.Text))
        {
            dlg.InitialDirectory = Path.GetDirectoryName(ExeBox.Text);
        }
        if (dlg.ShowDialog(this) == true) OutBox.Text = dlg.FileName;
    }

    private void ResetSteps()
    {
        for (int i = 0; i < 6; i++)
        {
            _icons[i].Text = "○";
            _icons[i].Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xB6, 0xC4));
            _names[i].Foreground = new SolidColorBrush(Color.FromRgb(0x17, 0x21, 0x2B));
            _msgs[i].Text = "等待";
            _msgs[i].Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x7A, 0x8C));
        }
        Progress.Value = 0;
    }

    private void OnProgress(UzProgress p)
    {
        int step = p.Step;
        if (step < 0 || step > 5) return;
        var green = new SolidColorBrush(Color.FromRgb(0x1E, 0x8E, 0x5A));
        var accent = new SolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xB2));
        var ink = new SolidColorBrush(Color.FromRgb(0x17, 0x21, 0x2B));
        for (int i = 0; i < 6; i++)
        {
            if (i < step)
            {
                _icons[i].Text = "✓";
                _icons[i].Foreground = green;
            }
            else if (i == step)
            {
                _icons[i].Text = "●";
                _icons[i].Foreground = accent;
                _names[i].Foreground = ink;
                _msgs[i].Text = p.Message;
                _msgs[i].Foreground = ink;
            }
        }
        Progress.Value = step <= 4 ? (step + p.Percent / 100.0) / 6.0 * 100.0 : 100.0;
        StatusLabel.Text = $"[{step + 1}/6] {p.StepName} — {p.Message}";
    }

    private void OnStart(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        if (Result != null)
        {
            DialogResult = true;
            return;
        }
        string zip = KeyBox.Text.Trim();
        string exe = ExeBox.Text.Trim();
        string outPath = OutBox.Text.Trim();
        if (!File.Exists(zip))
        {
            MessageBox.Show(this, "密钥包文件不存在，请重新选择。", "解锁并解压", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!File.Exists(exe))
        {
            MessageBox.Show(this, "解压器文件不存在，请选择配套的 专用解压器.exe。", "解锁并解压", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(outPath))
        {
            MessageBox.Show(this, "请填写输出文件路径。", "解锁并解压", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (File.Exists(outPath))
        {
            var r = MessageBox.Show(this, $"输出文件已存在：\n{outPath}\n继续会覆盖。是否继续？", "解锁并解压",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
        }

        ResetSteps();
        _running = true;
        StartButton.IsEnabled = false;
        CancelButton.Content = "中止";
        KeyBox.IsEnabled = false;
        ExeBox.IsEnabled = false;
        OutBox.IsEnabled = false;
        KeyHexBox.IsEnabled = false;
        StatusLabel.Text = "正在解压…";
        _cts = new CancellationTokenSource();
        var progress = new Progress<UzProgress>(OnProgress);
        string? keyOverride = string.IsNullOrWhiteSpace(KeyHexBox.Text) ? null : KeyHexBox.Text.Trim();
        var token = _cts.Token;

        Task.Run(() =>
        {
            try
            {
                var res = UzExtractor.Extract(zip, exe, outPath, keyOverride, progress, token);
                Dispatcher.Invoke(() => OnDone(res, null));
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => OnDone(null, ex));
            }
        });
    }

    private void OnDone(UzExtractResult? res, Exception? error)
    {
        _running = false;
        _cts?.Dispose();
        _cts = null;
        if (error == null && res != null)
        {
            for (int i = 0; i < 6; i++)
            {
                _icons[i].Text = "✓";
                _icons[i].Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x8E, 0x5A));
            }
            Progress.Value = 100;
            StatusLabel.Foreground = new SolidColorBrush(Color.FromRgb(0x1E, 0x8E, 0x5A));
            StatusLabel.Text = $"还原完成 · SHA-256 一致 · {res.OriginalName}（{res.BytesWritten:N0} 字节）→ {res.OutputPath} · {res.Elapsed.TotalSeconds:0.00} 秒";
            Result = res;
            StartButton.Content = "完成并关闭";
            StartButton.IsEnabled = true;
            CancelButton.Content = "关闭";
            return;
        }
        if (error is OperationCanceledException)
        {
            StatusLabel.Text = "已中止，未保留半成品文件。";
        }
        else
        {
            StatusLabel.Foreground = new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B));
            StatusLabel.Text = "解压失败：" + error?.Message;
            MessageBox.Show(this, error?.Message ?? "未知错误", "解锁并解压", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        StartButton.IsEnabled = true;
        CancelButton.Content = "关闭";
        KeyBox.IsEnabled = true;
        ExeBox.IsEnabled = true;
        OutBox.IsEnabled = true;
        KeyHexBox.IsEnabled = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            _cts?.Cancel();
            StatusLabel.Text = "正在中止…";
            return;
        }
        if (Result != null) DialogResult = true;
        else DialogResult = false;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_running)
        {
            _cts?.Cancel();
            e.Cancel = true;
            return;
        }
        base.OnClosing(e);
    }
}