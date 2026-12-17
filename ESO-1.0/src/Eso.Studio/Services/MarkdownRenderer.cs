using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Eso.Core.Protocol;
using Markdig;

namespace Eso.Studio.Services;

/// <summary>
/// 把卷内 Markdown 渲染成自包含 HTML：相对图片转成 data URI，相对链接改写成
/// WebView2 消息（点击后在软件内打开），外部链接交给系统浏览器。
/// </summary>
public sealed class MarkdownRenderer
{
    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    private readonly StudioSession _session;

    public MarkdownRenderer(StudioSession session) => _session = session;

    public async Task<string> RenderAsync(string markdown, string currentPath)
    {
        var body = Markdown.ToHtml(markdown, Pipeline);
        body = await RewriteImagesAsync(body, currentPath);
        body = RewriteLinks(body, currentPath);
        body = Sanitize(body);
        return Wrap(body, Path.GetFileName(currentPath));
    }

    public string RenderFolder(IEnumerable<EntryInfoDto> entries, string path)
    {
        var sb = new StringBuilder();
        sb.Append("<h1>").Append(Escape(path.Length == 0 ? "卷根目录" : path)).Append("</h1>");
        sb.Append("<div class=\"folder-list\">");
        var list = entries.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase);
        foreach (var entry in list)
        {
            sb.Append("<a href=\"").Append(OpenHref(entry.Path)).Append("\" data-eso-path=\"").Append(EscapeAttr(entry.Path)).Append("\" class=\"folder-item\">");
            sb.Append("<span class=\"fi-icon\">").Append(entry.IsDirectory ? "▣" : "▤").Append("</span>");
            sb.Append("<span class=\"fi-name\">").Append(Escape(entry.Name)).Append("</span>");
            sb.Append("<span class=\"fi-meta\">").Append(entry.IsDirectory ? "文件夹" : FormatSize(entry.Size)).Append("</span>");
            sb.Append("</a>");
        }
        sb.Append("</div>");
        return Wrap(sb.ToString(), path.Length == 0 ? "卷根目录" : path);
    }

    public static string Message(string title, string message) =>
        Wrap($"<h1>{Escape(title)}</h1><p>{Escape(message)}</p>", title);

    /// <summary>卷内路径的自定义导航地址，供 WebView2 的 NavigationStarting 拦截。</summary>
    public static string OpenHref(string path) => "eso-open:///" + Uri.EscapeDataString(path);

    private async Task<string> RewriteImagesAsync(string html, string currentPath)
    {
        var matches = Regex.Matches(html, "<img\\b[^>]*>", RegexOptions.IgnoreCase);
        foreach (Match match in matches.Cast<Match>().Reverse())
        {
            var tag = match.Value;
            var srcMatch = Regex.Match(tag, "src\\s*=\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
            if (!srcMatch.Success) continue;
            var src = WebUtility.HtmlDecode(srcMatch.Groups[1].Value);
            if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                continue;

            var resolved = Resolve(currentPath, src);
            if (resolved is null)
            {
                html = html.Remove(match.Index, match.Length).Insert(match.Index, "<span class=\"missing\">[图片路径无效]</span>");
                continue;
            }

            try
            {
                var bytes = await _session.ReadAsync(resolved);
                var data = Convert.ToBase64String(bytes);
                var mime = FileTypes.MimeFor(resolved);
                var replacement = tag.Replace(srcMatch.Groups[1].Value, $"data:{mime};base64,{data}");
                html = html.Remove(match.Index, match.Length).Insert(match.Index, replacement);
            }
            catch
            {
                html = html.Remove(match.Index, match.Length)
                    .Insert(match.Index, $"<span class=\"missing\">[图片无法读取：{Escape(Path.GetFileName(resolved))}]</span>");
            }
        }
        return html;
    }

    private static string RewriteLinks(string html, string currentPath)
    {
        return Regex.Replace(html, "<a\\b([^>]*?)href\\s*=\\s*\"([^\"]*)\"([^>]*)>",
            match =>
            {
                var href = WebUtility.HtmlDecode(match.Groups[2].Value);
                if (href.StartsWith("#"))
                    return match.Value;
                if (href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    href.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                    return $"<a{match.Groups[1].Value}data-external=\"{EscapeAttr(href)}\" href=\"#\"{match.Groups[3].Value}>";
                var resolved = Resolve(currentPath, href);
                if (resolved is null) return match.Value;
                return $"<a{match.Groups[1].Value}data-eso-path=\"{EscapeAttr(resolved)}\" href=\"{OpenHref(resolved)}\"{match.Groups[3].Value}>";
            }, RegexOptions.IgnoreCase);
    }

    private static string Sanitize(string html)
    {
        html = Regex.Replace(html, "<script[\\s\\S]*?</script>", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<style[\\s\\S]*?</style>", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<iframe[\\s\\S]*?</iframe>", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<(object|embed|form)[\\s\\S]*?>", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "\\son\\w+\\s*=\\s*\"[^\"]*\"", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "javascript:", "", RegexOptions.IgnoreCase);
        return html;
    }

    public static string? Resolve(string currentFile, string reference)
    {
        if (string.IsNullOrWhiteSpace(reference)) return null;
        var raw = reference.Split('#')[0].Split('?')[0];
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { raw = Uri.UnescapeDataString(raw); } catch { }
        raw = raw.Replace('\\', '/');

        var segments = new List<string>();
        if (!raw.StartsWith('/'))
        {
            var dir = currentFile.Replace('\\', '/');
            var slash = dir.LastIndexOf('/');
            if (slash >= 0) segments.AddRange(dir[..slash].Split('/', StringSplitOptions.RemoveEmptyEntries));
        }
        foreach (var part in raw.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (segments.Count == 0) return null;
                segments.RemoveAt(segments.Count - 1);
            }
            else segments.Add(part);
        }
        return string.Join('/', segments);
    }

    private static string Wrap(string body, string title) => $$"""
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{{Escape(title)}}</title>
<style>
:root { color-scheme: light; }
* { box-sizing: border-box; }
body {
  margin: 0; padding: 34px 46px 60px; background: #ffffff; color: #1f2937;
  font-family: "Microsoft YaHei UI", "Segoe UI", system-ui, sans-serif;
  font-size: 15px; line-height: 1.8; max-width: 980px;
}
h1 { font-size: 28px; margin: 0 0 18px; color: #12324f; letter-spacing: .5px; }
h2 { font-size: 21px; margin: 28px 0 10px; color: #17466f; border-left: 4px solid #1F6FB2; padding-left: 10px; }
h3 { font-size: 17px; margin: 22px 0 8px; color: #1c4d77; }
p { margin: 0 0 12px; }
a { color: #1769aa; text-decoration: none; border-bottom: 1px dashed #9dc3e0; }
a:hover { color: #0d4d82; border-bottom-style: solid; }
code { background: #f1f5f9; border: 1px solid #e2e8f0; border-radius: 4px; padding: 1px 5px; font-family: Consolas, "Cascadia Mono", monospace; font-size: 13px; }
pre { background: #f6f8fb; border: 1px solid #e2e8f0; border-radius: 6px; padding: 14px 16px; overflow: auto; }
pre code { background: transparent; border: 0; padding: 0; }
table { border-collapse: collapse; width: 100%; margin: 12px 0 18px; font-size: 14px; }
th, td { border: 1px solid #dbe3ec; padding: 8px 10px; text-align: left; }
th { background: #eef4fa; color: #17466f; }
blockquote { margin: 14px 0; padding: 8px 14px; border-left: 4px solid #9dc3e0; background: #f7fafd; color: #40566b; }
hr { border: 0; border-top: 1px solid #e2e8f0; margin: 24px 0; }
img { max-width: 100%; border-radius: 6px; box-shadow: 0 2px 10px rgba(23,50,79,.10); margin: 8px 0; }
ul, ol { padding-left: 24px; }
li { margin: 4px 0; }
.missing { display: inline-block; padding: 10px 14px; background: #fff4e5; border: 1px solid #f0c98a; border-radius: 6px; color: #8a5a00; }
.folder-list { display: flex; flex-direction: column; gap: 8px; margin-top: 18px; }
.folder-item { display: flex; align-items: center; gap: 12px; padding: 12px 14px; border: 1px solid #e2e8f0; border-radius: 6px; background: #fbfdff; border-bottom: 1px solid #e2e8f0; }
.folder-item:hover { background: #eff6fc; }
.fi-icon { font-size: 18px; }
.fi-name { flex: 1; font-weight: 600; }
.fi-meta { color: #7a8b9c; font-size: 12px; }
</style>
</head>
<body>
{{body}}
<script>
document.addEventListener('click', function (e) {
  var a = e.target.closest('a');
  if (!a) return;
  var p = a.getAttribute('data-eso-path');
  if (p) { e.preventDefault(); window.chrome.webview.postMessage({ type: 'open', path: p }); return; }
  var u = a.getAttribute('data-external');
  if (u) { e.preventDefault(); window.chrome.webview.postMessage({ type: 'external', url: u }); }
});
window.addEventListener('keydown', function (e) {
  if (e.ctrlKey && e.key === 'f') { e.preventDefault(); }
});
</script>
</body>
</html>
""";

    private static string Escape(string text) => WebUtility.HtmlEncode(text);

    private static string EscapeAttr(string text) => WebUtility.HtmlEncode(text).Replace("\"", "&quot;");

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024).ToString("0.0") + " MB";
        return (bytes / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";
    }
}
