using System.Windows;

namespace Eso.Studio.Dialogs;

public partial class KeyPromptWindow : Window
{
    public string? Key { get; private set; }

    public KeyPromptWindow(string fileName, string? error = null)
    {
        InitializeComponent();
        FileNameText.Text = fileName;
        if (!string.IsNullOrWhiteSpace(error)) ErrorText.Text = error;
        Loaded += (_, _) => KeyBox.Focus();
    }

    private void OnUnlock(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password;
        if (string.IsNullOrEmpty(key))
        {
            ErrorText.Text = "请输入密钥。";
            return;
        }
        Key = key;
        DialogResult = true;
    }

    public static string? Prompt(Window owner, string fileName, string? error = null)
    {
        var dialog = new KeyPromptWindow(fileName, error) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Key : null;
    }
}
