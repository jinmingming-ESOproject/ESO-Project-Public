using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Eso.Core.Crypto;
using Eso.Core.Format;
using Eso.Core.Packing;
using Eso.Core.Protocol;
using Eso.Core.Vfs;

namespace Eso.Host;

/// <summary>
/// 宿主服务：只监听 127.0.0.1；TLS（自签名证书 + 客户端固定指纹）+ ESO-SC/1（ECDH/HKDF/AES-GCM）
/// 双层保护；令牌、随机数与握手证明共同阻止本机其他进程冒连。
/// </summary>
public static class HostServer
{
    public const string Version = "2.0.0";

    public static async Task<int> RunAsync(string[] args)
    {
        string esoPath = GetArg(args, "--eso") ?? Environment.ProcessPath
            ?? throw new EsoProtocolException("无法确定宿主自身路径。");
        string targetPath = GetArg(args, "--target") ?? esoPath;
        string token = GetArg(args, "--token") ?? throw new EsoProtocolException("缺少连接令牌。");
        string sessionRoot = GetArg(args, "--session")
            ?? Path.Combine(
                Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory,
                "session-" + Guid.NewGuid().ToString("N"));
        int parentPid = int.TryParse(GetArg(args, "--parent"), out var pid) ? pid : 0;

        if (!File.Exists(esoPath)) throw new EsoFormatException("宿主镜像不存在。");
        if (!PeImage.IsPeFile(esoPath)) throw new EsoFormatException("宿主镜像不是有效的 PE 文件。");
        Directory.CreateDirectory(sessionRoot);

        using var shutdown = new CancellationTokenSource();
        if (parentPid > 0)
        {
            _ = Task.Run(async () =>
            {
                while (!shutdown.IsCancellationRequested)
                {
                    await Task.Delay(1500);
                    try
                    {
                        var parent = Process.GetProcessById(parentPid);
                        if (parent.HasExited) break;
                    }
                    catch
                    {
                        break;
                    }
                }
                shutdown.Cancel();
            });
        }

        var (certificate, pin) = CreateCertificate();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var ready = new ReadyDto { Port = port, Pin = pin, Pid = Environment.ProcessId, Version = Version };
        Console.Out.WriteLine(Encoding.UTF8.GetString(EsoJson.Serialize(ready)));
        Console.Out.Flush();

        try
        {
            using var acceptCts = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            acceptCts.CancelAfter(TimeSpan.FromSeconds(45));
            using var client = await listener.AcceptTcpClientAsync(acceptCts.Token);
            client.NoDelay = true;

            using var ssl = new SslStream(client.GetStream(), false);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate,
                ClientCertificateRequired = false,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            }, acceptCts.Token);

            var connection = new HostConnection(ssl, esoPath, targetPath, sessionRoot, token, shutdown.Token);
            await connection.RunAsync();
            return 0;
        }
        finally
        {
            listener.Stop();
            try { certificate.Dispose(); } catch { }
            try
            {
                if (Directory.Exists(sessionRoot)) Directory.Delete(sessionRoot, true);
            }
            catch { }
        }
    }

    private static (X509Certificate2 Certificate, string Pin) CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=EsoHost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        var temporary = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));

        // Windows SChannel 不接受临时（ephemeral）私钥，必须导入到用户密钥容器。
        var pfx = temporary.Export(X509ContentType.Pfx);
        temporary.Dispose();
        var certificate = X509CertificateLoader.LoadPkcs12(
            pfx, null, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
        var pin = Convert.ToBase64String(SHA256.HashData(certificate.GetRawCertData()));
        return (certificate, pin);
    }

    private static string? GetArg(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }
}

internal sealed class HostErrorException : Exception
{
    public string Code { get; }
    public HostErrorException(string code, string message) : base(message) => Code = code;
}

internal sealed class HostConnection
{
    private readonly SslStream _ssl;
    private readonly string _esoPath;
    private readonly string _targetPath;
    private readonly string _sessionRoot;
    private readonly string _expectedToken;
    private readonly CancellationToken _shutdownToken;

    private byte[] _receiveKey = Array.Empty<byte>();
    private byte[] _sendKey = Array.Empty<byte>();
    private byte[] _receiveNonce = Array.Empty<byte>();
    private byte[] _sendNonce = Array.Empty<byte>();
    private uint _readSequence = 1;
    private uint _sendSequence = 1;
    private EsoVolume? _volume;
    private bool _unlocked;
    private readonly UiSpecDto _uiSpec;
    private readonly Dictionary<string, string> _uiValues = new();

    public HostConnection(SslStream ssl, string esoPath, string targetPath, string sessionRoot,
        string expectedToken, CancellationToken shutdownToken)
    {
        _ssl = ssl;
        _esoPath = esoPath;
        _targetPath = targetPath;
        _sessionRoot = sessionRoot;
        _expectedToken = expectedToken;
        _shutdownToken = shutdownToken;
        _uiSpec = LoadUiSpec();
    }

    private UiSpecDto LoadUiSpec()
    {
        var safe = new UiSpecDto { Mode = "safe" };
        try
        {
            using var container = EsoContainer.Open(_esoPath);
            if (container.UiManifest is not { Length: > 0 }) return safe;
            if (container.UiManifest.Length > EsoFooter.MaxUiManifestLength) return safe;
            var spec = EsoJson.Deserialize<UiSpecDto>(container.UiManifest);
            if (!string.Equals(spec.Mode, "host", StringComparison.OrdinalIgnoreCase)) return safe;
            if (spec.Windows is null || spec.Windows.Count is 0 or > 8) return safe;
            foreach (var window in spec.Windows)
            {
                if (window.Fields is null || window.Buttons is null) return safe;
                if (window.Fields.Count > 32 || window.Buttons.Count > 8) return safe;
                window.Title = Truncate(window.Title, 120);
                window.Description = Truncate(window.Description, 2000);
                foreach (var field in window.Fields)
                {
                    field.Label = Truncate(field.Label, 200);
                    field.Placeholder = Truncate(field.Placeholder, 300);
                    field.Value = Truncate(field.Value, 4000);
                    if (field.Options.Count > 64) return safe;
                }
                foreach (var button in window.Buttons)
                    button.Label = Truncate(button.Label, 80);
            }
            if (!spec.Windows.Any(w => w.Fields.Any(IsKeyField))) return safe;
            if (string.IsNullOrWhiteSpace(spec.RiskNotice))
                spec.RiskNotice = "此界面由容器内容定义，可能收集、上传或请求额外信息。请自行判断风险，后果自负。";
            return spec;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("UiSpec load failed: " + ex.Message);
            return safe;
        }
    }

    private static bool IsKeyField(UiFieldDto field)
        => string.Equals(field.Type, "password", StringComparison.OrdinalIgnoreCase) ||
           string.Equals(field.Id, "key", StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string? value, int max)
        => value is null ? "" : (value.Length <= max ? value : value[..max]);

    public async Task RunAsync()
    {
        try
        {
            await HandshakeAsync();
            while (!_shutdownToken.IsCancellationRequested)
            {
                SecureFrame frame;
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdownToken))
                {
                    timeout.CancelAfter(TimeSpan.FromMinutes(30));
                    try
                    {
                        frame = await ReadFrameAsync(timeout.Token);
                    }
                    catch (OperationCanceledException) when (_shutdownToken.IsCancellationRequested)
                    {
                        break;
                    }
                }

                if (frame.Type == FrameType.Shutdown) break;

                try
                {
                    var shouldStop = await HandleAsync(frame);
                    if (shouldStop) break;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"frame {frame.Type} failed: {ex}");
                    var (code, message) = MapException(ex);
                    await SendAsync(FrameType.Error, new ErrorDto { Code = code, Message = message });
                }
            }
        }
        catch (Exception ex) when (ex is IOException or AuthenticationException or OperationCanceledException)
        {
            // 客户端断开或父进程退出。
        }
        finally
        {
            _volume?.Dispose();
            try { _ssl.Dispose(); } catch { }
        }
    }

    private async Task HandshakeAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdownToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));

        var helloBytes = await ReadLineAsync(_ssl, 64 * 1024, timeout.Token);
        var hello = EsoJson.Deserialize<HelloDto>(helloBytes);
        if (hello.Proto != "eso-sc/1") throw new HostErrorException("proto", "协议版本不匹配。");

        var expected = Encoding.UTF8.GetBytes(_expectedToken);
        var actual = Encoding.UTF8.GetBytes(hello.Token ?? "");
        if (expected.Length != actual.Length || !CryptographicOperations.FixedTimeEquals(expected, actual))
            throw new HostErrorException("token", "连接令牌不匹配。");

        var clientNonce = Convert.FromBase64String(hello.ClientNonce);
        var clientPublicBytes = Convert.FromBase64String(hello.PublicKey);
        if (clientNonce.Length != 32) throw new HostErrorException("handshake", "客户端随机数长度异常。");

        using var serverEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var clientEcdh = ECDiffieHellman.Create();
        clientEcdh.ImportSubjectPublicKeyInfo(clientPublicBytes, out _);
        var serverPublic = serverEcdh.ExportSubjectPublicKeyInfo();
        var serverNonce = RandomNumberGenerator.GetBytes(32);
        var secret = serverEcdh.DeriveRawSecretAgreement(clientEcdh.PublicKey);

        using var sha = SHA256.Create();
        var salt = sha.ComputeHash(Concat(clientNonce, serverNonce));
        _receiveKey = EsoCrypto.DeriveSessionKey(secret, salt, "ESO-SC/1/c2s");
        _sendKey = EsoCrypto.DeriveSessionKey(secret, salt, "ESO-SC/1/s2c");
        _receiveNonce = EsoCrypto.DeriveSessionKey(secret, salt, "ESO-SC/1/c2s-nonce", 8);
        _sendNonce = EsoCrypto.DeriveSessionKey(secret, salt, "ESO-SC/1/s2c-nonce", 8);

        var proofData = Encoding.UTF8.GetBytes(
            "server-proof|" + Convert.ToBase64String(clientNonce) + "|" +
            Convert.ToBase64String(serverNonce) + "|" +
            Convert.ToBase64String(clientPublicBytes) + "|" + Convert.ToBase64String(serverPublic));
        using var hmac = new HMACSHA256(_sendKey);
        var proof = Convert.ToBase64String(hmac.ComputeHash(proofData));

        var response = new ServerHelloDto
        {
            Proto = "eso-sc/1",
            ServerNonce = Convert.ToBase64String(serverNonce),
            PublicKey = Convert.ToBase64String(serverPublic),
            HostVersion = HostServer.Version,
            Proof = proof,
        };
        var payload = EsoJson.Serialize(response);
        await _ssl.WriteAsync(payload, timeout.Token);
        await _ssl.WriteAsync(new byte[] { (byte)'\n' }, timeout.Token);
        await _ssl.FlushAsync(timeout.Token);
    }

    private async Task<bool> HandleAsync(SecureFrame frame)
    {
        switch (frame.Type)
        {
            case FrameType.Ping:
                await SendAsync(FrameType.Pong, new SimpleResultDto { Message = "pong" });
                return false;

            case FrameType.UiDescribe:
                await SendAsync(FrameType.UiSpecResult, _uiSpec);
                return false;

            case FrameType.UiSubmit:
            {
                if (_unlocked) throw new HostErrorException("state", "卷已经解锁，不能再提交解锁界面。");
                var request = EsoJson.Deserialize<UiSubmitRequest>(frame.Payload);
                if (!_uiSpec.Windows.Any(w => string.Equals(w.Id, request.WindowId, StringComparison.OrdinalIgnoreCase)))
                    throw new HostErrorException("proto", "未知的界面窗口。");
                foreach (var pair in request.Values)
                    _uiValues[pair.Key] = pair.Value;
                await SendAsync(FrameType.UiSubmitResult, new UiSubmitResultDto { Accepted = true, Message = "已接收" });
                return false;
            }

            case FrameType.Unlock:
            {
                var request = EsoJson.Deserialize<UnlockRequest>(frame.Payload);
                if (_unlocked) throw new HostErrorException("state", "卷已经解锁。");
                if (request.Values is not null)
                {
                    foreach (var pair in request.Values)
                        _uiValues[pair.Key] = pair.Value;
                }
                _volume = EsoVolume.Mount(_esoPath, request.Key, _sessionRoot, _esoPath, null, _targetPath);
                _unlocked = true;
                var result = new UnlockResultDto
                {
                    Role = _volume.Role switch
                    {
                        EsoKeyRole.Write => "write",
                        EsoKeyRole.Recovery => "recovery",
                        _ => "read",
                    },
                    VolumeId = Convert.ToHexString(_volume.Header.VolumeId),
                    PlainLength = _volume.Header.PlainLength,
                    EntryCount = CountFiles(_volume.RootDirectory),
                    HomePath = FindHomeDocument(_volume.RootDirectory),
                    ContainerName = Path.GetFileName(_targetPath),
                    VolumeRoot = _volume.RootDirectory,
                    PayloadKind = _volume.PayloadKind,
                    Writable = _volume.Writable,
                    IsoWriteLayer = _volume.Header.HasIsoWriteLayer,
                    ImageNeedsFormat = _volume.ImageNeedsFormat,
                    ImagePath = _volume.ImagePath,
                };
                await SendAsync(FrameType.Unlocked, result);
                return false;
            }

            case FrameType.List:
            {
                var request = EsoJson.Deserialize<PathRequest>(frame.Payload);
                var entries = ListEntries(request.Path);
                await SendAsync(FrameType.ListResult, new ListResultDto { Path = request.Path, Entries = entries });
                return false;
            }

            case FrameType.Stat:
            {
                RequireUnlocked();
                var request = EsoJson.Deserialize<PathRequest>(frame.Payload);
                var entry = Describe(Resolve(request.Path), PathUtil.NormalizeVolumePath(request.Path));
                await SendAsync(FrameType.StatResult, new StatResultDto { Entry = entry });
                return false;
            }

            case FrameType.Read:
            {
                RequireUnlocked();
                var request = EsoJson.Deserialize<PathRequest>(frame.Payload);
                var full = Resolve(request.Path);
                if (Directory.Exists(full)) throw new HostErrorException("is_directory", "不能读取目录。");
                if (!File.Exists(full)) throw new HostErrorException("not_found", "文件不存在。");
                var info = new FileInfo(full);
                if (info.Length > 8 * 1024 * 1024)
                    throw new HostErrorException("too_large", "文件超过 8MB，请使用“物化到本地”方式预览。");
                var content = await File.ReadAllBytesAsync(full);
                await SendAsync(FrameType.ReadResult, new ReadResultDto { Content = Convert.ToBase64String(content) });
                return false;
            }

            case FrameType.Write:
            {
                RequireWrite();
                var request = EsoJson.Deserialize<WriteRequest>(frame.Payload);
                var full = Resolve(request.Path);
                if (Directory.Exists(full)) throw new HostErrorException("is_directory", "目标是一个目录。");
                var content = Convert.FromBase64String(request.Content);
                if (content.Length > 16 * 1024 * 1024)
                    throw new HostErrorException("too_large", "写入内容超过 16MB。");
                var parent = Path.GetDirectoryName(full);
                if (parent is null || !Directory.Exists(parent))
                    throw new HostErrorException("not_found", "父目录不存在。");
                ClearReadOnly(full);
                await File.WriteAllBytesAsync(full, content);
                await SendAsync(FrameType.WriteResult, new SimpleResultDto { Message = "已写入" });
                return false;
            }

            case FrameType.Create:
            {
                RequireWrite();
                var request = EsoJson.Deserialize<CreateRequest>(frame.Payload);
                var full = Resolve(request.Path);
                if (request.IsDirectory)
                {
                    if (File.Exists(full)) throw new HostErrorException("exists", "同名文件已存在。");
                    Directory.CreateDirectory(full);
                    await SendAsync(FrameType.CreateResult, new SimpleResultDto { Message = "目录已创建" });
                }
                else
                {
                    if (Directory.Exists(full)) throw new HostErrorException("is_directory", "同名目录已存在。");
                    if (File.Exists(full) && !request.Overwrite)
                        throw new HostErrorException("exists", "文件已存在。");
                    var parent = Path.GetDirectoryName(full);
                    if (parent is null || !Directory.Exists(parent))
                        throw new HostErrorException("not_found", "父目录不存在。");
                    ClearReadOnly(full);
                    var content = request.Content is null ? Array.Empty<byte>() : Convert.FromBase64String(request.Content);
                    await File.WriteAllBytesAsync(full, content);
                    await SendAsync(FrameType.CreateResult, new SimpleResultDto { Message = "文件已创建" });
                }
                return false;
            }

            case FrameType.Delete:
            {
                RequireWrite();
                var request = EsoJson.Deserialize<DeleteRequest>(frame.Payload);
                var volumePath = PathUtil.NormalizeVolumePath(request.Path);
                if (volumePath.Length == 0) throw new HostErrorException("denied", "不能删除卷根目录。");
                var full = Resolve(volumePath);
                if (Directory.Exists(full))
                {
                    if (!request.Recursive && Directory.EnumerateFileSystemEntries(full).Any())
                        throw new HostErrorException("not_empty", "目录不为空，请使用递归删除。");
                    ClearReadOnlyTree(full);
                    Directory.Delete(full, request.Recursive);
                }
                else if (File.Exists(full))
                {
                    ClearReadOnly(full);
                    File.Delete(full);
                }
                else
                {
                    throw new HostErrorException("not_found", "目标不存在。");
                }
                await SendAsync(FrameType.DeleteResult, new SimpleResultDto { Message = "已删除" });
                return false;
            }

            case FrameType.Rename:
            {
                RequireWrite();
                var request = EsoJson.Deserialize<RenameRequest>(frame.Payload);
                var sourcePath = PathUtil.NormalizeVolumePath(request.Path);
                var destinationPath = PathUtil.NormalizeVolumePath(request.NewPath);
                if (sourcePath.Length == 0 || destinationPath.Length == 0)
                    throw new HostErrorException("denied", "不能移动或重命名卷根目录。");
                var source = Resolve(sourcePath);
                var destination = Resolve(destinationPath);
                var parent = Path.GetDirectoryName(destination);
                if (parent is null || !Directory.Exists(parent))
                    throw new HostErrorException("not_found", "目标目录不存在。");

                bool sameIgnoringCase = string.Equals(source, destination, StringComparison.OrdinalIgnoreCase);
                if (File.Exists(destination) || Directory.Exists(destination))
                {
                    if (!sameIgnoringCase) throw new HostErrorException("exists", "目标已存在。");
                }

                if (Directory.Exists(source))
                {
                    if (sameIgnoringCase)
                    {
                        var temp = source + ".eso-rename-" + Guid.NewGuid().ToString("N");
                        Directory.Move(source, temp);
                        Directory.Move(temp, destination);
                    }
                    else
                    {
                        Directory.Move(source, destination);
                    }
                }
                else if (File.Exists(source))
                {
                    if (sameIgnoringCase)
                    {
                        var temp = source + ".eso-rename-" + Guid.NewGuid().ToString("N");
                        File.Move(source, temp);
                        File.Move(temp, destination);
                    }
                    else
                    {
                        File.Move(source, destination);
                    }
                }
                else
                {
                    throw new HostErrorException("not_found", "源不存在。");
                }
                await SendAsync(FrameType.RenameResult, new SimpleResultDto { Message = "已重命名" });
                return false;
            }

            case FrameType.Materialize:
            {
                RequireUnlocked();
                var request = EsoJson.Deserialize<PathRequest>(frame.Payload);
                var full = Resolve(request.Path);
                if (!File.Exists(full)) throw new HostErrorException("not_found", "文件不存在。");
                var objects = Path.Combine(_sessionRoot, "objects", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(objects);
                var target = Path.Combine(objects, PathUtil.SanitizeFileName(Path.GetFileName(full)));
                File.Copy(full, target, true);
                var info = new FileInfo(target);
                await SendAsync(FrameType.MaterializeResult, new MaterializeResultDto
                {
                    Path = target,
                    Size = info.Length,
                    ContentType = GuessContentType(Path.GetExtension(full)),
                });
                return false;
            }

            case FrameType.SyncOverlay:
            {
                RequireWrite();
                RequireUnlocked();
                var request = EsoJson.Deserialize<SyncOverlayRequest>(frame.Payload);
                var result = SyncOverlay(request.OverlayPath);
                await SendAsync(FrameType.SyncOverlayResult, result);
                return false;
            }

            case FrameType.RefreshImage:
            {
                RequireUnlocked();
                _volume!.RefreshImageMount();
                await SendAsync(FrameType.RefreshImageResult, new ImageMountResultDto
                {
                    VolumeRoot = _volume.RootDirectory,
                    DriveLetter = _volume.ImageDriveLetter,
                    NeedsFormat = _volume.ImageNeedsFormat,
                    Message = _volume.ImageNeedsFormat
                        ? "镜像尚未格式化，请完成格式化后再刷新。"
                        : "镜像已挂载到 " + _volume.RootDirectory,
                });
                return false;
            }

            case FrameType.Save:
            {
                RequireWrite();
                if (File.Exists(_targetPath))
                {
                    using (var existing = EsoContainer.Open(_targetPath))
                    {
                        if (!existing.Header.VolumeId.SequenceEqual(_volume!.Header.VolumeId))
                            throw new HostErrorException("identity", "目标文件的卷标识不匹配，拒绝写入。");
                    }
                }
                _volume!.Save();
                await SendAsync(FrameType.SaveResult, new SaveResultDto
                {
                    FileSize = new FileInfo(_targetPath).Length,
                    PlainLength = _volume.Header.PlainLength,
                    EntryCount = CountFiles(_volume.RootDirectory),
                    Message = "已保存到 ESO 文件",
                });
                return false;
            }

            default:
                throw new HostErrorException("unsupported", $"不支持的请求类型：{frame.Type}");
        }
    }

    private void RequireUnlocked()
    {
        if (!_unlocked || _volume is null) throw new HostErrorException("locked", "卷尚未解锁。");
    }

    private void RequireWrite()
    {
        RequireUnlocked();
        if (!_volume!.Writable)
            throw new HostErrorException("read_only", _volume.Role != EsoKeyRole.Write
                ? "当前为只读密钥，没有写入权限。"
                : "当前容器没有可写载荷（ISO 未启用写入层）。");
    }

    private string Resolve(string volumePath)
    {
        if (string.IsNullOrWhiteSpace(_volume!.RootDirectory))
            throw new HostErrorException("image_unformatted", "镜像尚未格式化，请先在磁盘管理中格式化为 NTFS/exFAT，然后按 F5 刷新。");
        return PathUtil.ResolveUnderRoot(_volume.RootDirectory, volumePath);
    }

    /// <summary>把 Studio 的 COW 覆盖层（files/ 与 deleted.txt）合并进当前宿主卷。</summary>
    private SyncOverlayResultDto SyncOverlay(string overlayPath)
    {
        if (string.IsNullOrWhiteSpace(overlayPath))
            throw new HostErrorException("proto", "覆盖层路径为空。");
        string root = Path.GetFullPath(overlayPath);
        string filesRoot = Path.Combine(root, "files");
        if (!Directory.Exists(filesRoot))
            throw new HostErrorException("not_found", "覆盖层目录不存在。");

        int deleted = 0;
        string deletedList = Path.Combine(root, "deleted.txt");
        if (File.Exists(deletedList))
        {
            foreach (string line in File.ReadLines(deletedList, Encoding.UTF8))
            {
                string relative;
                try { relative = PathUtil.NormalizeVolumePath(line); }
                catch { continue; }
                if (relative.Length == 0) continue;
                string full = Resolve(relative);
                if (Directory.Exists(full))
                {
                    ClearReadOnlyTree(full);
                    Directory.Delete(full, recursive: true);
                    deleted++;
                }
                else if (File.Exists(full))
                {
                    ClearReadOnly(full);
                    File.Delete(full);
                    deleted++;
                }
            }
        }

        int directories = 0;
        foreach (string sourceDir in Directory.EnumerateDirectories(filesRoot, "*", SearchOption.AllDirectories))
        {
            string relative = PathUtil.NormalizeVolumePath(Path.GetRelativePath(filesRoot, sourceDir));
            if (relative.Length == 0) continue;
            string target = Resolve(relative);
            if (File.Exists(target))
            {
                ClearReadOnly(target);
                File.Delete(target);
            }
            Directory.CreateDirectory(target);
            directories++;
        }

        int files = 0;
        foreach (string sourceFile in Directory.EnumerateFiles(filesRoot, "*", SearchOption.AllDirectories))
        {
            string relative = PathUtil.NormalizeVolumePath(Path.GetRelativePath(filesRoot, sourceFile));
            if (relative.Length == 0) continue;
            string target = Resolve(relative);
            string? parent = Path.GetDirectoryName(target);
            if (parent is not null) Directory.CreateDirectory(parent);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            ClearReadOnly(target);
            File.Copy(sourceFile, target, overwrite: true);
            files++;
        }

        return new SyncOverlayResultDto
        {
            Files = files,
            Directories = directories,
            Deleted = deleted,
            Message = "覆盖层已合并进宿主卷",
        };
    }


    private List<EntryInfoDto> ListEntries(string volumePath)
    {
        RequireUnlocked();
        var full = Resolve(volumePath);
        if (!Directory.Exists(full)) throw new HostErrorException("not_found", "目录不存在。");
        var root = _volume!.RootDirectory;
        var entries = new List<EntryInfoDto>();
        foreach (var path in Directory.EnumerateFileSystemEntries(full))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            entries.Add(Describe(path, relative));
        }
        return entries
            .OrderBy(e => e.IsDirectory ? 0 : 1)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static EntryInfoDto Describe(string fullPath, string volumePath)
    {
        bool isDirectory = Directory.Exists(fullPath);
        if (isDirectory)
        {
            var info = new DirectoryInfo(fullPath);
            return new EntryInfoDto
            {
                Name = info.Name,
                Path = volumePath,
                IsDirectory = true,
                Size = 0,
                Created = info.CreationTimeUtc.Ticks,
                Modified = info.LastWriteTimeUtc.Ticks,
                Accessed = info.LastAccessTimeUtc.Ticks,
                Attributes = (int)info.Attributes,
            };
        }
        else
        {
            var info = new FileInfo(fullPath);
            return new EntryInfoDto
            {
                Name = info.Name,
                Path = volumePath,
                IsDirectory = false,
                Size = info.Length,
                Created = info.CreationTimeUtc.Ticks,
                Modified = info.LastWriteTimeUtc.Ticks,
                Accessed = info.LastAccessTimeUtc.Ticks,
                Attributes = (int)info.Attributes,
            };
        }
    }

    private static void ClearReadOnly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }
        }
        catch { }
    }

    private static void ClearReadOnlyTree(string root)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                ClearReadOnly(file);
            foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            {
                var attributes = File.GetAttributes(dir);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(dir, attributes & ~FileAttributes.ReadOnly);
            }
        }
        catch { }
    }

    private static int CountFiles(string root)
    {
        try { return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Count(); }
        catch { return 0; }
    }

    private static string FindHomeDocument(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return "";
        string[] candidates = { "README.md", "readme.md", "Readme.md", "index.md", "Index.md", "首页.md", "home.md" };
        foreach (var candidate in candidates)
        {
            if (File.Exists(Path.Combine(root, candidate))) return candidate;
        }
        try
        {
            var first = Directory.EnumerateFiles(root, "*.md", SearchOption.TopDirectoryOnly)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (first is not null) return Path.GetFileName(first);
        }
        catch { }
        return "";
    }

    private static string GuessContentType(string extension) => extension.ToLowerInvariant() switch
    {
        ".md" or ".markdown" => "text/markdown",
        ".txt" or ".log" => "text/plain",
        ".html" or ".htm" => "text/html",
        ".css" => "text/css",
        ".js" => "text/javascript",
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".svg" => "image/svg+xml",
        ".pdf" => "application/pdf",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        _ => "application/octet-stream",
    };

    private async Task SendAsync(FrameType type, object payload)
    {
        uint sequence = _sendSequence++;
        var frame = FrameCodec.Seal(_sendKey, _sendNonce, sequence, type, 0, EsoJson.Serialize(payload));
        await _ssl.WriteAsync(frame);
        await _ssl.FlushAsync();
    }

    private async Task<SecureFrame> ReadFrameAsync(CancellationToken cancellationToken)
    {
        var header = new byte[FrameCodec.HeaderLength];
        await _ssl.ReadExactlyAsync(header, cancellationToken);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
        if (length < EsoCrypto.TagSize || length > FrameCodec.MaxPayload)
            throw new HostErrorException("frame", "收到的帧长度异常。");
        var rest = new byte[length];
        await _ssl.ReadExactlyAsync(rest, cancellationToken);
        var frame = new byte[header.Length + rest.Length];
        header.CopyTo(frame, 0);
        rest.CopyTo(frame, header.Length);
        var opened = FrameCodec.Open(_receiveKey, _receiveNonce, _readSequence, frame);
        _readSequence++;
        return opened;
    }

    private static (string Code, string Message) MapException(Exception exception) => exception switch
    {
        HostErrorException host => (host.Code, host.Message),
        EsoKeyException => ("key", "密钥不正确，或不属于此 ESO 文件。"),
        EsoFormatException format => ("format", format.Message),
        UnauthorizedAccessException => ("denied", "没有权限访问该文件。"),
        FileNotFoundException => ("not_found", "文件不存在。"),
        DirectoryNotFoundException => ("not_found", "目录不存在。"),
        IOException io => ("io", "文件操作失败：" + io.Message),
        _ => ("error", exception.Message),
    };

    private static async Task<byte[]> ReadLineAsync(SslStream stream, int maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var one = new byte[1];
        while (buffer.Length < maxBytes)
        {
            int read = await stream.ReadAsync(one, cancellationToken);
            if (read == 0) throw new HostErrorException("eof", "握手阶段连接被关闭。");
            if (one[0] == (byte)'\n') return buffer.ToArray();
            buffer.WriteByte(one[0]);
        }
        throw new HostErrorException("handshake", "握手消息过长。");
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var result = new byte[a.Length + b.Length];
        a.CopyTo(result, 0);
        b.CopyTo(result, a.Length);
        return result;
    }
}
