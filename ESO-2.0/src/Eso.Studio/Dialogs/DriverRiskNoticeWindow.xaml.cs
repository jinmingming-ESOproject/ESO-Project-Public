using System.Windows;

namespace Eso.Studio.Dialogs;

/// <summary>首次使用驱动前的强制风险声明。复选框只控制本窗口的“继续”，不会隐藏常驻风险提示。</summary>
public partial class DriverRiskNoticeWindow : Window
{
    public DriverRiskNoticeWindow()
    {
        InitializeComponent();
    }

    private void OnAckChanged(object sender, RoutedEventArgs e)
    {
        if (ContinueButton is not null)
            ContinueButton.IsEnabled = AckCheck.IsChecked == true;
    }

    private void OnContinue(object sender, RoutedEventArgs e)
    {
        if (AckCheck.IsChecked != true) return;
        DialogResult = true;
    }
}
