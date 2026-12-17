using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Eso.Studio.Dialogs;

/// <summary>
/// 鼠标轨迹恢复密钥。轨迹坐标+时间间隔先做 SHA-512，再与 CSPRNG 混合后 HKDF 出 32 字节密钥。
/// 轨迹只是熵源之一，不单独承担保密性；最终密钥以 Hex 形式导出，供恢复槽使用。
/// </summary>
public partial class MouseRecoveryWindow : Window
{
    private sealed record Sample(double X, double Y, long Ms);

    private readonly List<Sample> _samples = new();
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer;
    private bool _recording;
    private bool _leftDown;

    public string? RecoveryKey { get; private set; }
    public int SampleCount => _samples.Count;

    public MouseRecoveryWindow()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => Tick();
        Pad.SizeChanged += (_, _) => CenterHint();
        Loaded += (_, _) => CenterHint();
    }

    private void CenterHint()
    {
        PadHint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(PadHint, Math.Max(0, (Pad.ActualWidth - PadHint.DesiredSize.Width) / 2));
        Canvas.SetTop(PadHint, Math.Max(0, (Pad.ActualHeight - PadHint.DesiredSize.Height) / 2));
    }

    private void OnStart(object sender, RoutedEventArgs e)
    {
        if (_recording)
        {
            StopAndDerive();
            return;
        }
        _samples.Clear();
        _clock.Restart();
        _recording = true;
        _leftDown = false;
        Progress.Value = 0;
        KeyBox.Text = "";
        SaveButton.IsEnabled = false;
        StartButton.Content = "结束并生成";
        StatusText.Text = "采集中：按住左键在深色区域随机移动鼠标…";
        PadHint.Visibility = Visibility.Visible;
        _timer.Start();
    }

    private void Tick()
    {
        if (!_recording) return;
        Progress.Value = Math.Min(1, _samples.Count / 400.0);
        StatusText.Text = $"采集中：{_samples.Count} 个轨迹点，{_clock.Elapsed.TotalSeconds:0.0} 秒" +
                          (_leftDown ? "（已按下）" : "（请按住左键）");
        if (_clock.Elapsed >= TimeSpan.FromSeconds(10))
            StopAndDerive();
    }

    private void OnPadMouseDown(object sender, MouseButtonEventArgs e)
    {
        _leftDown = true;
        Pad.CaptureMouse();
        if (!_recording) return;
        AddSample(e.GetPosition(Pad));
    }

    private void OnPadMouseUp(object sender, MouseButtonEventArgs e)
    {
        _leftDown = false;
        if (Pad.IsMouseCaptured) Pad.ReleaseMouseCapture();
    }

    private void OnPadMouseMove(object sender, MouseEventArgs e)
    {
        if (!_recording || !_leftDown) return;
        AddSample(e.GetPosition(Pad));
    }

    private void AddSample(Point p)
    {
        _samples.Add(new Sample(p.X, p.Y, _clock.ElapsedMilliseconds));
        if (_samples.Count >= 400)
            StopAndDerive();
    }

    private void StopAndDerive()
    {
        _recording = false;
        _leftDown = false;
        _timer.Stop();
        Progress.Value = 1;
        StartButton.Content = "重新采集";
        PadHint.Visibility = Visibility.Collapsed;

        if (_samples.Count < 40)
        {
            StatusText.Text = "轨迹点太少（至少 40 个）。请重新采集，移动时间建议 5 秒以上。";
            return;
        }

        var text = new StringBuilder();
        foreach (var s in _samples)
        {
            text.Append(s.X.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                .Append(s.Y.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                .Append(s.Ms.ToString(CultureInfo.InvariantCulture)).Append(';');
        }

        var trajectoryHash = SHA512.HashData(Encoding.UTF8.GetBytes(text.ToString()));
        var random = RandomNumberGenerator.GetBytes(32);
        var salt = RandomNumberGenerator.GetBytes(16);
        var ikm = trajectoryHash.Concat(random).ToArray();
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt,
            Encoding.UTF8.GetBytes("ESO/1/mouse-recovery"));
        RecoveryKey = Convert.ToHexString(key);
        KeyBox.Text = RecoveryKey;
        SaveButton.IsEnabled = true;
        StatusText.Text = $"已生成 256 位恢复密钥（{_samples.Count} 个轨迹点）。密钥只读；创建容器时会自动导出同名 .recovery.txt。";
    }

    private void OnSaveTxt(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(RecoveryKey))
        {
            StatusText.Text = "请先生成恢复密钥。";
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "保存恢复密钥",
            Filter = "文本文件|*.txt",
            DefaultExt = ".txt",
            AddExtension = true,
            FileName = $"eso-recovery-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
        };
        if (dialog.ShowDialog(this) != true) return;
        File.WriteAllText(dialog.FileName, BuildTxt(RecoveryKey, _samples.Count), new UTF8Encoding(false));
        StatusText.Text = "已保存：" + dialog.FileName;
    }

    public static string BuildTxt(string recoveryKey, int sampleCount) =>
        $"""
ESO 鼠标轨迹恢复密钥
====================

恢复密钥（Hex，64 字符）：
{recoveryKey}

生成方式：鼠标轨迹坐标与时间间隔 → SHA-512 → 与 CSPRNG 混合 → HKDF-SHA256。
轨迹采样点数：{sampleCount}
生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}

使用方式：
  1. 打开 ESO 容器时，把上面的 Hex 字符串粘贴到密钥框；
  2. 恢复密钥只能以“只读恢复”身份打开容器，不能写入；
  3. 只读/写入密钥仍然有效，恢复密钥不会替代它们。

安全警告：
  - 这个 txt 与 .eso 具有同等的解密能力。请不要把它和 .eso 放在同一个地方、
    不要上传到同一个网盘、不要发给同一个人。
  - 建议离线保存（U 盘/纸质抄写/密码管理器），并与容器分开存放。
  - 任何人拿到这份 txt 都可以只读打开你的容器。
""";

    private void OnUseKey(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(RecoveryKey))
        {
            StatusText.Text = "请先采集轨迹并生成恢复密钥。";
            return;
        }
        DialogResult = true;
    }
}
