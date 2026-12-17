namespace Eso.Studio.Services;

public enum PreviewKind
{
    Markdown,
    Text,
    Csv,
    Image,
    Audio,
    Video,
    Pdf,
    Html,
    Binary,
}

/// <summary>
/// 扩展名 → 预览方式 → 侧边栏图标。这里的分类决定文件在软件内的“默认打开方式”。
/// </summary>
public static class FileTypes
{
    private static readonly HashSet<string> Markdown = new(StringComparer.OrdinalIgnoreCase)
    { ".md", ".markdown", ".mdown", ".mkd" };

    private static readonly HashSet<string> Text = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".ini", ".cfg", ".conf", ".json", ".xml", ".yml", ".yaml", ".toml",
        ".cs", ".py", ".js", ".ts", ".jsx", ".tsx", ".css", ".scss", ".less",
        ".sql", ".bat", ".cmd", ".ps1", ".sh", ".java", ".c", ".cpp", ".h", ".hpp", ".go",
        ".rs", ".php", ".rb", ".lua", ".vue", ".sln", ".csproj", ".props", ".gitignore", ".env",
    };

    private static readonly HashSet<string> Csv = new(StringComparer.OrdinalIgnoreCase)
    { ".csv", ".tsv" };

    private static readonly HashSet<string> Image = new(StringComparer.OrdinalIgnoreCase)
    { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".ico", ".svg" };

    private static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase)
    { ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".wma" };

    private static readonly HashSet<string> Video = new(StringComparer.OrdinalIgnoreCase)
    { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".mpg", ".mpeg" };

    public static PreviewKind Detect(string name)
    {
        var ext = System.IO.Path.GetExtension(name);
        if (Markdown.Contains(ext)) return PreviewKind.Markdown;
        if (Csv.Contains(ext)) return PreviewKind.Csv;
        if (Image.Contains(ext)) return PreviewKind.Image;
        if (Audio.Contains(ext)) return PreviewKind.Audio;
        if (Video.Contains(ext)) return PreviewKind.Video;
        if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase)) return PreviewKind.Pdf;
        if (string.Equals(ext, ".html", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".htm", StringComparison.OrdinalIgnoreCase)) return PreviewKind.Html;
        if (Text.Contains(ext)) return PreviewKind.Text;
        return PreviewKind.Binary;
    }

    public static string GlyphFor(string name, bool directory)
    {
        if (directory) return "\uE8B7"; // 文件夹
        return Detect(name) switch
        {
            PreviewKind.Markdown => "\uE8A5",
            PreviewKind.Text => "\uE8A5",
            PreviewKind.Csv => "\uE9F9",
            PreviewKind.Image => "\uEB9F",
            PreviewKind.Audio => "\uE8D6",
            PreviewKind.Video => "\uE8B2",
            PreviewKind.Pdf => "\uE8A5",
            PreviewKind.Html => "\uE774",
            _ => "\uE7C3",
        };
    }

    public static string MimeFor(string name) => System.IO.Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".ico" => "image/x-icon",
        _ => "application/octet-stream",
    };

    public static string KindLabel(PreviewKind kind) => kind switch
    {
        PreviewKind.Markdown => "Markdown 文档",
        PreviewKind.Text => "文本",
        PreviewKind.Csv => "表格",
        PreviewKind.Image => "图片",
        PreviewKind.Audio => "音频",
        PreviewKind.Video => "视频",
        PreviewKind.Pdf => "PDF",
        PreviewKind.Html => "HTML 网页",
        _ => "二进制文件",
    };
}
