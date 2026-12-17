using System;

namespace Eso.Studio.Services;

/// <summary>虚拟目录挂载的统一入口，两种版本共用 Studio 的挂载/卸载流程。</summary>
public interface IVirtualMount : IDisposable
{
    string MountPath { get; }
    string? OverlayPath { get; }
    bool IsWritable { get; }
}
