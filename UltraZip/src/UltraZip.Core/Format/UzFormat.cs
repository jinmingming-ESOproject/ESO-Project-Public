using System.Buffers.Binary;
using System.Text;

namespace UltraZip.Core.Format;

/// <summary>
/// UltraZip/1 文件布局常量与结构体。模仿经典 .eso 容器：
/// PE 宿主 + 64 KB 对齐预留区 + 320 字节载荷头 + 加密分块记录 + 32 字节尾部定位器。
/// </summary>
public static class UzFormat
{
    public const string HeaderMagic = "UZIPHDR1";
    public const string FooterMagic = "UZIPFTR1";
    public const string RecordMacPrefix = "UZIPCHNK";
    public const int Version = 1;
    public const int HeaderSize = 320;
    public const int FooterSize = 32;
    public const int ReservedAlign = 65536;          // 64 KB 预留区对齐
    public const int DefaultChunkSize = 1048576;     // 1 MiB 明文分块
    public const int MaxNameBytes = 128;
    public const int KeyPackageSize = 1024;          // 密钥包 zip 固定 1 KiB

    // 载荷头字段偏移（小端）
    public const int OffMagic = 0;          // 8   "UZIPHDR1"
    public const int OffVersion = 8;        // 4
    public const int OffHeaderSize = 12;    // 4
    public const int OffChunkSize = 16;     // 4
    public const int OffPlainLength = 20;   // 8
    public const int OffChunkCount = 28;    // 8
    public const int OffDataOffset = 36;    // 8   绝对文件偏移（分块记录起点）
    public const int OffCreatedTicks = 44;  // 8   原始文件修改时间（UTC ticks）
    public const int OffSha256 = 52;        // 32  原始明文 SHA-256
    public const int OffKeyId = 84;         // 16  DEK 指纹，用于密钥包 ↔ 解压器配对
    public const int OffNameLen = 100;      // 4   文件名 UTF-8 字节数
    public const int OffFlags = 104;        // 4
    public const int OffEncAlg = 108;       // 4   1 = AES-256-CBC + HMAC-SHA256
    public const int OffName = 112;         // 128 原始文件名 UTF-8（零填充）
    // 240..320 保留零填充
}

/// <summary>载荷头的强类型视图。</summary>
public sealed class UzPayloadHeader
{
    public int Version { get; set; } = UzFormat.Version;
    public int HeaderSize { get; set; } = UzFormat.HeaderSize;
    public int ChunkSize { get; set; } = UzFormat.DefaultChunkSize;
    public long PlainLength { get; set; }
    public long ChunkCount { get; set; }
    public long DataOffset { get; set; }
    public long CreatedTicks { get; set; }
    public byte[] Sha256 { get; set; } = new byte[32];
    public byte[] KeyId { get; set; } = new byte[16];
    public string OriginalName { get; set; } = "";
    public int Flags { get; set; }
    public int EncAlg { get; set; } = 1;

    public static UzPayloadHeader Read(ReadOnlySpan<byte> buf)
    {
        if (buf.Length < UzFormat.HeaderSize)
            throw new InvalidDataException("载荷头长度不足 320 字节");
        if (!buf.Slice(UzFormat.OffMagic, 8).SequenceEqual(Encoding.ASCII.GetBytes(UzFormat.HeaderMagic)))
            throw new InvalidDataException("载荷头魔数不是 UZIPHDR1");

        var h = new UzPayloadHeader
        {
            Version = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(UzFormat.OffVersion, 4)),
            HeaderSize = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(UzFormat.OffHeaderSize, 4)),
            ChunkSize = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(UzFormat.OffChunkSize, 4)),
            PlainLength = BinaryPrimitives.ReadInt64LittleEndian(buf.Slice(UzFormat.OffPlainLength, 8)),
            ChunkCount = BinaryPrimitives.ReadInt64LittleEndian(buf.Slice(UzFormat.OffChunkCount, 8)),
            DataOffset = BinaryPrimitives.ReadInt64LittleEndian(buf.Slice(UzFormat.OffDataOffset, 8)),
            CreatedTicks = BinaryPrimitives.ReadInt64LittleEndian(buf.Slice(UzFormat.OffCreatedTicks, 8)),
            Flags = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(UzFormat.OffFlags, 4)),
            EncAlg = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(UzFormat.OffEncAlg, 4)),
        };
        if (h.Version != UzFormat.Version) throw new InvalidDataException($"不支持的载荷版本 {h.Version}");
        if (h.HeaderSize != UzFormat.HeaderSize) throw new InvalidDataException($"载荷头尺寸异常 {h.HeaderSize}");
        if (h.ChunkSize <= 0 || h.ChunkSize > 64 * 1024 * 1024) throw new InvalidDataException("分块尺寸异常");

        h.Sha256 = buf.Slice(UzFormat.OffSha256, 32).ToArray();
        h.KeyId = buf.Slice(UzFormat.OffKeyId, 16).ToArray();
        int nameLen = BinaryPrimitives.ReadInt32LittleEndian(buf.Slice(UzFormat.OffNameLen, 4));
        if (nameLen < 0 || nameLen > UzFormat.MaxNameBytes) throw new InvalidDataException("文件名长度异常");
        h.OriginalName = Encoding.UTF8.GetString(buf.Slice(UzFormat.OffName, nameLen));
        return h;
    }

    /// <summary>写入 320 字节载荷头（SHA-256 为零时表示待回填）。</summary>
    public byte[] ToBytes(bool writeSha = true)
    {
        var buf = new byte[UzFormat.HeaderSize];
        Encoding.ASCII.GetBytes(UzFormat.HeaderMagic).CopyTo(buf, UzFormat.OffMagic);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(UzFormat.OffVersion), Version);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(UzFormat.OffHeaderSize), HeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(UzFormat.OffChunkSize), ChunkSize);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(UzFormat.OffPlainLength), PlainLength);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(UzFormat.OffChunkCount), ChunkCount);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(UzFormat.OffDataOffset), DataOffset);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(UzFormat.OffCreatedTicks), CreatedTicks);
        if (writeSha) Sha256.CopyTo(buf, UzFormat.OffSha256);
        KeyId.CopyTo(buf, UzFormat.OffKeyId);
        byte[] name = Encoding.UTF8.GetBytes(OriginalName);
        if (name.Length > UzFormat.MaxNameBytes)
            throw new InvalidDataException($"原始文件名 UTF-8 超过 {UzFormat.MaxNameBytes} 字节");
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(UzFormat.OffNameLen), name.Length);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(UzFormat.OffFlags), Flags);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(UzFormat.OffEncAlg), EncAlg);
        name.CopyTo(buf, UzFormat.OffName);
        return buf;
    }
}

/// <summary>32 字节尾部定位器。</summary>
public readonly record struct UzFooter(long PayloadOffset, long PayloadLength)
{
    public static UzFooter Read(ReadOnlySpan<byte> buf)
    {
        if (buf.Length < UzFormat.FooterSize) throw new InvalidDataException("定位器长度不足 32 字节");
        if (!buf.Slice(0, 8).SequenceEqual(Encoding.ASCII.GetBytes(UzFormat.FooterMagic)))
            throw new InvalidDataException("定位器魔数不是 UZIPFTR1");
        return new UzFooter(
            BinaryPrimitives.ReadInt64LittleEndian(buf.Slice(8, 8)),
            BinaryPrimitives.ReadInt64LittleEndian(buf.Slice(16, 8)));
    }

    public byte[] ToBytes()
    {
        var buf = new byte[UzFormat.FooterSize];
        Encoding.ASCII.GetBytes(UzFormat.FooterMagic).CopyTo(buf, 0);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(8), PayloadOffset);
        BinaryPrimitives.WriteInt64LittleEndian(buf.AsSpan(16), PayloadLength);
        return buf;
    }
}

/// <summary>PE 映像末尾探测：沿用 .eso 的“节表末尾之后才允许放载荷”。</summary>
public static class PeImage
{
    public static long GetImageEnd(byte[] pe)
    {
        if (pe.Length < 0x40) throw new InvalidDataException("文件太小，不是有效 PE");
        if (pe[0] != 'M' || pe[1] != 'Z') throw new InvalidDataException("缺少 MZ 头");
        int lfanew = BinaryPrimitives.ReadInt32LittleEndian(pe.AsSpan(0x3C, 4));
        if (lfanew <= 0 || lfanew + 24 > pe.Length) throw new InvalidDataException("e_lfanew 越界");
        if (!pe.AsSpan(lfanew, 4).SequenceEqual(new byte[] { (byte)'P', (byte)'E', 0, 0 }))
            throw new InvalidDataException("缺少 PE 签名");

        int coff = lfanew + 4;
        int numSections = BinaryPrimitives.ReadUInt16LittleEndian(pe.AsSpan(coff + 2, 2));
        int optSize = BinaryPrimitives.ReadUInt16LittleEndian(pe.AsSpan(coff + 16, 2));
        int opt = coff + 20;
        if (opt + optSize > pe.Length) throw new InvalidDataException("可选头越界");
        ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(pe.AsSpan(opt, 2));
        bool pe32Plus = magic == 0x20B;
        if (magic != 0x10B && magic != 0x20B) throw new InvalidDataException("未知的可选头魔数");

        // SizeOfHeaders 在可选头偏移 60（PE32 与 PE32+ 相同，因为 SizeOfImage 在 56）
        int sizeOfHeaders = BinaryPrimitives.ReadInt32LittleEndian(pe.AsSpan(opt + 60, 4));
        long end = sizeOfHeaders > 0 ? sizeOfHeaders : 0x400;

        int sect = opt + optSize;
        for (int i = 0; i < numSections; i++)
        {
            int s = sect + i * 40;
            if (s + 40 > pe.Length) throw new InvalidDataException("节表越界");
            int rawSize = BinaryPrimitives.ReadInt32LittleEndian(pe.AsSpan(s + 16, 4));
            int rawPtr = BinaryPrimitives.ReadInt32LittleEndian(pe.AsSpan(s + 20, 4));
            if (rawSize > 0 && rawPtr > 0)
                end = Math.Max(end, (long)rawPtr + rawSize);
        }
        // 证书表（数据目录索引 4）不参与文件布局，但若存在其偏移也在载荷之前，这里保守取最大值。
        int certDirOff = pe32Plus ? opt + 112 + 4 * 8 : opt + 96 + 4 * 8;
        if (certDirOff + 8 <= opt + optSize)
        {
            int certOff = BinaryPrimitives.ReadInt32LittleEndian(pe.AsSpan(certDirOff, 4));
            int certSize = BinaryPrimitives.ReadInt32LittleEndian(pe.AsSpan(certDirOff + 4, 4));
            if (certOff > 0 && certSize > 0) end = Math.Max(end, (long)certOff + certSize);
        }
        if (end > pe.Length) throw new InvalidDataException("PE 节表声明长度超过文件本身");
        return end;
    }

    public static long AlignUp(long value, long align) => (value + align - 1) / align * align;
}