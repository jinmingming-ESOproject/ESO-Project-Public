using System.Buffers.Binary;
using Eso.Core.Crypto;

namespace Eso.Core.Format;

/// <summary>
/// 只读的 ESO 容器访问器。负责定位尾部载荷、读取分块表、按块解密。
/// 文件本身不整体载入内存，可处理较大的 ISO。
/// </summary>
public sealed class EsoContainer : IDisposable
{
    private readonly FileStream _stream;
    private readonly List<ChunkInfo> _chunks = new();

    public string FilePath { get; }
    public long PayloadOffset { get; }
    public long PayloadLength { get; }
    public EsoHeader Header { get; }
    public byte[]? UiManifest { get; }
    public long ImageEnd { get; }
    public long FileLength { get; }
    public long PlainLength => Header.PlainLength;

    private EsoContainer(string path, FileStream stream, long payloadOffset, long payloadLength, EsoHeader header, long imageEnd, byte[]? uiManifest)
    {
        FilePath = path;
        _stream = stream;
        PayloadOffset = payloadOffset;
        PayloadLength = payloadLength;
        Header = header;
        UiManifest = uiManifest;
        ImageEnd = imageEnd;
        FileLength = stream.Length;
        ReadChunkTable();
    }

    public static EsoContainer Open(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("ESO 文件不存在。", path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            if (!PeImage.IsPeFile(path))
                throw new EsoFormatException("该文件不是可执行的 PE 宿主，无法作为 ESO 打开。");
            long imageEnd = PeImage.GetImageEnd(path);
            var footer = EsoFooter.TryRead(stream, stream.Length);
            if (footer is null)
                throw new EsoFormatException("文件中没有 ESO 载荷定位器（可能不是 ESO 文件，或文件被截断）。");

            stream.Seek(footer.PayloadOffset, SeekOrigin.Begin);
            var headerBytes = new byte[EsoHeader.Size];
            stream.ReadExactly(headerBytes, 0, headerBytes.Length);
            var header = EsoHeader.Parse(headerBytes);
            if (header.HasRecovery)
            {
                long extensionOffset = footer.PayloadOffset - EsoHeader.RecoveryExtensionSize;
                if (extensionOffset < imageEnd)
                    throw new EsoFormatException("恢复密钥块与宿主镜像重叠，文件可能已损坏。");
                stream.Seek(extensionOffset, SeekOrigin.Begin);
                var recoveryBytes = new byte[EsoHeader.RecoveryExtensionSize];
                stream.ReadExactly(recoveryBytes, 0, recoveryBytes.Length);
                header.ReadRecoveryExtension(recoveryBytes);
            }
            if (footer.PayloadLength < header.DataOffset + header.ChunkCount * 16)
                throw new EsoFormatException("载荷长度与头信息不一致，文件可能已损坏。");
            if (footer.PayloadOffset + footer.PayloadLength > stream.Length)
                throw new EsoFormatException("载荷超出文件范围，文件可能被截断。");

            byte[]? uiManifest = null;
            if (footer.UiManifestLength > 0)
            {
                stream.Seek(footer.UiManifestOffset, SeekOrigin.Begin);
                uiManifest = new byte[footer.UiManifestLength];
                stream.ReadExactly(uiManifest, 0, uiManifest.Length);
            }

            return new EsoContainer(path, stream, footer.PayloadOffset, footer.PayloadLength, header, imageEnd, uiManifest);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private void ReadChunkTable()
    {
        _stream.Seek(PayloadOffset + Header.ChunkTableOffset, SeekOrigin.Begin);
        var buffer = new byte[Header.ChunkTableLength];
        _stream.ReadExactly(buffer, 0, buffer.Length);
        long dataStart = Header.DataOffset;
        long dataEnd = PayloadLength;
        long expectedPlain = 0;

        for (int i = 0; i < Header.ChunkCount; i++)
        {
            int at = i * EsoHeader.ChunkTableEntrySize;
            long offset = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(at));
            uint cipherLength = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at + 8));
            uint plainLength = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at + 12));
            if (offset < dataStart || offset + cipherLength > dataEnd)
                throw new EsoFormatException($"第 {i} 个分块的偏移越界，文件已损坏。");
            if (cipherLength != plainLength + EsoCrypto.TagSize)
                throw new EsoFormatException($"第 {i} 个分块长度异常，文件已损坏。");
            if (plainLength > Header.ChunkSize)
                throw new EsoFormatException($"第 {i} 个分块超过声明的分块大小。");
            expectedPlain += plainLength;
            _chunks.Add(new ChunkInfo(offset, (int)cipherLength, (int)plainLength));
        }

        if (expectedPlain != Header.PlainLength)
            throw new EsoFormatException("分块总长度与载荷声明的明文长度不一致。");
    }

    public byte[] ReadChunk(int index, byte[] dek)
    {
        if (index < 0 || index >= _chunks.Count) throw new ArgumentOutOfRangeException(nameof(index));
        var chunk = _chunks[index];
        var cipher = new byte[chunk.CipherLength];
        _stream.Seek(PayloadOffset + chunk.Offset, SeekOrigin.Begin);
        _stream.ReadExactly(cipher, 0, cipher.Length);
        return EsoCrypto.DecryptChunk(dek, Header.NonceBase, (uint)index, cipher, chunk.PlainLength);
    }

    /// <summary>把整个明文 ISO 解密到目标文件。</summary>
    public void DecryptTo(string destination, byte[] dek, IProgress<double>? progress = null)
    {
        using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        for (int i = 0; i < _chunks.Count; i++)
        {
            var plain = ReadChunk(i, dek);
            output.Write(plain, 0, plain.Length);
            if (i % 16 == 0 || i == _chunks.Count - 1)
                progress?.Report((i + 1) / (double)_chunks.Count);
        }
        output.Flush();
        if (output.Length != Header.PlainLength)
            throw new EsoFormatException("解密后的长度与头信息不一致。");
    }

    /// <summary>抽查首块与末块，用于在挂载前快速校验密钥是否正确、数据是否完好。</summary>
    public void VerifySample(byte[] dek)
    {
        if (_chunks.Count == 0) return;
        _ = ReadChunk(0, dek);
        if (_chunks.Count > 1) _ = ReadChunk(_chunks.Count - 1, dek);
    }

    public void Dispose() => _stream.Dispose();

    private readonly record struct ChunkInfo(long Offset, int CipherLength, int PlainLength);
}
