namespace UltraZip.Core.Format;

/// <summary>进度回调载荷（步骤索引 + 步骤名 + 百分比 + 一句话）。</summary>
public sealed record UzProgress(int Step, string StepName, double Percent, string Message);

/// <summary>打包/解压步骤表，供 GUI 与解压器逐步展示。</summary>
public static class UzSteps
{
    public static readonly string[] Pack =
    {
        "校验源文件与解压器模板",
        "写入 PE 宿主 + 64 KB 预留区",
        "派生密钥并生成随机 DEK",
        "逐块加密载荷（AES-256-CBC + HMAC-SHA256）",
        "回写 SHA-256 与 32 字节定位器",
        "写出 1 KB 密钥包 zip",
    };

    public static readonly string[] Extract =
    {
        "读取尾部定位器 UZIPFTR1",
        "打开 1 KB 密钥包",
        "校验密钥并解包 DEK",
        "逐块解密载荷",
        "SHA-256 无损校验",
        "写出还原文件",
    };
}

/// <summary>把字节数格式化成人类可读文本（与资源管理器口径一致：1 KB = 1024 B）。</summary>
public static class UzSize
{
    public static string Format(long bytes)
    {
        double v = bytes;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        if (u == 0) return $"{bytes} B";
        if (v >= 100) return $"{v:0} {units[u]}";
        if (v >= 10) return $"{v:0.0} {units[u]}";
        return $"{v:0.00} {units[u]}";
    }

    public static string WithBytes(long bytes) => $"{Format(bytes)}（{bytes:N0} 字节）";
}