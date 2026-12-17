using System.Text.Json;
using System.Text.Json.Serialization;

namespace Eso.Core.Protocol;

public static class EsoJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        TypeInfoResolver = EsoJsonContext.Default,
    };

    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    public static T Deserialize<T>(byte[] data)
    {
        var value = JsonSerializer.Deserialize<T>(data, Options);
        if (value is null) throw new EsoProtocolException("协议消息解析失败。");
        return value;
    }
}

public enum FrameType : ushort
{
    Unlock = 3,
    Unlocked = 4,
    List = 10,
    ListResult = 11,
    Stat = 12,
    StatResult = 13,
    Read = 14,
    ReadResult = 15,
    Write = 16,
    WriteResult = 17,
    Create = 18,
    CreateResult = 19,
    Delete = 20,
    DeleteResult = 21,
    Rename = 22,
    RenameResult = 23,
    Save = 24,
    SaveResult = 25,
    Materialize = 26,
    MaterializeResult = 27,
    Ping = 28,
    Pong = 29,
    Shutdown = 30,
    UiDescribe = 40,
    UiSpecResult = 41,
    UiSubmit = 42,
    UiSubmitResult = 43,
    SyncOverlay = 44,
    SyncOverlayResult = 45,
    RefreshImage = 46,
    RefreshImageResult = 47,
    Error = 99,
}

public sealed class HelloDto
{
    public string Proto { get; set; } = "eso-sc/1";
    public string Token { get; set; } = "";
    public string ClientNonce { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public string ClientVersion { get; set; } = "";
}

public sealed class ServerHelloDto
{
    public string Proto { get; set; } = "eso-sc/1";
    public string ServerNonce { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public string HostVersion { get; set; } = "";
    public string Proof { get; set; } = "";
}

public sealed class ReadyDto
{
    public int Port { get; set; }
    public string Pin { get; set; } = "";
    public int Pid { get; set; }
    public string Version { get; set; } = "";
}

public sealed class UnlockRequest
{
    public string Key { get; set; } = "";
    /// <summary>宿主自定义界面收集的字段；固定安全壳模式为空。</summary>
    public Dictionary<string, string>? Values { get; set; }
}

public sealed class UnlockResultDto
{
    public string Role { get; set; } = "read";
    public string VolumeId { get; set; } = "";
    public long PlainLength { get; set; }
    public int EntryCount { get; set; }
    public string HomePath { get; set; } = "";
    public string ContainerName { get; set; } = "";
    /// <summary>宿主物化后的卷根目录；仅用于本机“完整物化版”的可写直通挂载。</summary>
    public string VolumeRoot { get; set; } = "";
    /// <summary>"iso"（B/C 版）、"vhd" 或 "vhdx"（A 版）。</summary>
    public string PayloadKind { get; set; } = "iso";
    /// <summary>当前密钥 + 载荷类型是否真正允许写入；ISO 未启用写入层时即使写入密钥也为 false。</summary>
    public bool Writable { get; set; }
    /// <summary>ISO 载荷是否带 COW 写入层。</summary>
    public bool IsoWriteLayer { get; set; }
    /// <summary>A 版 VHD/VHDX 尚未格式化时为 true；用户需自行格式化为 NTFS/exFAT。</summary>
    public bool ImageNeedsFormat { get; set; }
    /// <summary>A 版明文 VHD/VHDX 路径（仅宿主本地使用）。</summary>
    public string ImagePath { get; set; } = "";
}

public sealed class ImageMountResultDto
{
    public string PayloadKind { get; set; } = "vhd";
    public string VolumeRoot { get; set; } = "";
    public string DriveLetter { get; set; } = "";
    public bool NeedsFormat { get; set; }
    public string Message { get; set; } = "";
}

public sealed class EntryInfoDto
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public bool IsDirectory { get; set; }
    public long Size { get; set; }
    public long Created { get; set; }
    public long Modified { get; set; }
    public long Accessed { get; set; }
    public int Attributes { get; set; }
}

public sealed class PathRequest
{
    public string Path { get; set; } = "";
}

public sealed class ListResultDto
{
    public string Path { get; set; } = "";
    public List<EntryInfoDto> Entries { get; set; } = new();
}

public sealed class StatResultDto
{
    public EntryInfoDto Entry { get; set; } = new();
}

public sealed class ReadResultDto
{
    public string Content { get; set; } = "";
}

public sealed class WriteRequest
{
    public string Path { get; set; } = "";
    public string Content { get; set; } = "";
    public bool Create { get; set; }
    public bool Overwrite { get; set; }
}

public sealed class CreateRequest
{
    public string Path { get; set; } = "";
    public bool IsDirectory { get; set; }
    public string? Content { get; set; }
    public bool Overwrite { get; set; }
}

public sealed class DeleteRequest
{
    public string Path { get; set; } = "";
    public bool Recursive { get; set; }
}

public sealed class RenameRequest
{
    public string Path { get; set; } = "";
    public string NewPath { get; set; } = "";
}

public sealed class MaterializeResultDto
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string ContentType { get; set; } = "application/octet-stream";
}

public sealed class SaveResultDto
{
    public long FileSize { get; set; }
    public long PlainLength { get; set; }
    public int EntryCount { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>把虚拟目录覆盖层同步进宿主卷。路径由 Studio 生成，宿主只读取该目录。</summary>
public sealed class SyncOverlayRequest
{
    public string OverlayPath { get; set; } = "";
}

public sealed class SyncOverlayResultDto
{
    public int Files { get; set; }
    public int Directories { get; set; }
    public int Deleted { get; set; }
    public string Message { get; set; } = "";
}

public sealed class SimpleResultDto
{
    public string Message { get; set; } = "";
}

public sealed class ErrorDto
{
    public string Code { get; set; } = "error";
    public string Message { get; set; } = "";
}

// ── 宿主声明的界面（UiSpec）────────────────────────────────────────────

public sealed class UiSpecDto
{
    public string Version { get; set; } = "eso-ui/1";
    /// <summary>safe = 客户端固定安全壳；host = 使用宿主声明的窗口。</summary>
    public string Mode { get; set; } = "safe";
    public string RiskNotice { get; set; } = "";
    public List<UiWindowDto> Windows { get; set; } = new();
}

public sealed class UiWindowDto
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<UiFieldDto> Fields { get; set; } = new();
    public List<UiButtonDto> Buttons { get; set; } = new();
}

public sealed class UiFieldDto
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>text / password / number / select / checkbox / readonly</summary>
    public string Type { get; set; } = "text";
    public string? Placeholder { get; set; }
    public bool Required { get; set; }
    public bool Sensitive { get; set; }
    public bool ReadOnly { get; set; }
    public string? Value { get; set; }
    public List<UiOptionDto> Options { get; set; } = new();
}

public sealed class UiOptionDto
{
    public string Value { get; set; } = "";
    public string Label { get; set; } = "";
}

public sealed class UiButtonDto
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>primary / secondary / danger</summary>
    public string Role { get; set; } = "secondary";
    public bool Default { get; set; }
    public bool Cancel { get; set; }
}

public sealed class UiSubmitRequest
{
    public string WindowId { get; set; } = "";
    public string ButtonId { get; set; } = "";
    public Dictionary<string, string> Values { get; set; } = new();
}

public sealed class UiSubmitResultDto
{
    public bool Accepted { get; set; } = true;
    public string Message { get; set; } = "";
}

public sealed class EsoProtocolException : Exception
{
    public EsoProtocolException(string message) : base(message) { }
    public EsoProtocolException(string message, Exception inner) : base(message, inner) { }
}

public sealed class EsoRemoteException : Exception
{
    public string Code { get; }
    public EsoRemoteException(string code, string message) : base(message) { Code = code; }
}
