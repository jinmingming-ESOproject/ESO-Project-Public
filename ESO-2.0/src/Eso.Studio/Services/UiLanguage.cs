using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;

namespace Eso.Studio.Services;

/// <summary>
/// 轻量中英双语层：默认中文；安装器写入 language.txt=en 或传入 --lang en 时启用英文。
/// 静态 XAML 文案在窗口 Loaded 时翻译；MessageBox 通过 UiMessageBox 统一翻译。
/// 翻译表放在应用目录 Localization\en.tsv，使用“中文<TAB>English”一行一条。
/// </summary>
public static class UiLanguage
{
    private static Dictionary<string, string> _map = new(StringComparer.Ordinal);
    private static DispatcherTimer? _timer;
    private static bool _initialized;

    public static bool IsEnglish { get; private set; }

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        var lang = Environment.GetEnvironmentVariable("ESO_STUDIO_LANG");
        if (string.IsNullOrWhiteSpace(lang))
        {
            try
            {
                if (File.Exists(EsoStudioPaths.LanguageFile))
                    lang = File.ReadAllText(EsoStudioPaths.LanguageFile, Encoding.UTF8).Trim();
            }
            catch { }
        }
        foreach (var arg in Environment.GetCommandLineArgs())
        {
            if (arg.StartsWith("--lang=", StringComparison.OrdinalIgnoreCase))
                lang = arg[7..];
            else if (string.Equals(arg, "--lang", StringComparison.OrdinalIgnoreCase))
                lang = "en";
        }
        IsEnglish = lang is not null &&
            (lang.Equals("en", StringComparison.OrdinalIgnoreCase) ||
             lang.Equals("english", StringComparison.OrdinalIgnoreCase));
        if (IsEnglish) LoadMap();
    }

    private static void LoadMap()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Localization", "en.tsv");
            if (!File.Exists(path)) return;
            foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (raw.Length == 0 || raw[0] == '#') continue;
                var tab = raw.IndexOf('\t');
                if (tab <= 0) continue;
                var key = raw[..tab];
                var value = raw[(tab + 1)..];
                if (key.Length > 0 && value.Length > 0) _map[key] = value;
            }
        }
        catch
        {
            _map = new(StringComparer.Ordinal);
        }
    }

    public static string T(string chinese, string english) => IsEnglish ? english : chinese;

    public static string Translate(string? text)
    {
        if (!IsEnglish || string.IsNullOrWhiteSpace(text)) return text ?? "";
        if (_map.TryGetValue(text, out var exact)) return exact;
        foreach (var (prefix, english) in MessagePrefixes)
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
                return english + text[prefix.Length..];
        }
        return text;
    }

    // 代码拼接出来的错误文本带有路径/异常明细，整句无法命中词典；这里翻译常见前缀。
    private static readonly (string Prefix, string English)[] MessagePrefixes =
    {
        ("ESO Studio 启动失败：", "ESO Studio failed to start: "),
        ("无法打开容器：\n", "Unable to open the container:\n"),
        ("无法打开 ESO2/ESO3 磁盘：\n", "Unable to open the ESO2/ESO3 disk:\n"),
        ("解锁失败：\n", "Unlock failed:\n"),
        ("文件不存在：", "File not found: "),
        ("保存文件失败：\n", "Failed to save the file:\n"),
        ("保存容器失败：\n", "Failed to save the container:\n"),
        ("创建文件失败：\n", "Failed to create the file:\n"),
        ("创建文件夹失败：\n", "Failed to create the folder:\n"),
        ("导入失败：\n", "Import failed:\n"),
        ("导出失败：\n", "Export failed:\n"),
        ("重命名失败：\n", "Rename failed:\n"),
        ("删除失败：\n", "Delete failed:\n"),
        ("启动驱动失败：\n", "Failed to start the driver:\n"),
        ("停止驱动失败：\n", "Failed to stop the driver:\n"),
        ("修改启动类型失败：\n", "Failed to change the start type:\n"),
        ("创建 ESOX 磁盘失败：\n", "Failed to create the ESOX disk:\n"),
        ("目标文件已存在，不会覆盖：\n", "The target file already exists and will not be overwritten:\n"),
        ("驱动安装失败：", "Driver installation failed: "),
        ("安装/修复驱动需要管理员权限。", "Administrator permission is required to install or repair the driver."),
        ("已请求启动 EsoXtsDisk 驱动。", "A request to start the EsoXtsDisk driver has been sent."),
        ("单个文件超过 16MB 写入上限。", "A single file exceeds the 16 MB write limit."),
        ("只读密钥不能保存到容器。", "A read-only key cannot save changes to the container."),
        ("当前文件有未保存的修改，是否先写入卷？", "The current file has unsaved changes. Write them to the volume first?"),
        ("当前文件有未保存的修改，是否先保存？", "The current file has unsaved changes. Save it first?"),
        ("容器声明的界面没有可用的密钥输入框，已拒绝解锁。", "The container UI has no usable key field, so unlocking was refused."),
    };

    public static void StartAutoLocalize()
    {
        if (!IsEnglish || _timer is not null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _timer.Tick += (_, _) =>
        {
            try
            {
                foreach (Window window in Application.Current.Windows)
                    Localize(window);
            }
            catch { }
        };
        _timer.Start();
    }

    public static void StopAutoLocalize()
    {
        _timer?.Stop();
        _timer = null;
    }

    public static void Localize(DependencyObject root)
    {
        if (!IsEnglish || root is null) return;
        try { LocalizeCore(root); } catch { }
    }

    private static void LocalizeCore(DependencyObject node)
    {
        if (node is Window window)
            window.Title = Translate(window.Title);
        if (node is TextBlock textBlock)
        {
            if (textBlock.GetBindingExpression(TextBlock.TextProperty) is null)
                textBlock.Text = Translate(textBlock.Text);
        }
        else if (node is ContentControl contentControl && contentControl.Content is string content)
        {
            contentControl.Content = Translate(content);
        }
        else if (node is HeaderedContentControl headered && headered.Header is string header)
        {
            headered.Header = Translate(header);
        }
        else if (node is Run run)
        {
            run.Text = Translate(run.Text);
        }
        if (node is FrameworkElement element && element.ToolTip is string tooltip)
            element.ToolTip = Translate(tooltip);

        foreach (var child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject dependency)
                LocalizeCore(dependency);
        }
    }
}
