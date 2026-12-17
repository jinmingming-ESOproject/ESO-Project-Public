using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Eso.Core.Format;
using Eso.Payload.Vhd;
using Eso.Studio.Services;
using Eso.Studio.Xts;
using Microsoft.Win32;

namespace Eso.Studio.Dialogs;
/// <summary>
/// 无驱动应急只读导出：直接用户态解密 ESO2/ESO3 扇区，不加载 EsoXtsDisk。
/// 只读容器、只写用户选择的目标文件；绝不写回容器或 AppData/TEMP。
/// </summary>
public partial class DriverlessExportWindow : Window
{
    private readonly string _containerPath;
    private readonly EsoXtsDiskInfo _info;
    private CancellationTokenSource? _exportCts;
    private bool _isExporting;
    private bool _closeAfterExport;

    public DriverlessExportWindow(string containerPath, EsoXtsDiskInfo info, string? dekHex = null)
    {
        InitializeComponent();
        _containerPath = containerPath;
        _info = info;
        PathText.Text = containerPath;
        InfoText.Text = UiLanguage.T(
            $"{info.FormatLabel} · {info.AddressBitsLabel} · {info.SizeLabel}\n" +
            $"扇区 {info.SectorSize} B · 共 {info.SectorCount:N0} 个扇区 · " +
            $"{(info.ThinProvisioned ? "动态稀疏" : "固定布局")}",
            $"{info.FormatLabel} · {info.AddressBitsLabel} · {info.SizeLabel}\n" +
            $"Sector {info.SectorSize} B · {info.SectorCount:N0} sectors · " +
            $"{(info.ThinProvisioned ? "thin-provisioned" : "fixed layout")}");
        if (!string.IsNullOrWhiteSpace(dekHex))
            DekBox.Text = dekHex.Trim();
        StartSectorBox.Text = "0";
        SectorCountBox.Text = "1";
        UpdateRangeText();
        StartSectorBox.TextChanged += (_, _) => UpdateRangeText();
        SectorCountBox.TextChanged += (_, _) => UpdateRangeText();
        ExportWholeButton.ToolTip = CanExportWhole
            ? UiLanguage.T(
                "整卷导出为动态 VHD/VHDX、稀疏 IMG 或 QCOW2",
                "Export the whole disk as dynamic VHD/VHDX, sparse IMG, or QCOW2")
            : WholeExportUnsupportedMessage();
        ApplyGate();
    }

    private bool CanExportVhd =>
        _info.Format == EsoXtsFormat.Eso2
        && _info.SectorSize == 512
        && _info.PlainLength >= (ulong)EsoDynamicVhdWriter.MinimumVirtualSize
        && _info.PlainLength <= (ulong)EsoDynamicVhdWriter.MaximumVirtualSize;

    private bool CanExportVhdx =>
        _info.SectorSize is 512 or 4096
        && _info.PlainLength > 0
        && _info.PlainLength <= EsoDynamicVhdxWriter.MaximumVirtualSize;

    private bool CanExportRaw =>
        _info.PlainLength > 0
        && _info.PlainLength <= (ulong)long.MaxValue;

    private bool CanExportWhole => CanExportRaw;

    private string VhdxUnsupportedMessage()
    {
        if (_info.SectorSize is not (512 or 4096))
            return UiLanguage.T(
                $"VHDX 仅支持 512/4096 字节逻辑扇区；该容器为 {_info.SectorSize} 字节，请改选 IMG/QCOW2。",
                $"VHDX only supports 512/4096-byte logical sectors; this container is {_info.SectorSize} bytes. Choose IMG/QCOW2 instead.");
        if (_info.PlainLength == 0)
            return UiLanguage.T(
                "容器逻辑容量为 0，无法导出为 VHDX。",
                "The container has zero logical size and cannot be exported as VHDX.");
        if (_info.PlainLength > EsoDynamicVhdxWriter.MaximumVirtualSize)
            return UiLanguage.T(
                $"VHDX 最大支持 {EsoDynamicVhdxWriter.MaximumVirtualSize / (1024UL * 1024UL * 1024UL * 1024UL)} TiB；" +
                "当前容器超过上限，请改选 IMG/QCOW2。",
                $"VHDX supports at most {EsoDynamicVhdxWriter.MaximumVirtualSize / (1024UL * 1024UL * 1024UL * 1024UL)} TiB; " +
                "this container exceeds that limit. Choose IMG/QCOW2 instead.");
        return UiLanguage.T("当前容器不满足 VHDX 导出条件。", "The current container does not meet the VHDX export conditions.");
    }

    private string WholeExportUnsupportedMessage()
    {
        if (_info.PlainLength == 0)
            return UiLanguage.T(
                "容器逻辑容量为 0，无法整卷导出；请改用扇区范围导出。",
                "The container has zero logical size and cannot be exported as a whole disk; use sector-range export.");
        if (_info.PlainLength > (ulong)long.MaxValue)
            return UiLanguage.T(
                "容器逻辑容量超过 .NET 文件长度上限，无法整卷导出；请改用扇区范围导出。",
                "The container exceeds the .NET file-length limit and cannot be exported as a whole disk; use sector-range export.");
        return UiLanguage.T(
            "当前容器不满足整卷导出条件；请改用扇区范围导出。",
            "The current container does not meet whole-disk export conditions; use sector-range export.");
    }

    private void OnRiskCheckChanged(object sender, RoutedEventArgs e) => ApplyGate();

    private void ApplyGate()
    {
        bool ok = RiskCheck.IsChecked == true;
        ExportRangeButton.IsEnabled = ok && !_isExporting;
        ExportWholeButton.IsEnabled = ok && !_isExporting && CanExportWhole;
    }

    private void UpdateRangeText()
    {
        try
        {
            ulong start = ParseUlong(StartSectorBox.Text, UiLanguage.T("起始扇区", "Start sector"));
            ulong count = ParseUlong(SectorCountBox.Text, UiLanguage.T("扇区数量", "Sector count"));
            if (start >= _info.SectorCount || count == 0)
            {
                RangeSizeText.Text = UiLanguage.T("范围无效", "Invalid range");
                return;
            }
            RangeSizeText.Text = UiLanguage.T(
                $"约 {FormatSectorBytes(count)} · 结束扇区 {start + count - 1:N0}",
                $"About {FormatSectorBytes(count)} · end sector {start + count - 1:N0}");
        }
        catch
        {
            RangeSizeText.Text = UiLanguage.T("范围无效", "Invalid range");
        }
    }

    private static ulong ParseUlong(string text, string label)
    {
        string normalized = text.Replace(",", "").Trim();
        if (!ulong.TryParse(normalized, out ulong value))
            throw new FormatException(
                label + UiLanguage.T("必须是十进制整数。", " must be a decimal integer."));
        return value;
    }

    private string FormatSectorBytes(ulong sectors)
    {
        ulong bytes = sectors * (ulong)_info.SectorSize;
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.##} {units[unit]}";
    }

    private byte[] ReadDek()
    {
        byte[] dek = EsoXtsFormatDetector.ParseDek(DekBox.Text);
        try
        {
            EsoXtsFormatDetector.ValidateKey(_info, dek);
            return dek;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(dek);
            throw;
        }
    }

    private async void OnExportRange(object sender, RoutedEventArgs e)
    {
        try
        {
            ulong start = ParseUlong(StartSectorBox.Text, UiLanguage.T("起始扇区", "Start sector"));
            ulong count = ParseUlong(SectorCountBox.Text, UiLanguage.T("扇区数量", "Sector count"));
            if (count == 0)
                throw new ArgumentException(UiLanguage.T("扇区数量必须大于 0。", "Sector count must be greater than zero."));
            if (start >= _info.SectorCount || count > _info.SectorCount - start)
                throw new ArgumentException(UiLanguage.T(
                    "导出范围超出磁盘逻辑扇区数。", "The export range exceeds the disk's logical sector count."));
            var dialog = new SaveFileDialog
            {
                Title = UiLanguage.T("导出明文扇区范围", "Export plaintext sector range"),
                FileName = Path.GetFileNameWithoutExtension(_containerPath) + $"-s{start}-{count}.bin",
                Filter = UiLanguage.T(
                    "明文二进制 (*.bin)|*.bin|所有文件 (*.*)|*.*",
                    "Plain binary (*.bin)|*.bin|All files (*.*)|*.*"),
            };
            if (dialog.ShowDialog(this) != true) return;
            await ExportAsync(start, count, dialog.FileName, UiLanguage.T("扇区范围", "Sector range"));
        }
        catch (Exception ex)
        {
            StatusText.Text = UiLanguage.T("导出失败：", "Export failed: ") + ex.Message;
        }
    }

    private async void OnExportWhole(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!CanExportWhole)
                throw new NotSupportedException(WholeExportUnsupportedMessage());

            string defaultExt = CanExportVhd ? ".vhd" : CanExportVhdx ? ".vhdx" : ".img";
            var dialog = new SaveFileDialog
            {
                Title = UiLanguage.T(
                    "导出整卷镜像（VHD/VHDX/IMG/QCOW2）",
                    "Export whole-disk image (VHD/VHDX/IMG/QCOW2)"),
                FileName = Path.GetFileNameWithoutExtension(_containerPath) + "-plain" + defaultExt,
                Filter = BuildWholeExportFilter(),
                DefaultExt = defaultExt,
                AddExtension = true,
            };
            if (dialog.ShowDialog(this) != true) return;
            if (string.Equals(
                    Path.GetFullPath(dialog.FileName),
                    Path.GetFullPath(_containerPath),
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(UiLanguage.T(
                    "输出路径不能是容器自身，请另选目标文件。",
                    "The output path cannot be the container itself. Choose another target file."));
            }

            string extension = Path.GetExtension(dialog.FileName);
            if (extension.Equals(".vhd", StringComparison.OrdinalIgnoreCase))
            {
                if (!CanExportVhd)
                    throw new NotSupportedException(UiLanguage.T(
                        "VHD 仅支持 ESO2 的 512 字节逻辑扇区且容量在 64 MiB–2,048,000 MiB 之间；" +
                        "4096 扇区请改选 VHDX，其他扇区请改选 IMG/QCOW2。",
                        "VHD supports only ESO2 containers with 512-byte logical sectors and 64 MiB-2,048,000 MiB capacity; " +
                        "choose VHDX for 4096-byte sectors, or IMG/QCOW2 for other sector sizes."));
                await ExportWholeVhdAsync(dialog.FileName);
            }
            else if (extension.Equals(".vhdx", StringComparison.OrdinalIgnoreCase))
            {
                if (!CanExportVhdx)
                    throw new NotSupportedException(VhdxUnsupportedMessage());
                await ExportWholeVhdxAsync(dialog.FileName);
            }
            else if (extension.Equals(".img", StringComparison.OrdinalIgnoreCase))
            {
                await ExportWholeImgAsync(dialog.FileName);
            }
            else if (extension.Equals(".qcow2", StringComparison.OrdinalIgnoreCase))
            {
                await ExportWholeQcow2Async(dialog.FileName);
            }
            else
            {
                throw new InvalidOperationException(UiLanguage.T(
                    "请选择 .vhd、.vhdx、.img 或 .qcow2 输出文件。",
                    "Choose a .vhd, .vhdx, .img, or .qcow2 output file."));
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = UiLanguage.T("导出失败：", "Export failed: ") + ex.Message;
        }
    }

    private string BuildWholeExportFilter()
    {
        var parts = new List<string>();
        if (CanExportVhd)
            parts.Add(UiLanguage.T("动态 VHD (*.vhd)|*.vhd", "Dynamic VHD (*.vhd)|*.vhd"));
        if (CanExportVhdx)
            parts.Add(UiLanguage.T("动态 VHDX (*.vhdx)|*.vhdx", "Dynamic VHDX (*.vhdx)|*.vhdx"));
        parts.Add(UiLanguage.T("稀疏 RAW (*.img)|*.img", "Sparse RAW (*.img)|*.img"));
        parts.Add("QCOW2 (*.qcow2)|*.qcow2");
        parts.Add(UiLanguage.T("所有文件 (*.*)|*.*", "All files (*.*)|*.*"));
        return string.Join("|", parts);
    }

    private async Task ExportWholeVhdAsync(string outputPath)
    {
        byte[] dek = ReadDek();
        BeginExport();
        IDisposable? device = null;
        bool success = false;
        VhdxExportResult? result = null;
        try
        {
            SetBusy(true);
            StatusText.Text = UiLanguage.T(
                "正在扫描容器 BAT，估算 VHD 物理占用…",
                "Scanning container BAT to estimate VHD physical size...");
            device = OpenDevice(dek);
            CryptographicOperations.ZeroMemory(dek);
            dek = [];
            CancellationToken token = _exportCts!.Token;

            VhdExportPlan plan = await Task.Run(
                () => VhdPlaintextExporter.CreatePlan(device!, _info, outputPath, token), token);
            token.ThrowIfCancellationRequested();
            CheckOutputDrive(outputPath, plan.EstimatedPhysicalBytes,
                UiLanguage.T("整卷 VHD 导出", "Whole VHD export"));

            string sectorWarning = _info.SectorSize == 512
                ? string.Empty
                : UiLanguage.T(
                    $"\n\n注意：VHD 固定使用 512 字节逻辑扇区，而该容器记录为 {_info.SectorSize} 字节扇区。" +
                    "若卷内是 4Kn 文件系统，Windows 可能只把该 VHD 识别为 RAW；需要保留 4K 逻辑语义时请改选 VHDX。",
                    $"\n\nNote: VHD always uses 512-byte logical sectors, while this container reports {_info.SectorSize}-byte sectors. " +
                    "If the volume uses a 4Kn file system, Windows may see the VHD as RAW. Choose VHDX to preserve 4K logical semantics.");
            string confirmText = UiLanguage.T(
                $"将把整卷 {FormatBytes(plan.VirtualSize)} 导出为动态 VHD。\n\n" +
                $"VHD 逻辑容量保持 {FormatBytes(plan.VirtualSize)}，物理文件预计最多 " +
                $"{FormatBytes(plan.EstimatedPhysicalBytes)}。\n" +
                $"已分配块 {plan.AllocatedContainerBlocks:N0}；未分配块和全零块不会写入文件。" +
                sectorWarning + "\n\n" +
                "导出后该 VHD 不再受 ESO 容器保护，确定继续吗？",
                $"Export the entire {FormatBytes(plan.VirtualSize)} volume as a dynamic VHD.\n\n" +
                $"The VHD virtual size stays {FormatBytes(plan.VirtualSize)}; the physical file is estimated at up to " +
                $"{FormatBytes(plan.EstimatedPhysicalBytes)}.\n" +
                $"Allocated blocks: {plan.AllocatedContainerBlocks:N0}; unallocated and all-zero blocks are not written." +
                sectorWarning + "\n\n" +
                "The VHD will no longer be protected by the ESO container. Continue?");
            if (UiMessageBox.Show(this, confirmText,
                    UiLanguage.T("导出整卷动态 VHD", "Export whole dynamic VHD"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            StatusText.Text = UiLanguage.T("正在解密并写入动态 VHD…", "Decrypting and writing dynamic VHD...");
            Progress.Visibility = Visibility.Visible;
            Progress.Value = 0;
            var progress = new Progress<VhdxExportProgress>(p =>
            {
                Progress.Value = Math.Clamp(p.Percent, 0, 100);
                StatusText.Text = UiLanguage.T(
                    $"已处理 {p.ProcessedBlocks:N0} / {p.TotalBlocks:N0} 个输出块（{p.Percent:0.0}%）\n" +
                    $"已写入 {p.WrittenBlocks:N0} 个非零输出块，跳过未分配 {p.SkippedContainerBlocks:N0} 个容器块、" +
                    $"全零 {p.SkippedZeroOutputBlocks:N0} 个输出块；当前物理大小 {FormatBytes(p.PhysicalBytes)}",
                    $"Processed {p.ProcessedBlocks:N0} / {p.TotalBlocks:N0} output blocks ({p.Percent:0.0}%)\n" +
                    $"Wrote {p.WrittenBlocks:N0} non-zero output blocks; skipped {p.SkippedContainerBlocks:N0} unallocated container blocks " +
                    $"and {p.SkippedZeroOutputBlocks:N0} all-zero output blocks; current physical size {FormatBytes(p.PhysicalBytes)}");
            });

            result = await Task.Run(() => VhdPlaintextExporter.Export(
                device!, _info, plan, outputPath, progress, token), token);
            success = true;
            Progress.Value = 100;
            StatusText.Text = UiLanguage.T(
                $"导出完成：{outputPath}\n" +
                $"VHD 逻辑容量 {FormatBytes(plan.VirtualSize)}，物理大小 {FormatBytes(result.PhysicalBytes)}；" +
                $"写入 {result.WrittenBlocks:N0} 个输出块，跳过未分配 {result.SkippedContainerBlocks:N0} 个容器块、" +
                $"全零 {result.SkippedZeroOutputBlocks:N0} 个输出块；耗时 {FormatDuration(result.Elapsed)}。\n" +
                "明文 VHD 已不受 ESO 容器保护，请自行加密、转移或删除。",
                $"Export complete: {outputPath}\n" +
                $"VHD virtual size {FormatBytes(plan.VirtualSize)}, physical size {FormatBytes(result.PhysicalBytes)}; " +
                $"wrote {result.WrittenBlocks:N0} output blocks; skipped {result.SkippedContainerBlocks:N0} unallocated container blocks " +
                $"and {result.SkippedZeroOutputBlocks:N0} all-zero output blocks; elapsed {FormatDuration(result.Elapsed)}.\n" +
                "The plaintext VHD is no longer protected by the ESO container. Encrypt, move, or delete it yourself.");
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = UiLanguage.T(
                "已取消整卷 VHD 导出，临时文件已清理。",
                "Whole VHD export cancelled; temporary files cleaned up.");
        }
        catch (Exception ex)
        {
            StatusText.Text = UiLanguage.T("导出失败：", "Export failed: ") + ex.Message;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
            device?.Dispose();
            Progress.Visibility = Visibility.Collapsed;
            SetBusy(false);
            WriteAudit(
                "整卷 VHD", 0, _info.SectorCount, outputPath, success, sha256: null,
                note: result is null
                    ? "dynamic-vhd"
                    : $"dynamic-vhd physical={result.PhysicalBytes} written={result.WrittenBlocks} " +
                      $"skip-container-blocks={result.SkippedContainerBlocks} skip-zero-output-blocks={result.SkippedZeroOutputBlocks}");
            EndExport();
        }
    }

    private async Task ExportWholeVhdxAsync(string outputPath)
    {
        byte[] dek = ReadDek();
        BeginExport();
        IDisposable? device = null;
        bool success = false;
        VhdxExportResult? result = null;
        try
        {
            SetBusy(true);
            StatusText.Text = UiLanguage.T(
                "正在扫描容器 BAT，估算 VHDX 物理占用…",
                "Scanning container BAT to estimate VHDX physical size...");
            device = OpenDevice(dek);
            CryptographicOperations.ZeroMemory(dek);
            dek = [];
            CancellationToken token = _exportCts!.Token;

            VhdxExportPlan plan = await Task.Run(
                () => VhdxPlaintextExporter.CreatePlan(device!, _info, outputPath, token), token);
            token.ThrowIfCancellationRequested();
            CheckOutputDrive(outputPath, plan.EstimatedPhysicalBytes,
                UiLanguage.T("整卷 VHDX 导出", "Whole VHDX export"));

            string confirmText = UiLanguage.T(
                $"将把整卷 {FormatBytes(plan.VirtualSize)} 导出为动态 VHDX。\n\n" +
                $"VHDX 逻辑容量保持 {FormatBytes(plan.VirtualSize)}，物理文件预计最多 " +
                $"{FormatBytes(plan.EstimatedPhysicalBytes)}。\n" +
                $"已分配块 {plan.AllocatedContainerBlocks:N0}；未分配块和全零块不会写入文件。\n\n" +
                "导出后该 VHDX 不再受 ESO 容器保护，确定继续吗？",
                $"Export the entire {FormatBytes(plan.VirtualSize)} volume as a dynamic VHDX.\n\n" +
                $"The VHDX virtual size stays {FormatBytes(plan.VirtualSize)}; the physical file is estimated at up to " +
                $"{FormatBytes(plan.EstimatedPhysicalBytes)}.\n" +
                $"Allocated blocks: {plan.AllocatedContainerBlocks:N0}; unallocated and all-zero blocks are not written.\n\n" +
                "The VHDX will no longer be protected by the ESO container. Continue?");
            if (UiMessageBox.Show(this, confirmText,
                    UiLanguage.T("导出整卷动态 VHDX", "Export whole dynamic VHDX"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            StatusText.Text = UiLanguage.T("正在解密并写入动态 VHDX…", "Decrypting and writing dynamic VHDX...");
            Progress.Visibility = Visibility.Visible;
            Progress.Value = 0;
            var progress = new Progress<VhdxExportProgress>(p =>
            {
                Progress.Value = Math.Clamp(p.Percent, 0, 100);
                StatusText.Text = UiLanguage.T(
                    $"已处理 {p.ProcessedBlocks:N0} / {p.TotalBlocks:N0} 个输出块（{p.Percent:0.0}%）\n" +
                    $"已写入 {p.WrittenBlocks:N0} 个非零输出块，跳过未分配 {p.SkippedContainerBlocks:N0} 个容器块、" +
                    $"全零 {p.SkippedZeroOutputBlocks:N0} 个输出块；当前物理大小 {FormatBytes(p.PhysicalBytes)}",
                    $"Processed {p.ProcessedBlocks:N0} / {p.TotalBlocks:N0} output blocks ({p.Percent:0.0}%)\n" +
                    $"Wrote {p.WrittenBlocks:N0} non-zero output blocks; skipped {p.SkippedContainerBlocks:N0} unallocated container blocks " +
                    $"and {p.SkippedZeroOutputBlocks:N0} all-zero output blocks; current physical size {FormatBytes(p.PhysicalBytes)}");
            });

            result = await Task.Run(() => VhdxPlaintextExporter.Export(
                device!, _info, plan, outputPath, progress, token), token);
            success = true;
            Progress.Value = 100;
            StatusText.Text = UiLanguage.T(
                $"导出完成：{outputPath}\n" +
                $"VHDX 逻辑容量 {FormatBytes(plan.VirtualSize)}，物理大小 {FormatBytes(result.PhysicalBytes)}；" +
                $"写入 {result.WrittenBlocks:N0} 个输出块，跳过未分配 {result.SkippedContainerBlocks:N0} 个容器块、" +
                $"全零 {result.SkippedZeroOutputBlocks:N0} 个输出块；耗时 {FormatDuration(result.Elapsed)}。\n" +
                "明文 VHDX 已不受 ESO 容器保护，请自行加密、转移或删除。",
                $"Export complete: {outputPath}\n" +
                $"VHDX virtual size {FormatBytes(plan.VirtualSize)}, physical size {FormatBytes(result.PhysicalBytes)}; " +
                $"wrote {result.WrittenBlocks:N0} output blocks; skipped {result.SkippedContainerBlocks:N0} unallocated container blocks " +
                $"and {result.SkippedZeroOutputBlocks:N0} all-zero output blocks; elapsed {FormatDuration(result.Elapsed)}.\n" +
                "The plaintext VHDX is no longer protected by the ESO container. Encrypt, move, or delete it yourself.");
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = UiLanguage.T(
                "已取消整卷 VHDX 导出，临时文件已清理。",
                "Whole VHDX export cancelled; temporary files cleaned up.");
        }
        catch (Exception ex)
        {
            StatusText.Text = UiLanguage.T("导出失败：", "Export failed: ") + ex.Message;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
            device?.Dispose();
            Progress.Visibility = Visibility.Collapsed;
            SetBusy(false);
            WriteAudit(
                "整卷 VHDX", 0, _info.SectorCount, outputPath, success, sha256: null,
                note: result is null
                    ? "dynamic-vhdx"
                    : $"dynamic-vhdx physical={result.PhysicalBytes} written={result.WrittenBlocks} " +
                      $"skip-container-blocks={result.SkippedContainerBlocks} skip-zero-output-blocks={result.SkippedZeroOutputBlocks}");
            EndExport();
        }
    }

    private async Task ExportWholeImgAsync(string outputPath)
    {
        byte[] dek = ReadDek();
        BeginExport();
        IDisposable? device = null;
        bool success = false;
        RawExportResult? result = null;
        string? sidecarWarning = null;
        string? failureReason = null;
        try
        {
            SetBusy(true);
            StatusText.Text = UiLanguage.T(
                "正在扫描容器 BAT，估算稀疏 IMG 物理占用…",
                "Scanning container BAT to estimate sparse IMG physical size...");
            device = OpenDevice(dek);
            CryptographicOperations.ZeroMemory(dek);
            dek = [];
            CancellationToken token = _exportCts!.Token;

            RawExportPlan plan = await Task.Run(
                () => RawPlaintextExporter.CreatePlan(device!, _info, outputPath, token), token);
            token.ThrowIfCancellationRequested();
            CheckOutputDrive(outputPath, plan.EstimatedPhysicalBytes,
                UiLanguage.T("整卷 IMG 导出", "Whole IMG export"),
                requireSparseFilesystem: true);

            string confirmText = UiLanguage.T(
                $"将把整卷 {FormatBytes(plan.VirtualSize)} 导出为稀疏 RAW IMG。\n\n" +
                $"IMG 逻辑容量保持 {FormatBytes(plan.VirtualSize)}，物理文件预计最多 " +
                $"{FormatBytes(plan.EstimatedPhysicalBytes)}。\n" +
                $"已分配块 {plan.AllocatedContainerBlocks:N0}；未分配块和全零块保持为稀疏零。" +
                "\n\nIMG 不记录逻辑扇区大小，导出成功后会生成同名 .meta.json sidecar" +
                $"（记录 {_info.SectorSize} 字节扇区）。目标卷必须是 NTFS 或 ReFS；" +
                "Windows 不能原生挂载 IMG，需要 QEMU/第三方工具或自定义读取器。\n\n" +
                "导出后该明文镜像不再受 ESO 容器保护，确定继续吗？",
                $"Export the entire {FormatBytes(plan.VirtualSize)} volume as a sparse RAW IMG.\n\n" +
                $"The IMG virtual size stays {FormatBytes(plan.VirtualSize)}; the physical file is estimated at up to " +
                $"{FormatBytes(plan.EstimatedPhysicalBytes)}.\n" +
                $"Allocated blocks: {plan.AllocatedContainerBlocks:N0}; unallocated and all-zero blocks remain sparse zeros." +
                "\n\nThe IMG format does not record logical sector size, so a .meta.json sidecar is created after export " +
                $"(recording {_info.SectorSize}-byte sectors). The target volume must be NTFS or ReFS. " +
                "Windows cannot mount IMG natively; use QEMU, a third-party tool, or a custom reader.\n\n" +
                "The plaintext image will no longer be protected by the ESO container. Continue?");
            if (UiMessageBox.Show(this, confirmText,
                    UiLanguage.T("导出整卷稀疏 IMG", "Export whole sparse IMG"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            StatusText.Text = UiLanguage.T("正在解密并写入稀疏 IMG…", "Decrypting and writing sparse IMG...");
            Progress.Visibility = Visibility.Visible;
            Progress.IsIndeterminate = false;
            Progress.Value = 0;
            var progress = new Progress<RawExportProgress>(p =>
            {
                Progress.Value = Math.Clamp(p.Percent, 0, 100);
                StatusText.Text = UiLanguage.T(
                    $"已处理 {p.ProcessedBlocks:N0} / {p.TotalBlocks:N0} 个容器块（{p.Percent:0.0}%）\n" +
                    $"已写入 {p.WrittenBlocks:N0} 个非零块，跳过未分配 {p.SkippedContainerBlocks:N0} 个、" +
                    $"全零 {p.SkippedZeroBlocks:N0} 个；当前物理大小 {FormatBytes(p.PhysicalBytes)}",
                    $"Processed {p.ProcessedBlocks:N0} / {p.TotalBlocks:N0} container blocks ({p.Percent:0.0}%)\n" +
                    $"Wrote {p.WrittenBlocks:N0} non-zero blocks; skipped {p.SkippedContainerBlocks:N0} unallocated " +
                    $"and {p.SkippedZeroBlocks:N0} all-zero blocks; current physical size {FormatBytes(p.PhysicalBytes)}");
            });

            result = await Task.Run(() => RawPlaintextExporter.Export(
                device!, _info, plan, outputPath, progress, atomicCommit: true, token), token);
            success = true;
            Progress.Value = 100;
            try
            {
                ExportSidecar.Write(outputPath, "img", _info, _containerPath);
            }
            catch (Exception ex)
            {
                sidecarWarning = ex.Message;
            }
            StatusText.Text = UiLanguage.T(
                $"导出完成：{outputPath}\n" +
                $"IMG 逻辑容量 {FormatBytes(result.VirtualSize)}，物理大小 {FormatBytes(result.PhysicalBytes)}；" +
                $"写入 {result.WrittenBlocks:N0} 个容器块，跳过未分配 {result.SkippedContainerBlocks:N0} 个、" +
                $"全零 {result.SkippedZeroBlocks:N0} 个；耗时 {FormatDuration(result.Elapsed)}。\n" +
                "已生成 .meta.json sidecar；明文 IMG 不受 ESO 容器保护，请自行加密、转移或删除。" +
                (sidecarWarning is null ? string.Empty : $"\n警告：sidecar 写入失败：{sidecarWarning}"),
                $"Export complete: {outputPath}\n" +
                $"IMG virtual size {FormatBytes(result.VirtualSize)}, physical size {FormatBytes(result.PhysicalBytes)}; " +
                $"wrote {result.WrittenBlocks:N0} container blocks; skipped {result.SkippedContainerBlocks:N0} unallocated " +
                $"and {result.SkippedZeroBlocks:N0} all-zero blocks; elapsed {FormatDuration(result.Elapsed)}.\n" +
                "A .meta.json sidecar was written. The plaintext IMG is no longer protected by the ESO container; " +
                "encrypt, move, or delete it yourself." +
                (sidecarWarning is null ? string.Empty : $"\nWarning: sidecar write failed: {sidecarWarning}"));
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = UiLanguage.T(
                "已取消整卷 IMG 导出，临时文件已清理。",
                "Whole IMG export cancelled; temporary files cleaned up.");
        }
        catch (Exception ex)
        {
            failureReason = ex.Message;
            StatusText.Text = UiLanguage.T("导出失败：", "Export failed: ") + ex.Message;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
            device?.Dispose();
            Progress.IsIndeterminate = false;
            Progress.Visibility = Visibility.Collapsed;
            SetBusy(false);
            WriteAudit(
                "整卷 IMG", 0, _info.SectorCount, outputPath, success, sha256: null,
                note: result is null
                    ? (failureReason is null
                        ? "raw-img cancelled"
                        : "raw-img failed=" + AuditDetail(failureReason))
                    : $"raw-img physical={result.PhysicalBytes} written={result.WrittenBlocks} " +
                      $"skip-container-blocks={result.SkippedContainerBlocks} skip-zero-blocks={result.SkippedZeroBlocks} " +
                      (sidecarWarning is null
                          ? "sidecar=ok"
                          : "sidecar=failed:" + AuditDetail(sidecarWarning)));
            EndExport();
        }
    }

    private async Task ExportWholeQcow2Async(string outputPath)
    {
        byte[] dek = ReadDek();
        BeginExport();
        IDisposable? device = null;
        bool success = false;
        Qcow2ExportResult? result = null;
        string? sidecarWarning = null;
        string? failureReason = null;
        try
        {
            string? qemu = QemuImgLocator.Resolve();
            if (qemu is null)
                throw new InvalidOperationException(UiLanguage.T(
                    "找不到 qemu-img.exe。请确认安装目录 redist\\qemu-img.exe 存在，或设置 ESO_QEMU_IMG 环境变量。",
                    "qemu-img.exe was not found. Check that redist\\qemu-img.exe exists in the install directory, " +
                    "or set the ESO_QEMU_IMG environment variable."));

            SetBusy(true);
            StatusText.Text = UiLanguage.T(
                "正在扫描容器 BAT，估算 QCOW2 两阶段占用…",
                "Scanning container BAT to estimate two-stage QCOW2 size...");
            device = OpenDevice(dek);
            CryptographicOperations.ZeroMemory(dek);
            dek = [];
            CancellationToken token = _exportCts!.Token;

            RawExportPlan plan = await Task.Run(
                () => RawPlaintextExporter.CreatePlan(device!, _info, outputPath, token), token);
            token.ThrowIfCancellationRequested();
            ulong twoStageEstimate = plan.EstimatedPhysicalBytes > (ulong.MaxValue - 64UL * 1024 * 1024) / 2
                ? ulong.MaxValue
                : plan.EstimatedPhysicalBytes * 2 + 64UL * 1024 * 1024;
            CheckOutputDrive(outputPath, twoStageEstimate,
                UiLanguage.T("整卷 QCOW2 导出", "Whole QCOW2 export"),
                requireSparseFilesystem: true);

            string confirmText = UiLanguage.T(
                $"将把整卷 {FormatBytes(plan.VirtualSize)} 导出为 QCOW2。\n\n" +
                $"QCOW2 逻辑容量保持 {FormatBytes(plan.VirtualSize)}。转换分两阶段：" +
                "先生成稀疏 RAW 临时文件，再用内置 qemu-img 转换为 QCOW2；" +
                "临时 RAW 在成功后删除，转换期间目标卷需同时容纳两者。\n" +
                $"已分配块 {plan.AllocatedContainerBlocks:N0}；未分配块和全零块不会写入。\n" +
                "QCOW2 不记录逻辑扇区大小，导出成功后会生成同名 .meta.json sidecar" +
                $"（记录 {_info.SectorSize} 字节扇区）。Windows 需 QEMU/Arsenal Image Mounter 等工具，" +
                "8K 等非标准扇区语义需用该 sidecar 恢复。\n\n" +
                "导出后该明文镜像不再受 ESO 容器保护，确定继续吗？",
                $"Export the entire {FormatBytes(plan.VirtualSize)} volume as QCOW2.\n\n" +
                $"The QCOW2 virtual size stays {FormatBytes(plan.VirtualSize)}. Conversion has two stages: " +
                "a sparse RAW temporary file is created first, then converted to QCOW2 with bundled qemu-img; " +
                "the temporary RAW is deleted on success, and the target volume must hold both during conversion.\n" +
                $"Allocated blocks: {plan.AllocatedContainerBlocks:N0}; unallocated and all-zero blocks are not written.\n" +
                "QCOW2 does not record logical sector size, so a .meta.json sidecar is created after export " +
                $"(recording {_info.SectorSize}-byte sectors). Windows requires QEMU, Arsenal Image Mounter, or similar; " +
                "non-standard sector semantics such as 8K must be restored from that sidecar.\n\n" +
                "The plaintext image will no longer be protected by the ESO container. Continue?");
            if (UiMessageBox.Show(this, confirmText,
                    UiLanguage.T("导出整卷 QCOW2", "Export whole QCOW2"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            StatusText.Text = UiLanguage.T(
                "阶段 1/2：正在导出稀疏 RAW 临时文件…",
                "Stage 1/2: exporting sparse RAW temporary file...");
            Progress.Visibility = Visibility.Visible;
            Progress.IsIndeterminate = false;
            Progress.Value = 0;
            var rawProgress = new Progress<RawExportProgress>(p =>
            {
                Progress.Value = Math.Clamp(p.Percent, 0, 100);
                StatusText.Text = UiLanguage.T(
                    $"阶段 1/2：RAW {p.Percent:0.0}%（{p.ProcessedBlocks:N0} / {p.TotalBlocks:N0} 个容器块）\n" +
                    $"已写入 {p.WrittenBlocks:N0} 个非零块，跳过未分配 {p.SkippedContainerBlocks:N0} 个、" +
                    $"全零 {p.SkippedZeroBlocks:N0} 个；当前 RAW 物理大小 {FormatBytes(p.PhysicalBytes)}",
                    $"Stage 1/2: RAW {p.Percent:0.0}% ({p.ProcessedBlocks:N0} / {p.TotalBlocks:N0} container blocks)\n" +
                    $"Wrote {p.WrittenBlocks:N0} non-zero blocks; skipped {p.SkippedContainerBlocks:N0} unallocated " +
                    $"and {p.SkippedZeroBlocks:N0} all-zero blocks; current RAW physical size {FormatBytes(p.PhysicalBytes)}");
            });
            var stageProgress = new Progress<string>(text =>
            {
                StatusText.Text = text;
                if (text.StartsWith("阶段 2/2", StringComparison.Ordinal) ||
                    text.StartsWith("Stage 2/2", StringComparison.Ordinal))
                    Progress.IsIndeterminate = true;
            });

            result = await Qcow2PlaintextExporter.ExportAsync(
                device!, _info, plan, outputPath,
                rawProgress, stageProgress,
                qemuImgPath: qemu,
                qemuLog: AppendQemuLog,
                cancellationToken: token);
            success = true;
            Progress.IsIndeterminate = false;
            Progress.Value = 100;
            try
            {
                ExportSidecar.Write(outputPath, "qcow2", _info, _containerPath, 64UL * 1024);
            }
            catch (Exception ex)
            {
                sidecarWarning = ex.Message;
            }
            StatusText.Text = UiLanguage.T(
                $"导出完成：{outputPath}\n" +
                $"QCOW2 逻辑容量 {FormatBytes(result.VirtualSize)}，文件物理大小 {FormatBytes(result.Qcow2PhysicalBytes)}；" +
                $"RAW 阶段写入 {result.WrittenBlocks:N0} 个容器块，跳过未分配 {result.SkippedContainerBlocks:N0} 个、" +
                $"全零 {result.SkippedZeroBlocks:N0} 个；总耗时 {FormatDuration(result.Elapsed)}。\n" +
                "已生成 .meta.json sidecar；明文 QCOW2 不受 ESO 容器保护，请自行加密、转移或删除。" +
                (sidecarWarning is null ? string.Empty : $"\n警告：sidecar 写入失败：{sidecarWarning}"),
                $"Export complete: {outputPath}\n" +
                $"QCOW2 virtual size {FormatBytes(result.VirtualSize)}, file physical size {FormatBytes(result.Qcow2PhysicalBytes)}; " +
                $"RAW stage wrote {result.WrittenBlocks:N0} container blocks; skipped {result.SkippedContainerBlocks:N0} unallocated " +
                $"and {result.SkippedZeroBlocks:N0} all-zero blocks; total elapsed {FormatDuration(result.Elapsed)}.\n" +
                "A .meta.json sidecar was written. The plaintext QCOW2 is no longer protected by the ESO container; " +
                "encrypt, move, or delete it yourself." +
                (sidecarWarning is null ? string.Empty : $"\nWarning: sidecar write failed: {sidecarWarning}"));
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = UiLanguage.T(
                "已取消整卷 QCOW2 导出，临时 RAW/QCOW2 文件已清理。",
                "Whole QCOW2 export cancelled; temporary RAW/QCOW2 files cleaned up.");
        }
        catch (Exception ex)
        {
            failureReason = ex.Message;
            StatusText.Text = UiLanguage.T("导出失败：", "Export failed: ") + ex.Message;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
            device?.Dispose();
            Progress.IsIndeterminate = false;
            Progress.Visibility = Visibility.Collapsed;
            SetBusy(false);
            WriteAudit(
                "整卷 QCOW2", 0, _info.SectorCount, outputPath, success, sha256: null,
                note: result is null
                    ? (failureReason is null
                        ? "qcow2 cancelled"
                        : "qcow2 failed=" + AuditDetail(failureReason))
                    : $"qcow2 virtual={result.VirtualSize} raw-physical={result.RawPhysicalBytes} " +
                      $"qcow2-physical={result.Qcow2PhysicalBytes} written={result.WrittenBlocks} " +
                      $"skip-container-blocks={result.SkippedContainerBlocks} skip-zero-blocks={result.SkippedZeroBlocks} " +
                      (sidecarWarning is null
                          ? "sidecar=ok"
                          : "sidecar=failed:" + AuditDetail(sidecarWarning)));
            EndExport();
        }
    }

    private static void AppendQemuLog(string line)
    {
        try
        {
            Directory.CreateDirectory(EsoStudioPaths.LogDirectory);
            File.AppendAllText(
                EsoStudioPaths.QemuImgLogFile,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{line}\n",
                Encoding.UTF8);
        }
        catch
        {
            // qemu 日志失败不影响转换结果。
        }
    }


    private IDisposable OpenDevice(byte[] dek)
    {
        if (_info.Format == EsoXtsFormat.Eso2)
            return XtsBlockDevice.OpenReadOnly(_containerPath, dek);
        return Eso3BlockDevice.OpenReadOnly(_containerPath, dek);
    }

    private void SetBusy(bool busy)
    {
        if (busy)
        {
            ExportRangeButton.IsEnabled = false;
            ExportWholeButton.IsEnabled = false;
            CancelButton.Visibility = Visibility.Visible;
            CancelButton.IsEnabled = true;
            Progress.Visibility = Visibility.Visible;
        }
        else
        {
            CancelButton.Visibility = Visibility.Collapsed;
            Progress.Visibility = Visibility.Collapsed;
            ApplyGate();
        }
    }

    private void BeginExport()
    {
        _exportCts?.Dispose();
        _exportCts = new CancellationTokenSource();
        _isExporting = true;
        _closeAfterExport = false;
    }

    private void EndExport()
    {
        _isExporting = false;
        _exportCts?.Dispose();
        _exportCts = null;
        CancelButton.Visibility = Visibility.Collapsed;
        ApplyGate();
        if (_closeAfterExport)
        {
            _closeAfterExport = false;
            Close();
        }
    }

    private void OnCancelExport(object sender, RoutedEventArgs e)
    {
        if (!_isExporting) return;
        CancelButton.IsEnabled = false;
        StatusText.Text = UiLanguage.T("正在取消导出…", "Cancelling export...");
        _exportCts?.Cancel();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isExporting)
        {
            e.Cancel = true;
            if (_closeAfterExport) return;

            var result = UiMessageBox.Show(
                this,
                UiLanguage.T(
                    "导出正在进行。是否取消导出并关闭窗口？\n" +
                    "取消后临时文件会被删除；已导出的公开内容不受影响。",
                    "An export is in progress. Cancel it and close the window?\n" +
                    "Temporary files will be deleted; already exported public content is unaffected."),
                UiLanguage.T("导出进行中", "Export in progress"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;

            _closeAfterExport = true;
            CancelButton.IsEnabled = false;
            StatusText.Text = UiLanguage.T(
                "正在取消导出，完成后关闭窗口…",
                "Cancelling export; the window will close when done...");
            _exportCts?.Cancel();
            return;
        }

        base.OnClosing(e);
    }

    private static void CheckOutputDrive(
        string outputPath,
        ulong estimatedPhysicalBytes,
        string kind,
        bool rejectFat32 = true,
        bool requireSparseFilesystem = false)
    {
        string? root = Path.GetPathRoot(Path.GetFullPath(outputPath));
        if (string.IsNullOrWhiteSpace(root)) return;

        DriveInfo drive;
        try
        {
            drive = new DriveInfo(root);
        }
        catch (ArgumentException)
        {
            return; // UNC 路径等不是本地盘符，跳过预检。
        }
        if (!drive.IsReady) return;

        ExportTargetPolicy.ValidateFormat(
            drive.DriveFormat, kind, rejectFat32, requireSparseFilesystem);

        long required = checked((long)Math.Min(
            estimatedPhysicalBytes > ulong.MaxValue - 64UL * 1024 * 1024
                ? ulong.MaxValue
                : estimatedPhysicalBytes + 64UL * 1024 * 1024,
            (ulong)long.MaxValue));
        if (drive.AvailableFreeSpace < required)
        {
            throw new IOException(UiLanguage.T(
                $"目标卷可用空间 {FormatBytes((ulong)drive.AvailableFreeSpace)}，" +
                $"{kind}预计至少需要 {FormatBytes((ulong)required)}（含 64 MiB 余量）。",
                $"The target volume has {FormatBytes((ulong)drive.AvailableFreeSpace)} free; " +
                $"{kind} needs at least {FormatBytes((ulong)required)} including a 64 MiB margin."));
        }
    }

    private static string FormatBytes(ulong bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0
            ? $"{value:0} {units[unit]}"
            : $"{value:0.##} {units[unit]}";
    }

    private static string FormatDuration(TimeSpan elapsed)
    {
        if (elapsed.TotalHours >= 1)
        {
            return UiLanguage.T(
                $"{(int)elapsed.TotalHours} 小时 {elapsed.Minutes} 分 {elapsed.Seconds} 秒",
                $"{(int)elapsed.TotalHours} h {elapsed.Minutes} min {elapsed.Seconds} s");
        }
        if (elapsed.TotalMinutes >= 1)
        {
            return UiLanguage.T(
                $"{elapsed.Minutes} 分 {elapsed.Seconds} 秒",
                $"{elapsed.Minutes} min {elapsed.Seconds} s");
        }
        return UiLanguage.T(
            $"{elapsed.TotalSeconds:0.0} 秒",
            $"{elapsed.TotalSeconds:0.0} s");
    }

    private async Task ExportAsync(ulong startSector, ulong sectorCount, string outputPath, string operation)
    {
        byte[] dek = ReadDek();
        string partialPath = outputPath + ".partial";
        BeginExport();
        SetBusy(true);
        Progress.Value = 0;
        bool success = false;
        bool preservePartial = false;
        string? sha256 = null;
        byte[] buffer = new byte[checked((int)_info.SectorSize)];
        try
        {
            ulong dataBytes = checked(sectorCount * (ulong)_info.SectorSize);
            CheckOutputDrive(
                outputPath, dataBytes, operation,
                rejectFat32: dataBytes >= 4UL * 1024 * 1024 * 1024);

            StatusText.Text = UiLanguage.T("正在打开容器（只读）…", "Opening container read-only...");
            using IDisposable device = _info.Format == EsoXtsFormat.Eso2
                ? XtsBlockDevice.OpenReadOnly(_containerPath, dek)
                : Eso3BlockDevice.OpenReadOnly(_containerPath, dek);
            CryptographicOperations.ZeroMemory(dek);
            dek = [];

            StatusText.Text = UiLanguage.T(
                $"正在解密导出 {FormatSectorBytes(sectorCount)}…",
                $"Decrypting and exporting {FormatSectorBytes(sectorCount)}...");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            ulong lastPercent = 0;
            CancellationToken token = _exportCts!.Token;
            await using (var output = new FileStream(
                partialPath, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 256 * 1024, FileOptions.SequentialScan))
            {
                for (ulong i = 0; i < sectorCount; i++)
                {
                    token.ThrowIfCancellationRequested();
                    buffer = ReadSector(device, startSector + i, buffer);
                    hash.AppendData(buffer);
                    await output.WriteAsync(buffer.AsMemory(), token);
                    if (sectorCount >= 256)
                    {
                        ulong percent = (i + 1) * 100 / sectorCount;
                        if (percent != lastPercent)
                        {
                            lastPercent = percent;
                            Progress.Value = percent;
                            if (percent % 5 == 0)
                            {
                                StatusText.Text = UiLanguage.T(
                                    $"已导出 {FormatSectorBytes(i + 1)} / {FormatSectorBytes(sectorCount)}（{percent}%）",
                                    $"Exported {FormatSectorBytes(i + 1)} / {FormatSectorBytes(sectorCount)} ({percent}%)");
                                await System.Windows.Threading.Dispatcher.Yield();
                            }
                        }
                    }
                }
                await output.FlushAsync(token);
            }
            EsoAtomicFile.CommitPartial(partialPath, outputPath);
            sha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            success = true;
            Progress.Value = 100;
            StatusText.Text = UiLanguage.T(
                $"导出完成：{outputPath}\nSHA-256：{sha256}\n明文已不受 ESO 容器保护，请自行加密/转移/删除。",
                $"Export complete: {outputPath}\nSHA-256: {sha256}\nThe plaintext data is no longer protected by the ESO container. Encrypt, move, or delete it yourself.");
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = UiLanguage.T(
                "已取消扇区范围导出，临时文件已清理。",
                "Sector-range export cancelled; temporary files cleaned up.");
        }
        catch (EsoAtomicFileException ex)
        {
            preservePartial = true;
            StatusText.Text = UiLanguage.T("导出失败：", "Export failed: ") + ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = UiLanguage.T("导出失败：", "Export failed: ") + ex.Message;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(buffer);
            CryptographicOperations.ZeroMemory(dek);
            if (!success && !preservePartial)
            {
                try { if (File.Exists(partialPath)) File.Delete(partialPath); }
                catch { }
            }
            SetBusy(false);
            WriteAudit(operation, startSector, sectorCount, outputPath, success, sha256);
            EndExport();
        }
    }

    private static byte[] ReadSector(IDisposable device, ulong sectorIndex, byte[] buffer)
    {
        byte[] plain = device switch
        {
            XtsBlockDevice eso2 => eso2.ReadSector(sectorIndex),
            Eso3BlockDevice eso3 => eso3.ReadSector(sectorIndex),
            _ => throw new InvalidOperationException(UiLanguage.T(
                "未知的 ESO 块设备类型。", "Unknown ESO block-device type.")),
        };
        try
        {
            if (plain.Length != buffer.Length)
                throw new InvalidDataException(UiLanguage.T(
                    "扇区解密长度与磁盘扇区大小不一致。",
                    "Decrypted sector length does not match the disk sector size."));
            Buffer.BlockCopy(plain, 0, buffer, 0, plain.Length);
            return buffer;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static string AuditDetail(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "unknown";
        string clean = message.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        return clean.Length <= 240 ? clean : clean[..240] + "...";
    }

    private void WriteAudit(string operation, ulong startSector, ulong sectorCount,
        string outputPath, bool success, string? sha256, string? note = null)
    {
        try
        {
            Directory.CreateDirectory(EsoStudioPaths.LogDirectory);
            string line =
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\tcontainer={_containerPath}\toperation={operation}\t" +
                $"start={startSector}\tcount={sectorCount}\toutput={outputPath}\t" +
                $"success={success}\tsha256={sha256 ?? "-"}\tnote={note ?? "-"}\n";
            File.AppendAllText(EsoStudioPaths.DriverlessExportLogFile, line, Encoding.UTF8);
        }
        catch
        {
            // 审计日志失败不覆盖导出结果。
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
