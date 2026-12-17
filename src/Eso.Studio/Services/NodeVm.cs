using System.Collections.ObjectModel;
using Eso.Core.Protocol;

namespace Eso.Studio.Services;

/// <summary>目录树节点：名称、卷内绝对路径、文件夹标记与图标字形。</summary>
public sealed class NodeVm
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public bool IsDirectory { get; init; }
    public bool IsExpanded { get; set; }
    public long Size { get; init; }
    public long Modified { get; init; }
    public string Glyph { get; init; } = "";
    public ObservableCollection<NodeVm> Children { get; } = new();

    public static NodeVm FromEntry(EntryInfoDto entry) => new()
    {
        Name = entry.Name,
        Path = entry.Path,
        IsDirectory = entry.IsDirectory,
        Size = entry.Size,
        Modified = entry.Modified,
        Glyph = FileTypes.GlyphFor(entry.Name, entry.IsDirectory),
    };
}
