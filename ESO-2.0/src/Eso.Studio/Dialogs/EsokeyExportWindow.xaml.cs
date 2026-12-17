using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media.Imaging;
using Eso.Studio.Xts;
using Microsoft.Win32;
using QRCoder;

namespace Eso.Studio.Dialogs;

public partial class EsokeyExportWindow : Window
{
    private readonly byte[] _dek;
    private bool _busy;

    public string? SavedPath { get; private set; }

    public EsokeyExportWindow(byte[] dek, string suggestedPath)
    {
        InitializeComponent();
        _dek = dek.ToArray();
        PathBox.Text = suggestedPath;
        Closed += (_, _) => CryptographicOperations.ZeroMemory(_dek);
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存密码加密密钥文件",
            Filter = "ESO 密钥文件 (*.esokey)|*.esokey|所有文件 (*.*)|*.*",
            DefaultExt = ".esokey",
            AddExtension = true,
            FileName = Path.GetFileName(PathBox.Text),
            InitialDirectory = Path.GetDirectoryName(PathBox.Text) is { Length: > 0 } dir && Directory.Exists(dir)
                ? dir
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(this) == true)
            PathBox.Text = dialog.FileName;
    }

    private async void OnGenerate(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        string password = PasswordBox.Password;
        string confirm = ConfirmBox.Password;
        if (string.IsNullOrEmpty(password))
        {
            StatusText.Text = "密钥文件密码不能为空。";
            return;
        }
        if (password != confirm)
        {
            StatusText.Text = "两次输入的密码不一致。";
            return;
        }
        if (password.Length < 12)
        {
            var weak = UiMessageBox.Show(this,
                "密码少于 12 个字符。离线爆破风险会明显增加；仍要使用这个弱密码吗？",
                "弱密码警告", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (weak != MessageBoxResult.Yes) return;
        }
        string path = PathBox.Text.Trim();
        if (path.Length == 0)
        {
            StatusText.Text = "请选择保存位置。";
            return;
        }
        if (File.Exists(path))
        {
            if (UiMessageBox.Show(this, "目标文件已存在，是否覆盖？\n" + path,
                    "覆盖密钥文件", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
        }

        _busy = true;
        GenerateButton.IsEnabled = false;
        Cursor = System.Windows.Input.Cursors.Wait;
        try
        {
            StatusText.Text = "正在用 Argon2id 派生 KEK 并加密 DEK…";
            var envelope = await Task.Run(() => Esokey.Create(_dek, password));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            await File.WriteAllBytesAsync(path, envelope.Bytes);
            SavedPath = Path.GetFullPath(path);
            KeyIdText.Text = envelope.KeyId;
            KdfText.Text = $"Argon2id · {envelope.MemoryKiB / 1024} MiB · {envelope.Iterations} 次迭代 · 并行 {envelope.Parallelism}";
            ShowQr(envelope.QrPayload);
            StatusText.Text = $"已生成 {Path.GetFileName(path)}。key_id：{envelope.KeyId}。密码丢失后无法恢复。";
        }
        catch (Exception ex)
        {
            StatusText.Text = "生成失败：" + ex.Message;
        }
        finally
        {
            Cursor = System.Windows.Input.Cursors.Arrow;
            GenerateButton.IsEnabled = true;
            _busy = false;
        }
    }

    private void ShowQr(string payload)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
        using var qr = new PngByteQRCode(data);
        byte[] png = qr.GetGraphic(8);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        QrImage.Source = image;
        QrImage.Visibility = Visibility.Visible;
        QrHintText.Visibility = Visibility.Visible;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
