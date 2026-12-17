using System.IO.Compression;
using System.Text;
using System.Text.Json;
using UltraZip.Core.Crypto;
using UltraZip.Core.Format;

namespace UltraZip.Core.KeyPackage;

/// <summary>
/// 1 KiB 密钥包（zip）。zip 内只有 key.json（主密钥 + 校验值 + KEK 包裹的 DEK）和一份说明；
/// 通过 ZIP 注释填充，使文件大小永远恰好 1024 字节——对外宣称“压到 1 KB”的那个 1 KB。
/// </summary>
public sealed class UzKeyPackage
{
    public string Format { get; set; } = "UltraZip-Key/1";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string Sha256Hex { get; set; } = "";
    public int Chunk { get; set; } = UzFormat.DefaultChunkSize;
    public string KeyIdHex { get; set; } = "";
    public string MasterKeyHex { get; set; } = "";
    public string SaltHex { get; set; } = "";
    public string CheckHex { get; set; } = "";
    public string WrapBase64 { get; set; } = "";

    public const string JsonEntryName = "key.json";
    public const string ReadmeEntryName = "说明.txt";
    public const string ReadmeContent =
        "UltraZip 极限压缩 · 密钥包\r\n" +
        "真正的数据在 专用解压器.exe 里，这个 zip 只放密钥。\r\n" +
        "别删它：删了，解压器就不认识你了。\r\n";

    public string ToJson()
    {
        static string S(string v) => JsonSerializer.Serialize(v);
        var sb = new StringBuilder(560);
        sb.Append("{\"format\":").Append(S(Format));
        sb.Append(",\"name\":").Append(S(Name));
        sb.Append(",\"size\":").Append(Size.ToString(System.Globalization.CultureInfo.InvariantCulture));
        sb.Append(",\"sha256\":").Append(S(Sha256Hex));
        sb.Append(",\"chunk\":").Append(Chunk.ToString(System.Globalization.CultureInfo.InvariantCulture));
        sb.Append(",\"keyid\":").Append(S(KeyIdHex));
        sb.Append(",\"key\":").Append(S(MasterKeyHex));
        sb.Append(",\"salt\":").Append(S(SaltHex));
        sb.Append(",\"check\":").Append(S(CheckHex));
        sb.Append(",\"wrap\":").Append(S(WrapBase64));
        sb.Append('}');
        return sb.ToString();
    }

    public static UzKeyPackage FromJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        string GetStr(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : throw new InvalidDataException($"key.json 缺少字段 {n}");
        long GetLong(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt64() : throw new InvalidDataException($"key.json 缺少字段 {n}");
        var pkg = new UzKeyPackage
        {
            Format = GetStr("format"),
            Name = GetStr("name"),
            Size = GetLong("size"),
            Sha256Hex = GetStr("sha256"),
            Chunk = (int)GetLong("chunk"),
            KeyIdHex = GetStr("keyid"),
            MasterKeyHex = GetStr("key"),
            SaltHex = GetStr("salt"),
            CheckHex = GetStr("check"),
            WrapBase64 = GetStr("wrap"),
        };
        if (pkg.Format != "UltraZip-Key/1") throw new InvalidDataException($"不支持的密钥包格式 {pkg.Format}");
        if (pkg.Chunk <= 0 || pkg.Chunk > 64 * 1024 * 1024) throw new InvalidDataException("密钥包分块尺寸异常");
        return pkg;
    }

    private static byte[] BuildArchive(UzKeyPackage pkg, bool includeReadme, string comment)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
        {
            WriteEntry(zip, JsonEntryName, pkg.ToJson());
            if (includeReadme) WriteEntry(zip, ReadmeEntryName, ReadmeContent);
            zip.Comment = comment;
        }
        return ms.ToArray();
    }

    private static void WriteEntry(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var s = entry.Open();
        byte[] data = new UTF8Encoding(false).GetBytes(text);
        s.Write(data, 0, data.Length);
    }

    /// <summary>生成恰好 1024 字节的密钥包 zip 字节。</summary>
    public byte[] ToKeyZipBytes()
    {
        // 第一遍：空注释，量出基础长度
        bool includeReadme = true;
        byte[] probe = BuildArchive(this, includeReadme, "");
        if (probe.Length > UzFormat.KeyPackageSize)
        {
            includeReadme = false;
            probe = BuildArchive(this, includeReadme, "");
            if (probe.Length > UzFormat.KeyPackageSize)
                throw new InvalidDataException($"密钥包条目本身 {probe.Length} 字节，已超过 1024 字节目标");
        }
        int padLen = UzFormat.KeyPackageSize - probe.Length;
        if (padLen < 0) throw new InvalidDataException("密钥包填充长度计算失败");
        if (padLen == 0) return probe;

        // 注释内容：一句中文 + 空格填充到精确字节数
        string baseComment = "UltraZip 1KB key package | 极限压缩 · 密钥包 | ";
        byte[] baseBytes = Encoding.UTF8.GetBytes(baseComment);
        string comment;
        if (baseBytes.Length <= padLen)
            comment = baseComment + new string(' ', padLen - baseBytes.Length);
        else
            comment = new string(' ', padLen); // 空间不够就不写文案，只填空格

        byte[] result = BuildArchive(this, includeReadme, comment);
        if (result.Length != UzFormat.KeyPackageSize)
            throw new InvalidDataException($"密钥包尺寸异常：{result.Length} 字节（应为 1024）");
        return result;
    }

    public void WriteToFile(string zipPath)
    {
        byte[] bytes = ToKeyZipBytes();
        File.WriteAllBytes(zipPath, bytes);
    }

    public static UzKeyPackage ReadFromFile(string zipPath)
    {
        using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
        var entry = zip.GetEntry(JsonEntryName)
            ?? throw new InvalidDataException($"zip 里没有 {JsonEntryName}，这不是 UltraZip 密钥包");
        using var s = entry.Open();
        using var sr = new StreamReader(s, Encoding.UTF8);
        string json = sr.ReadToEnd();
        return FromJson(json);
    }

    /// <summary>若 zip 是 UltraZip 密钥包则返回包对象，否则返回 null（用于扫描同目录 zip）。</summary>
    public static UzKeyPackage? TryReadFromFile(string zipPath)
    {
        try { return ReadFromFile(zipPath); }
        catch { return null; }
    }

    public byte[] MasterKeyBytes() => UzCrypto.FromHex(MasterKeyHex);
    public byte[] SaltBytes() => UzCrypto.FromHex(SaltHex);
    public byte[] KeyIdBytes() => UzCrypto.FromHex(KeyIdHex);
    public byte[] ExpectedSha256() => UzCrypto.FromHex(Sha256Hex);
}