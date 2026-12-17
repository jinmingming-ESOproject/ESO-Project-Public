// UltraZip 娱乐项目 · 专用解压器（自解密宿主）
// 编译：csc.exe（.NET Framework 4.8，C# 5 语法），产物即 专用解压器.exe 的模板；
// 打包时在 PE 末尾 64 KB 对齐处追加：320B 载荷头 + 分块记录 + 32B 定位器，与经典 .eso 布局同构。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace UltraZip.Stub
{
    internal static class UzFormat
    {
        public const string HeaderMagic = "UZIPHDR1";
        public const string FooterMagic = "UZIPFTR1";
        public const string RecordPrefix = "UZIPCHNK";
        public const int HeaderSize = 320;
        public const int FooterSize = 32;
        public const int ReservedAlign = 65536;
        public const int KeyPackageSize = 1024;
    }

    internal sealed class KeyPackage
    {
        public string Format = "";
        public string Name = "";
        public long Size;
        public string Sha256Hex = "";
        public int Chunk;
        public string KeyIdHex = "";
        public string MasterKeyHex = "";
        public string SaltHex = "";
        public string CheckHex = "";
        public string WrapBase64 = "";

        public static string GetJsonString(string json, string name)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            if (!m.Success) throw new InvalidDataException("key.json 缺少字段 " + name);
            return Unescape(m.Groups[1].Value);
        }

        public static long GetJsonLong(string json, string name)
        {
            Match m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*(-?\\d+)");
            if (!m.Success) throw new InvalidDataException("key.json 缺少字段 " + name);
            return long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\\' || i + 1 >= s.Length) { sb.Append(c); continue; }
                char n = s[++i];
                switch (n)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 < s.Length)
                        {
                            sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16));
                            i += 4;
                        }
                        break;
                    default: sb.Append(n); break;
                }
            }
            return sb.ToString();
        }

        public static KeyPackage ReadFromFile(string zipPath)
        {
            using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                ZipArchiveEntry entry = null;
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    if (string.Equals(e.FullName, "key.json", StringComparison.OrdinalIgnoreCase)) { entry = e; break; }
                }
                if (entry == null) throw new InvalidDataException("zip 里没有 key.json，这不是 UltraZip 密钥包");
                string json;
                using (Stream s = entry.Open())
                using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                    json = sr.ReadToEnd();

                KeyPackage p = new KeyPackage();
                p.Format = GetJsonString(json, "format");
                if (p.Format != "UltraZip-Key/1") throw new InvalidDataException("不支持的密钥包格式 " + p.Format);
                p.Name = GetJsonString(json, "name");
                p.Size = GetJsonLong(json, "size");
                p.Sha256Hex = GetJsonString(json, "sha256");
                p.Chunk = (int)GetJsonLong(json, "chunk");
                p.KeyIdHex = GetJsonString(json, "keyid");
                p.MasterKeyHex = GetJsonString(json, "key");
                p.SaltHex = GetJsonString(json, "salt");
                p.CheckHex = GetJsonString(json, "check");
                p.WrapBase64 = GetJsonString(json, "wrap");
                if (p.Chunk <= 0 || p.Chunk > 64 * 1024 * 1024) throw new InvalidDataException("密钥包 chunk 字段异常");
                return p;
            }
        }

        public static KeyPackage TryReadFromFile(string zipPath)
        {
            try { return ReadFromFile(zipPath); }
            catch { return null; }
        }
    }

    internal sealed class ExeInfo
    {
        public string Path = "";
        public long FileLength;
        public long PayloadOffset;
        public long PayloadLength;
        public int ChunkSize;
        public long PlainLength;
        public long ChunkCount;
        public long DataOffset;
        public byte[] Sha256 = new byte[32];
        public byte[] KeyId = new byte[16];
        public string OriginalName = "";
        public string KeyIdHex { get { return UzCrypto.Hex(KeyId); } }

        private static byte[] ReadExact(Stream s, int count)
        {
            byte[] buf = new byte[count];
            int total = 0;
            while (total < count)
            {
                int n = s.Read(buf, total, count - total);
                if (n <= 0) throw new EndOfStreamException();
                total += n;
            }
            return buf;
        }

        public static ExeInfo Inspect(string exePath)
        {
            exePath = System.IO.Path.GetFullPath(exePath);
            using (FileStream fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long len = fs.Length;
                if (len < UzFormat.HeaderSize + UzFormat.FooterSize)
                    throw new InvalidDataException("文件太小，里面没有 UltraZip 载荷");
                fs.Position = len - UzFormat.FooterSize;
                byte[] f = ReadExact(fs, UzFormat.FooterSize);
                if (Encoding.ASCII.GetString(f, 0, 8) != UzFormat.FooterMagic)
                    throw new InvalidDataException("尾部没有 UZIPFTR1 定位器：这只是一个尚未打包载荷的解压器模板");
                long payloadOffset = BitConverter.ToInt64(f, 8);
                long payloadLength = BitConverter.ToInt64(f, 16);
                if (payloadOffset <= 0 || payloadLength < UzFormat.HeaderSize
                    || payloadOffset + payloadLength + UzFormat.FooterSize != len)
                    throw new InvalidDataException("尾部定位器与文件长度不一致，解压器已损坏");
                if (payloadOffset % UzFormat.ReservedAlign != 0)
                    throw new InvalidDataException("载荷起点未按 64 KB 对齐，格式不是 UltraZip/1");
                fs.Position = payloadOffset;
                byte[] h = ReadExact(fs, UzFormat.HeaderSize);
                if (Encoding.ASCII.GetString(h, 0, 8) != UzFormat.HeaderMagic)
                    throw new InvalidDataException("载荷头魔数不是 UZIPHDR1");
                int version = BitConverter.ToInt32(h, 8);
                int headerSize = BitConverter.ToInt32(h, 12);
                if (version != 1 || headerSize != UzFormat.HeaderSize)
                    throw new InvalidDataException("不支持的载荷头版本 " + version);

                ExeInfo info = new ExeInfo();
                info.Path = exePath;
                info.FileLength = len;
                info.PayloadOffset = payloadOffset;
                info.PayloadLength = payloadLength;
                info.ChunkSize = BitConverter.ToInt32(h, 16);
                info.PlainLength = BitConverter.ToInt64(h, 20);
                info.ChunkCount = BitConverter.ToInt64(h, 28);
                info.DataOffset = BitConverter.ToInt64(h, 36);
                Buffer.BlockCopy(h, 52, info.Sha256, 0, 32);
                Buffer.BlockCopy(h, 84, info.KeyId, 0, 16);
                int nameLen = BitConverter.ToInt32(h, 100);
                if (info.ChunkSize <= 0 || info.ChunkSize > 64 * 1024 * 1024) throw new InvalidDataException("载荷头分块尺寸异常");
                if (nameLen < 0 || nameLen > 128) throw new InvalidDataException("载荷头文件名字段异常");
                if (info.ChunkCount != (info.PlainLength == 0 ? 0 : (info.PlainLength + info.ChunkSize - 1) / info.ChunkSize))
                    throw new InvalidDataException("载荷头分块计数与明文长度不符");
                if (info.DataOffset < payloadOffset + UzFormat.HeaderSize || info.DataOffset >= len + 1)
                    throw new InvalidDataException("载荷头 DataOffset 越界");
                info.OriginalName = Encoding.UTF8.GetString(h, 112, nameLen);
                return info;
            }
        }
    }

    internal static class UzCrypto
    {
        public const int KeySize = 32;
        public const int IvSize = 16;
        public const int MacSize = 32;
        public const int KdfIterations = 120000;

        public static string Hex(byte[] data)
        {
            StringBuilder sb = new StringBuilder(data.Length * 2);
            for (int i = 0; i < data.Length; i++) sb.Append(data[i].ToString("x2"));
            return sb.ToString();
        }

        public static byte[] FromHex(string hex)
        {
            if (hex == null) throw new FormatException("hex 为空");
            hex = hex.Trim();
            if (hex.Length == 0 || (hex.Length & 1) != 0) throw new FormatException("十六进制长度非法");
            byte[] r = new byte[hex.Length / 2];
            for (int i = 0; i < r.Length; i++)
                r[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return r;
        }

        public static byte[] HmacSha256(byte[] key, byte[] data)
        {
            using (HMACSHA256 h = new HMACSHA256(key)) return h.ComputeHash(data);
        }

        public static byte[] HmacLabel(byte[] key, string label)
        {
            return HmacSha256(key, Encoding.UTF8.GetBytes(label));
        }

        public static bool FixedEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        public static byte[] DeriveKek(byte[] masterKey, byte[] salt)
        {
            using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(masterKey, salt, KdfIterations, HashAlgorithmName.SHA256))
                return kdf.GetBytes(KeySize);
        }

        public static byte[] UnwrapDek(byte[] masterKey, byte[] salt, string checkHex, string wrapBase64)
        {
            try
            {
                byte[] kek = DeriveKek(masterKey, salt);
                byte[] check = HmacLabel(kek, "UZIP/1/verify");
                byte[] checkGiven = FromHex(checkHex);
                if (!FixedEquals(check, checkGiven)) throw new InvalidDataException("密钥不正确或密钥包已损坏");

                byte[] wrap = Convert.FromBase64String(wrapBase64);
                if (wrap.Length != IvSize + 48 + MacSize) throw new InvalidDataException("密钥包裹长度异常");
                byte[] iv = new byte[IvSize];
                byte[] ct = new byte[48];
                byte[] mac = new byte[MacSize];
                Buffer.BlockCopy(wrap, 0, iv, 0, IvSize);
                Buffer.BlockCopy(wrap, IvSize, ct, 0, 48);
                Buffer.BlockCopy(wrap, IvSize + 48, mac, 0, MacSize);

                byte[] macKey = HmacLabel(kek, "UZIP/1/wrap/mac");
                byte[] macInput = new byte[iv.Length + ct.Length];
                Buffer.BlockCopy(iv, 0, macInput, 0, iv.Length);
                Buffer.BlockCopy(ct, 0, macInput, iv.Length, ct.Length);
                if (!FixedEquals(mac, HmacSha256(macKey, macInput))) throw new InvalidDataException("密钥不正确或密钥包已损坏");

                byte[] encKey = HmacLabel(kek, "UZIP/1/wrap/enc");
                using (AesCryptoServiceProvider aes = new AesCryptoServiceProvider())
                {
                    aes.KeySize = 256;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = encKey;
                    aes.IV = iv;
                    using (ICryptoTransform dec = aes.CreateDecryptor())
                    {
                        byte[] dek = dec.TransformFinalBlock(ct, 0, ct.Length);
                        if (dek.Length != KeySize) throw new InvalidDataException("密钥不正确或密钥包已损坏");
                        return dek;
                    }
                }
            }
            catch (Exception ex)
            {
                if (ex is InvalidDataException) throw;
                throw new InvalidDataException("密钥不正确或密钥包已损坏");
            }
        }
    }

    internal static class Job
    {
        public static volatile bool Cancel;
    }

    internal sealed class ExtractResult
    {
        public string OutputPath = "";
        public long Bytes;
        public string Sha256Hex = "";
        public double Seconds;
        public string OriginalName = "";
    }

    internal static class Extractor
    {
        public static byte[] GetKeyId(byte[] dek)
        {
            byte[] full = UzCrypto.HmacLabel(dek, "UZIP/1/keyid");
            byte[] id = new byte[16];
            Buffer.BlockCopy(full, 0, id, 0, 16);
            return id;
        }

        public static byte[] ComputeRecordMac(byte[] macKey, long index, int plainLen, int cipherLen, byte[] iv, byte[] ct, int ctLen)
        {
            byte[] head = new byte[40];
            Encoding.ASCII.GetBytes(UzFormat.RecordPrefix).CopyTo(head, 0);
            Buffer.BlockCopy(BitConverter.GetBytes(index), 0, head, 8, 8);
            Buffer.BlockCopy(BitConverter.GetBytes(plainLen), 0, head, 16, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(cipherLen), 0, head, 20, 4);
            Buffer.BlockCopy(iv, 0, head, 24, 16);
            using (HMACSHA256 h = new HMACSHA256(macKey))
            {
                h.TransformBlock(head, 0, 40, null, 0);
                h.TransformBlock(ct, 0, ctLen, null, 0);
                h.TransformFinalBlock(new byte[0], 0, 0);
                return h.Hash;
            }
        }

        private static void ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = s.Read(buf, offset + total, count - total);
                if (n <= 0) throw new EndOfStreamException("解压器文件提前结束");
                total += n;
            }
        }

        public static ExtractResult Extract(string zipPath, string exePath, string outPath, string masterKeyHexOverride,
            Action<int, double, string> report)
        {
            Stopwatch sw = Stopwatch.StartNew();
            exePath = Path.GetFullPath(exePath);
            zipPath = Path.GetFullPath(zipPath);
            outPath = Path.GetFullPath(outPath);
            if (report == null) report = delegate(int a, double b, string c) { };

            ExeInfo info = ExeInfo.Inspect(exePath);
            report(0, 100, string.Format("定位器有效：载荷 @ 0x{0:X}，长度 {1}", info.PayloadOffset, FormatSize(info.PayloadLength)));

            KeyPackage pkg = KeyPackage.ReadFromFile(zipPath);
            FileInfo zfi = new FileInfo(zipPath);
            report(1, 100, string.Format("密钥包 {0} · {1:N0} 字节 · 目标 {2}", zfi.Name, zfi.Length, pkg.Name));

            byte[] masterKey;
            if (string.IsNullOrWhiteSpace(masterKeyHexOverride))
            {
                try { masterKey = UzCrypto.FromHex(pkg.MasterKeyHex); }
                catch (FormatException) { throw new InvalidDataException("密钥包里的主密钥格式错误"); }
            }
            else
            {
                try { masterKey = UzCrypto.FromHex(masterKeyHexOverride); }
                catch (FormatException) { throw new InvalidDataException("手动密钥格式错误：需要 64 个十六进制字符"); }
            }
            if (masterKey.Length != 32) throw new InvalidDataException("主密钥长度错误：需要 32 字节（64 个十六进制字符）");

            byte[] dek = UzCrypto.UnwrapDek(masterKey, UzCrypto.FromHex(pkg.SaltHex), pkg.CheckHex, pkg.WrapBase64);
            byte[] keyId = GetKeyId(dek);
            if (!UzCrypto.FixedEquals(keyId, info.KeyId))
                throw new InvalidDataException("密钥包与解压器不匹配：keyId 不同（这不是这一对的密钥）");
            byte[] pkgKeyId;
            try { pkgKeyId = UzCrypto.FromHex(pkg.KeyIdHex); }
            catch (FormatException) { pkgKeyId = new byte[0]; }
            if (!UzCrypto.FixedEquals(pkgKeyId, info.KeyId)
                || pkg.Size != info.PlainLength
                || !string.Equals(pkg.Sha256Hex, UzCrypto.Hex(info.Sha256), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("密钥包元数据与载荷头不一致（长度或 SHA-256 对不上）");
            report(2, 100, string.Format("HMAC 校验通过；DEK 已解包；keyId {0}… 与载荷匹配", info.KeyIdHex.Substring(0, 16)));

            string outDir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir)) Directory.CreateDirectory(outDir);
            string tempPath = outPath + ".part";
            bool success = false;
            try
            {
                byte[] dataEncKey = UzCrypto.HmacLabel(dek, "UZIP/1/data/enc");
                byte[] dataMacKey = UzCrypto.HmacLabel(dek, "UZIP/1/data/mac");
                int chunkSize = info.ChunkSize;
                long plainLength = info.PlainLength;
                long chunkCount = info.ChunkCount;

                using (FileStream inFs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                using (FileStream outFs = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.SequentialScan))
                using (AesCryptoServiceProvider aes = new AesCryptoServiceProvider())
                using (SHA256CryptoServiceProvider sha = new SHA256CryptoServiceProvider())
                {
                    aes.KeySize = 256;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = dataEncKey;

                    inFs.Position = info.DataOffset;
                    byte[] recHead = new byte[8];
                    byte[] iv = new byte[UzCrypto.IvSize];
                    byte[] mac = new byte[UzCrypto.MacSize];
                    byte[] ctBuf = new byte[chunkSize + UzCrypto.IvSize];
                    byte[] plainBuf = new byte[chunkSize + 32];
                    byte[] hashZero = new byte[0];
                    long done = 0;
                    long lastReport = 0;
                    for (long i = 0; i < chunkCount; i++)
                    {
                        if (Job.Cancel) throw new OperationCanceledException("已中止");
                        ReadExact(inFs, recHead, 0, 8);
                        int cipherLen = BitConverter.ToInt32(recHead, 0);
                        int plainLen = BitConverter.ToInt32(recHead, 4);
                        if (cipherLen <= 0 || cipherLen > chunkSize + UzCrypto.IvSize || (cipherLen & 15) != 0)
                            throw new InvalidDataException(string.Format("第 {0} 个分块密文长度非法：{1}", i, cipherLen));
                        if (plainLen <= 0 || plainLen > chunkSize)
                            throw new InvalidDataException(string.Format("第 {0} 个分块明文长度非法：{1}", i, plainLen));
                        ReadExact(inFs, iv, 0, iv.Length);
                        ReadExact(inFs, ctBuf, 0, cipherLen);
                        ReadExact(inFs, mac, 0, mac.Length);

                        byte[] calcMac = ComputeRecordMac(dataMacKey, i, plainLen, cipherLen, iv, ctBuf, cipherLen);
                        if (!UzCrypto.FixedEquals(calcMac, mac))
                            throw new InvalidDataException(string.Format("第 {0} 个分块 HMAC 校验失败：载荷被修改或密钥不匹配", i));

                        int got;
                        int tailLen;
                        using (ICryptoTransform dec = aes.CreateDecryptor(aes.Key, iv))
                        {
                            int n1 = dec.TransformBlock(ctBuf, 0, cipherLen, plainBuf, 0);
                            byte[] tail = dec.TransformFinalBlock(ctBuf, cipherLen, 0);
                            tailLen = tail.Length;
                            got = n1 + tailLen;
                            if (got != plainLen)
                                throw new InvalidDataException(string.Format("第 {0} 个分块解密后长度不符：{1} ≠ {2}", i, got, plainLen));
                            if (n1 > 0) { outFs.Write(plainBuf, 0, n1); sha.TransformBlock(plainBuf, 0, n1, null, 0); }
                            if (tailLen > 0) { outFs.Write(tail, 0, tailLen); sha.TransformBlock(tail, 0, tailLen, null, 0); }
                        }
                        done += plainLen;

                        long now = Environment.TickCount;
                        if (now - lastReport >= 120 || i == chunkCount - 1)
                        {
                            lastReport = now;
                            double pct = plainLength == 0 ? 100 : done * 100.0 / plainLength;
                            report(3, pct, string.Format("解密分块 {0:N0} / {1:N0} · {2} / {3}", i + 1, chunkCount, FormatSize(done), FormatSize(plainLength)));
                        }
                    }
                    outFs.Flush(true);
                    if (done != plainLength) throw new InvalidDataException(string.Format("还原长度不符：{0} ≠ {1}", done, plainLength));
                    sha.TransformFinalBlock(hashZero, 0, 0);
                    byte[] actual = sha.Hash;
                    if (!UzCrypto.FixedEquals(actual, info.Sha256))
                        throw new InvalidDataException("SHA-256 校验失败：还原结果与原文件不一致");
                    report(4, 100, "SHA-256 一致：" + UzCrypto.Hex(actual));

                    outFs.Close();
                    if (File.Exists(outPath)) File.Delete(outPath);
                    File.Move(tempPath, outPath);
                    report(5, 100, "已写出 " + outPath);
                    success = true;
                    sw.Stop();
                    ExtractResult r = new ExtractResult();
                    r.OutputPath = outPath;
                    r.Bytes = done;
                    r.Sha256Hex = UzCrypto.Hex(actual);
                    r.Seconds = sw.Elapsed.TotalSeconds;
                    r.OriginalName = info.OriginalName;
                    return r;
                }
            }
            finally
            {
                if (!success)
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                }
            }
        }

        public static string FormatSize(long bytes)
        {
            double v = bytes;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            if (u == 0) return bytes + " B";
            if (v >= 100) return string.Format("{0:0} {1}", v, units[u]);
            if (v >= 10) return string.Format("{0:0.0} {1}", v, units[u]);
            return string.Format("{0:0.00} {1}", v, units[u]);
        }
    }

    internal static class PairFinder
    {
        public static string FindKeyZipForExe(string exePath, ExeInfo info)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(exePath));
            string preferred = Path.Combine(dir, Path.GetFileNameWithoutExtension(exePath) + ".zip");
            if (File.Exists(preferred))
            {
                KeyPackage p = KeyPackage.TryReadFromFile(preferred);
                if (p != null && string.Equals(p.KeyIdHex, info.KeyIdHex, StringComparison.OrdinalIgnoreCase)) return preferred;
            }
            string[] zips;
            try { zips = Directory.GetFiles(dir, "*.zip", SearchOption.TopDirectoryOnly); }
            catch { return null; }
            int scanned = 0;
            for (int i = 0; i < zips.Length && scanned < 64; i++, scanned++)
            {
                if (string.Equals(zips[i], preferred, StringComparison.OrdinalIgnoreCase)) continue;
                KeyPackage p = KeyPackage.TryReadFromFile(zips[i]);
                if (p != null && string.Equals(p.KeyIdHex, info.KeyIdHex, StringComparison.OrdinalIgnoreCase)) return zips[i];
            }
            return null;
        }
    }

    /// <summary>命令行模式：--cli --key &lt;zip&gt; [--out &lt;path&gt;] [--log &lt;file&gt;] [--keyhex &lt;hex&gt;]</summary>
    internal static class CliMode
    {
        public static int Run(string[] args)
        {
            string key = null, outPath = null, logPath = null, keyHex = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--key" && i + 1 < args.Length) key = args[++i];
                else if (args[i] == "--out" && i + 1 < args.Length) outPath = args[++i];
                else if (args[i] == "--log" && i + 1 < args.Length) logPath = args[++i];
                else if (args[i] == "--keyhex" && i + 1 < args.Length) keyHex = args[++i];
            }
            StringBuilder log = new StringBuilder();
            int code = 1;
            try
            {
                string exePath = Application.ExecutablePath;
                ExeInfo info = ExeInfo.Inspect(exePath);
                if (string.IsNullOrEmpty(key)) key = PairFinder.FindKeyZipForExe(exePath, info);
                if (string.IsNullOrEmpty(key) || !File.Exists(key))
                    throw new FileNotFoundException("同目录找不到匹配的 1 KB 密钥包，请用 --key 指定");

                if (string.IsNullOrEmpty(outPath))
                {
                    // 命令行默认输出到当前目录，避免覆盖样片所在目录里的其他文件
                    KeyPackage pre = KeyPackage.ReadFromFile(key);
                    outPath = Path.Combine(Environment.CurrentDirectory, pre.Name);
                }
                log.AppendLine("zip=" + key);
                log.AppendLine("exe=" + exePath);
                log.AppendLine("out=" + outPath);
                ExtractResult r = Extractor.Extract(key, exePath, outPath, keyHex, delegate(int step, double pct, string msg)
                {
                    log.AppendLine(string.Format("[{0}/6] {1} {2:0.0}% {3}", step + 1, UzStepsExtract.Names[step], pct, msg));
                });
                log.AppendLine("OK bytes=" + r.Bytes + " sha256=" + r.Sha256Hex + " seconds=" + r.Seconds.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                code = 0;
            }
            catch (Exception ex)
            {
                log.AppendLine("FAIL " + ex.GetType().Name + ": " + ex.Message);
                code = 1;
            }
            if (!string.IsNullOrEmpty(logPath))
            {
                try { File.WriteAllText(logPath, log.ToString(), new UTF8Encoding(false)); } catch { }
            }
            return code;
        }
    }

    internal static class UzStepsExtract
    {
        public static readonly string[] Names =
        {
            "读取尾部定位器 UZIPFTR1",
            "打开 1 KB 密钥包",
            "校验密钥并解包 DEK",
            "逐块解密载荷",
            "SHA-256 无损校验",
            "写出还原文件"
        };
    }

    internal sealed class Card : Panel
    {
        public Card()
        {
            BackColor = Color.White;
            Padding = new Padding(0);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (Pen p = new Pen(Color.FromArgb(0xDC, 0xE3, 0xEB), 1))
                e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    internal sealed class FlatProgressBar : Control
    {
        private double _value;
        public double Value
        {
            get { return _value; }
            set { _value = Math.Max(0, Math.Min(100, value)); Invalidate(); }
        }
        public FlatProgressBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            Height = 10;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath gp = RoundRect(r, Height / 2))
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(0xDC, 0xE3, 0xEB)))
                e.Graphics.FillPath(bg, gp);
            int w = (int)((Width - 1) * (_value / 100.0));
            if (w > 0)
            {
                Rectangle fr = new Rectangle(0, 0, Math.Max(Height, w), Height - 1);
                using (GraphicsPath gp = RoundRect(fr, Height / 2))
                using (SolidBrush fg = new SolidBrush(Color.FromArgb(0x1F, 0x6F, 0xB2)))
                    e.Graphics.FillPath(fg, gp);
            }
        }
        private static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            GraphicsPath gp = new GraphicsPath();
            int d = radius * 2;
            gp.AddArc(r.X, r.Y, d, d, 180, 90);
            gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }
    }

    internal sealed class StubForm : Form
    {
        private static readonly Color CInk = Color.FromArgb(0x17, 0x21, 0x2B);
        private static readonly Color CDeep = Color.FromArgb(0x12, 0x32, 0x4F);
        private static readonly Color CAccent = Color.FromArgb(0x1F, 0x6F, 0xB2);
        private static readonly Color CMuted = Color.FromArgb(0x6B, 0x7A, 0x8C);
        private static readonly Color CLine = Color.FromArgb(0xDC, 0xE3, 0xEB);
        private static readonly Color CGreen = Color.FromArgb(0x1E, 0x8E, 0x5A);
        private static readonly Color CRed = Color.FromArgb(0xC0, 0x39, 0x2B);

        private readonly string[] _args;
        private ExeInfo _info;
        private string _keyPath;
        private string _outPathOverride;
        private volatile bool _running;
        private Thread _worker;

        private Label _lblExe, _lblKey, _lblTarget, _lblStatus, _lblResult;
        private Label[] _stepIcon = new Label[6];
        private Label[] _stepName = new Label[6];
        private Label[] _stepMsg = new Label[6];
        private FlatProgressBar _bar;
        private Button _btnStart, _btnPick, _btnClose, _btnFolder;
        private System.Windows.Forms.Timer _autoTimer;

        public StubForm(string[] args)
        {
            _args = args ?? new string[0];
            for (int i = 0; i < _args.Length; i++)
            {
                if (_args[i] == "--key" && i + 1 < _args.Length) _keyPath = _args[++i];
                else if (_args[i] == "--out" && i + 1 < _args.Length) _outPathOverride = _args[++i];
            }
            BuildUi();
        }

        private void BuildUi()
        {
            Text = "专用解压器 — UltraZip 自解密宿主";
            ClientSize = new Size(660, 604);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(0xF3, 0xF6, 0xFA);
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.Dpi;

            // 顶部白色工具栏
            Panel header = new Panel();
            header.Location = new Point(0, 0);
            header.Size = new Size(660, 72);
            header.BackColor = Color.White;
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(CLine)) e.Graphics.DrawLine(p, 0, 71, 660, 71);
            };
            Controls.Add(header);

            Label title = new Label();
            title.Text = "专用解压器";
            title.Font = new Font("Microsoft YaHei UI", 16F, FontStyle.Bold);
            title.ForeColor = CDeep;
            title.AutoSize = true;
            title.Location = new Point(22, 10);
            header.Controls.Add(title);

            Label sub = new Label();
            sub.Text = "UltraZip 自解密宿主 · PE 宿主 + 64 KB 预留区 + 加密载荷 + 32 字节定位器";
            sub.Font = new Font("Microsoft YaHei UI", 8.5F);
            sub.ForeColor = CMuted;
            sub.AutoSize = true;
            sub.Location = new Point(24, 44);
            header.Controls.Add(sub);

            Label badge = new Label();
            badge.Text = "1 KB 密钥包";
            badge.TextAlign = ContentAlignment.MiddleCenter;
            badge.BackColor = Color.FromArgb(0xE7, 0xF0, 0xF8);
            badge.ForeColor = CAccent;
            badge.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            badge.Location = new Point(526, 20);
            badge.Size = new Size(110, 26);
            header.Controls.Add(badge);

            // 信息卡片
            Card infoCard = new Card();
            infoCard.Location = new Point(20, 88);
            infoCard.Size = new Size(620, 106);
            Controls.Add(infoCard);
            _lblExe = AddInfoRow(infoCard, 12, "解压器");
            _lblKey = AddInfoRow(infoCard, 41, "密钥包");
            _lblTarget = AddInfoRow(infoCard, 70, "目标文件");

            // 步骤卡片
            Card stepCard = new Card();
            stepCard.Location = new Point(20, 206);
            stepCard.Size = new Size(620, 236);
            Controls.Add(stepCard);

            Label stepTitle = new Label();
            stepTitle.Text = "解密流程（6 步）";
            stepTitle.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            stepTitle.ForeColor = CDeep;
            stepTitle.AutoSize = true;
            stepTitle.Location = new Point(16, 10);
            stepCard.Controls.Add(stepTitle);

            for (int i = 0; i < 6; i++)
            {
                int y = 42 + i * 32;
                _stepIcon[i] = new Label();
                _stepIcon[i].Text = "○";
                _stepIcon[i].Font = new Font("Microsoft YaHei UI", 11F);
                _stepIcon[i].ForeColor = Color.FromArgb(0xA8, 0xB6, 0xC4);
                _stepIcon[i].Location = new Point(16, y - 2);
                _stepIcon[i].Size = new Size(24, 24);
                _stepIcon[i].TextAlign = ContentAlignment.MiddleCenter;
                stepCard.Controls.Add(_stepIcon[i]);

                _stepName[i] = new Label();
                _stepName[i].Text = UzStepsExtract.Names[i];
                _stepName[i].ForeColor = CInk;
                _stepName[i].Location = new Point(46, y + 1);
                _stepName[i].Size = new Size(150, 22);
                _stepName[i].AutoEllipsis = true;
                stepCard.Controls.Add(_stepName[i]);

                _stepMsg[i] = new Label();
                _stepMsg[i].Text = "等待";
                _stepMsg[i].ForeColor = CMuted;
                _stepMsg[i].Location = new Point(198, y + 1);
                _stepMsg[i].Size = new Size(408, 22);
                _stepMsg[i].AutoEllipsis = true;
                stepCard.Controls.Add(_stepMsg[i]);
            }

            _bar = new FlatProgressBar();
            _bar.Location = new Point(20, 454);
            _bar.Size = new Size(620, 10);
            Controls.Add(_bar);

            _lblStatus = new Label();
            _lblStatus.Text = "正在检查密钥包…";
            _lblStatus.Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
            _lblStatus.ForeColor = CDeep;
            _lblStatus.AutoEllipsis = true;
            _lblStatus.Location = new Point(20, 472);
            _lblStatus.Size = new Size(620, 24);
            Controls.Add(_lblStatus);

            _lblResult = new Label();
            _lblResult.Text = "";
            _lblResult.ForeColor = CAccent;
            _lblResult.AutoEllipsis = true;
            _lblResult.Location = new Point(20, 498);
            _lblResult.Size = new Size(620, 22);
            Controls.Add(_lblResult);

            _btnFolder = MakeButton("打开所在文件夹", 20, 530, 132, false);
            _btnFolder.Visible = false;
            _btnFolder.Click += delegate { OpenFolder(); };
            Controls.Add(_btnFolder);

            _btnPick = MakeButton("更换密钥包…", 294, 530, 126, false);
            _btnPick.Click += delegate { PickKey(); };
            Controls.Add(_btnPick);

            _btnStart = MakeButton("开始解压", 430, 530, 104, true);
            _btnStart.Click += delegate { StartOrShowResult(); };
            Controls.Add(_btnStart);

            _btnClose = MakeButton("退出", 544, 530, 96, false);
            _btnClose.Click += delegate { Close(); };
            Controls.Add(_btnClose);

            Panel statusBar = new Panel();
            statusBar.Location = new Point(0, 574);
            statusBar.Size = new Size(660, 30);
            statusBar.BackColor = Color.FromArgb(0x16, 0x32, 0x4F);
            Controls.Add(statusBar);
            Label footer = new Label();
            footer.Text = "UltraZip 娱乐项目 · “无损压缩到 1 KB”的真相：解压器把源文件背在身上";
            footer.ForeColor = Color.FromArgb(0xD8, 0xE6, 0xF2);
            footer.Font = new Font("Microsoft YaHei UI", 8.5F);
            footer.Location = new Point(14, 6);
            footer.Size = new Size(630, 20);
            statusBar.Controls.Add(footer);
        }

        private Label AddInfoRow(Card card, int y, string caption)
        {
            Label cap = new Label();
            cap.Text = caption;
            cap.ForeColor = CMuted;
            cap.Location = new Point(16, y);
            cap.Size = new Size(70, 22);
            card.Controls.Add(cap);
            Label val = new Label();
            val.ForeColor = CInk;
            val.Location = new Point(92, y);
            val.Size = new Size(512, 22);
            val.AutoEllipsis = true;
            card.Controls.Add(val);
            return val;
        }

        private Button MakeButton(string text, int x, int y, int w, bool primary)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, 32);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.Cursor = Cursors.Hand;
            if (primary)
            {
                b.BackColor = CAccent;
                b.ForeColor = Color.White;
                b.FlatAppearance.BorderColor = Color.FromArgb(0x15, 0x50, 0x7F);
            }
            else
            {
                b.BackColor = Color.White;
                b.ForeColor = CInk;
                b.FlatAppearance.BorderColor = CLine;
            }
            return b;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            LoadInfo();
            if (_info != null && !string.IsNullOrEmpty(_keyPath) && File.Exists(_keyPath))
            {
                _autoTimer = new System.Windows.Forms.Timer();
                _autoTimer.Interval = 450;
                _autoTimer.Tick += delegate
                {
                    _autoTimer.Stop();
                    _autoTimer.Dispose();
                    StartExtract();
                };
                _autoTimer.Start();
            }
        }

        private void LoadInfo()
        {
            try
            {
                _info = ExeInfo.Inspect(Application.ExecutablePath);
                _lblExe.Text = string.Format("{0} · {1}（{2:N0} 字节）", Path.GetFileName(_info.Path),
                    Extractor.FormatSize(_info.FileLength), _info.FileLength);
                _lblTarget.Text = string.Format("{0} · {1}（{2:N0} 字节）", _info.OriginalName,
                    Extractor.FormatSize(_info.PlainLength), _info.PlainLength);
                if (string.IsNullOrEmpty(_keyPath)) _keyPath = PairFinder.FindKeyZipForExe(_info.Path, _info);
                UpdateKeyLabel();
                if (string.IsNullOrEmpty(_keyPath))
                {
                    _lblKey.Text = "同目录未找到匹配的 1 KB 密钥包（点“更换密钥包…”手动选择）";
                    _lblStatus.Text = "缺少密钥包";
                    _btnStart.Enabled = false;
                }
                else
                {
                    _lblStatus.Text = "已找到密钥包，准备就绪";
                }
            }
            catch (Exception ex)
            {
                _lblExe.Text = Path.GetFileName(Application.ExecutablePath);
                _lblKey.Text = "—";
                _lblTarget.Text = "—";
                _lblStatus.Text = "这是一个尚未打包载荷的解压器模板";
                _lblResult.Text = ex.Message;
                _btnStart.Enabled = false;
                _btnPick.Enabled = false;
            }
        }

        private void UpdateKeyLabel()
        {
            if (string.IsNullOrEmpty(_keyPath)) { _lblKey.Text = "—"; return; }
            try
            {
                FileInfo fi = new FileInfo(_keyPath);
                KeyPackage pkg = KeyPackage.ReadFromFile(_keyPath);
                _lblKey.Text = string.Format("{0} · {1}（{2:N0} 字节）", fi.Name, Extractor.FormatSize(fi.Length), fi.Length);
                if (_info != null && !string.Equals(pkg.KeyIdHex, _info.KeyIdHex, StringComparison.OrdinalIgnoreCase))
                {
                    _lblResult.Text = "警告：这个密钥包的 keyId 与当前解压器不匹配";
                    _lblResult.ForeColor = CRed;
                }
                else if (_info != null)
                {
                    _lblResult.Text = "";
                    _lblResult.ForeColor = CAccent;
                }
            }
            catch (Exception ex)
            {
                _lblKey.Text = "密钥包无法读取：" + ex.Message;
            }
        }

        private void PickKey()
        {
            if (_running) return;
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择 UltraZip 1 KB 密钥包";
                dlg.Filter = "UltraZip 密钥包 (*.zip)|*.zip|所有文件 (*.*)|*.*";
                string dir = _keyPath != null ? Path.GetDirectoryName(_keyPath) : Path.GetDirectoryName(Application.ExecutablePath);
                if (!string.IsNullOrEmpty(dir)) dlg.InitialDirectory = dir;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _keyPath = dlg.FileName;
                UpdateKeyLabel();
                _btnStart.Enabled = _info != null;
                _lblStatus.Text = "已选择密钥包，准备就绪";
            }
        }

        private void StartOrShowResult()
        {
            if (_running) return;
            if (!_btnFolder.Visible) StartExtract();
            else OpenFolder();
        }

        private void ResetSteps()
        {
            for (int i = 0; i < 6; i++)
            {
                _stepIcon[i].Text = "○";
                _stepIcon[i].ForeColor = Color.FromArgb(0xA8, 0xB6, 0xC4);
                _stepName[i].ForeColor = CInk;
                _stepMsg[i].Text = "等待";
                _stepMsg[i].ForeColor = CMuted;
            }
            _bar.Value = 0;
            _lblResult.Text = "";
            _lblResult.ForeColor = CAccent;
        }

        private void StartExtract()
        {
            if (_running || _info == null) return;
            if (string.IsNullOrEmpty(_keyPath) || !File.Exists(_keyPath))
            {
                MessageBox.Show(this, "没有找到匹配的 1 KB 密钥包，请先选择密钥包。", "专用解压器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string outPath = _outPathOverride;
            if (string.IsNullOrEmpty(outPath))
                outPath = Path.Combine(Path.GetDirectoryName(_info.Path), _info.OriginalName);

            ResetSteps();
            Job.Cancel = false;
            _running = true;
            _btnStart.Enabled = false;
            _btnPick.Enabled = false;
            _btnFolder.Visible = false;
            _lblStatus.Text = "正在解压…";
            _lblStatus.ForeColor = CDeep;

            string zipPath = _keyPath;
            string exePath = _info.Path;
            _worker = new Thread(delegate()
            {
                ExtractResult result = null;
                Exception error = null;
                try
                {
                    result = Extractor.Extract(zipPath, exePath, outPath, null, delegate(int step, double pct, string msg)
                    {
                        int s = step; double p = pct; string m = msg;
                        try { BeginInvoke(new Action(delegate { OnProgress(s, p, m); })); }
                        catch { }
                    });
                }
                catch (Exception ex) { error = ex; }
                try { BeginInvoke(new Action(delegate { OnFinished(result, error); })); }
                catch { }
            });
            _worker.IsBackground = true;
            _worker.Start();
        }

        private void OnProgress(int step, double pct, string msg)
        {
            if (step < 0 || step > 5) return;
            for (int i = 0; i < 6; i++)
            {
                if (i < step)
                {
                    if (_stepIcon[i].Text != "✓") { _stepIcon[i].Text = "✓"; _stepIcon[i].ForeColor = CGreen; }
                }
                else if (i == step)
                {
                    _stepIcon[i].Text = "●";
                    _stepIcon[i].ForeColor = CAccent;
                    _stepName[i].ForeColor = CDeep;
                    _stepMsg[i].Text = msg;
                    _stepMsg[i].ForeColor = CInk;
                }
            }
            _bar.Value = step <= 4 ? (step + pct / 100.0) / 6.0 * 100.0 : 100.0;
        }

        private void OnFinished(ExtractResult result, Exception error)
        {
            _running = false;
            _btnPick.Enabled = true;
            if (error == null && result != null)
            {
                for (int i = 0; i < 6; i++)
                {
                    _stepIcon[i].Text = "✓";
                    _stepIcon[i].ForeColor = CGreen;
                    _stepName[i].ForeColor = CInk;
                }
                _bar.Value = 100;
                _lblStatus.Text = "还原完成 · 无损校验通过";
                _lblStatus.ForeColor = CGreen;
                _lblResult.ForeColor = CAccent;
                _lblResult.Text = string.Format("{0} · {1}（{2:N0} 字节）· SHA-256 一致 · {3:0.0} 秒 · → {4}",
                    result.OriginalName, Extractor.FormatSize(result.Bytes), result.Bytes, result.Seconds, result.OutputPath);
                _btnFolder.Visible = true;
                _btnStart.Enabled = true;
                _btnStart.Text = "再次解压";
            }
            else
            {
                int cur = 0;
                for (int i = 0; i < 6; i++)
                {
                    if (_stepIcon[i].Text == "●") cur = i;
                }
                _stepIcon[cur].Text = "✗";
                _stepIcon[cur].ForeColor = CRed;
                _stepName[cur].ForeColor = CRed;
                _lblStatus.Text = "解压失败";
                _lblStatus.ForeColor = CRed;
                _lblResult.ForeColor = CRed;
                string msg = error is OperationCanceledException ? "已中止" : error.Message;
                _stepMsg[cur].Text = msg;
                _lblResult.Text = msg;
                _btnStart.Enabled = true;
                MessageBox.Show(this, msg, "专用解压器", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OpenFolder()
        {
            try
            {
                string target = _outPathOverride;
                if (string.IsNullOrEmpty(target) && _info != null)
                    target = Path.Combine(Path.GetDirectoryName(_info.Path), _info.OriginalName);
                if (!string.IsNullOrEmpty(target) && File.Exists(target))
                    Process.Start("explorer.exe", "/select,\"" + target + "\"");
                else
                    Process.Start("explorer.exe", "\"" + Path.GetDirectoryName(Application.ExecutablePath) + "\"");
            }
            catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_running && e.CloseReason == CloseReason.UserClosing)
            {
                if (MessageBox.Show(this, "正在解压，确定要中止并退出吗？", "专用解压器",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                Job.Cancel = true;
            }
            base.OnFormClosing(e);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--cli") return CliMode.Run(args);
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new StubForm(args));
            return 0;
        }
    }
}