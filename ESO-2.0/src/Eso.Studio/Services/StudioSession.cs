using System.IO;
using Eso.Core.Crypto;
using Eso.Core.Protocol;

namespace Eso.Studio.Services;

/// <summary>
/// 一次图形会话：持有宿主进程与加密客户端，并把协议调用收敛为界面友好的方法。
/// 宿主由 .eso 内的 EXE 启动，只监听本机回环地址。
/// </summary>
public sealed class StudioSession : IAsyncDisposable
{
    public EsoSessionHost Host { get; }
    public string ContainerPath { get; }
    public UnlockResultDto Info { get; private set; } = new();
    public EsoKeyRole Role { get; private set; } = EsoKeyRole.Read;
    public bool CanWrite => Info.Writable;

    private StudioSession(EsoSessionHost host, string containerPath)
    {
        Host = host;
        ContainerPath = containerPath;
    }

    public static async Task<StudioSession> StartAsync(string path)
    {
        var host = await EsoSessionHost.StartAsync(path, runtimeRoot: EsoStudioPaths.EnsureRuntimeDirectory());
        return new StudioSession(host, Path.GetFullPath(path));
    }

    public async Task<UiSpecDto> DescribeUiAsync() => await Host.Client.DescribeUiAsync();
    public Task SubmitUiAsync(UiWindowDto window, string buttonId, Dictionary<string, string> values) =>
        Host.Client.SubmitUiAsync(window, buttonId, values);

    public async Task<UnlockResultDto> UnlockAsync(string key, Dictionary<string, string>? values = null)
    {
        Info = await Host.Client.UnlockAsync(key, values);
        Role = Host.Client.Role;
        return Info;
    }

    public Task<List<EntryInfoDto>> ListAsync(string path) => Host.Client.ListAsync(path);
    public Task<EntryInfoDto> StatAsync(string path) => Host.Client.StatAsync(path);
    public Task<byte[]> ReadAsync(string path) => Host.Client.ReadAsync(path);
    public Task WriteAsync(string path, byte[] content) => Host.Client.WriteAsync(path, content);
    public Task CreateFileAsync(string path, byte[] content, bool overwrite = false) =>
        Host.Client.CreateFileAsync(path, content, overwrite);
    public Task CreateDirectoryAsync(string path) => Host.Client.CreateDirectoryAsync(path);
    public Task DeleteAsync(string path, bool recursive) => Host.Client.DeleteAsync(path, recursive);
    public Task RenameAsync(string path, string newPath) => Host.Client.RenameAsync(path, newPath);
    public Task<MaterializeResultDto> MaterializeAsync(string path) => Host.Client.MaterializeAsync(path);
    public Task<SaveResultDto> SaveAsync() => Host.Client.SaveAsync();
    public Task<SyncOverlayResultDto> SyncOverlayAsync(string overlayPath) => Host.Client.SyncOverlayAsync(overlayPath);
    public async Task<ImageMountResultDto> RefreshImageAsync()
    {
        var result = await Host.Client.RefreshImageAsync();
        Info.VolumeRoot = result.VolumeRoot;
        Info.ImageNeedsFormat = result.NeedsFormat;
        return result;
    }

    public async ValueTask DisposeAsync()
    {
        try { await Host.Client.ShutdownAsync(); } catch { }
        try { await Host.DisposeAsync(); } catch { }
    }
}
