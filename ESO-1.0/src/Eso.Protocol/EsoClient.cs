using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Eso.Core.Crypto;

namespace Eso.Core.Protocol;

/// <summary>
/// ESO 客户端：连接宿主进程的 TLS 服务，完成 ESO-SC/1 握手（ECDH + HKDF），
/// 之後所有请求都在加密帧中传输。密钥本身只在加密帧里出现。
/// </summary>
public sealed class EsoClient : IDisposable
{
    private readonly TcpClient _tcp;
    private readonly SslStream _ssl;
    private readonly byte[] _sendKey;
    private readonly byte[] _receiveKey;
    private readonly byte[] _sendNonce;
    private readonly byte[] _receiveNonce;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private uint _sendSequence = 1;
    private uint _readSequence = 1;
    private bool _disposed;

    public EsoKeyRole Role { get; private set; } = EsoKeyRole.None;
    public UnlockResultDto? Volume { get; private set; }
    public string HostVersion { get; private set; } = "";
    public bool IsWriteAllowed => Role == EsoKeyRole.Write;

    private EsoClient(TcpClient tcp, SslStream ssl, byte[] sendKey, byte[] receiveKey,
        byte[] sendNonce, byte[] receiveNonce, string hostVersion)
    {
        _tcp = tcp;
        _ssl = ssl;
        _sendKey = sendKey;
        _receiveKey = receiveKey;
        _sendNonce = sendNonce;
        _receiveNonce = receiveNonce;
        HostVersion = hostVersion;
    }

    public static async Task<EsoClient> ConnectAsync(string host, int port, string pinBase64, string token,
        string clientVersion, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var timeoutValue = timeout ?? TimeSpan.FromSeconds(15);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeoutValue);

        var tcp = new TcpClient();
        try
        {
            await tcp.ConnectAsync(host, port, linked.Token);
            tcp.NoDelay = true;
            var ssl = new SslStream(tcp.GetStream(), false);
            var expectedPin = Convert.FromBase64String(pinBase64);

            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "esohost.local",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    if (certificate is null) return false;
                    var actual = SHA256.HashData(certificate.GetRawCertData());
                    return CryptographicOperations.FixedTimeEquals(actual, expectedPin);
                },
            }, linked.Token);

            using var clientEcdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            var clientPublic = clientEcdh.ExportSubjectPublicKeyInfo();
            var clientNonce = RandomNumberGenerator.GetBytes(32);
            var hello = new HelloDto
            {
                Token = token,
                ClientNonce = Convert.ToBase64String(clientNonce),
                PublicKey = Convert.ToBase64String(clientPublic),
                ClientVersion = clientVersion,
            };
            await WriteLineAsync(ssl, EsoJson.Serialize(hello), linked.Token);

            var line = await ReadLineAsync(ssl, 16 * 1024, linked.Token);
            var serverHello = EsoJson.Deserialize<ServerHelloDto>(line);
            if (serverHello.Proto != "eso-sc/1") throw new EsoProtocolException("宿主协议版本不匹配。");

            var serverNonce = Convert.FromBase64String(serverHello.ServerNonce);
            var serverPublicBytes = Convert.FromBase64String(serverHello.PublicKey);
            using var serverEcdh = ECDiffieHellman.Create();
            serverEcdh.ImportSubjectPublicKeyInfo(serverPublicBytes, out _);
            var secret = clientEcdh.DeriveRawSecretAgreement(serverEcdh.PublicKey);

            using var sha = SHA256.Create();
            var salt = sha.ComputeHash(Concat(clientNonce, serverNonce));
            var sendKey = EsoCrypto.DeriveSessionKey(secret, salt, "ESO-SC/1/c2s");
            var receiveKey = EsoCrypto.DeriveSessionKey(secret, salt, "ESO-SC/1/s2c");
            var sendNonceBase = EsoCrypto.DeriveSessionKey(secret, salt, "ESO-SC/1/c2s-nonce", 8);
            var receiveNonceBase = EsoCrypto.DeriveSessionKey(secret, salt, "ESO-SC/1/s2c-nonce", 8);

            var proofData = Encoding.UTF8.GetBytes(
                "server-proof|" + Convert.ToBase64String(clientNonce) + "|" +
                Convert.ToBase64String(serverNonce) + "|" +
                Convert.ToBase64String(clientPublic) + "|" + Convert.ToBase64String(serverPublicBytes));
            using var hmac = new HMACSHA256(receiveKey);
            var expectedProof = hmac.ComputeHash(proofData);
            var actualProof = Convert.FromBase64String(serverHello.Proof);
            if (!CryptographicOperations.FixedTimeEquals(expectedProof, actualProof))
                throw new EsoProtocolException("宿主身份校验失败（握手证明不匹配）。");

            return new EsoClient(tcp, ssl, sendKey, receiveKey, sendNonceBase, receiveNonceBase, serverHello.HostVersion);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
    }

    public async Task<UiSpecDto> DescribeUiAsync(CancellationToken cancellationToken = default)
    {
        var payload = await RequestAsync(FrameType.UiDescribe, FrameType.UiSpecResult,
            new SimpleResultDto(), TimeSpan.FromSeconds(15), cancellationToken);
        return EsoJson.Deserialize<UiSpecDto>(payload);
    }

    public async Task SubmitUiAsync(UiWindowDto window, string buttonId, Dictionary<string, string> values,
        CancellationToken cancellationToken = default)
    {
        await RequestAsync(FrameType.UiSubmit, FrameType.UiSubmitResult,
            new UiSubmitRequest { WindowId = window.Id, ButtonId = buttonId, Values = values },
            TimeSpan.FromSeconds(20), cancellationToken);
    }

    public async Task<UnlockResultDto> UnlockAsync(string key, Dictionary<string, string>? values = null,
        CancellationToken cancellationToken = default)
    {
        var payload = await RequestAsync(FrameType.Unlock, FrameType.Unlocked,
            new UnlockRequest { Key = key, Values = values }, TimeSpan.FromSeconds(180), cancellationToken);
        var result = EsoJson.Deserialize<UnlockResultDto>(payload);
        Role = result.Role switch
        {
            "write" => EsoKeyRole.Write,
            "recovery" => EsoKeyRole.Recovery,
            _ => EsoKeyRole.Read,
        };
        Volume = result;
        return result;
    }

    public async Task<List<EntryInfoDto>> ListAsync(string path, CancellationToken cancellationToken = default)
    {
        var payload = await RequestAsync(FrameType.List, FrameType.ListResult,
            new PathRequest { Path = path }, TimeSpan.FromSeconds(20), cancellationToken);
        return EsoJson.Deserialize<ListResultDto>(payload).Entries;
    }

    public async Task<EntryInfoDto> StatAsync(string path, CancellationToken cancellationToken = default)
    {
        var payload = await RequestAsync(FrameType.Stat, FrameType.StatResult,
            new PathRequest { Path = path }, TimeSpan.FromSeconds(20), cancellationToken);
        return EsoJson.Deserialize<StatResultDto>(payload).Entry;
    }

    public async Task<byte[]> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        var payload = await RequestAsync(FrameType.Read, FrameType.ReadResult,
            new PathRequest { Path = path }, TimeSpan.FromSeconds(30), cancellationToken);
        return Convert.FromBase64String(EsoJson.Deserialize<ReadResultDto>(payload).Content);
    }

    public async Task WriteAsync(string path, byte[] content, CancellationToken cancellationToken = default)
    {
        await RequestAsync(FrameType.Write, FrameType.WriteResult,
            new WriteRequest
            {
                Path = path,
                Content = Convert.ToBase64String(content),
                Create = true,
                Overwrite = true,
            }, TimeSpan.FromSeconds(60), cancellationToken);
    }

    public async Task CreateFileAsync(string path, byte[] content, bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        await RequestAsync(FrameType.Create, FrameType.CreateResult,
            new CreateRequest
            {
                Path = path,
                IsDirectory = false,
                Content = Convert.ToBase64String(content),
                Overwrite = overwrite,
            }, TimeSpan.FromSeconds(60), cancellationToken);
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        await RequestAsync(FrameType.Create, FrameType.CreateResult,
            new CreateRequest { Path = path, IsDirectory = true },
            TimeSpan.FromSeconds(30), cancellationToken);
    }

    public async Task DeleteAsync(string path, bool recursive, CancellationToken cancellationToken = default)
    {
        await RequestAsync(FrameType.Delete, FrameType.DeleteResult,
            new DeleteRequest { Path = path, Recursive = recursive },
            TimeSpan.FromSeconds(60), cancellationToken);
    }

    public async Task RenameAsync(string path, string newPath, CancellationToken cancellationToken = default)
    {
        await RequestAsync(FrameType.Rename, FrameType.RenameResult,
            new RenameRequest { Path = path, NewPath = newPath },
            TimeSpan.FromSeconds(60), cancellationToken);
    }

    public async Task<MaterializeResultDto> MaterializeAsync(string path, CancellationToken cancellationToken = default)
    {
        var payload = await RequestAsync(FrameType.Materialize, FrameType.MaterializeResult,
            new PathRequest { Path = path }, TimeSpan.FromSeconds(120), cancellationToken);
        return EsoJson.Deserialize<MaterializeResultDto>(payload);
    }

    public async Task<SaveResultDto> SaveAsync(CancellationToken cancellationToken = default)
    {
        var payload = await RequestAsync(FrameType.Save, FrameType.SaveResult,
            new SimpleResultDto(), TimeSpan.FromMinutes(10), cancellationToken);
        return EsoJson.Deserialize<SaveResultDto>(payload);
    }

    public async Task<SyncOverlayResultDto> SyncOverlayAsync(string overlayPath, CancellationToken cancellationToken = default)
    {
        var payload = await RequestAsync(FrameType.SyncOverlay, FrameType.SyncOverlayResult,
            new SyncOverlayRequest { OverlayPath = overlayPath }, TimeSpan.FromMinutes(5), cancellationToken);
        return EsoJson.Deserialize<SyncOverlayResultDto>(payload);
    }

    public async Task<ImageMountResultDto> RefreshImageAsync(CancellationToken cancellationToken = default)
    {
        var payload = await RequestAsync(FrameType.RefreshImage, FrameType.RefreshImageResult,
            new SimpleResultDto(), TimeSpan.FromSeconds(30), cancellationToken);
        return EsoJson.Deserialize<ImageMountResultDto>(payload);
    }

    public async Task PingAsync(CancellationToken cancellationToken = default)
    {
        await RequestAsync(FrameType.Ping, FrameType.Pong, new SimpleResultDto(), TimeSpan.FromSeconds(10), cancellationToken);
    }

    private async Task<byte[]> RequestAsync(FrameType type, FrameType expected, object request,
        TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(EsoClient));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        await _gate.WaitAsync(linked.Token);
        try
        {
            uint sequence = _sendSequence++;
            var frame = FrameCodec.Seal(_sendKey, _sendNonce, sequence, type, 0, EsoJson.Serialize(request));
            await _ssl.WriteAsync(frame, linked.Token);
            await _ssl.FlushAsync(linked.Token);

            var response = await ReadFrameAsync(linked.Token);
            if (response.Type == FrameType.Error)
            {
                var error = EsoJson.Deserialize<ErrorDto>(response.Payload);
                throw new EsoRemoteException(error.Code, error.Message);
            }
            if (response.Type != expected)
                throw new EsoProtocolException($"响应类型不匹配（期望 {expected}，收到 {response.Type}）。");
            return response.Payload;
        }
        catch (IOException ex)
        {
            throw new EsoProtocolException("与宿主的连接已断开。", ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SecureFrame> ReadFrameAsync(CancellationToken cancellationToken)
    {
        var header = new byte[FrameCodec.HeaderLength];
        await _ssl.ReadExactlyAsync(header, cancellationToken);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
        if (length < EsoCrypto.TagSize || length > FrameCodec.MaxPayload)
            throw new EsoProtocolException("收到异常的帧长度。");
        var rest = new byte[length];
        await _ssl.ReadExactlyAsync(rest, cancellationToken);
        var frame = new byte[header.Length + rest.Length];
        header.CopyTo(frame, 0);
        rest.CopyTo(frame, header.Length);
        var opened = FrameCodec.Open(_receiveKey, _receiveNonce, _readSequence, frame);
        _readSequence++;
        return opened;
    }

    public async Task ShutdownAsync()
    {
        if (_disposed) return;
        try
        {
            uint sequence = _sendSequence++;
            var frame = FrameCodec.Seal(_sendKey, _sendNonce, sequence, FrameType.Shutdown, 0, Array.Empty<byte>());
            await _ssl.WriteAsync(frame);
            await _ssl.FlushAsync();
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _ssl.Dispose(); } catch { }
        try { _tcp.Dispose(); } catch { }
        _gate.Dispose();
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var result = new byte[a.Length + b.Length];
        a.CopyTo(result, 0);
        b.CopyTo(result, a.Length);
        return result;
    }

    private static async Task WriteLineAsync(SslStream stream, byte[] payload, CancellationToken cancellationToken)
    {
        await stream.WriteAsync(payload, cancellationToken);
        await stream.WriteAsync(new byte[] { (byte)'\n' }, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static async Task<byte[]> ReadLineAsync(SslStream stream, int maxBytes, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        var one = new byte[1];
        while (buffer.Length < maxBytes)
        {
            int read = await stream.ReadAsync(one, cancellationToken);
            if (read == 0) throw new EsoProtocolException("宿主在握手阶段关闭了连接。");
            if (one[0] == (byte)'\n') return buffer.ToArray();
            buffer.WriteByte(one[0]);
        }
        throw new EsoProtocolException("握手消息过长。");
    }
}
