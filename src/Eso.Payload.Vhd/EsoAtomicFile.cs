using System.IO;

namespace Eso.Payload.Vhd;

/// <summary>
/// 导出完成时把同目录的 .partial 临时文件原子替换为目标文件。
/// 替换失败时保留 .partial，并抛出 <see cref="EsoAtomicFileException"/>，
/// 调用方不得在 finally 中无条件删除临时文件。
/// </summary>
public static class EsoAtomicFile
{
    public static void CommitPartial(string partialPath, string finalPath)
    {
        string partial = Path.GetFullPath(partialPath);
        string final = Path.GetFullPath(finalPath);
        if (!File.Exists(partial))
        {
            throw new EsoAtomicFileException(
                $"临时文件不存在：{partial}", partial, final);
        }

        try
        {
            if (File.Exists(final))
            {
                // 同目录、同卷替换；不先删除旧文件。
                File.Replace(partial, final, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(partial, final);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or PlatformNotSupportedException or NotSupportedException)
        {
            throw new EsoAtomicFileException(
                $"无法原子替换目标文件：{final}；临时文件已保留：{partial}", partial, final, ex);
        }
    }
}

public sealed class EsoAtomicFileException : IOException
{
    public EsoAtomicFileException(
        string message, string partialPath, string finalPath, Exception? innerException = null)
        : base(message, innerException)
    {
        PartialPath = partialPath;
        FinalPath = finalPath;
        Data["EsoPartialPath"] = partialPath;
    }

    public string PartialPath { get; }
    public string FinalPath { get; }
}
