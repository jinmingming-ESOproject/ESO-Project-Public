using System.Windows;
using System.Windows.Threading;
using Eso.Studio.Services;

namespace Eso.Studio.Dialogs;

public partial class AuthPromptWindow : Window
{
    private readonly DispatcherTimer _timer;
    private int _remainingSeconds = 25;

    public AuthDecision Decision { get; private set; } = AuthDecision.Deny;
    public bool Remember { get; private set; }

    public AuthPromptWindow(AuthRequest request)
    {
        InitializeComponent();

        DeviceText.Text = request.DeviceLabel;
        AccessText.Text = $"{request.AccessText}（当前队列 {request.PendingCount} 项）";
        ProcessText.Text = string.IsNullOrWhiteSpace(request.ImageName)
            ? $"(未知进程)  PID {request.ProcessId}"
            : $"{request.ImageName}   PID {request.ProcessId}";
        QueueText.Text = $"保护等级 L{request.Level}";
        SubtitleText.Text = $"L{request.Level} 读取保护 · 应用请求访问";

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _timer.Tick += (_, _) =>
        {
            _remainingSeconds--;
            if (_remainingSeconds <= 0)
            {
                CountdownText.Text = "已超时，自动拒绝";
                Complete(AuthDecision.Deny);
                return;
            }
            UpdateCountdown();
        };
        UpdateCountdown();
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void UpdateCountdown()
    {
        CountdownText.Text = $"将在 {_remainingSeconds} 秒后自动拒绝";
    }

    private void Deny_Click(object sender, RoutedEventArgs e)
        => Complete(AuthDecision.Deny);

    private void ReadOnly_Click(object sender, RoutedEventArgs e)
        => Complete(AuthDecision.ReadOnly);

    private void ReadWrite_Click(object sender, RoutedEventArgs e)
        => Complete(AuthDecision.ReadWrite);

    private void Complete(AuthDecision decision)
    {
        Decision = decision;
        Remember = decision != AuthDecision.Deny && RememberCheck.IsChecked == true;
        _timer.Stop();
        DialogResult = true;
        Close();
    }
}
