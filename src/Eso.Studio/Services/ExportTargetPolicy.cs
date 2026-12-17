using System.IO;

namespace Eso.Studio.Services;

/// <summary>
/// 导出目标卷的格式策略。与 GUI 解耦，便于单测直接验证 exFAT/FAT32 的预检行为。
/// </summary>
public static class ExportTargetPolicy
{
    public static bool IsSparseCapable(string? driveFormat) =>
        string.Equals(driveFormat, "NTFS", StringComparison.OrdinalIgnoreCase)
        || string.Equals(driveFormat, "ReFS", StringComparison.OrdinalIgnoreCase);

    public static bool IsFat32(string? driveFormat) =>
        string.Equals(driveFormat, "FAT32", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 在用户确认前校验目标卷格式。稀疏 RAW 导出只接受 NTFS/ReFS；
    /// 普通整卷导出仍允许 exFAT，但超过 FAT32 单文件上限时拒绝 FAT32。
    /// </summary>
    public static void ValidateFormat(
        string? driveFormat,
        string kind,
        bool rejectFat32,
        bool requireSparseFilesystem)
    {
        string format = string.IsNullOrWhiteSpace(driveFormat)
            ? UiLanguage.T("未知", "unknown")
            : driveFormat;
        if (requireSparseFilesystem && !IsSparseCapable(format))
        {
            throw new IOException(UiLanguage.T(
                $"{kind}需要 NTFS 或 ReFS 目标卷：当前为 {format}。" +
                "稀疏 RAW 依赖 FSCTL_SET_SPARSE，exFAT/FAT32 会在确认后才失败。",
                $"{kind} requires an NTFS or ReFS target volume; current format is {format}. " +
                "Sparse RAW depends on FSCTL_SET_SPARSE, so exFAT/FAT32 would fail after confirmation."));
        }

        if (rejectFat32 && IsFat32(format))
        {
            throw new IOException(UiLanguage.T(
                $"{kind}不支持 FAT32 目标卷：FAT32 单文件上限为 4 GiB。请选择 NTFS、ReFS 或 exFAT 卷。",
                $"{kind} does not support FAT32 target volumes: FAT32 has a 4 GiB per-file limit. " +
                "Choose an NTFS, ReFS or exFAT volume."));
        }
    }
}
