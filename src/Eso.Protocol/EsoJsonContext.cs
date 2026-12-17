using System.Text.Json.Serialization;

namespace Eso.Core.Protocol;

/// <summary>
/// System.Text.Json 源生成上下文。使用它作为 TypeInfoResolver 后，
/// 宿主即使经过裁剪（trim）也能正确序列化协议消息。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(HelloDto))]
[JsonSerializable(typeof(ServerHelloDto))]
[JsonSerializable(typeof(ReadyDto))]
[JsonSerializable(typeof(UnlockRequest))]
[JsonSerializable(typeof(UnlockResultDto))]
[JsonSerializable(typeof(EntryInfoDto))]
[JsonSerializable(typeof(List<EntryInfoDto>))]
[JsonSerializable(typeof(ListResultDto))]
[JsonSerializable(typeof(PathRequest))]
[JsonSerializable(typeof(StatResultDto))]
[JsonSerializable(typeof(ReadResultDto))]
[JsonSerializable(typeof(WriteRequest))]
[JsonSerializable(typeof(CreateRequest))]
[JsonSerializable(typeof(DeleteRequest))]
[JsonSerializable(typeof(RenameRequest))]
[JsonSerializable(typeof(MaterializeResultDto))]
[JsonSerializable(typeof(SaveResultDto))]
[JsonSerializable(typeof(ImageMountResultDto))]
[JsonSerializable(typeof(SyncOverlayRequest))]
[JsonSerializable(typeof(SyncOverlayResultDto))]
[JsonSerializable(typeof(SimpleResultDto))]
[JsonSerializable(typeof(ErrorDto))]
[JsonSerializable(typeof(UiSpecDto))]
[JsonSerializable(typeof(UiWindowDto))]
[JsonSerializable(typeof(UiFieldDto))]
[JsonSerializable(typeof(UiOptionDto))]
[JsonSerializable(typeof(UiButtonDto))]
[JsonSerializable(typeof(UiSubmitRequest))]
[JsonSerializable(typeof(UiSubmitResultDto))]
[JsonSerializable(typeof(Dictionary<string, string>))]
public partial class EsoJsonContext : JsonSerializerContext
{
}
