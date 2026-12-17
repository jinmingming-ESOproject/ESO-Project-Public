using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Eso.Core.Crypto;
using Eso.Core.Packing;
using Microsoft.Win32;

namespace Eso.Studio.Dialogs;

public partial class NewContainerWindow : Window
{
    public string? CreatedPath { get; private set; }
    private int _recoverySampleCount;

    public NewContainerWindow()
    {
        InitializeComponent();
        var stub = Path.Combine(AppContext.BaseDirectory, "Eso.Host.exe");
        StubBox.Text = File.Exists(stub) ? stub : "";
        UpdatePayloadUi();
        Loaded += (_, _) =>
        {
            if (IsoRadio.IsChecked == true) SourceBox.Focus();
            else SizeBox.Focus();
        };
    }

    private bool IsIso => IsoRadio.IsChecked == true;
    private bool IsVhdx => VhdxRadio.IsChecked == true;

    private void OnPayloadKindChanged(object sender, RoutedEventArgs e) => UpdatePayloadUi();

    private void UpdatePayloadUi()
    {
        if (SourceRow is null || SizeRow is null || IsoLayerRow is null || SizeHint is null ||
            IsoStreamCheck is null) return;
        bool iso = IsIso;
        SourceRow.Visibility = iso ? Visibility.Visible : Visibility.Collapsed;
        SizeRow.Visibility = iso ? Visibility.Collapsed : Visibility.Visible;
        IsoLayerRow.Visibility = iso ? Visibility.Visible : Visibility.Collapsed;
        SizeHint.Text = IsVhdx ? "64–66060288" : "64–2048000";
    }

    private void OnBrowseSource(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择要打包的文件夹",
        };
        if (dialog.ShowDialog(this) == true)
            SourceBox.Text = dialog.FolderName;
    }

    private void OnBrowseOutput(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "保存 ESO 容器",
            Filter = "ESO 容器|*.eso",
            DefaultExt = ".eso",
            AddExtension = true,
            FileName = IsIso && !string.IsNullOrWhiteSpace(SourceBox.Text)
                ? Path.GetFileName(SourceBox.Text.TrimEnd('\\')) + ".eso"
                : IsVhdx ? "ESO-VHDX.eso" : "ESO-IMAGE.eso",
        };
        if (dialog.ShowDialog(this) == true)
            OutputBox.Text = dialog.FileName;
    }

    private void OnBrowseStub(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择宿主模板",
            Filter = "宿主程序|Eso.Host.exe|可执行文件|*.exe",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true)
            StubBox.Text = dialog.FileName;
    }

    private void OnBrowseUi(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择界面定义 JSON",
            Filter = "JSON|*.json|所有文件|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true)
            UiBox.Text = dialog.FileName;
    }

    private void OnGenerateRecoveryKey(object sender, RoutedEventArgs e)
    {
        var dialog = new MouseRecoveryWindow { Owner = this };
        if (dialog.ShowDialog() == true && !string.IsNullOrEmpty(dialog.RecoveryKey))
        {
            RecoveryKeyBox.Text = dialog.RecoveryKey;
            _recoverySampleCount = dialog.SampleCount;
            StatusText.Text = "已填入鼠标轨迹恢复密钥；创建时会自动在同目录导出 .recovery.txt。";
        }
    }

    private void Fail(string message)
    {
        StatusText.Text = message;
    }

    private async void OnCreate(object sender, RoutedEventArgs e)
    {
        var source = SourceBox.Text.Trim();
        var output = OutputBox.Text.Trim();
        var stub = StubBox.Text.Trim();
        var readKey = ReadKeyBox.Password;
        var writeKey = WriteKeyBox.Password;
        var recoveryKey = RecoveryKeyBox.Text.Trim();
        var label = LabelBox.Text.Trim();
        var uiPath = UiBox.Text.Trim();

        if (IsIso && !Directory.Exists(source)) { Fail("源文件夹不存在。"); return; }
        if (string.IsNullOrWhiteSpace(output)) { Fail("请选择输出文件。"); return; }
        if (!File.Exists(stub)) { Fail("宿主模板不存在，请确认安装目录下的 Eso.Host.exe 或手动选择。"); return; }
        if (!string.IsNullOrWhiteSpace(uiPath) && !File.Exists(uiPath)) { Fail("界面定义文件不存在。"); return; }
        if (string.IsNullOrEmpty(readKey) || string.IsNullOrEmpty(writeKey)) { Fail("只读密钥和写入密钥都不能为空。"); return; }
        if (EsoCrypto.KeysEquivalent(readKey, writeKey)) { Fail("只读密钥与写入密钥不能相同（NFC 归一化后比较）。"); return; }
        if (!string.IsNullOrEmpty(recoveryKey) &&
            (EsoCrypto.KeysEquivalent(recoveryKey, readKey) || EsoCrypto.KeysEquivalent(recoveryKey, writeKey)))
        {
            Fail("恢复密钥不能与只读密钥或写入密钥相同。");
            return;
        }

        long sizeMb = 0;
        if (!IsIso)
        {
            if (!long.TryParse(SizeBox.Text.Trim(), out sizeMb) || sizeMb < 64)
            {
                Fail("最大容量必须是大于等于 64 的整数（MB）。");
                return;
            }
            long max = IsVhdx ? EsoBlankVhdxMaximumMb : EsoBlankVhdMaximumMb;
            if (sizeMb > max)
            {
                Fail($"最大容量超出格式上限：{(IsVhdx ? "VHDX" : "VHD")} 最多 {max} MB。");
                return;
            }
        }

        CreateButton.IsEnabled = false;
        StatusText.Text = IsIso
            ? "正在生成 ISO 并加密…"
            : IsVhdx ? "正在生成动态 VHDX 并加密…" : "正在生成动态 VHD 并加密…";
        Progress.Value = 0;
        try
        {
            var uiManifest = string.IsNullOrWhiteSpace(uiPath) ? null : File.ReadAllBytes(uiPath);
            EsoPackResult result;
            if (IsIso)
            {
                result = await Task.Run(() => EsoPacker.Create(new EsoPackOptions
                {
                    SourceDirectory = source,
                    OutputPath = output,
                    ReadKey = readKey,
                    WriteKey = writeKey,
                    RecoveryKey = string.IsNullOrEmpty(recoveryKey) ? null : recoveryKey,
                    HostStubPath = stub,
                    EnableIsoWriteLayer = IsoWriteLayerCheck.IsChecked == true,
                    EnableIsoStreaming = IsoStreamCheck.IsChecked == true,
                    VolumeLabel = string.IsNullOrWhiteSpace(label) ? "ESO VOLUME" : label,
                    UiManifest = uiManifest,
                    Progress = new Progress<double>(p => Progress.Value = p),
                }));
                string mode = IsoStreamCheck.IsChecked == true ? "流式 ISO" : "内存 ISO";
                StatusText.Text = IsoWriteLayerCheck.IsChecked == true
                    ? $"创建完成：{mode} + COW 写入层，{result.EntryCount} 个文件，{result.FileSize / 1024.0 / 1024:0.0} MB"
                    : $"创建完成：{mode}（只读），{result.EntryCount} 个文件，{result.FileSize / 1024.0 / 1024:0.0} MB";
            }
            else
            {
                result = await Task.Run(() => EsoPacker.CreateImageBlank(new EsoVhdPackOptions
                {
                    OutputPath = output,
                    ReadKey = readKey,
                    WriteKey = writeKey,
                    RecoveryKey = string.IsNullOrEmpty(recoveryKey) ? null : recoveryKey,
                    HostStubPath = stub,
                    Format = IsVhdx ? EsoImageFormat.Vhdx : EsoImageFormat.Vhd,
                    SizeMb = sizeMb,
                    VolumeLabel = string.IsNullOrWhiteSpace(label) ? "ESO VOLUME" : label,
                    UiManifest = uiManifest,
                    Progress = new Progress<double>(p => Progress.Value = p),
                }));
                StatusText.Text = $"创建完成：动态 {(IsVhdx ? "VHDX" : "VHD")}（最大 {sizeMb} MB），容器 {result.FileSize / 1024.0 / 1024:0.0} MB";
            }
            Progress.Value = 1;
            CreatedPath = result.Path;
            if (!string.IsNullOrEmpty(recoveryKey))
            {
                var recoveryPath = result.Path + ".recovery.txt";
                File.WriteAllText(recoveryPath, MouseRecoveryWindow.BuildTxt(recoveryKey, _recoverySampleCount),
                    new System.Text.UTF8Encoding(false));
                StatusText.Text += $"；恢复密钥已导出：{recoveryPath}";
            }
            DialogResult = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = "创建失败：" + ex.Message;
            CreateButton.IsEnabled = true;
        }
    }

    private const long EsoBlankVhdMaximumMb = 2_048_000;
    private const long EsoBlankVhdxMaximumMb = 63L * 1024 * 1024;
}
