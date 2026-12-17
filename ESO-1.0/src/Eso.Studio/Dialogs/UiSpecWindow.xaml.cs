using System.Windows;
using System.Windows.Controls;
using Eso.Core.Protocol;
using Eso.Studio.Services;

namespace Eso.Studio.Dialogs;

/// <summary>
/// 通用窗口：按宿主下发的 UiWindowDto 动态生成字段和按钮。
/// 只接受语义化布局，不执行宿主提供的任意代码或绝对像素坐标。
/// </summary>
public partial class UiSpecWindow : Window
{
    private const int MaxHostRiskNoticeDisplay = 600;
    public string? ButtonId { get; private set; }
    public Dictionary<string, string> Values { get; private set; } = new();

    private readonly UiWindowDto _window;
    private readonly Dictionary<string, Func<string>> _readers = new();
    private readonly List<Button> _actionButtons = new();
    private readonly bool _hostMode;

    public UiSpecWindow(UiSpecDto spec, UiWindowDto window, bool showRisk, string? error = null)
    {
        InitializeComponent();
        _window = window;
        _hostMode = string.Equals(spec.Mode, "host", StringComparison.OrdinalIgnoreCase);

        Title = string.IsNullOrWhiteSpace(window.Title) ? "ESO 容器界面" : window.Title + " — ESO Studio";
        TitleText.Text = string.IsNullOrWhiteSpace(window.Title) ? "ESO 容器界面" : window.Title;
        DescriptionText.Text = window.Description ?? "";
        DescriptionText.Visibility = string.IsNullOrWhiteSpace(window.Description)
            ? Visibility.Collapsed : Visibility.Visible;

        if (showRisk && _hostMode)
        {
            RiskBanner.Visibility = Visibility.Visible;
            // 这段是 Studio 自己的强制说明，不能被宿主的 riskNotice 替换。
            RiskText.Text = UiLanguage.T(
                "这个窗口的标题、说明、字段、按钮和“安全提示词”都由容器自定义，不是 ESO Studio 的安全界面。" +
                "容器可以收集你输入的密码、密钥、路径或文本并上传，也可以用“取消”“退出”等字样" +
                "诱导你提交；Studio 只负责渲染字段，无法验证容器用途，也无法阻止容器进程读取或发送这些值。" +
                "容器自己写的“安全词”不是 Studio 的验证结果。只打开来源可信的容器。",
                "The title, description, fields, buttons and “security notice” of this window are all " +
                "defined by the container; this is not an ESO Studio security screen. The container can " +
                "collect the passwords, keys, paths or text you enter and upload them, and can label a " +
                "button “Cancel” or “Exit” while submitting something else. Studio only renders the fields; " +
                "it cannot verify the container's purpose or prevent the container process from reading or " +
                "sending these values. Any “security phrase” written by the container is not a Studio " +
                "verification result. Only open containers from sources you trust.");
            if (!string.IsNullOrWhiteSpace(spec.RiskNotice))
            {
                var notice = spec.RiskNotice;
                var display = notice.Length <= MaxHostRiskNoticeDisplay
                    ? notice
                    : notice[..MaxHostRiskNoticeDisplay] + UiLanguage.T(
                        "…（内容过长，已截断）", "… (truncated because it is too long)");
                HostClaimText.Text = UiLanguage.T(
                    "容器自定义的提示词（不可信，内容由宿主提供）：",
                    "Container-provided notice (untrusted, supplied by the host): ") + display;
                HostClaimText.ToolTip = notice;
                HostClaimText.Visibility = Visibility.Visible;
            }
            else
            {
                HostClaimText.Visibility = Visibility.Collapsed;
            }
            RiskCheck.Checked += (_, _) => SetActionsEnabled(true);
            RiskCheck.Unchecked += (_, _) => SetActionsEnabled(false);
        }

        if (!string.IsNullOrWhiteSpace(error)) ErrorText.Text = error;
        BuildFields();
        BuildButtons();
        if (RiskBanner.Visibility == Visibility.Visible) SetActionsEnabled(false);

        Loaded += (_, _) =>
        {
            var first = _readers.Keys.FirstOrDefault();
            if (first is not null)
            {
                var control = FieldsPanel.Children.OfType<StackPanel>()
                    .SelectMany(p => p.Children.OfType<FrameworkElement>())
                    .FirstOrDefault(c => c.Tag as string == first);
                if (control is TextBox tb) tb.Focus();
                else if (control is PasswordBox pb) pb.Focus();
            }
        };
    }

    private void OnRiskDetails(object sender, RoutedEventArgs e)
    {
        UiMessageBox.Show(
            this,
            UiLanguage.T(
            "为什么自定义宿主界面有安全风险：\n\n" +
            "1. 这个窗口的标题、说明、字段、按钮和“安全提示词”都由容器提供。Studio 只按协议渲染，无法验证这些文字是不是容器作者写的，也无法验证其用途。\n\n" +
            "2. 你在这里输入的密码、DEK、路径和其他文本，最终会作为表单值发送给容器宿主进程。宿主程序拿到这些值后可以保存、转发或上传到网络；Studio 不控制宿主的网络和文件权限。\n\n" +
            "3. 容器可以把按钮文字写成“取消”“退出”或“仅检查”，但实际提交的 action 仍可能是“解锁”“删除”或“上传”。按钮含义由宿主定义，Studio 不能替你判断真实后果。\n\n" +
            "4. 容器可以伪造“Studio 安全提示”“系统提示”“证书已验证”等文字，诱导你相信当前界面。宿主提供的 riskNotice 只是它的自述，不能当作安全凭证。\n\n" +
            "5. 如果宿主显示的“安全词”是容器自己生成的，它并不保密：容器作者、恶意容器或能改容器内容的人都能知道或替换它。安全词只能作为辅助提示，不能替代来源校验、签名校验和最小权限。\n\n" +
            "6. 宿主进程本身以你的用户权限运行，可能访问文件、网络、剪贴板或其它窗口。Studio 不能把宿主沙箱化，也不能保证它只做界面上声明的事。\n\n" +
            "因此：只打开来源可信、你知道其用途的容器；不要把管理员密码、系统凭据或无关的私密信息输入宿主自定义界面。",
            "Why a custom host UI is risky:\n\n" +
            "1. The title, description, fields, buttons and “security notice” are supplied by the container. Studio only renders them according to the protocol; it cannot verify who wrote them or what they are for.\n\n" +
            "2. The passwords, DEK, paths and other text you enter here are ultimately sent to the container host process as form values. The host can store, forward or upload them; Studio does not control the host's network or file permissions.\n\n" +
            "3. A button may say “Cancel”, “Exit” or “Check only” while its actual action is “Unlock”, “Delete” or “Upload”. The host defines what the button does, and Studio cannot judge the real consequence for you.\n\n" +
            "4. A container can forge text such as “Studio security notice”, “System notice” or “Certificate verified” to make you trust the screen. The host-provided riskNotice is only its own claim, not a security credential.\n\n" +
            "5. If the host shows a “security phrase” it generated itself, that phrase is not secret: the container author, a malicious container, or anyone who can modify the container can know or replace it. A security phrase is only a helper, not a substitute for source verification, signatures and least privilege.\n\n" +
            "6. The host process runs with your user permissions and may access files, the network, the clipboard or other windows. Studio cannot sandbox the host or guarantee that it does only what the UI claims.\n\n" +
            "Therefore: only open containers from sources you trust and whose purpose you know; do not enter administrator passwords, system credentials or unrelated private information into a host-defined UI."),
            UiLanguage.T("为什么有安全风险", "Why this is risky"),
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void BuildFields()
    {
        foreach (var field in _window.Fields ?? new List<UiFieldDto>())
        {
            if (string.IsNullOrWhiteSpace(field.Id)) continue;
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            var label = new TextBlock
            {
                Text = field.Label + (field.Required ? " *" : ""),
                Foreground = System.Windows.Media.Brushes.Gray,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 5),
            };
            row.Children.Add(label);

            FrameworkElement control;
            Func<string> read;
            switch (field.Type.ToLowerInvariant())
            {
                case "password":
                {
                    var box = new PasswordBox { Height = 30, Padding = new Thickness(6, 4, 6, 4) };
                    box.Password = field.Value ?? "";
                    box.Tag = field.Id;
                    row.Children.Add(box);
                    control = box;
                    read = () => box.Password;
                    break;
                }
                case "select":
                {
                    var combo = new ComboBox { Height = 30, Tag = field.Id };
                    combo.DisplayMemberPath = "Label";
                    combo.SelectedValuePath = "Value";
                    combo.ItemsSource = field.Options;
                    if (!string.IsNullOrWhiteSpace(field.Value)) combo.SelectedValue = field.Value;
                    else if (field.Options.Count > 0) combo.SelectedIndex = 0;
                    row.Children.Add(combo);
                    control = combo;
                    read = () => (combo.SelectedValue as string) ?? "";
                    break;
                }
                case "checkbox":
                {
                    var check = new CheckBox
                    {
                        Content = field.Placeholder ?? field.Label,
                        IsChecked = string.Equals(field.Value, "true", StringComparison.OrdinalIgnoreCase),
                        Tag = field.Id,
                    };
                    row.Children.Add(check);
                    control = check;
                    read = () => check.IsChecked == true ? "true" : "false";
                    break;
                }
                case "readonly":
                {
                    var text = new TextBlock
                    {
                        Text = field.Value ?? "",
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = System.Windows.Media.Brushes.DimGray,
                        Tag = field.Id,
                    };
                    row.Children.Add(text);
                    control = text;
                    read = () => field.Value ?? "";
                    break;
                }
                default:
                {
                    var box = new TextBox
                    {
                        Height = 30,
                        Padding = new Thickness(6, 4, 6, 4),
                        Text = field.Value ?? "",
                        Tag = field.Id,
                        ToolTip = field.Placeholder,
                    };
                    row.Children.Add(box);
                    control = box;
                    read = () => box.Text;
                    break;
                }
            }

            if (field.ReadOnly && control is TextBox tb) tb.IsReadOnly = true;
            if (field.ReadOnly && control is ComboBox cb) cb.IsEnabled = false;
            _readers[field.Id] = read;
            FieldsPanel.Children.Add(row);
        }
    }

    private void BuildButtons()
    {
        var buttons = _window.Buttons is { Count: > 0 }
            ? _window.Buttons
            : new List<UiButtonDto> { new() { Id = "cancel", Label = "取消", Cancel = true } };

        foreach (var spec in buttons)
        {
            var button = new Button
            {
                Content = string.IsNullOrWhiteSpace(spec.Label) ? spec.Id : spec.Label,
                MinWidth = 92,
                Height = 32,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(10, 2, 10, 2),
                Tag = spec,
            };
            if (spec.Default) button.IsDefault = true;
            button.Click += (_, _) => OnAction(spec);
            _actionButtons.Add(button);
            ButtonsPanel.Children.Add(button);
        }
    }

    private void SetActionsEnabled(bool enabled)
    {
        foreach (var button in _actionButtons)
        {
            var spec = (UiButtonDto)button.Tag;
            if (spec.Cancel)
            {
                button.IsEnabled = true;
                continue;
            }
            button.IsEnabled = enabled;
        }
    }

    private void OnAction(UiButtonDto button)
    {
        if (button.Cancel)
        {
            ButtonId = button.Id;
            DialogResult = false;
            return;
        }
        if (RiskBanner.Visibility == Visibility.Visible && RiskCheck.IsChecked != true)
        {
            ErrorText.Text = "请先勾选“我已阅读上述说明，理解宿主界面可能收集/上传我的输入，仍继续”。";
            return;
        }

        var values = new Dictionary<string, string>();
        foreach (var field in _window.Fields ?? new List<UiFieldDto>())
        {
            var value = _readers.TryGetValue(field.Id, out var read) ? read() : "";
            if (field.Required && string.IsNullOrWhiteSpace(value))
            {
                ErrorText.Text = $"请填写：{field.Label}";
                return;
            }
            values[field.Id] = value;
        }

        Values = values;
        ButtonId = button.Id;
        DialogResult = true;
    }
}
