using System.IO;
using System.Windows;

namespace Eso.Studio.Dialogs;

public partial class InputDialog : Window
{
    public string Value { get; private set; } = "";

    public InputDialog(string title, string hint, string initial = "")
    {
        InitializeComponent();
        TitleText.Text = title;
        HintText.Text = hint;
        ValueBox.Text = initial;
        Loaded += (_, _) =>
        {
            ValueBox.Focus();
            ValueBox.SelectAll();
        };
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var value = ValueBox.Text;
        if (string.IsNullOrWhiteSpace(value))
        {
            ErrorText.Text = "不能为空。";
            return;
        }
        if (value.Contains('/') || value.Contains('\\') || value.Contains(':') ||
            value.Contains('*') || value.Contains('?') || value.Contains('"') ||
            value.Contains('<') || value.Contains('>') || value.Contains('|'))
        {
            ErrorText.Text = "名称不能包含路径分隔符或 Windows 非法字符。";
            return;
        }
        Value = value;
        DialogResult = true;
    }

    public static string? Prompt(Window owner, string title, string hint, string initial = "")
    {
        var dialog = new InputDialog(title, hint, initial) { Owner = owner };
        return dialog.ShowDialog() == true ? dialog.Value : null;
    }
}
