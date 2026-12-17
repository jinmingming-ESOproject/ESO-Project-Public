using System.IO;
using System.Text;
using System.Windows;
using Eso.Studio.Dialogs;

namespace Eso.Studio.Services;

/// <summary>
/// 驱动风险确认状态。只记录“用户读过声明”，不记录任何驱动/密钥信息。
/// 确认后风险提示仍然常驻在驱动管理窗口，不会因为勾选而消失。
/// </summary>
public static class DriverRiskAck
{
    private const string AckToken = "eso-driver-risk-ack-v1-20261121";

    public static string AckFile => Path.Combine(EsoStudioPaths.DataDirectory, "driver-risk-ack.txt");

    public static bool IsAcknowledged
    {
        get
        {
            try
            {
                return File.Exists(AckFile) &&
                       File.ReadAllText(AckFile, Encoding.UTF8).Trim() == AckToken;
            }
            catch
            {
                return false;
            }
        }
    }

    public static void Acknowledge()
    {
        try
        {
            EsoStudioPaths.EnsureDataDirectory();
            File.WriteAllText(AckFile, AckToken, Encoding.UTF8);
        }
        catch
        {
            // 写不进去不影响本次使用；下次还会再提示。
        }
    }

    /// <summary>首次打开驱动相关界面时显示强制声明；用户取消则返回 false。</summary>
    public static bool Ensure(Window owner)
    {
        if (IsAcknowledged) return true;
        var dialog = new DriverRiskNoticeWindow { Owner = owner };
        if (dialog.ShowDialog() != true) return false;
        Acknowledge();
        return true;
    }
}
