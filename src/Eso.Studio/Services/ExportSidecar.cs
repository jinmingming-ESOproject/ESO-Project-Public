using System.IO;
using System.Text;
using System.Text.Json;
using Eso.Payload.Vhd;
using Eso.Studio.Xts;

namespace Eso.Studio.Services;

/// <summary>
/// 为 RAW/QCOW2 写 sidecar 元数据。QCOW2 本身不记录 ESOX 的逻辑扇区大小，
/// 8K/16K 等容器必须依赖这份 JSON 才能恢复扇区语义。
/// </summary>
public static class ExportSidecar
{
    public const string Schema = "eso-export-meta-v1";

    public static string MetaPath(string imagePath) => imagePath + ".meta.json";

    public static void Write(
        string imagePath,
        string format,
        EsoXtsDiskInfo info,
        string sourceContainer,
        ulong? clusterSize = null)
    {
        var meta = new Dictionary<string, object?>
        {
            ["schema"] = Schema,
            ["format"] = format,
            ["virtual_size"] = info.PlainLength,
            ["logical_sector_size"] = info.SectorSize,
            ["physical_sector_size"] = info.SectorSize,
            ["block_size"] = info.BlockSize,
            ["source_container"] = Path.GetFullPath(sourceContainer),
            ["source_format"] = info.FormatLabel,
            ["created_utc"] = DateTime.UtcNow.ToString("o"),
        };
        if (clusterSize.HasValue)
            meta["cluster_size"] = clusterSize.Value;

        string metaPath = MetaPath(Path.GetFullPath(imagePath));
        string partialPath = metaPath + ".partial";
        string json = JsonSerializer.Serialize(meta, new JsonSerializerOptions
        {
            WriteIndented = true,
        });
        File.WriteAllText(partialPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        EsoAtomicFile.CommitPartial(partialPath, metaPath);
    }
}
