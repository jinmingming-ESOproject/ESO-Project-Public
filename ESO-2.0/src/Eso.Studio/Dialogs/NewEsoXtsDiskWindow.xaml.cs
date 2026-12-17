using System.IO;
using System.Security.Cryptography;
using System.Windows;
using Eso.Studio.Xts;
using Microsoft.Win32;

namespace Eso.Studio.Dialogs;

public partial class NewEsoXtsDiskWindow : Window
{
    public string? CreatedPath { get; private set; }

    public NewEsoXtsDiskWindow()
    {
        InitializeComponent();
        FormatBox.ItemsSource = new[]
        {
            new FormatChoice(EsoXtsFormat.Eso2, "ESO2 · 32 位 LBA · .eso2"),
            new FormatChoice(EsoXtsFormat.Eso3, "ESO3 · 64 位 LBA · .eso3"),
        };
        FormatBox.SelectedIndex = 0;
        GenerateDek();
        UpdatePathExtension();
    }

    private sealed record FormatChoice(EsoXtsFormat Format, string Label)
    {
        public override string ToString() => Label;
    }

    private EsoXtsFormat SelectedFormat =>
        FormatBox.SelectedItem is FormatChoice choice ? choice.Format : EsoXtsFormat.Eso2;

    private void OnFormatChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        UpdatePathExtension();
        TipText.Text = SelectedFormat == EsoXtsFormat.Eso2
            ? "ESO2 使用 32 位 LBA，逻辑容量不能超过 2 TiB。创建只写头部和块表，不预分配数据块。"
            : "ESO3 使用 64 位 LBA，适合大容量。创建只写头部和块表，不预分配数据块。";
    }

    private void UpdatePathExtension()
    {
        if (PathBox is null) return;
        string extension = EsoXtsFormatDetector.DefaultExtension(SelectedFormat);
        string current = PathBox.Text.Trim();
        if (current.Length == 0)
        {
            PathBox.Text = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "ESO-Disk-64GB" + extension);
            return;
        }
        string existing = Path.GetExtension(current);
        if (existing.Equals(".eso2", StringComparison.OrdinalIgnoreCase) ||
            existing.Equals(".eso3", StringComparison.OrdinalIgnoreCase))
        {
            PathBox.Text = Path.ChangeExtension(current, extension);
        }
    }

    private void OnGenerateDek(object sender, RoutedEventArgs e) => GenerateDek();

    private void OnExportEsokey(object sender, RoutedEventArgs e)
    {
        byte[] dek;
        try
        {
            dek = EsoXtsFormatDetector.ParseDek(DekBox.Text);
        }
        catch (Exception ex)
        {
            StatusText.Text = "DEK 格式错误：" + ex.Message;
            return;
        }
        string diskPath = PathBox.Text.Trim();
        string suggested = diskPath.Length > 0
            ? Path.ChangeExtension(diskPath, ".esokey")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ESO-Disk-64GB.esokey");
        var dialog = new EsokeyExportWindow(dek, suggested) { Owner = this };
        dialog.ShowDialog();
        if (dialog.SavedPath is { Length: > 0 } saved)
            StatusText.Text = "已生成密码加密密钥文件：" + saved;
    }

    private void GenerateDek()
    {
        DekBox.Text = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        StatusText.Text = "已生成随机 DEK。请复制并妥善保存；丢失后无法恢复。";
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var format = SelectedFormat;
        var extension = EsoXtsFormatDetector.DefaultExtension(format);
        var dialog = new SaveFileDialog
        {
            Title = "选择 ESOX 磁盘保存位置",
            Filter = format == EsoXtsFormat.Eso2
                ? "ESO2 磁盘 (*.eso2)|*.eso2|所有文件 (*.*)|*.*"
                : "ESO3 磁盘 (*.eso3)|*.eso3|所有文件 (*.*)|*.*",
            DefaultExt = extension,
            AddExtension = true,
            FileName = Path.GetFileName(PathBox.Text),
            InitialDirectory = Path.GetDirectoryName(PathBox.Text) is { Length: > 0 } dir && Directory.Exists(dir)
                ? dir
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(this) == true)
            PathBox.Text = dialog.FileName;
    }

    private void OnCreate(object sender, RoutedEventArgs e)
    {
        string path = PathBox.Text.Trim();
        if (path.Length == 0)
        {
            StatusText.Text = "请先选择保存位置。";
            return;
        }
        if (File.Exists(path))
        {
            UiMessageBox.Show(this, "目标文件已存在，不会覆盖：\n" + path,
                "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        long sizeGb;
        try
        {
            sizeGb = long.Parse(SizeBox.Text.Trim());
        }
        catch
        {
            StatusText.Text = "容量必须是正整数 GB。";
            return;
        }

        uint sectorSize = 4096;
        if (SectorBox.SelectedItem is System.Windows.Controls.ComboBoxItem item &&
            item.Tag is string tag &&
            uint.TryParse(tag, out uint parsed))
            sectorSize = parsed;

        try
        {
            byte[] dek = EsoXtsFormatDetector.ParseDek(DekBox.Text);
            StatusText.Text = "正在创建稀疏容器…";
            Cursor = System.Windows.Input.Cursors.Wait;

            EsoXtsFormatDetector.CreateEmpty(path, SelectedFormat, sizeGb, dek, sectorSize);
            CreatedPath = Path.GetFullPath(path);
            StatusText.Text = $"已创建 {Path.GetFileName(path)}（{sizeGb} GB，{SelectedFormat}）。";
            UiMessageBox.Show(this,
                "ESOX 磁盘已创建。\n\n下一步：在 Studio 中打开它并挂载，首次使用请在磁盘管理中初始化并格式化。",
                "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            StatusText.Text = "创建失败：" + ex.Message;
            UiMessageBox.Show(this, "创建 ESOX 磁盘失败：\n" + ex.Message,
                "ESO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Cursor = System.Windows.Input.Cursors.Arrow;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
