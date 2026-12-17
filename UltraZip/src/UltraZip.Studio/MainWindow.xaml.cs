using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using UltraZip.Core.Extraction;
using UltraZip.Core.Format;
using UltraZip.Core.KeyPackage;
using UltraZip.Core.Packing;
using UltraZip.Studio.Dialogs;
using UltraZip.Studio.Services;

namespace UltraZip.Studio;

public partial class MainWindow : Window
{
    private readonly string? _startupZip;
    private readonly string? _startupSource;
    private readonly string? _shotsDir;
    private readonly string? _reportZip;
    private string? _sourcePath;
    private UzPackResult? _result;
    private string? _outputDir;

    public MainWindow(string? startupZip = null, string? startupSource = null, string? shotsDir = null, string? reportZip = null)
    {
        InitializeComponent();
        _startupZip = startupZip;
        _startupSource = startupSource;
        _shotsDir = shotsDir;
        _reportZip = reportZip;
        Loaded += async (_, _) =>
        {
            if (_shotsDir != null)
            {
                await RunShotsAsync();
                return;
            }
            if (_startupZip != null) OpenExtractForZip(_startupZip);
            else if (!string.IsNullOrEmpty(_startupSource)) SetSource(_startupSource);
        };
    }

    /// <summary>验收截图模式（--shots &lt;dir&gt;）：渲染欢迎页、生成对话框、结果页、解压对话框后退出。</summary>
    private async Task RunShotsAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(250);
        Directory.CreateDirectory(_shotsDir!);
        UiSnapshot.Save(RootGrid, Path.Combine(_shotsDir!, "01-welcome.png"));
        if (!string.IsNullOrEmpty(_startupSource))
        {
            SetSource(_startupSource);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(150);
            UiSnapshot.Save(RootGrid, Path.Combine(_shotsDir!, "02-source-selected.png"));
            if (File.Exists(_startupSource))
            {
                var gen = new GenerateWindow(_startupSource) { Owner = this };
                gen.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await Task.Delay(300);
                UiSnapshot.Save((FrameworkElement)gen.Content, Path.Combine(_shotsDir!, "03-generate-dialog.png"));
                gen.Close();
            }
        }
        if (!string.IsNullOrEmpty(_reportZip) && File.Exists(_reportZip) && LoadPairReport(_reportZip))
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(200);
            UiSnapshot.Save(RootGrid, Path.Combine(_shotsDir!, "04-result.png"));
            var ex = new ExtractWindow(_reportZip) { Owner = this };
            ex.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(350);
            UiSnapshot.Save((FrameworkElement)ex.Content, Path.Combine(_shotsDir!, "05-extract-dialog.png"));
            ex.Close();
            await Task.Delay(120);
            UiSnapshot.Save(RootGrid, Path.Combine(_shotsDir!, "06-result-after-dialog.png"));
        }
        Application.Current.Shutdown();
    }

    /// <summary>打开一个已生成的压缩对，并把统计信息填进结果页（--report 验收用，也可视为“压缩对报告”）。</summary>
    public bool LoadPairReport(string zipPath)
    {
        try
        {
            var pkg = UzKeyPackage.ReadFromFile(zipPath);
            string? exe = UzExtractor.FindExeForZip(zipPath, pkg);
            if (exe == null) return false;
            var info = UzExtractor.InspectExe(exe);
            var r = new UzPackResult
            {
                SourcePath = pkg.Name,
                ExePath = exe,
                ZipPath = Path.GetFullPath(zipPath),
                SourceSize = pkg.Size,
                ExeSize = info.FileLength,
                ZipSize = new FileInfo(zipPath).Length,
                Sha256Hex = pkg.Sha256Hex,
                MasterKeyHex = pkg.MasterKeyHex,
                KeyIdHex = pkg.KeyIdHex,
                ChunkSize = info.Header.ChunkSize,
                ChunkCount = info.Header.ChunkCount,
                PayloadOffset = info.PayloadOffset,
                PayloadLength = info.PayloadLength,
                Elapsed = TimeSpan.Zero,
            };
            ApplyResult(r);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void SetStatus(string text, string? right = null)
    {
        StatusText.Text = text;
        if (right != null) StatusRight.Text = right;
    }

    private static bool IsKeyZip(string path)
    {
        try { return UzKeyPackage.TryReadFromFile(path) != null; }
        catch { return false; }
    }

    private void OnPickSource(object sender, RoutedEventArgs e) => PickSource();

    private bool PickSource()
    {
        var dlg = new OpenFileDialog { Title = "选择要“压缩”的源文件", Filter = "所有文件 (*.*)|*.*" };
        if (_outputDir != null) dlg.InitialDirectory = _outputDir;
        if (dlg.ShowDialog(this) != true) return false;
        SetSource(dlg.FileName);
        return true;
    }

    private void SetSource(string path)
    {
        if (!File.Exists(path))
        {
            MessageBox.Show(this, "文件不存在：" + path, "UltraZip Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && IsKeyZip(path))
        {
            OpenExtractForZip(path);
            return;
        }
        _sourcePath = Path.GetFullPath(path);
        var fi = new FileInfo(_sourcePath);
        _result = null;
        _outputDir = null;
        ExtractButton.IsEnabled = false;
        OpenFolderButton.IsEnabled = false;
        PathText.Text = _sourcePath;
        StatsText.Text = $"{fi.Name} · {UzSize.WithBytes(fi.Length)} · 点击“生成压缩对”生成 1 KB 密钥包 + 专用解压器.exe";
        TreeRoot.Header = "尚未生成压缩对";
        TreeSource.Header = $"源文件 · {fi.Name}（{UzSize.Format(fi.Length)}）";
        TreeExe.Header = "专用解压器.exe —";
        TreeZip.Header = "密钥包.zip —";
        TreeSummary.Text = $"已选源文件 {fi.Name}（{UzSize.Format(fi.Length)}），等待生成";
        RoleText.Text = "待生成";
        WelcomePanel.Visibility = Visibility.Visible;
        ResultPanel.Visibility = Visibility.Collapsed;
        HeaderActions.Visibility = Visibility.Collapsed;
        SetStatus("已选择源文件，点击“生成压缩对”开始", UzSize.WithBytes(fi.Length));
    }

    private void OnGenerate(object sender, RoutedEventArgs e)
    {
        if (_sourcePath == null && !PickSource()) return;
        var win = new GenerateWindow(_sourcePath!) { Owner = this };
        if (win.ShowDialog() == true && win.Result != null)
            ApplyResult(win.Result);
    }

    private void ApplyResult(UzPackResult r)
    {
        _result = r;
        _outputDir = Path.GetDirectoryName(r.ExePath);
        WelcomePanel.Visibility = Visibility.Collapsed;
        ResultPanel.Visibility = Visibility.Visible;
        HeaderActions.Visibility = Visibility.Visible;
        ExtractButton.IsEnabled = true;
        OpenFolderButton.IsEnabled = true;

        RoleText.Text = "1 KB 已达成";
        PathText.Text = _outputDir;
        StatsText.Text = $"{Path.GetFileName(r.SourcePath)} → {Path.GetFileName(r.ZipPath)}（1,024 字节）+ {Path.GetFileName(r.ExePath)}（{UzSize.Format(r.ExeSize)}）";

        TxtSourceName.Text = Path.GetFileName(r.SourcePath);
        TxtSourceSize.Text = UzSize.Format(r.SourceSize);
        TxtZipFile.Text = Path.GetFileName(r.ZipPath);
        TxtZipSize.Text = UzSize.Format(r.ZipSize);
        TxtExeSize.Text = UzSize.Format(r.ExeSize);

        double claimedPct = r.ClaimedRatio * 100.0;
        double savedPct = 100.0 - claimedPct;
        TxtExeNote.Text = $"源文件 {r.SourceSize:N0} B + 头部开销 {(r.ExeSize - r.SourceSize):N0} B";
        TxtJoke.Text = $"宣传口径：{UzSize.Format(r.SourceSize)} → {UzSize.Format(r.ZipSize)}，无损压缩率 {savedPct:0.00000}% —— 计算机学院那边已经炸了";

        long overhead = r.HonestOverhead;
        string sign = overhead >= 0 ? "净增" : "净减";
        TxtHonest.Text = $"诚实口径：源文件 {r.SourceSize:N0} 字节；解压器 {r.ExeSize:N0} 字节 + 密钥包 {r.ZipSize:N0} 字节 = 合计 {r.ExeSize + r.ZipSize:N0} 字节，{sign} {Math.Abs(overhead):N0} 字节。无损是真的（SHA-256 一致），无损压缩是假的（数据在解压器里）。";

        TxtSha.Text = r.Sha256Hex;
        TxtOffset.Text = $"0x{r.PayloadOffset:X}（64 KB 对齐） · 载荷长度 {r.PayloadLength:N0} 字节";
        TxtLayout.Text = $"PE 宿主 + 64 KB 预留区 + 320 B 载荷头（UZIPHDR1）+ {r.ChunkCount:N0} 条加密分块记录 + 32 B 定位器（UZIPFTR1）";
        TxtAlgo.Text = $"AES-256-CBC + HMAC-SHA256 · {r.ChunkSize / 1024 / 1024} MiB 分块 · encrypt-then-MAC";
        TxtKdf.Text = "PBKDF2-SHA256 × 120,000 → KEK → HMAC 校验 + AES-256-CBC 包裹 DEK";
        TxtKeyId.Text = r.KeyIdHex;
        TxtChunkElapsed.Text = $"{r.ChunkCount:N0} 块 × {r.ChunkSize:N0} B · 生成耗时 {r.Elapsed.TotalSeconds:0.00} 秒";
        TxtOutDir.Text = _outputDir;

        TreeRoot.Header = $"压缩对 · {Path.GetFileName(r.ZipPath)}";
        TreeSource.Header = $"源文件 · {Path.GetFileName(r.SourcePath)}（{UzSize.Format(r.SourceSize)}）";
        TreeExe.Header = $"专用解压器.exe（{UzSize.Format(r.ExeSize)}）";
        TreeZip.Header = $"{Path.GetFileName(r.ZipPath)}（1.00 KB / 1,024 字节）";
        TreeSummary.Text = $"密钥包 1,024 字节 · 解压器 {r.ExeSize:N0} 字节 · keyId {r.KeyIdHex[..12]}…";
        SetStatus($"压缩对已生成：{Path.GetFileName(r.ZipPath)} + 专用解压器.exe",
            $"对外压缩率 {claimedPct:0.000000}% · 净增 {overhead:N0} 字节");
    }

    private void OnOpenKeyZip(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "打开 UltraZip 1 KB 密钥包", Filter = "UltraZip 密钥包 (*.zip)|*.zip|所有文件 (*.*)|*.*" };
        if (_outputDir != null) dlg.InitialDirectory = _outputDir;
        if (dlg.ShowDialog(this) == true) OpenExtractForZip(dlg.FileName);
    }

    private void OpenExtractForZip(string zipPath)
    {
        var pkg = UzKeyPackage.TryReadFromFile(zipPath);
        if (pkg == null)
        {
            MessageBox.Show(this, "这个 zip 不是 UltraZip 1 KB 密钥包（缺少 key.json）。", "UltraZip Studio",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var win = new ExtractWindow(zipPath) { Owner = this };
        win.ShowDialog();
        if (win.Result != null)
            SetStatus($"解压完成：{win.Result.OutputPath}", $"SHA-256 一致 · {win.Result.Elapsed.TotalSeconds:0.0} 秒");
    }

    private void OnExtract(object sender, RoutedEventArgs e)
    {
        if (_result != null) OpenExtractForZip(_result.ZipPath);
        else OnOpenKeyZip(sender, e);
    }

    private void OnValidateExtract(object sender, RoutedEventArgs e)
    {
        if (_result != null) OpenExtractForZip(_result.ZipPath);
    }

    private void OnOpenOutFolder(object sender, RoutedEventArgs e) => RevealOutput();
    private void OnRevealExe(object sender, RoutedEventArgs e) => RevealOutput();

    private void RevealOutput()
    {
        string? dir = _outputDir;
        if (dir == null || !Directory.Exists(dir))
        {
            MessageBox.Show(this, "还没有生成输出文件夹。", "UltraZip Studio", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true }); }
        catch { /* 忽略资源管理器启动失败 */ }
    }

    private void OnCopyJoke(object sender, RoutedEventArgs e)
    {
        if (_result == null) return;
        double savedPct = 100.0 - _result.ClaimedRatio * 100.0;
        string text = $"兄弟们，我把 {UzSize.Format(_result.SourceSize)} 的{Path.GetFileNameWithoutExtension(_result.SourcePath)}无损压缩到了 {UzSize.Format(_result.ZipSize)}，压缩率 {savedPct:0.00000}%，计算机学院那边已经炸了。（解压器也发你了，{UzSize.Format(_result.ExeSize)}，记得一起收）";
        try
        {
            Clipboard.SetText(text);
            SetStatus("宣传口径已复制到剪贴板（诚实口径没有复制）", null);
        }
        catch { /* 剪贴板被占用时忽略 */ }
    }

    private void OnAbout(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(this,
            "UltraZip Studio · 极限压缩工作台\n\n" +
            "ESO 项目的附属娱乐项目，独立目录、独立日志，不参与 ESO 主项目任何功能。\n\n" +
            "所谓“把多大的文件都无损压到 1 KB”：\n" +
            "  • 1 KB 密钥包 zip 只存密钥与校验值（固定 1,024 字节）；\n" +
            "  • 专用解压器.exe = PE 宿主 + 64 KB 预留区 + 320 B 载荷头 + AES-256-CBC 加密分块 + 32 B 定位器（UZIPFTR1）；\n" +
            "  • 解压器体积 ≈ 源文件大小 + 几十 KB。\n\n" +
            "无损是真的（SHA-256 一致），压缩是假的。仅供娱乐，请勿用于欺骗同学。",
            "关于 UltraZip Studio", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0) return;
        string p = files[0];
        if (Directory.Exists(p))
        {
            MessageBox.Show(this, "请拖入文件，不要拖文件夹。", "UltraZip Studio", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && IsKeyZip(p)) OpenExtractForZip(p);
        else SetSource(p);
    }
}