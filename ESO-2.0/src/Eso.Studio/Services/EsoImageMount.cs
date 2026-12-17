using System.IO;

namespace Eso.Studio.Services;

/// <summary>
/// A 版 VHD 镜像的虚拟目录句柄。真正的附加/挂载由宿主完成；
/// 这里只暴露已挂载好的卷根目录，保存时由宿主负责卸载与重新附加。
/// </summary>
public sealed class EsoImageMount : IVirtualMount
{
    private EsoImageMount(string mountPath, bool writable)
    {
        MountPath = mountPath;
        IsWritable = writable;
    }

    public string MountPath { get; }
    public bool IsMounted => true;
    public bool IsWritable { get; }
    public string? OverlayPath => null;

    public static EsoImageMount Open(string volumeRoot, bool writable)
    {
        if (string.IsNullOrWhiteSpace(volumeRoot))
            throw new InvalidOperationException("宿主没有返回可用的 VHD 卷根目录。");
        if (!Directory.Exists(volumeRoot))
            throw new DirectoryNotFoundException("VHD 卷根目录不存在：" + volumeRoot);
        return new EsoImageMount(volumeRoot, writable);
    }

    public void Dispose()
    {
        // 卷由宿主持有，Studio 关闭时随宿主进程一起卸载。
    }
}
