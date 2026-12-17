using System.Diagnostics;
using System.Security.Cryptography;
using UltraZip.Core.Crypto;
using UltraZip.Core.Format;
using UltraZip.Core.KeyPackage;

namespace UltraZip.Core.Packing;

public sealed class UzPackResult
{
    public string SourcePath { get; init; } = "";
    public string ExePath { get; init; } = "";
    public string ZipPath { get; init; } = "";
    public long SourceSize { get; init; }
    public long ExeSize { get; init; }
    public long ZipSize { get; init; }
    public string Sha256Hex { get; init; } = "";
    public string MasterKeyHex { get; init; } = "";
    public string KeyIdHex { get; init; } = "";
    public int ChunkSize { get; init; }
    public long ChunkCount { get; init; }
    public long PayloadOffset { get; init; }
    public long PayloadLength { get; init; }
    public TimeSpan Elapsed { get; init; }

    /// <summary>对外宣称的压缩率：1 KB / 源文件大小。</summary>
    public double ClaimedRatio => SourceSize > 0 ? (double)ZipSize / SourceSize : 0;
    /// <summary>诚实统计：解压器 + 密钥包相对源文件的净变化字节数（正数=膨胀）。</summary>
    public long HonestOverhead => (ExeSize + ZipSize) - SourceSize;
}

/// <summary>
/// 打包器：把源文件加密后追加进 专用解压器.exe（PE 宿主 + 64KB 预留 + 320B 头 + 分块记录 + 32B 定位器），
/// 并生成恰好 1 KiB 的密钥包 zip。
/// </summary>
public static class UzPacker
{
    public const string DefaultExeName = "专用解压器.exe";

    public static UzPackResult Pack(
        string sourcePath,
        string stubPath,
        string outDir,
        string? exeFileName = null,
        string? zipFileName = null,
        IProgress<UzProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        sourcePath = Path.GetFullPath(sourcePath);
        stubPath = Path.GetFullPath(stubPath);
        outDir = Path.GetFullPath(outDir);
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("源文件不存在", sourcePath);
        if (!File.Exists(stubPath)) throw new FileNotFoundException("解压器模板不存在（请先构建 stub）", stubPath);
        Directory.CreateDirectory(outDir);

        string srcName = Path.GetFileName(sourcePath);
        if (System.Text.Encoding.UTF8.GetByteCount(srcName) > UzFormat.MaxNameBytes)
            throw new InvalidDataException($"文件名 UTF-8 超过 {UzFormat.MaxNameBytes} 字节，装不进 320 字节载荷头");

        exeFileName ??= DefaultExeName;
        zipFileName ??= Path.GetFileNameWithoutExtension(sourcePath) + ".zip";
        string exePath = Path.Combine(outDir, exeFileName);
        string zipPath = Path.Combine(outDir, zipFileName);

        void Report(int step, double pct, string msg) =>
            progress?.Report(new UzProgress(step, UzSteps.Pack[step], Math.Clamp(pct, 0, 100), msg));

        byte[] stub = File.ReadAllBytes(stubPath);
        long imageEnd = PeImage.GetImageEnd(stub);
        long payloadOffset = PeImage.AlignUp(imageEnd, UzFormat.ReservedAlign);

        var srcInfo = new FileInfo(sourcePath);
        long plainLength = srcInfo.Length;
        int chunkSize = UzFormat.DefaultChunkSize;
        long chunkCount = plainLength == 0 ? 0 : (plainLength + chunkSize - 1) / chunkSize;

        // 预留空间：载荷头 + 每块 56 字节记录开销 + PKCS7 每块最多 16 字节 + 定位器 + 余量
        long needed = payloadOffset + UzFormat.HeaderSize + plainLength + chunkCount * (56 + 16) + UzFormat.FooterSize + 8L * 1024 * 1024;
        string? root = Path.GetPathRoot(outDir);
        if (root != null)
        {
            var di = new DriveInfo(root);
            if (di.IsReady && di.AvailableFreeSpace < needed)
                throw new IOException($"输出盘剩余空间不足：需要约 {UzSize.Format(needed)}，可用 {UzSize.Format(di.AvailableFreeSpace)}");
        }

        Report(0, 0, $"源文件 {srcName} · {UzSize.Format(plainLength)}；模板 {stub.Length:N0} 字节，PE 末尾偏移 {imageEnd:N0}");

        byte[] masterKey = RandomNumberGenerator.GetBytes(32);
        byte[] dek = RandomNumberGenerator.GetBytes(32);
        byte[] keyId = UzCrypto.GetKeyId(dek);

        var header = new UzPayloadHeader
        {
            ChunkSize = chunkSize,
            PlainLength = plainLength,
            ChunkCount = chunkCount,
            DataOffset = payloadOffset + UzFormat.HeaderSize,
            CreatedTicks = srcInfo.LastWriteTimeUtc.Ticks,
            Sha256 = new byte[32],
            KeyId = keyId,
            OriginalName = srcName,
            EncAlg = 1,
        };

        Report(1, 0, $"写入 PE 宿主并零填充到 64 KB 对齐：载荷起点 0x{payloadOffset:X}");
        Report(2, 0, "主密钥与 DEK 已用 CSPRNG 生成；KEK = PBKDF2-SHA256(masterKey, salt, 120000)");

        bool ok = false;
        try
        {
            using (var outFs = new FileStream(exePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.SequentialScan))
            using (var srcFs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
            {
                outFs.Write(stub, 0, stub.Length);
                // 64 KB 对齐零填充（预留区）
                long zeros = payloadOffset - outFs.Position;
                if (zeros < 0) throw new InvalidDataException("PE 末尾超过 64 KB 对齐点");
                WriteZeros(outFs, zeros);
                if (outFs.Position != payloadOffset) throw new InvalidDataException("预留区对齐失败");

                outFs.Write(header.ToBytes(writeSha: false), 0, UzFormat.HeaderSize);

                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var cipher = new UzChunkCipher(dek);
                byte[] plainBuf = new byte[chunkSize];
                byte[] recHead = new byte[8];
                long done = 0;
                long lastReport = 0;
                for (long i = 0; i < chunkCount; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    int want = (int)Math.Min(chunkSize, plainLength - done);
                    int got = ReadFully(srcFs, plainBuf, want);
                    if (got != want) throw new EndOfStreamException("读取源文件时提前到达文件尾");
                    sha.AppendData(plainBuf, 0, got);
                    byte[] ctBytes = cipher.EncryptChunk(i, plainBuf, got, out byte[] iv, out byte[] mac);

                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(recHead.AsSpan(0, 4), ctBytes.Length);
                    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(recHead.AsSpan(4, 4), got);
                    outFs.Write(recHead, 0, 8);
                    outFs.Write(iv, 0, iv.Length);
                    outFs.Write(ctBytes, 0, ctBytes.Length);
                    outFs.Write(mac, 0, mac.Length);

                    done += got;
                    long now = Environment.TickCount64;
                    if (now - lastReport >= 120 || i == chunkCount - 1)
                    {
                        lastReport = now;
                        double pct = plainLength == 0 ? 100 : done * 100.0 / plainLength;
                        Report(3, pct, $"分块 {i + 1:N0} / {chunkCount:N0} · 已加密 {UzSize.Format(done)} / {UzSize.Format(plainLength)}");
                    }
                }

                byte[] finalHash = sha.GetHashAndReset();
                if (finalHash.Length != 32) throw new CryptographicException("SHA-256 长度异常");

                long dataEnd = outFs.Position;
                long payloadLength = dataEnd - payloadOffset;

                // 回填载荷头里的 SHA-256
                outFs.Position = payloadOffset + UzFormat.OffSha256;
                outFs.Write(finalHash, 0, 32);
                // 尾部 32 字节定位器
                outFs.Position = dataEnd;
                var footer = new UzFooter(payloadOffset, payloadLength);
                outFs.Write(footer.ToBytes(), 0, UzFormat.FooterSize);
                outFs.Flush(true);

                long expectedLen = payloadOffset + payloadLength + UzFormat.FooterSize;
                if (outFs.Length != expectedLen) throw new InvalidDataException("输出 exe 长度与定位器不一致");

                Report(4, 100, $"SHA-256 已回填；载荷 {UzSize.Format(payloadLength)}，定位器 @ 0x{dataEnd:X}");

                // 1 KB 密钥包
                var (salt, checkHex, wrapB64) = UzCrypto.WrapDek(masterKey, dek);
                var pkg = new UzKeyPackage
                {
                    Name = srcName,
                    Size = plainLength,
                    Sha256Hex = UzCrypto.Hex(finalHash),
                    Chunk = chunkSize,
                    KeyIdHex = UzCrypto.Hex(keyId),
                    MasterKeyHex = UzCrypto.Hex(masterKey),
                    SaltHex = UzCrypto.Hex(salt),
                    CheckHex = checkHex,
                    WrapBase64 = wrapB64,
                };
                pkg.WriteToFile(zipPath);
                long zipLen = new FileInfo(zipPath).Length;
                if (zipLen != UzFormat.KeyPackageSize)
                    throw new InvalidDataException($"密钥包不是 1024 字节（{zipLen}）");
                Report(5, 100, $"密钥包 {Path.GetFileName(zipPath)} = {zipLen:N0} 字节（1.0 KB）；解压器 = {UzSize.Format(new FileInfo(exePath).Length)}");

                ok = true;
                sw.Stop();
                return new UzPackResult
                {
                    SourcePath = sourcePath,
                    ExePath = exePath,
                    ZipPath = zipPath,
                    SourceSize = plainLength,
                    ExeSize = new FileInfo(exePath).Length,
                    ZipSize = zipLen,
                    Sha256Hex = UzCrypto.Hex(finalHash),
                    MasterKeyHex = UzCrypto.Hex(masterKey),
                    KeyIdHex = UzCrypto.Hex(keyId),
                    ChunkSize = chunkSize,
                    ChunkCount = chunkCount,
                    PayloadOffset = payloadOffset,
                    PayloadLength = payloadLength,
                    Elapsed = sw.Elapsed,
                };
            }
        }
        finally
        {
            if (!ok)
            {
                try { if (File.Exists(exePath)) File.Delete(exePath); } catch { /* 忽略清理失败 */ }
                try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { /* 忽略清理失败 */ }
            }
        }
    }

    private static void WriteZeros(Stream s, long count)
    {
        byte[] zeros = new byte[65536];
        while (count > 0)
        {
            int n = (int)Math.Min(zeros.Length, count);
            s.Write(zeros, 0, n);
            count -= n;
        }
    }

    private static int ReadFully(Stream s, byte[] buf, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = s.Read(buf, total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }
}