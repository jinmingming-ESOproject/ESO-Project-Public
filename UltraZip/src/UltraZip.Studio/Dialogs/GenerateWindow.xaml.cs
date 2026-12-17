using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using UltraZip.Core.Format;
using UltraZip.Core.Packing;

namespace UltraZip.Studio.Dialogs;

public partial class GenerateWindow : Window
{
    private readonly TextBlock[] _icons = new TextBlock[6];
    private readonly TextBlock[] _names = new TextBlock[6];
    private readonly TextBlock[] _msgs = new TextBlock[6];
    private CancellationTokenSource? _cts;
    private bool _running;

    public UzPackResult? Result { get; private set; }

    public GenerateWindow(string sourcePath)
    {
        InitializeComponent();
        BuildStepRows();
        SourceBox.Text = sourcePath;
        string dir = Path.GetDirectoryName(sourcePath) ?? "";
        string baseName = Path.GetFileNameWithoutExtension(sourcePath);
        OutBox.Text = Path.Combine(dir, baseName + "-极限压缩");
        UpdatePreview();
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
                Text = UzSteps.Pack[i], FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0x17, 0x21, 0x2B)),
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

    private string? FindStub()
    {
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "stub", "专用解压器.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "stub", "专用解压器.exe")),
            Path.Combine(baseDir, "专用解压器.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "build", "stub", "专用解压器.exe")),
        };
        foreach (string c in candidates)
            if (File.Exists(c)) return c;
        return null;
    }

    private void OnPathTextChanged(object sender, TextChangedEventArgs e) => UpdatePreview();

    private const long WindowsExeLimit = 4294967296L; // Windows 加载器硬上限：≥4 GiB 的 EXE 无法启动（ERROR_BAD_EXE_FORMAT）

    private long EstimateExeSize(long sourceSize, string? stubPath)
    {
        long stubLen = stubPath != null && File.Exists(stubPath) ? new FileInfo(stubPath).Length : 31232;
        long headerOffset = (stubLen + 65535) / 65536 * 65536;
        long chunks = sourceSize <= 0 ? 1 : (sourceSize + 1048575) / 1048576;
        long cipherExtra = chunks * 16;   // PKCS7 整块补位（块长始终为 1 MiB 的倍数）
        return headerOffset + 320 + sourceSize + cipherExtra + chunks * 56 + 32;
    }

    private void UpdatePreview()
    {
        string src = SourceBox.Text.Trim();
        string outDir = OutBox.Text.Trim();
        bool big = false;
        if (File.Exists(src))
        {
            var fi = new FileInfo(src);
            string baseName = Path.GetFileNameWithoutExtension(src);
            string zipName = baseName + ".zip";
            string stem = string.IsNullOrWhiteSpace(outDir) ? "" : outDir.TrimEnd('\\', '/') + "\\";
            TxtZipPreview.Text = $"密钥包：{stem}{zipName}（固定 1,024 字节 = 1.00 KB）";
            TxtExePreview.Text = $"解压器：{stem}专用解压器.exe（≈ {UzSize.Format(fi.Length)} + 约 64 KB 头部开销）";
            big = EstimateExeSize(fi.Length, FindStub()) >= WindowsExeLimit;
        }
        else
        {
            TxtZipPreview.Text = "密钥包：<源文件名>.zip（固定 1,024 字节 = 1.00 KB）";
            TxtExePreview.Text = "解压器：专用解压器.exe（≈ 源文件大小 + 约 64 KB 头部开销）";
        }
        TxtLimitWarn.Visibility = big ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBrowseSource(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        var dlg = new OpenFileDialog { Title = "选择要“压缩”的源文件", Filter = "所有文件 (*.*)|*.*" };
        if (File.Exists(SourceBox.Text)) dlg.InitialDirectory = Path.GetDirectoryName(SourceBox.Text);
        if (dlg.ShowDialog(this) != true) return;
        SourceBox.Text = dlg.FileName;
        OutBox.Text = Path.Combine(Path.GetDirectoryName(dlg.FileName) ?? "", Path.GetFileNameWithoutExtension(dlg.FileName) + "-极限压缩");
    }

    private void OnBrowseOut(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        var dlg = new OpenFolderDialog { Title = "选择输出文件夹" };
        if (Directory.Exists(OutBox.Text)) dlg.InitialDirectory = OutBox.Text;
        if (dlg.ShowDialog(this) == true) OutBox.Text = dlg.FolderName;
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
        var muted = new SolidColorBrush(Color.FromRgb(0x6B, 0x7A, 0x8C));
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
        string src = SourceBox.Text.Trim();
        string outDir = OutBox.Text.Trim();
        if (!File.Exists(src))
        {
            MessageBox.Show(this, "源文件不存在，请重新选择。", "生成极限压缩对", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(outDir))
        {
            MessageBox.Show(this, "请填写输出文件夹。", "生成极限压缩对", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        string? stub = FindStub();
        if (stub == null)
        {
            MessageBox.Show(this, "找不到解压器模板（stub\\专用解压器.exe）。\n请先运行 tools\\build.ps1 构建模板。", "生成极限压缩对",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        string exePath = Path.Combine(outDir, UzPacker.DefaultExeName);
        string zipPath = Path.Combine(outDir, Path.GetFileNameWithoutExtension(src) + ".zip");
        long estimated = EstimateExeSize(new FileInfo(src).Length, stub);
        if (estimated >= WindowsExeLimit)
        {
            var w = MessageBox.Show(this,
                $"生成的 专用解压器.exe 约 {UzSize.Format(estimated)}，达到或超过 4 GiB。\n" +
                "Windows 无法加载 4 GiB 及以上的 EXE（双击会提示“不是有效的 Win32 应用程序”）。\n" +
                "密钥包与加密载荷依然有效，之后可在 UltraZip Studio 里“验证解压”或用 uzip 命令行还原。\n\n" +
                "仍要生成这个纪念版吗？",
                "超过 Windows 单文件 EXE 上限", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (w != MessageBoxResult.Yes) return;
        }
        if (File.Exists(exePath) || File.Exists(zipPath))
        {
            var r = MessageBox.Show(this, $"输出文件夹里已有同名文件（专用解压器.exe 或 {Path.GetFileName(zipPath)}），继续会覆盖。是否继续？",
                "生成极限压缩对", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
        }

        ResetSteps();
        _running = true;
        StartButton.IsEnabled = false;
        CancelButton.Content = "中止";
        SourceBox.IsEnabled = false;
        OutBox.IsEnabled = false;
        StatusLabel.Text = "正在生成…";
        _cts = new CancellationTokenSource();
        var progress = new Progress<UzProgress>(OnProgress);
        var token = _cts.Token;

        Task.Run(() =>
        {
            try
            {
                var res = UzPacker.Pack(src, stub, outDir, progress: progress, ct: token);
                Dispatcher.Invoke(() => OnDone(res, null));
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => OnDone(null, ex));
            }
        });
    }

    private void OnDone(UzPackResult? res, Exception? error)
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
            StatusLabel.Text = $"生成完成：{Path.GetFileName(res.ZipPath)} = {res.ZipSize:N0} 字节；专用解压器.exe = {res.ExeSize:N0} 字节（{res.Elapsed.TotalSeconds:0.00} 秒）";
            Result = res;
            DialogResult = true;
            return;
        }
        if (error is OperationCanceledException)
        {
            StatusLabel.Text = "已中止，未保留半成品文件。";
        }
        else
        {
            StatusLabel.Text = "生成失败：" + error?.Message;
            MessageBox.Show(this, error?.Message ?? "未知错误", "生成极限压缩对", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        StartButton.IsEnabled = true;
        CancelButton.Content = "取消";
        SourceBox.IsEnabled = true;
        OutBox.IsEnabled = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            _cts?.Cancel();
            StatusLabel.Text = "正在中止…";
            return;
        }
        DialogResult = false;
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