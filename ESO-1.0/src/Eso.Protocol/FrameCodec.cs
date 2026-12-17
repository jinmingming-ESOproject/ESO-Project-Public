using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Eso.Core.Crypto;

namespace Eso.Core.Protocol;

public readonly record struct SecureFrame(FrameType Type, ushort Flags, uint Sequence, byte[] Payload);

/// <summary>
/// ESO-SC/1 帧格式：16 字节头（magic/版本/类型/标志/序号/长度）+ AES-256-GCM 密文。
/// 序号单调递增，重复或跳号会被拒绝，防止重放。
/// </summary>
public static class FrameCodec
{
    public const int HeaderLength = 16;
    public const uint MaxPayload = 48 * 1024 * 1024;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("ESOF");

    public static byte[] Seal(byte[] key, byte[] nonceBase, uint sequence, FrameType type, ushort flags, byte[] payload)
    {
        var header = new byte[HeaderLength];
        Magic.CopyTo(header, 0);
        header[4] = 1;
        header[5] = (byte)type;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)(payload.Length + EsoCrypto.TagSize));

        var nonce = new byte[EsoCrypto.NonceSize];
        Buffer.BlockCopy(nonceBase, 0, nonce, 0, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(nonce.AsSpan(8), sequence);

        var cipher = new byte[payload.Length + EsoCrypto.TagSize];
        using var aes = new AesGcm(key, EsoCrypto.TagSize);
        aes.Encrypt(nonce, payload, cipher.AsSpan(0, payload.Length), cipher.AsSpan(payload.Length, EsoCrypto.TagSize), header);

        var frame = new byte[HeaderLength + cipher.Length];
        header.CopyTo(frame, 0);
        cipher.CopyTo(frame, HeaderLength);
        return frame;
    }

    public static SecureFrame Open(byte[] key, byte[] nonceBase, uint expectedSequence, ReadOnlySpan<byte> frame)
    {
        if (frame.Length < HeaderLength + EsoCrypto.TagSize)
            throw new EsoProtocolException("帧长度不足。");
        if (!frame[..4].SequenceEqual(Magic) || frame[4] != 1)
            throw new EsoProtocolException("帧头无效。");

        var type = (FrameType)frame[5];
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(frame[6..]);
        uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(frame[8..]);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(frame[12..]);
        if (length > MaxPayload || length != frame.Length - HeaderLength)
            throw new EsoProtocolException("帧长度异常。");
        if (sequence != expectedSequence)
            throw new EsoProtocolException($"帧序号错误（期望 {expectedSequence}，收到 {sequence}）。");

        int payloadLength = (int)length - EsoCrypto.TagSize;
        var nonce = new byte[EsoCrypto.NonceSize];
        Buffer.BlockCopy(nonceBase, 0, nonce, 0, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(nonce.AsSpan(8), sequence);

        var payload = new byte[payloadLength];
        var header = frame[..HeaderLength].ToArray();
        using var aes = new AesGcm(key, EsoCrypto.TagSize);
        aes.Decrypt(nonce, frame.Slice(HeaderLength, payloadLength), frame.Slice(HeaderLength + payloadLength, EsoCrypto.TagSize),
            payload, header);
        return new SecureFrame(type, flags, sequence, payload);
    }
}
