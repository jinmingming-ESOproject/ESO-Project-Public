using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Eso.Core.Crypto;
using Eso.Core.Format;

namespace Eso.Studio.Services;

/// <summary>
/// 本地回环 API 端口：仅监听 127.0.0.1，不暴露到局域网。
/// 双因素：X-ESO-Api-Key（安装级 API 密钥）+ X-ESO-User-Key（容器用户密钥）。
/// 用户密钥决定本次请求的读写等级；只读/恢复密钥永远不能调用写接口。
/// </summary>
public sealed class EsoApiServer : IAsyncDisposable
{
    private readonly StudioSession _session;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private readonly string _apiKey;

    public int Port { get; }
    public string ApiKeyPath { get; }
    public string ApiKey => _apiKey;

    private EsoApiServer(StudioSession session, TcpListener listener, string apiKey, string apiKeyPath)
    {
        _session = session;
        _listener = listener;
        _apiKey = apiKey;
        ApiKeyPath = apiKeyPath;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public static EsoApiServer Start(StudioSession session, int preferredPort = 45800)
    {
        EsoStudioPaths.EnsureDataDirectory();
        var keyPath = EsoStudioPaths.ApiKeyFile;
        string apiKey = "";
        if (File.Exists(keyPath))
        {
            apiKey = File.ReadAllText(keyPath).Trim();
        }
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            apiKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            File.WriteAllText(keyPath, apiKey, new UTF8Encoding(false));
        }

        TcpListener? listener = null;
        for (int port = preferredPort; port < preferredPort + 12; port++)
        {
            try
            {
                var candidate = new TcpListener(IPAddress.Loopback, port);
                candidate.Start();
                listener = candidate;
                break;
            }
            catch (SocketException) { }
        }
        if (listener is null)
            throw new InvalidOperationException("本地 API 端口 45800–45811 都被占用。");
        return new EsoApiServer(session, listener, apiKey, keyPath);
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(cancellationToken); }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { break; }
            _ = Task.Run(() => HandleAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            client.NoDelay = true;
            await using var stream = client.GetStream();
            try
            {
                var request = await ReadRequestAsync(stream, cancellationToken);
                if (request is null) return;
                var response = await DispatchAsync(request, cancellationToken);
                await WriteResponseAsync(stream, response, cancellationToken);
            }
            catch (Exception ex)
            {
                try { await WriteResponseAsync(stream, Response.Plain(500, "api_error", ex.Message), cancellationToken); }
                catch { }
            }
        }
    }

    private async Task<Response> DispatchAsync(Request request, CancellationToken cancellationToken)
    {
        if (request.Method == "GET" && request.Path == "/health")
            return Response.Json(200, new { ok = true, service = "eso-api", port = Port });

        var apiKey = request.Header("x-eso-api-key");
        var userKey = request.Header("x-eso-user-key");
        if (string.IsNullOrEmpty(apiKey) || string.IsNullOrEmpty(userKey))
            return Response.Plain(401, "unauthorized", "需要 X-ESO-Api-Key 与 X-ESO-User-Key 两个请求头。");
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(apiKey), Encoding.UTF8.GetBytes(_apiKey)))
            return Response.Plain(401, "bad_api_key", "API 密钥不正确。");

        EsoKeyRole role;
        try
        {
            using var container = EsoContainer.Open(_session.ContainerPath);
            role = EsoCrypto.Unlock(container.Header, userKey).Role;
        }
        catch (Exception ex)
        {
            return Response.Plain(401, "bad_user_key", "用户密钥无法解锁当前容器：" + ex.Message);
        }

        bool canWrite = role == EsoKeyRole.Write;
        string path = request.Query("path") ?? "";
        switch (request.Method + " " + request.Path)
        {
            case "GET /v1/volume":
                return Response.Json(200, new
                {
                    role = role == EsoKeyRole.Write ? "write" : role == EsoKeyRole.Recovery ? "recovery" : "read",
                    writable = canWrite,
                    container = Path.GetFileName(_session.ContainerPath),
                    payloadKind = _session.Info.PayloadKind,
                    port = Port,
                });
            case "GET /v1/list":
                return Response.Json(200, new { entries = await _session.ListAsync(path) });
            case "GET /v1/read":
                if (string.IsNullOrEmpty(path)) return Response.Plain(400, "bad_request", "缺少 path。");
                return Response.Bytes(200, await _session.ReadAsync(path));
            case "PUT /v1/write":
                if (!canWrite) return Response.Plain(403, "read_only", "该用户密钥没有写入等级。");
                if (string.IsNullOrEmpty(path)) return Response.Plain(400, "bad_request", "缺少 path。");
                await _session.CreateFileAsync(path, request.Body, overwrite: true);
                return Response.Json(200, new { ok = true });
            case "POST /v1/mkdir":
                if (!canWrite) return Response.Plain(403, "read_only", "该用户密钥没有写入等级。");
                if (string.IsNullOrEmpty(path)) return Response.Plain(400, "bad_request", "缺少 path。");
                await _session.CreateDirectoryAsync(path);
                return Response.Json(200, new { ok = true });
            case "POST /v1/delete":
                if (!canWrite) return Response.Plain(403, "read_only", "该用户密钥没有写入等级。");
                if (string.IsNullOrEmpty(path)) return Response.Plain(400, "bad_request", "缺少 path。");
                await _session.DeleteAsync(path, string.Equals(request.Query("recursive"), "true", StringComparison.OrdinalIgnoreCase));
                return Response.Json(200, new { ok = true });
            case "POST /v1/save":
                if (!canWrite) return Response.Plain(403, "read_only", "该用户密钥没有写入等级。");
                return Response.Json(200, await _session.SaveAsync());
            default:
                return Response.Plain(404, "not_found", "未知接口。可用：/health、/v1/volume、/v1/list、/v1/read、/v1/write、/v1/mkdir、/v1/delete、/v1/save。");
        }
    }

    private static async Task<Request?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var headerBytes = new List<byte>(1024);
        var one = new byte[1];
        while (headerBytes.Count < 32 * 1024)
        {
            int read = await stream.ReadAsync(one, cancellationToken);
            if (read == 0) return null;
            headerBytes.Add(one[0]);
            int n = headerBytes.Count;
            if (n >= 4 && headerBytes[n - 4] == '\r' && headerBytes[n - 3] == '\n' &&
                headerBytes[n - 2] == '\r' && headerBytes[n - 1] == '\n')
                break;
        }

        var lines = Encoding.Latin1.GetString(headerBytes.ToArray())
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;
        var first = lines[0].Split(' ');
        if (first.Length < 3) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0) headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        int contentLength = 0;
        if (headers.TryGetValue("Content-Length", out var lengthText))
            int.TryParse(lengthText, out contentLength);
        contentLength = Math.Clamp(contentLength, 0, 64 * 1024 * 1024);
        var body = new byte[contentLength];
        int offset = 0;
        while (offset < contentLength)
        {
            int read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), cancellationToken);
            if (read == 0) break;
            offset += read;
        }
        if (offset != contentLength) body = body[..offset];

        var target = first[1];
        int q = target.IndexOf('?');
        var path = q >= 0 ? target[..q] : target;
        var query = q >= 0 ? target[(q + 1)..] : "";
        return new Request(first[0].ToUpperInvariant(), path, query, headers, body);
    }

    private static async Task WriteResponseAsync(NetworkStream stream, Response response, CancellationToken cancellationToken)
    {
        var head = $"HTTP/1.1 {response.Status} {response.Reason}\r\n" +
                   $"Content-Type: {response.ContentType}\r\n" +
                   $"Content-Length: {response.Body.Length}\r\n" +
                   "Connection: close\r\n" +
                   "Cache-Control: no-store\r\n\r\n";
        var headBytes = Encoding.UTF8.GetBytes(head);
        await stream.WriteAsync(headBytes, cancellationToken);
        if (response.Body.Length > 0)
            await stream.WriteAsync(response.Body, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        try { await _loop; } catch { }
        _cts.Dispose();
    }

    private sealed record Request(string Method, string Path, string QueryString,
        Dictionary<string, string> Headers, byte[] Body)
    {
        public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
        public string? Query(string name)
        {
            foreach (var pair in QueryString.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                var key = eq >= 0 ? pair[..eq] : pair;
                if (!string.Equals(Uri.UnescapeDataString(key), name, StringComparison.OrdinalIgnoreCase)) continue;
                return eq >= 0 ? Uri.UnescapeDataString(pair[(eq + 1)..]) : "";
            }
            return null;
        }
    }

    private sealed class Response
    {
        public required int Status { get; init; }
        public required string Reason { get; init; }
        public required string ContentType { get; init; }
        public required byte[] Body { get; init; }

        public static Response Json(int status, object value) => new()
        {
            Status = status,
            Reason = ReasonOf(status),
            ContentType = "application/json; charset=utf-8",
            Body = JsonSerializer.SerializeToUtf8Bytes(value,
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
        };

        public static Response Plain(int status, string code, string message) => new()
        {
            Status = status,
            Reason = ReasonOf(status),
            ContentType = "text/plain; charset=utf-8",
            Body = Encoding.UTF8.GetBytes(code + ": " + message),
        };

        public static Response Bytes(int status, byte[] body) => new()
        {
            Status = status,
            Reason = ReasonOf(status),
            ContentType = "application/octet-stream",
            Body = body,
        };

        private static string ReasonOf(int status) => status switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            500 => "Internal Server Error",
            _ => "OK",
        };
    }
}
