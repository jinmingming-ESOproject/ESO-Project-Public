using System.Buffers.Binary;
using System.Text;

namespace Eso.Core.Format;

/// <summary>
/// .eso 文件末尾 32 字节定位器。它使宿主无需解析 PE 覆盖层即可找到载荷，
/// 同时保证 .NET 单文件宿主自身的打包清单不被破坏。
/// </summary>
public sealed class EsoFooter
{
    public const int Size = 32;
    public const int MaxUiManifestLength = 64 * 1024;
    public const string MagicValue = "ESOFTR01";
    private const int SearchWindow = 256 * 1024;

    public long PayloadOffset { get; set; }
    public long PayloadLength { get; set; }
    public int UiManifestLength { get; set; }
    public long UiManifestOffset { get; set; }

    public byte[] ToBytes()
    {
        var buffer = new byte[Size];
        Encoding.ASCII.GetBytes(MagicValue, 0, 8, buffer, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10), 0);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(12), PayloadOffset);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(20), PayloadLength);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(28), (uint)UiManifestLength);
        return buffer;
    }

    /// <summary>
    /// 从文件末尾向前寻找定位器。旧格式定位器在文件最后 32 字节；
    /// 新格式允许在定位器之后追加一段明文界面清单，因此不能只读最后 32 字节。
    /// </summary>
    public static EsoFooter? TryRead(Stream stream, long fileLength)
    {
        if (fileLength < Size) return null;
        int window = (int)Math.Min(fileLength, SearchWindow);
        stream.Seek(fileLength - window, SeekOrigin.Begin);
        var buffer = new byte[window];
        stream.ReadExactly(buffer, 0, buffer.Length);

        for (int at = buffer.Length - Size; at >= 0; at--)
        {
            if (!buffer.AsSpan(at, 8).SequenceEqual(Encoding.ASCII.GetBytes(MagicValue))) continue;
            var version = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(at + 8));
            if (version != 1) continue;

            var footer = new EsoFooter
            {
                PayloadOffset = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(at + 12)),
                PayloadLength = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(at + 20)),
                UiManifestLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at + 28)),
            };
            if (footer.PayloadOffset < 0 || footer.PayloadLength <= 0) continue;
            if (footer.UiManifestLength < 0 || footer.UiManifestLength > MaxUiManifestLength) continue;

            long footerStart = fileLength - window + at;
            long manifestStart = footerStart + Size;
            if (manifestStart + footer.UiManifestLength != fileLength) continue;
            if (footer.PayloadOffset + footer.PayloadLength + Size + footer.UiManifestLength != fileLength) continue;

            footer.UiManifestOffset = manifestStart;
            return footer;
        }
        return null;
    }
}
