using System.Windows;
using Eso.Studio.Services;

namespace Eso.Studio;

/// <summary>
/// MessageBox 的统一入口：英文模式下先查 Localization\en.tsv，再按原参数调用 WPF MessageBox。
/// 这样不用逐个改调用点的文案，也不会把用户输入的文件名/路径当成界面文案。
/// </summary>
public static class UiMessageBox
{
    public static MessageBoxResult Show(
        string text,
        string caption = "ESO Studio",
        MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.Information)
        => MessageBox.Show(UiLanguage.Translate(text), UiLanguage.Translate(caption), button, icon);

    public static MessageBoxResult Show(
        string text,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon,
        MessageBoxResult defaultResult)
        => MessageBox.Show(UiLanguage.Translate(text), UiLanguage.Translate(caption), button, icon, defaultResult);

    public static MessageBoxResult Show(
        Window owner,
        string text,
        string caption = "ESO Studio",
        MessageBoxButton button = MessageBoxButton.OK,
        MessageBoxImage icon = MessageBoxImage.Information)
        => MessageBox.Show(owner, UiLanguage.Translate(text), UiLanguage.Translate(caption), button, icon);

    public static MessageBoxResult Show(
        Window owner,
        string text,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon,
        MessageBoxResult defaultResult)
        => MessageBox.Show(owner, UiLanguage.Translate(text), UiLanguage.Translate(caption), button, icon, defaultResult);

    public static MessageBoxResult Show(
        Window owner,
        string text,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon,
        MessageBoxResult defaultResult,
        MessageBoxOptions options)
        => MessageBox.Show(owner, UiLanguage.Translate(text), UiLanguage.Translate(caption), button, icon, defaultResult, options);
}
