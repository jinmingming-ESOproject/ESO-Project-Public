using System.Security.Cryptography;
using System.Windows;
using Eso.Studio.Xts;

namespace Eso.Studio.Dialogs;

public partial class EsokeyOpenWindow : Window
{
    private readonly EsokeyEnvelope _envelope;
    private readonly EsoXtsDiskInfo? _container;
    private bool _busy;

    public byte[]? Dek { get; private set; }

    public EsokeyOpenWindow(EsokeyEnvelope envelope, string sourceLabel, EsoXtsDiskInfo? container = null)
    {
        InitializeComponent();
        _envelope = envelope;
        _container = container;
        SourceText.Text = sourceLabel;
        KeyIdText.Text = envelope.KeyId;
        Loaded += (_, _) => PasswordBox.Focus();
        Closed += (_, _) =>
        {
            if (Dek is not null && DialogResult != true)
            {
                CryptographicOperations.ZeroMemory(Dek);
                Dek = null;
            }
        };
    }

    private async void OnUnlock(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        string password = PasswordBox.Password;
        if (string.IsNullOrEmpty(password))
        {
            ErrorText.Text = "请输入密钥文件密码。";
            return;
        }
        _busy = true;
        UnlockButton.IsEnabled = false;
        ErrorText.Text = "正在用 Argon2id 解开密钥信封…";
        try
        {
            byte[] dek = await Task.Run(() => Esokey.Open(_envelope.Bytes, password));
            if (_container is not null)
            {
                try
                {
                    EsoXtsFormatDetector.ValidateKey(_container, dek);
                }
                catch (Exception ex)
                {
                    CryptographicOperations.ZeroMemory(dek);
                    throw new InvalidOperationException(
                        "密钥解开了，但不属于当前磁盘（容器 KeyCheck 不匹配）。" + ex.Message);
                }
            }
            Dek = dek;
            DialogResult = true;
        }
        catch (EsokeyException ex)
        {
            ErrorText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorText.Text = "解锁失败：" + ex.Message;
        }
        finally
        {
            UnlockButton.IsEnabled = true;
            _busy = false;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();
}
