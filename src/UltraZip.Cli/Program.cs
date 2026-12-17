using System.Text;
using UltraZip.Core.Crypto;
using UltraZip.Core.Extraction;
using UltraZip.Core.Format;
using UltraZip.Core.KeyPackage;
using UltraZip.Core.Packing;

Console.OutputEncoding = Encoding.UTF8;

string? Arg(string[] a, string name)
{
    for (int i = 0; i < a.Length - 1; i++)
        if (a[i] == name) return a[i + 1];
    return null;
}

string DefaultStub()
{
    string p = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "stub", "专用解压器.exe"));
    if (File.Exists(p)) return p;
    p = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "stub", "专用解压器.exe"));
    return p;
}

void PrintResult(UzPackResult r)
{
    Console.WriteLine($"源文件    : {r.SourcePath}");
    Console.WriteLine($"源大小    : {UzSize.WithBytes(r.SourceSize)}");
    Console.WriteLine($"专用解压器: {r.ExePath}  ({UzSize.WithBytes(r.ExeSize)})");
    Console.WriteLine($"密钥包    : {r.ZipPath}  ({UzSize.WithBytes(r.ZipSize)})");
    Console.WriteLine($"载荷起点  : 0x{r.PayloadOffset:X}（64 KB 对齐）  载荷长度 {r.PayloadLength:N0}  B  分块 {r.ChunkCount:N0} × {r.ChunkSize:N0} B");
    Console.WriteLine($"SHA-256   : {r.Sha256Hex}");
    Console.WriteLine($"对外口径  : 压缩率 {r.ClaimedRatio * 100:0.000000}%（{UzSize.Format(r.SourceSize)} → 1.0 KB）");
    Console.WriteLine($"诚实口径  : 净增 {r.HonestOverhead:N0} 字节（解压器 {r.ExeSize:N0} + 密钥包 {r.ZipSize:N0} − 源 {r.SourceSize:N0}）");
    Console.WriteLine($"耗时      : {r.Elapsed.TotalSeconds:0.00} s");
    if (r.ExeSize >= 4294967296L)
        Console.WriteLine("提示      : 专用解压器.exe ≥ 4 GiB，超过 Windows 能加载的 EXE 大小上限（双击会报“不是有效的 Win32 应用程序”）。\n            密钥包与加密格式依然有效：可用 uzip unpack 或 UltraZip Studio“验证解压”还原；仅这个超大 exe 不能直接当程序启动。");
}

int Main(string[] args)
{
    if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
    {
        Console.WriteLine("uzip — UltraZip 极限压缩工作台命令行（娱乐项目）");
        Console.WriteLine("  pack   <source> --out <dir> [--stub <专用解压器模板.exe>]");
        Console.WriteLine("  info   <密钥包.zip>");
        Console.WriteLine("  unpack <密钥包.zip> [--exe <专用解压器.exe>] [--out <输出文件>] [--key <64位hex>]");
        Console.WriteLine("  verify <专用解压器.exe>");
        Console.WriteLine("  selftest <source>   （打包 → 解压 → SHA-256 对比 → 错误密钥必须失败）");
        return 0;
    }

    try
    {
        switch (args[0])
        {
            case "pack":
            {
                string src = Path.GetFullPath(args[1]);
                string outDir = Path.GetFullPath(Arg(args, "--out") ?? Path.Combine(Path.GetDirectoryName(src)!, Path.GetFileNameWithoutExtension(src) + "-极限压缩"));
                string stub = Path.GetFullPath(Arg(args, "--stub") ?? DefaultStub());
                var r = UzPacker.Pack(src, stub, outDir, progress: new SyncProgress());
                PrintResult(r);
                return 0;
            }
            case "info":
            {
                string zip = Path.GetFullPath(args[1]);
                var pkg = UzKeyPackage.ReadFromFile(zip);
                Console.WriteLine($"密钥包    : {zip}  ({new FileInfo(zip).Length:N0} 字节)");
                Console.WriteLine($"目标文件  : {pkg.Name}  ({UzSize.WithBytes(pkg.Size)})");
                Console.WriteLine($"SHA-256   : {pkg.Sha256Hex}");
                Console.WriteLine($"keyId     : {pkg.KeyIdHex}");
                Console.WriteLine($"分块      : {pkg.Chunk:N0} B");
                Console.WriteLine($"主密钥    : {pkg.MasterKeyHex}");
                string? exe = UzExtractor.FindExeForZip(zip, pkg);
                Console.WriteLine($"配对解压器: {(exe ?? "（同目录未找到）")}");
                if (exe != null)
                {
                    var info = UzExtractor.InspectExe(exe);
                    Console.WriteLine($"解压器大小: {UzSize.WithBytes(info.FileLength)}  PE 末尾 {info.ImageEnd:N0}  载荷 @ 0x{info.PayloadOffset:X}");
                }
                return 0;
            }
            case "unpack":
            {
                string zip = Path.GetFullPath(args[1]);
                var pkg = UzKeyPackage.ReadFromFile(zip);
                string exe = Path.GetFullPath(Arg(args, "--exe") ?? UzExtractor.FindExeForZip(zip, pkg)
                    ?? throw new InvalidOperationException("同目录找不到匹配的解压器，请用 --exe 指定"));
                string outPath = Path.GetFullPath(Arg(args, "--out") ?? Path.Combine(Path.GetDirectoryName(exe)!, pkg.Name));
                string? key = Arg(args, "--key");
                var r = UzExtractor.Extract(zip, exe, outPath, key, new SyncProgress());
                Console.WriteLine($"已还原    : {r.OutputPath}  ({UzSize.WithBytes(r.BytesWritten)})");
                Console.WriteLine($"SHA-256   : {r.Sha256Hex}  （与载荷头一致 ✓）");
                Console.WriteLine($"耗时      : {r.Elapsed.TotalSeconds:0.00} s");
                return 0;
            }
            case "verify":
            {
                var info = UzExtractor.InspectExe(Path.GetFullPath(args[1]));
                Console.WriteLine($"解压器    : {info.Path}");
                Console.WriteLine($"文件大小  : {UzSize.WithBytes(info.FileLength)}  PE 末尾 {info.ImageEnd:N0}  预留区 {info.PayloadOffset - info.ImageEnd:N0} B");
                Console.WriteLine($"载荷      : @ 0x{info.PayloadOffset:X}  长度 {info.PayloadLength:N0}  Footer {(info.FooterValid ? "OK" : "BAD")}");
                Console.WriteLine($"目标文件  : {info.Header.OriginalName}  ({UzSize.WithBytes(info.Header.PlainLength)})  分块 {info.Header.ChunkCount:N0} × {info.Header.ChunkSize:N0} B");
                Console.WriteLine($"SHA-256   : {info.Sha256Hex}");
                Console.WriteLine($"keyId     : {info.KeyIdHex}");
                return 0;
            }
            case "selftest":
            {
                string src = Path.GetFullPath(args[1]);
                string stub = Path.GetFullPath(Arg(args, "--stub") ?? DefaultStub());
                string root = Path.Combine(Path.GetTempPath(), "uzip-selftest-" + Guid.NewGuid().ToString("N")[..8]);
                Directory.CreateDirectory(root);
                try
                {
                    Console.WriteLine("== 1. pack ==");
                    var r = UzPacker.Pack(src, stub, root, progress: null);
                    PrintResult(r);
                    if (r.ZipSize != 1024) throw new Exception("密钥包不是 1024 字节");
                    if (r.ExeSize != r.PayloadOffset + r.PayloadLength + 32) throw new Exception("解压器长度与定位器不一致");
                    Console.WriteLine("== 2. verify ==");
                    var info = UzExtractor.InspectExe(r.ExePath);
                    Console.WriteLine($"Footer OK={info.FooterValid}, keyId={info.KeyIdHex}");
                    Console.WriteLine("== 3. unpack ==");
                    string outPath = Path.Combine(root, "restored", r.SourceSize > 0 ? Path.GetFileName(r.SourcePath) : "empty.bin");
                    var ex = UzExtractor.Extract(r.ZipPath, r.ExePath, outPath);
                    Console.WriteLine($"还原 {UzSize.WithBytes(ex.BytesWritten)}，耗时 {ex.Elapsed.TotalSeconds:0.00}s，SHA-256 {ex.Sha256Hex}");
                    string srcHash = UzCrypto.Hex(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(src)));
                    if (!srcHash.Equals(ex.Sha256Hex, StringComparison.OrdinalIgnoreCase)) throw new Exception("SHA-256 不一致");
                    Console.WriteLine("SHA-256 与源文件一致 ✓");
                    Console.WriteLine("== 4. 错误密钥必须被拒绝 ==");
                    var bad = new byte[32];
                    Array.Fill(bad, (byte)0xEE);
                    string badHex = UzCrypto.Hex(bad) == r.MasterKeyHex ? "00" + r.MasterKeyHex[2..] : UzCrypto.Hex(bad);
                    bool rejected = false;
                    try { UzExtractor.Extract(r.ZipPath, r.ExePath, outPath + ".bad", badHex); }
                    catch (InvalidDataException e2) { rejected = true; Console.WriteLine("拒绝原因: " + e2.Message); }
                    if (!rejected) throw new Exception("错误密钥竟然通过了！");
                    if (File.Exists(outPath + ".bad")) throw new Exception("失败后残留输出文件");
                    Console.WriteLine("错误密钥已拒绝 ✓");
                    Console.WriteLine("SELFTEST PASS");
                    return 0;
                }
                finally
                {
                    try { Directory.Delete(root, true); } catch { }
                }
            }
            default:
                Console.WriteLine("未知命令: " + args[0]);
                return 2;
        }
    }
    catch (Exception ex)
    {
        Console.WriteLine("失败: " + ex.Message);
        return 1;
    }
}

return Main(args);

sealed class SyncProgress : IProgress<UzProgress>
{
    private int _lastStep = -1;
    public void Report(UzProgress value)
    {
        if (value.Step != _lastStep || value.Percent >= 100)
        {
            Console.WriteLine($"  [{value.Step + 1}/6] {value.StepName} — {value.Message}");
            _lastStep = value.Step;
        }
    }
}