using System.Security.Cryptography;
using Eso.Core.Crypto;
using Eso.Core.Format;

namespace Eso.Core.Packing;

/// <summary>
/// 把明文载荷（ISO 或 VHD）加密后写入宿主 EXE 尾部：擦除旧载荷、重建分块表、写定位器。
/// 创建新卷与“保存回原文件”共用同一套写入逻辑；支持从文件流式读取载荷，避免整卷 byte[] 常驻内存。
/// </summary>
public static class EsoWriter
{
    public const int GapAlignment = 64 * 1024;

    public static EsoHeader CreateNew(string stubPath, string targetPath, byte[] payload,
        string readKey, string writeKey, string volumeLabel, uint iterations, IProgress<double>? progress = null,
        byte[]? uiManifest = null, uint flags = 0, string? recoveryKey = null)
    {
        return CreateNewCore(stubPath, targetPath, payload.Length,
            index => Slice(payload, index), readKey, writeKey, volumeLabel, iterations, progress, uiManifest,
            flags, recoveryKey);
    }

    /// <summary>从磁盘上的明文载荷文件创建容器；载荷按 64KB 分块读入，不整体载入内存。</summary>
    public static EsoHeader CreateNewFromFile(string stubPath, string targetPath, string payloadPath,
        string readKey, string writeKey, string volumeLabel, uint iterations, IProgress<double>? progress = null,
        byte[]? uiManifest = null, uint flags = 0, string? recoveryKey = null)
    {
        using var payload = new FileStream(payloadPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return CreateNewCore(stubPath, targetPath, payload.Length,
            index => ReadChunkFrom(payload, index), readKey, writeKey, volumeLabel, iterations, progress,
            uiManifest, flags, recoveryKey);
    }

    /// <summary>保存回原 .eso。prefixSource 是正在运行的宿主镜像（原文件已被复制，原文件可写）。</summary>
    public static EsoHeader Save(string prefixSource, long payloadOffset, string targetPath,
        byte[] payload, EsoHeader header, byte[] dek, string volumeLabel, IProgress<double>? progress = null,
        byte[]? uiManifest = null)
    {
        return SaveCore(prefixSource, payloadOffset, targetPath, payload.Length,
            index => Slice(payload, index), header, dek, volumeLabel, progress, uiManifest);
    }

    /// <summary>直接从明文载荷文件保存回 .eso；用于 A 版 VHD 整镜像回写。</summary>
    public static EsoHeader SaveFromFile(string prefixSource, long payloadOffset, string targetPath,
        string payloadPath, EsoHeader header, byte[] dek, string volumeLabel, IProgress<double>? progress = null,
        byte[]? uiManifest = null)
    {
        using var payload = new FileStream(payloadPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return SaveCore(prefixSource, payloadOffset, targetPath, payload.Length,
            index => ReadChunkFrom(payload, index), header, dek, volumeLabel, progress, uiManifest);
    }

    private static EsoHeader CreateNewCore(string stubPath, string targetPath, long plainLength,
        Func<int, byte[]> readChunk, string readKey, string writeKey, string volumeLabel, uint iterations,
        IProgress<double>? progress, byte[]? uiManifest, uint flags, string? recoveryKey)
    {
        if (!PeImage.IsPeFile(stubPath)) throw new EsoFormatException("宿主存根不是有效的 PE 文件。");
        if (string.IsNullOrEmpty(readKey) || string.IsNullOrEmpty(writeKey))
            throw new EsoKeyException("只读密钥与写入密钥都必须设置。");
        if (EsoCrypto.KeysEquivalent(readKey, writeKey))
            throw new EsoKeyException("只读密钥与写入密钥不能相同（相同会导致权限无法区分）。");
        if (!string.IsNullOrEmpty(recoveryKey) &&
            (EsoCrypto.KeysEquivalent(recoveryKey, readKey) || EsoCrypto.KeysEquivalent(recoveryKey, writeKey)))
            throw new EsoKeyException("恢复密钥不能与只读/写入密钥相同。");

        var dek = RandomNumberGenerator.GetBytes(EsoCrypto.DekSize);
        var salt = RandomNumberGenerator.GetBytes(16);
        var header = new EsoHeader
        {
            Version = 1,
            ChunkSize = EsoHeader.DefaultChunkSize,
            Salt = salt,
            Iterations = iterations,
            NonceBase = RandomNumberGenerator.GetBytes(8),
            VolumeId = RandomNumberGenerator.GetBytes(16),
        };

        var readKek = EsoCrypto.DeriveKek(readKey, salt, iterations);
        var writeKek = EsoCrypto.DeriveKek(writeKey, salt, iterations);
        header.ReadVerifier = EsoCrypto.ComputeVerifier(readKek, "ESO/1/verify/read");
        header.WriteVerifier = EsoCrypto.ComputeVerifier(writeKek, "ESO/1/verify/write");

        var readWrap = EsoCrypto.WrapDek(readKek, dek);
        header.ReadNonce = readWrap.Nonce;
        header.ReadWrappedDek = readWrap.Wrapped;
        var writeWrap = EsoCrypto.WrapDek(writeKek, dek);
        header.WriteNonce = writeWrap.Nonce;
        header.WriteWrappedDek = writeWrap.Wrapped;

        if (!string.IsNullOrEmpty(recoveryKey))
        {
            var recoveryKek = EsoCrypto.DeriveKek(recoveryKey, salt, iterations);
            header.RecoveryVerifier = EsoCrypto.ComputeVerifier(recoveryKek, "ESO/1/verify/recovery");
            var recoveryWrap = EsoCrypto.WrapDek(recoveryKek, dek);
            header.RecoveryNonce = recoveryWrap.Nonce;
            header.RecoveryWrappedDek = recoveryWrap.Wrapped;
            header.Flags |= EsoHeader.FlagHasRecovery;
        }

        long stubLength = new FileInfo(stubPath).Length;
        long payloadOffset = Align(stubLength, GapAlignment);
        WriteContainer(stubPath, stubLength, payloadOffset, targetPath, plainLength, readChunk,
            header, dek, volumeLabel, progress, uiManifest, flags);
        return header;
    }

    private static EsoHeader SaveCore(string prefixSource, long payloadOffset, string targetPath,
        long plainLength, Func<int, byte[]> readChunk, EsoHeader header, byte[] dek, string volumeLabel,
        IProgress<double>? progress, byte[]? uiManifest)
    {
        // 保存时前缀只复制到恢复块之前；恢复块由 header 重新生成并写回，
        // 否则 prefixLength 会被当成 payloadOffset，导致“空隙不足”的误判。
        long prefixLength = header.HasRecovery
            ? payloadOffset - EsoHeader.RecoveryExtensionSize
            : payloadOffset;
        WriteContainer(prefixSource, prefixLength, payloadOffset, targetPath, plainLength, readChunk,
            header, dek, volumeLabel, progress, uiManifest, header.Flags);
        return header;
    }

    private static void WriteContainer(string prefixSource, long prefixLength, long payloadOffset,
        string targetPath, long plainLength, Func<int, byte[]> readChunk, EsoHeader header, byte[] dek,
        string volumeLabel, IProgress<double>? progress, byte[]? uiManifest, uint flags)
    {
        if (uiManifest is { Length: > EsoFooter.MaxUiManifestLength })
            throw new EsoFormatException($"界面清单超过 {EsoFooter.MaxUiManifestLength} 字节上限。");
        if (plainLength < 0) throw new EsoFormatException("载荷长度无效。");
        header.ChunkCount = (uint)((plainLength + header.ChunkSize - 1) / header.ChunkSize);
        header.PlainLength = plainLength;
        header.Flags = flags | (header.HasRecovery ? EsoHeader.FlagHasRecovery : 0);
        header.IndexOffset = 0;
        header.IndexLength = 0;

        string? directory = Path.GetDirectoryName(Path.GetFullPath(targetPath));
        if (string.IsNullOrEmpty(directory)) throw new EsoFormatException("输出路径无效。");
        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.tmp-{Guid.NewGuid():N}");

        try
        {
            using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var prefix = new FileStream(prefixSource, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var buffer = new byte[64 * 1024];
                long remaining = prefixLength;
                while (remaining > 0)
                {
                    int wanted = (int)Math.Min(buffer.Length, remaining);
                    int read = prefix.Read(buffer, 0, wanted);
                    if (read <= 0) throw new EsoFormatException("读取宿主前缀失败。");
                    output.Write(buffer, 0, read);
                    remaining -= read;
                }

                // 预留空白区：宿主镜像与加密载荷之间的零填充（.eso 的“空白部分”）。
                for (long i = prefixLength; i < payloadOffset; i += buffer.Length)
                {
                    int count = (int)Math.Min(buffer.Length, payloadOffset - i);
                    output.Write(new byte[count], 0, count);
                }

                if (header.HasRecovery)
                {
                    long extensionOffset = payloadOffset - EsoHeader.RecoveryExtensionSize;
                    if (extensionOffset < prefixLength)
                        throw new EsoFormatException(
                            $"宿主与载荷之间的保留空隙不足，无法放置恢复密钥块（前缀 {prefixLength}，扩展 {extensionOffset}，载荷 {payloadOffset}）。");
                    output.Seek(extensionOffset, SeekOrigin.Begin);
                    var extension = header.RecoveryExtensionBytes();
                    output.Write(extension, 0, extension.Length);
                    output.Seek(payloadOffset, SeekOrigin.Begin);
                }

                output.Write(header.ToBytes(), 0, EsoHeader.Size);

                long dataOffset = header.DataOffset;
                long cursor = dataOffset;
                var entries = new (long Offset, uint Cipher, uint Plain)[(int)header.ChunkCount];
                for (int i = 0; i < header.ChunkCount; i++)
                {
                    long start = (long)i * header.ChunkSize;
                    int plainChunkLength = (int)Math.Min((long)header.ChunkSize, plainLength - start);
                    uint cipherLength = (uint)(plainChunkLength + EsoCrypto.TagSize);
                    entries[i] = (cursor, cipherLength, (uint)plainChunkLength);
                    cursor += cipherLength;
                }

                var recordBuffer = new byte[EsoHeader.ChunkTableEntrySize];
                foreach (var entry in entries)
                {
                    System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(recordBuffer, entry.Offset);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(recordBuffer.AsSpan(8), entry.Cipher);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(recordBuffer.AsSpan(12), entry.Plain);
                    output.Write(recordBuffer, 0, recordBuffer.Length);
                }

                // 分块表与 4096 对齐的数据区之间补齐零，保证表内偏移与实际写入位置一致。
                long tableEnd = EsoHeader.Size + (long)entries.Length * EsoHeader.ChunkTableEntrySize;
                for (long i = tableEnd; i < dataOffset; i++)
                    output.WriteByte(0);

                for (int i = 0; i < header.ChunkCount; i++)
                {
                    long start = (long)i * header.ChunkSize;
                    int plainChunkLength = (int)Math.Min((long)header.ChunkSize, plainLength - start);
                    var plain = readChunk(i);
                    if (plain.Length != plainChunkLength)
                        throw new EsoFormatException($"第 {i} 个分块读取长度不一致。");
                    var cipher = EsoCrypto.EncryptChunk(dek, header.NonceBase, (uint)i, plain);
                    output.Write(cipher, 0, cipher.Length);
                    if (i % 8 == 0 || i == header.ChunkCount - 1)
                        progress?.Report(header.ChunkCount == 0 ? 1 : (i + 1) / (double)header.ChunkCount);
                }

                long payloadLength = cursor;
                var footer = new EsoFooter
                {
                    PayloadOffset = payloadOffset,
                    PayloadLength = payloadLength,
                    UiManifestLength = uiManifest?.Length ?? 0,
                };
                output.Write(footer.ToBytes(), 0, EsoFooter.Size);
                if (uiManifest is { Length: > 0 })
                    output.Write(uiManifest, 0, uiManifest.Length);
                output.Flush();
            }

            // 写入后自检，防止产生半截文件。
            using (var check = EsoContainer.Open(tempPath))
            {
                check.VerifySample(dek);
                if (check.Header.PlainLength != plainLength)
                    throw new EsoFormatException("写入后的容器自检失败。");
            }

            var targetInfo = new FileInfo(targetPath);
            var originalAttributes = targetInfo.Exists ? targetInfo.Attributes : (FileAttributes)0;
            if (targetInfo.Exists && (originalAttributes & FileAttributes.ReadOnly) != 0)
                targetInfo.Attributes &= ~FileAttributes.ReadOnly;

            File.Move(tempPath, targetPath, overwrite: true);
            if (targetInfo.Exists && (originalAttributes & FileAttributes.ReadOnly) != 0)
                new FileInfo(targetPath).Attributes |= FileAttributes.ReadOnly;
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private static byte[] Slice(byte[] payload, int index)
    {
        int start = index * (int)EsoHeader.DefaultChunkSize;
        int length = Math.Min((int)EsoHeader.DefaultChunkSize, payload.Length - start);
        if (length <= 0) return Array.Empty<byte>();
        return payload.AsSpan(start, length).ToArray();
    }

    private static byte[] ReadChunkFrom(FileStream stream, int index)
    {
        long start = (long)index * EsoHeader.DefaultChunkSize;
        int length = (int)Math.Min((long)EsoHeader.DefaultChunkSize, stream.Length - start);
        if (length <= 0) return Array.Empty<byte>();
        stream.Seek(start, SeekOrigin.Begin);
        var buffer = new byte[length];
        stream.ReadExactly(buffer, 0, length);
        return buffer;
    }

    private static long Align(long value, long alignment) => (value + alignment - 1) / alignment * alignment;
}
