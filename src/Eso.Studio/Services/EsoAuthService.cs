using System.IO;
using System.Windows;
using Eso.Studio.Dialogs;

namespace Eso.Studio.Services;

/// <summary>
/// Studio 启动时创建一份；负责轮询驱动、弹窗、白名单持久化。
/// 只处理直接控制设备 I/O；卷挂载后的文件系统 I/O 仍需要 minifilter。
/// </summary>
public sealed class EsoAuthService
{
    private readonly Window _owner;
    private readonly AuthPolicyStore _store = new();
    private readonly string _logPath;
    private AuthCoordinator? _coordinator;

    public EsoAuthService(Window owner)
    {
        _owner = owner;
        _logPath = EsoStudioPaths.AuthLogFile;
        EsoStudioPaths.EnsureLogDirectory();
    }

    public AuthPolicyStore PolicyStore => _store;

    public bool IsRunning => _coordinator?.IsRunning == true;

    public string LogPath => _logPath;

    public AuthStatusSnapshot Snapshot() => _coordinator?.Snapshot() ?? new AuthStatusSnapshot(
        false,
        false,
        AuthProtocol.DevicePaths.Length,
        0,
        0,
        0,
        null,
        "",
        "",
        "",
        false);

    public void Start()
    {
        try
        {
            _store.Load();
            ReplayWhitelist();
            _coordinator = new AuthCoordinator(
                AuthProtocol.DevicePaths,
                Prompt,
                AfterRespond,
                _logPath);
            _coordinator.Start();
            Log("service started");
        }
        catch (Exception ex)
        {
            Log("service start failed: " + ex);
        }
    }

    public void Stop()
    {
        _coordinator?.Stop();
        Log("service stopped");
    }

    private void ReplayWhitelist()
    {
        foreach (var entry in _store.Entries)
        {
            if (!AuthProtocol.DevicePaths.Contains(entry.Device))
                continue;
            bool ok = AuthProtocol.AddPolicy(
                entry.Device, entry.Image, entry.ReadOnly, out string? error);
            if (!ok && error is not null)
                Log("replay failed: " + error);
        }
    }

    private AuthChoice? Prompt(AuthRequest request)
    {
        // 设置窗口可能刚清空持久化项；这里重新读盘，避免继续用旧的内存列表。
        _store.Load();
        var saved = _store.Find(request.DevicePath, request.ImageName);
        if (saved is not null)
        {
            // 驱动重启后白名单会丢失；命中持久化项时顺手补回驱动策略。
            AuthProtocol.AddPolicy(
                request.DevicePath, request.ImageName, saved.ReadOnly, out _);
            var decision = saved.ReadOnly ? AuthDecision.ReadOnly : AuthDecision.ReadWrite;
            Log($"auto-allow saved id={request.Id} image={request.ImageName} readOnly={(saved.ReadOnly ? 1 : 0)}");
            return new AuthChoice(decision, false);
        }

        var window = new AuthPromptWindow(request);
        // 主窗口隐藏到托盘时，授权弹窗必须自己出现在任务栏，不能挂在不可见的 owner 后面。
        if (_owner.IsVisible)
            window.Owner = _owner;
        else
            window.ShowInTaskbar = true;
        bool? result = window.ShowDialog();
        if (result != true)
            return null;
        return new AuthChoice(window.Decision, window.Remember);
    }

    private void AfterRespond(AuthRequest request, AuthChoice choice)
    {
        if (!choice.Remember || choice.Decision == AuthDecision.Deny)
            return;
        _store.Remember(
            request.DevicePath,
            request.ImageName,
            choice.Decision == AuthDecision.ReadOnly);
        Log(
            $"remembered image={request.ImageName} device={request.DeviceLabel} " +
            $"readOnly={(choice.Decision == AuthDecision.ReadOnly ? 1 : 0)}");
    }

    private void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
            File.AppendAllText(
                _logPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 日志失败不能阻断 Studio。
        }
    }
}
