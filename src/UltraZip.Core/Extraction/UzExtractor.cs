using System.Diagnostics;
using System.Security.Cryptography;
using UltraZip.Core.Crypto;
using UltraZip.Core.Format;
using UltraZip.Core.KeyPackage;

namespace UltraZip.Core.Extraction;

/// <summary>对 专用解压器.exe 的只读检查结果。</summary>
public sealed class UzExeInfo
{
    public string Path { get; init; } = "";
    public long FileLength { get; init; }
    public long ImageEnd { get; init; }
    public long PayloadOffset { get; init; }
    public long PayloadLength { get; init; }
    public bool FooterValid { get; init; }
    public UzPayloadHeader Header { get; init; } = new();
    public string KeyIdHex => UzCrypto.Hex(Header.KeyId);
    public string Sha256Hex => UzCrypto.Hex(Header.Sha256);
}

public sealed class UzExtractResult
{
    public string OutputPath { get; init; } = "";
    public long BytesWritten { get; init; }
    public string Sha256Hex { get; init; } = "";
    public int ChunkCount { get; init; }
    public string OriginalName { get; init; } = "";
    public TimeSpan Elapsed { get; init; }
    public UzExeInfo ExeInfo { get; init; } = new();
    public UzKeyPackage KeyPackage { get; init; } = new();
}

/// <summary>解包器：校验密钥包 → 解包 DEK → 逐块验 MAC 解密 → SHA-256 无损校验 → 写出还原文件。</summary>
public static class UzExtractor
{
    public static UzExeInfo InspectExe(string exePath, bool requireFooter = true)
    {
        exePath = Path.GetFullPath(exePath);
        if (!File.Exists(exePath)) throw new FileNotFoundException("解压器文件不存在", exePath);
        using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
        long len = fs.Length;
        if (len < UzFormat.HeaderSize + UzFormat.FooterSize)
            throw new InvalidDataException("文件太小，不像是 UltraZip 自解密宿主");

        // 先看文件头是不是 PE
        byte[] peProbe = new byte[(int)Math.Min(len, 1 << 20)];
        fs.ReadExactly(peProbe, 0, peProbe.Length);
        long imageEnd = PeImage.GetImageEnd(peProbe);

        fs.Position = len - UzFormat.FooterSize;
        byte[] fbuf = new byte[UzFormat.FooterSize];
        fs.ReadExactly(fbuf, 0, fbuf.Length);
        UzFooter footer;
        try { footer = UzFooter.Read(fbuf); }
        catch (InvalidDataException) when (!requireFooter)
        {
            return new UzExeInfo { Path = exePath, FileLength = len, ImageEnd = imageEnd, FooterValid = false };
        }

        bool footerOkay = footer.PayloadOffset >= imageEnd
                          && footer.PayloadLength >= UzFormat.HeaderSize
                          && footer.PayloadOffset + footer.PayloadLength + UzFormat.FooterSize == len;
        if (!footerOkay)
            throw new InvalidDataException($"尾部定位器与文件长度不一致（payloadOffset={footer.PayloadOffset}, payloadLength={footer.PayloadLength}, file={len}）");

        // 64 KB 对齐校验（仿 .eso 预留区）
        if (footer.PayloadOffset % UzFormat.ReservedAlign != 0)
            throw new InvalidDataException($"载荷起点 0x{footer.PayloadOffset:X} 未按 64 KB 对齐");

        fs.Position = footer.PayloadOffset;
        byte[] hbuf = new byte[UzFormat.HeaderSize];
        fs.ReadExactly(hbuf, 0, hbuf.Length);
        var header = UzPayloadHeader.Read(hbuf);
        if (header.DataOffset < footer.PayloadOffset + UzFormat.HeaderSize || header.DataOffset >= len)
            throw new InvalidDataException("载荷头 DataOffset 越界");
        if (header.PlainLength < 0 || header.ChunkCount < 0)
            throw new InvalidDataException("载荷头长度字段非法");
        long expectChunks = header.ChunkSize <= 0 ? -1 : (header.PlainLength == 0 ? 0 : (header.PlainLength + header.ChunkSize - 1) / header.ChunkSize);
        if (header.ChunkSize <= 0 || expectChunks != header.ChunkCount)
            throw new InvalidDataException("载荷头分块计数与明文长度不一致");

        return new UzExeInfo
        {
            Path = exePath,
            FileLength = len,
            ImageEnd = imageEnd,
            PayloadOffset = footer.PayloadOffset,
            PayloadLength = footer.PayloadLength,
            FooterValid = true,
            Header = header,
        };
    }

    public static UzExeInfo? TryInspectExe(string exePath)
    {
        try { return InspectExe(exePath, requireFooter: false); }
        catch { return null; }
    }

    /// <summary>
    /// 在解压器同目录寻找匹配的 1 KB 密钥包：优先 &lt;解压器名&gt;.zip，再扫描所有 *.zip 的 keyId。
    /// </summary>
    public static string? FindKeyZipForExe(string exePath)
    {
        var info = TryInspectExe(exePath);
        if (info?.FooterValid != true) return null;
        string dir = Path.GetDirectoryName(Path.GetFullPath(exePath))!;
        string preferred = Path.Combine(dir, Path.GetFileNameWithoutExtension(exePath) + ".zip");
        if (File.Exists(preferred))
        {
            var pkg = UzKeyPackage.TryReadFromFile(preferred);
            if (pkg != null && pkg.KeyIdHex.Equals(info.KeyIdHex, StringComparison.OrdinalIgnoreCase)) return preferred;
        }
        IEnumerable<string> zips;
        try { zips = Directory.EnumerateFiles(dir, "*.zip", SearchOption.TopDirectoryOnly); }
        catch { return null; }
        int scanned = 0;
        foreach (string z in zips)
        {
            if (++scanned > 64) break;
            if (z.Equals(preferred, StringComparison.OrdinalIgnoreCase)) continue;
            var pkg = UzKeyPackage.TryReadFromFile(z);
            if (pkg != null && pkg.KeyIdHex.Equals(info.KeyIdHex, StringComparison.OrdinalIgnoreCase)) return z;
        }
        return null;
    }

    /// <summary>根据密钥包找同目录匹配的解压器：优先 专用解压器.exe，再扫描其他 *.exe。</summary>
    public static string? FindExeForZip(string zipPath, UzKeyPackage? pkg = null)
    {
        zipPath = Path.GetFullPath(zipPath);
        pkg ??= UzKeyPackage.TryReadFromFile(zipPath);
        if (pkg == null) return null;
        string dir = Path.GetDirectoryName(zipPath)!;
        string preferred = Path.Combine(dir, "专用解压器.exe");
        if (File.Exists(preferred))
        {
            var info = TryInspectExe(preferred);
            if (info?.FooterValid == true && info.KeyIdHex.Equals(pkg.KeyIdHex, StringComparison.OrdinalIgnoreCase)) return preferred;
        }
        string own = Path.Combine(dir, Path.GetFileNameWithoutExtension(zipPath) + ".exe");
        if (!own.Equals(preferred, StringComparison.OrdinalIgnoreCase) && File.Exists(own))
        {
            var info = TryInspectExe(own);
            if (info?.FooterValid == true && info.KeyIdHex.Equals(pkg.KeyIdHex, StringComparison.OrdinalIgnoreCase)) return own;
        }
        IEnumerable<string> exes;
        try { exes = Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly); }
        catch { return null; }
        int scanned = 0;
        foreach (string e in exes)
        {
            if (++scanned > 64) break;
            if (e.Equals(preferred, StringComparison.OrdinalIgnoreCase) || e.Equals(own, StringComparison.OrdinalIgnoreCase)) continue;
            var info = TryInspectExe(e);
            if (info?.FooterValid == true && info.KeyIdHex.Equals(pkg.KeyIdHex, StringComparison.OrdinalIgnoreCase)) return e;
        }
        return null;
    }

    public static UzExtractResult Extract(
        string zipPath,
        string exePath,
        string outputPath,
        string? masterKeyHexOverride = null,
        IProgress<UzProgress>? progress = null,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        zipPath = Path.GetFullPath(zipPath);
        exePath = Path.GetFullPath(exePath);
        outputPath = Path.GetFullPath(outputPath);

        void Report(int step, double pct, string msg) =>
            progress?.Report(new UzProgress(step, UzSteps.Extract[step], Math.Clamp(pct, 0, 100), msg));

        var info = InspectExe(exePath, requireFooter: true);
        Report(0, 100, $"定位器有效：载荷 @ 0x{info.PayloadOffset:X}，长度 {UzSize.Format(info.PayloadLength)}，明文 {UzSize.Format(info.Header.PlainLength)}");

        var pkg = UzKeyPackage.ReadFromFile(zipPath);
        Report(1, 100, $"密钥包 {Path.GetFileName(zipPath)} · {new FileInfo(zipPath).Length:N0} 字节 · 目标 {pkg.Name}");

        byte[] masterKey;
        if (string.IsNullOrWhiteSpace(masterKeyHexOverride))
        {
            masterKey = pkg.MasterKeyBytes();
        }
        else
        {
            try { masterKey = UzCrypto.FromHex(masterKeyHexOverride.Trim()); }
            catch (FormatException) { throw new InvalidDataException("手动密钥格式错误：需要 64 个十六进制字符"); }
            if (masterKey.Length != 32) throw new InvalidDataException("手动密钥长度错误：需要 32 字节（64 个十六进制字符）");
        }

        byte[] dek = UzCrypto.UnwrapDek(masterKey, pkg.SaltBytes(), pkg.CheckHex, pkg.WrapBase64);
        byte[] keyId = UzCrypto.GetKeyId(dek);
        if (!UzCrypto.FixedEquals(keyId, info.Header.KeyId))
            throw new InvalidDataException("密钥包与解压器不匹配：keyId 不同（这不是这一对的密钥）");
        if (!pkg.KeyIdHex.Equals(info.KeyIdHex, StringComparison.OrdinalIgnoreCase)
            || pkg.Size != info.Header.PlainLength
            || !pkg.Sha256Hex.Equals(info.Sha256Hex, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("密钥包元数据与载荷头不一致（keyId 相同但长度或 SHA-256 对不上）");
        Report(2, 100, $"HMAC 校验通过；DEK 已解包；keyId {info.KeyIdHex[..16]}… 与载荷匹配");

        string outDir = Path.GetDirectoryName(outputPath) ?? ".";
        Directory.CreateDirectory(outDir);
        string tempPath = outputPath + ".part";

        var header = info.Header;
        int chunkSize = header.ChunkSize;
        long plainLength = header.PlainLength;
        long chunkCount = header.ChunkCount;

        bool ok = false;
        try
        {
            using (var inFs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
            using (var outFs = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.SequentialScan))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (var cipher = new UzChunkCipher(dek))
            {
                inFs.Position = header.DataOffset;
                byte[] head = new byte[8];
                byte[] iv = new byte[UzCrypto.IvSize];
                byte[] mac = new byte[UzCrypto.MacSize];
                byte[] ctBuf = new byte[chunkSize + UzCrypto.IvSize];
                long done = 0;
                long lastReport = 0;
                for (long i = 0; i < chunkCount; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    inFs.ReadExactly(head, 0, 8);
                    int cipherLen = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(0, 4));
                    int plainLen = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4, 4));
                    if (cipherLen <= 0 || cipherLen > chunkSize + UzCrypto.IvSize || (cipherLen & 15) != 0)
                        throw new InvalidDataException($"第 {i} 个分块密文长度非法：{cipherLen}");
                    if (plainLen <= 0 || plainLen > chunkSize)
                        throw new InvalidDataException($"第 {i} 个分块明文长度非法：{plainLen}");

                    inFs.ReadExactly(iv, 0, iv.Length);
                    byte[] ctArr = ctBuf;
                    inFs.ReadExactly(ctArr, 0, cipherLen);
                    inFs.ReadExactly(mac, 0, mac.Length);

                    byte[] plain = cipher.DecryptChunk(i, plainLen, iv, ctArr, cipherLen, mac);
                    if (plain.Length != plainLen)
                        throw new InvalidDataException($"第 {i} 个分块解密后长度不符：{plain.Length} ≠ {plainLen}");
                    sha.AppendData(plain, 0, plain.Length);
                    outFs.Write(plain, 0, plain.Length);
                    done += plain.Length;

                    long now = Environment.TickCount64;
                    if (now - lastReport >= 120 || i == chunkCount - 1)
                    {
                        lastReport = now;
                        double pct = plainLength == 0 ? 100 : done * 100.0 / plainLength;
                        Report(3, pct, $"解密分块 {i + 1:N0} / {chunkCount:N0} · {UzSize.Format(done)} / {UzSize.Format(plainLength)}");
                    }
                }

                outFs.Flush(true);
                if (done != plainLength) throw new InvalidDataException($"还原长度不符：{done} ≠ {plainLength}");
                byte[] actualHash = sha.GetHashAndReset();
                if (!UzCrypto.FixedEquals(actualHash, header.Sha256))
                    throw new InvalidDataException("SHA-256 校验失败：还原结果与原文件不一致");
                Report(4, 100, $"SHA-256 一致：{UzCrypto.Hex(actualHash)}");

                outFs.Close();
                File.Move(tempPath, outputPath, overwrite: true);
                Report(5, 100, $"已写出 {outputPath}");
                ok = true;
                sw.Stop();
                return new UzExtractResult
                {
                    OutputPath = outputPath,
                    BytesWritten = done,
                    Sha256Hex = UzCrypto.Hex(actualHash),
                    ChunkCount = (int)chunkCount,
                    OriginalName = header.OriginalName,
                    Elapsed = sw.Elapsed,
                    ExeInfo = info,
                    KeyPackage = pkg,
                };
            }
        }
        finally
        {
            if (!ok)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* 忽略清理失败 */ }
            }
        }
    }
}