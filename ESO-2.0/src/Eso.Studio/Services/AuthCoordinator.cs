using System.IO;
using System.Windows.Threading;

namespace Eso.Studio.Services;

internal sealed record AuthChoice(AuthDecision Decision, bool Remember);

/// <summary>后台授权轮询的可展示快照，供 Studio 后台状态窗口使用。</summary>
public sealed record AuthStatusSnapshot(
    bool IsRunning,
    bool IsBusy,
    int DeviceCount,
    int RequestCount,
    int AllowCount,
    int DenyCount,
    DateTime? LastRequestAt,
    string LastImage,
    string LastAccess,
    string LastDecision,
    bool LastRemember);

internal sealed class AuthCoordinator
{
    private readonly string[] _devices;
    private readonly Func<AuthRequest, AuthChoice?> _prompt;
    private readonly Action<AuthRequest, AuthChoice>? _afterRespond;
    private readonly DispatcherTimer _timer;
    private readonly string _logPath;
    private bool _busy;
    private bool _running;
    private int _requestCount;
    private int _allowCount;
    private int _denyCount;
    private DateTime? _lastRequestAt;
    private string _lastImage = "";
    private string _lastAccess = "";
    private string _lastDecision = "";
    private bool _lastRemember;

    public AuthCoordinator(
        string[] devices,
        Func<AuthRequest, AuthChoice?> prompt,
        Action<AuthRequest, AuthChoice>? afterRespond,
        string logPath)
    {
        _devices = devices;
        _prompt = prompt;
        _afterRespond = afterRespond;
        _logPath = logPath;
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250),
        };
        _timer.Tick += (_, _) => PollOnce();
    }

    public void Start()
    {
        _running = true;
        Log("auth coordinator started");
        _timer.Start();
    }

    public void Stop()
    {
        _running = false;
        _timer.Stop();
        Log("auth coordinator stopped");
    }

    public bool IsRunning => _running;

    public AuthStatusSnapshot Snapshot() => new(
        _running,
        _busy,
        _devices.Length,
        _requestCount,
        _allowCount,
        _denyCount,
        _lastRequestAt,
        _lastImage,
        _lastAccess,
        _lastDecision,
        _lastRemember);

    private void PollOnce()
    {
        if (_busy) return;

        foreach (string device in _devices)
        {
            AuthRequest? request = AuthProtocol.Query(device, out string? error);
            if (error is not null)
                Log(error);
            if (request is null)
                continue;

            _busy = true;
            _timer.Stop();
            _requestCount++;
            _lastRequestAt = DateTime.Now;
            _lastImage = request.ImageName;
            _lastAccess = request.AccessText;
            try
            {
                Log(
                    $"pending id={request.Id} pid={request.ProcessId} " +
                    $"access={(request.IsWrite ? "write" : "read")} level={request.Level} " +
                    $"pending={request.PendingCount} image={request.ImageName} " +
                    $"device={request.DeviceLabel}");

                AuthChoice? choice;
                try
                {
                    choice = _prompt(request);
                }
                catch (Exception ex)
                {
                    Log($"prompt failed id={request.Id}: {ex.Message}");
                    choice = new AuthChoice(AuthDecision.Deny, false);
                }

                if (choice is null)
                {
                    choice = new AuthChoice(AuthDecision.Deny, false);
                    Log($"prompt closed for id={request.Id}; deny");
                }

                bool ok;
                try
                {
                    ok = AuthProtocol.Respond(
                        request.DevicePath, request.Id, choice.Decision, choice.Remember, out string? respondError);
                    if (!ok)
                        Log($"respond failed id={request.Id}: {respondError ?? "unknown error"}");
                }
                catch (Exception ex)
                {
                    ok = false;
                    Log($"respond threw id={request.Id}: {ex.Message}");
                }

                if (ok)
                {
                    if (choice.Decision == AuthDecision.Deny) _denyCount++;
                    else _allowCount++;
                    _lastDecision = choice.Decision switch
                    {
                        AuthDecision.ReadOnly => "允许只读",
                        AuthDecision.ReadWrite => "允许读写",
                        _ => "拒绝",
                    };
                    _lastRemember = choice.Remember;
                    Log(
                        $"responded id={request.Id} decision={choice.Decision} " +
                        $"remember={(choice.Remember ? 1 : 0)}");
                    try
                    {
                        _afterRespond?.Invoke(request, choice);
                    }
                    catch (Exception ex)
                    {
                        Log($"after-respond failed id={request.Id}: {ex.Message}");
                    }
                }
                else
                {
                    _lastDecision = "应答失败";
                    _lastRemember = false;
                }
            }
            finally
            {
                _busy = false;
                _timer.Start();
            }
            return;
        }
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
            // 日志失败不能阻断授权流程。
        }
    }
}
