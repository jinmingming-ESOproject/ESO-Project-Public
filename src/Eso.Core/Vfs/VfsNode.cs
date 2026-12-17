namespace Eso.Core.Vfs;

/// <summary>ESO 卷内的节点模型。既用于从磁盘打包，也用于生成 ISO 目录树。</summary>
public sealed class VfsNode
{
    public string Name { get; set; } = "";
    public bool IsDirectory { get; set; }
    public byte[]? Content { get; set; }
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime Modified { get; set; } = DateTime.Now;
    public DateTime Accessed { get; set; } = DateTime.Now;
    public FileAttributes Attributes { get; set; } = FileAttributes.Normal;
    public List<VfsNode> Children { get; } = new();
    public VfsNode? Parent { get; set; }

    /// <summary>相对卷根的路径，使用 / 分隔；根为空字符串。</summary>
    public string Path
    {
        get
        {
            if (Parent is null) return "";
            var parent = Parent.Path;
            return parent.Length == 0 ? Name : parent + "/" + Name;
        }
    }

    public static VfsNode NewDirectory(string name)
        => new() { Name = name, IsDirectory = true, Attributes = FileAttributes.Directory };

    public VfsNode AddDirectory(string name)
    {
        var node = NewDirectory(name);
        node.Parent = this;
        Children.Add(node);
        return node;
    }

    public VfsNode AddFile(string name, byte[] content, DateTime? modified = null)
    {
        var node = new VfsNode
        {
            Name = name,
            Content = content,
            Modified = modified ?? DateTime.Now,
            Created = Modified,
            Accessed = Modified,
            Parent = this,
        };
        Children.Add(node);
        return node;
    }

    public VfsNode? FindChild(string name)
        => Children.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<VfsNode> Descendants(bool includeSelf = false)
    {
        if (includeSelf) yield return this;
        foreach (var child in Children)
        {
            yield return child;
            foreach (var d in child.Descendants()) yield return d;
        }
    }

    public long TotalBytes() => Descendants().Where(n => !n.IsDirectory)
        .Sum(n => (long)(n.Content?.Length ?? 0));
}
