using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Eso.Core.Format;

/// <summary>
/// ESO 载荷头（320 字节，小端）。位于 .eso 文件尾部定位器指向的载荷起点。
/// 头中只保存盐、迭代次数、两类密钥的校验值和被包裹的数据密钥（DEK），
/// 不保存明文密钥，也不保存明文 ISO。
/// </summary>
public sealed class EsoHeader
{
    public const int Size = 320;
    public const string MagicValue = "ESO1";
    public const uint DefaultChunkSize = 64 * 1024;
    public const uint DefaultIterations = 120_000;
    public const int ChunkTableEntrySize = 16;
    /// <summary>载荷是 VHD 虚拟磁盘镜像（旧 A 版）。</summary>
    public const uint FlagVhdPayload = 0x00000002;
    /// <summary>载荷是 VHDX 虚拟磁盘镜像（可持久化、最大 64TB）。</summary>
    public const uint FlagVhdxPayload = 0x00000004;
    /// <summary>ISO 载荷带 COW 写入层；未设置时即使持写入密钥也只能只读浏览。</summary>
    public const uint FlagIsoWriteLayer = 0x00000008;
    /// <summary>头部之前存在 128 字节恢复密钥扩展块。</summary>
    public const uint FlagHasRecovery = 0x00000010;
    /// <summary>ISO 载荷由流式写入器生成（创建时未把整卷常驻内存）。</summary>
    public const uint FlagIsoStreaming = 0x00000020;

    public bool IsVhdPayload => (Flags & FlagVhdPayload) != 0;
    public bool IsVhdxPayload => (Flags & FlagVhdxPayload) != 0;
    public bool IsImagePayload => IsVhdPayload || IsVhdxPayload;
    public bool HasIsoWriteLayer => (Flags & FlagIsoWriteLayer) != 0;
    public bool HasRecovery => (Flags & FlagHasRecovery) != 0;
    public bool HasIsoStreaming => (Flags & FlagIsoStreaming) != 0;

    public ushort Version { get; set; } = 1;
    public uint ChunkSize { get; set; } = DefaultChunkSize;
    public uint ChunkCount { get; set; }
    public long PlainLength { get; set; }
    /// <summary>保留：明文 ISO 内索引文件的偏移，当前版本写 0。</summary>
    public long IndexOffset { get; set; }
    /// <summary>保留：明文 ISO 内索引文件的长度，当前版本写 0。</summary>
    public long IndexLength { get; set; }
    public byte[] Salt { get; set; } = new byte[16];
    public uint Iterations { get; set; } = DefaultIterations;
    public uint Flags { get; set; }
    public byte[] ReadVerifier { get; set; } = new byte[32];
    public byte[] WriteVerifier { get; set; } = new byte[32];
    public byte[] ReadNonce { get; set; } = new byte[12];
    public byte[] ReadWrappedDek { get; set; } = new byte[48];
    public byte[] WriteNonce { get; set; } = new byte[12];
    public byte[] WriteWrappedDek { get; set; } = new byte[48];
    public byte[] NonceBase { get; set; } = new byte[8];
    public byte[] VolumeId { get; set; } = new byte[16];

    /// <summary>恢复密钥校验值（仅头部扩展区，128 字节）。</summary>
    public byte[] RecoveryVerifier { get; set; } = new byte[32];
    public byte[] RecoveryNonce { get; set; } = new byte[12];
    public byte[] RecoveryWrappedDek { get; set; } = new byte[48];

    /// <summary>恢复块固定长度：32 校验 + 12 nonce + 4 长度 + 48 包裹 DEK + 32 保留。</summary>
    public const int RecoveryExtensionSize = 128;

    /// <summary>恢复块存放在头部之前的保留空隙中（载荷头偏移 -128）。</summary>
    public byte[] RecoveryExtensionBytes()
    {
        var buffer = new byte[RecoveryExtensionSize];
        RecoveryVerifier.CopyTo(buffer, 0);
        RecoveryNonce.CopyTo(buffer, 32);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(44), (uint)RecoveryWrappedDek.Length);
        RecoveryWrappedDek.CopyTo(buffer, 48);
        return buffer;
    }

    public void ReadRecoveryExtension(ReadOnlySpan<byte> data)
    {
        if (data.Length < RecoveryExtensionSize) throw new EsoFormatException("恢复密钥块长度不足。");
        RecoveryVerifier = data.Slice(0, 32).ToArray();
        RecoveryNonce = data.Slice(32, 12).ToArray();
        RecoveryWrappedDek = data.Slice(48, 48).ToArray();
        var declared = BinaryPrimitives.ReadUInt32LittleEndian(data[44..]);
        if (declared != 48) throw new EsoFormatException("恢复密钥块长度字段异常。");
    }

    public long ChunkTableOffset => Size;
    public long ChunkTableLength => (long)ChunkCount * ChunkTableEntrySize;

    /// <summary>分块数据区相对载荷起点的偏移（4096 对齐）。</summary>
    public long DataOffset => Align(Size + ChunkTableLength, 4096);

    public static long Align(long value, long alignment)
        => (value + alignment - 1) / alignment * alignment;

    public byte[] ToBytes()
    {
        var buffer = new byte[Size];
        Encoding.ASCII.GetBytes(MagicValue, 0, 4, buffer, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(6), (ushort)Size);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8), ChunkSize);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12), ChunkCount);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(16), PlainLength);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(24), IndexOffset);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(32), IndexLength);
        Salt.CopyTo(buffer, 40);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(56), Iterations);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(60), Flags);
        ReadVerifier.CopyTo(buffer, 64);
        WriteVerifier.CopyTo(buffer, 96);
        ReadNonce.CopyTo(buffer, 128);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(140), (uint)ReadWrappedDek.Length);
        ReadWrappedDek.CopyTo(buffer, 144);
        WriteNonce.CopyTo(buffer, 192);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(204), (uint)WriteWrappedDek.Length);
        WriteWrappedDek.CopyTo(buffer, 208);
        NonceBase.CopyTo(buffer, 256);
        VolumeId.CopyTo(buffer, 264);
        return buffer;
    }

    public static EsoHeader Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < Size) throw new EsoFormatException("载荷头长度不足。");
        if (!data[..4].SequenceEqual(Encoding.ASCII.GetBytes(MagicValue)))
            throw new EsoFormatException("不是有效的 ESO 载荷（magic 不匹配）。");

        var header = new EsoHeader
        {
            Version = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]),
            ChunkSize = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]),
            ChunkCount = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]),
            PlainLength = BinaryPrimitives.ReadInt64LittleEndian(data[16..]),
            IndexOffset = BinaryPrimitives.ReadInt64LittleEndian(data[24..]),
            IndexLength = BinaryPrimitives.ReadInt64LittleEndian(data[32..]),
            Salt = data.Slice(40, 16).ToArray(),
            Iterations = BinaryPrimitives.ReadUInt32LittleEndian(data[56..]),
            Flags = BinaryPrimitives.ReadUInt32LittleEndian(data[60..]),
            ReadVerifier = data.Slice(64, 32).ToArray(),
            WriteVerifier = data.Slice(96, 32).ToArray(),
            ReadNonce = data.Slice(128, 12).ToArray(),
            ReadWrappedDek = data.Slice(144, 48).ToArray(),
            WriteNonce = data.Slice(192, 12).ToArray(),
            WriteWrappedDek = data.Slice(208, 48).ToArray(),
            NonceBase = data.Slice(256, 8).ToArray(),
            VolumeId = data.Slice(264, 16).ToArray(),
        };

        ushort declaredSize = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
        if (header.Version != 1) throw new EsoFormatException($"不支持的 ESO 版本：{header.Version}。");
        if (declaredSize != Size) throw new EsoFormatException("载荷头大小字段异常。");
        if (header.ChunkSize is < 4096 or > 4 * 1024 * 1024)
            throw new EsoFormatException("分块大小超出支持范围。");
        if (header.ChunkCount > 1_048_576)
            throw new EsoFormatException("分块数量异常。");
        if (header.PlainLength < 0 || header.ChunkCount == 0 && header.PlainLength > 0)
            throw new EsoFormatException("载荷长度字段异常。");
        return header;
    }
}

public sealed class EsoFormatException : Exception
{
    public EsoFormatException(string message) : base(message) { }
    public EsoFormatException(string message, Exception inner) : base(message, inner) { }
}

public sealed class EsoKeyException : Exception
{
    public EsoKeyException(string message) : base(message) { }
}
