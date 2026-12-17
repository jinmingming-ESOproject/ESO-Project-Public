using System.Text;
using Eso.Core.Crypto;
using Eso.Core.Format;
using Eso.Core.Iso;
using Eso.Core.Packing;
using Eso.Core.Vfs;

namespace Eso.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 0) return Help();

        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "create" => Create(args),
                "create-image" => CreateImage(args),
                "info" => Info(args),
                "verify" => Verify(args),
                "extract" => Extract(args),
                "decrypt" => Decrypt(args),
                "help" or "-h" or "--help" => Help(),
                _ => Unknown(args[0]),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("错误：" + ex.Message);
            return 2;
        }
    }

    private static int Help()
    {
        Console.WriteLine("""
ESO 命令行工具 v2.0

  eso create  --source <目录> --out <文件.eso> --read-key <只读密钥> --write-key <写入密钥>
              [--recovery-key <鼠标恢复密钥>] [--stub <Eso.Host.exe>] [--label <卷标>]
              [--iterations <次数>] [--ui <界面.json>] [--write-layer] [--stream-iso]
  eso create-image --out <文件.eso> --size-mb <64-2048> --read-key <只读密钥> --write-key <写入密钥>
              [--vhdx] [--recovery-key <鼠标恢复密钥>] [--stub <Eso.Host.exe>] [--label <卷标>]
              [--ui <界面.json>]   （生成动态 VHD/VHDX）
  eso info    <文件.eso>
  eso verify  <文件.eso> --key <密钥>
  eso extract <文件.eso> --key <密钥> --out <目录>
  eso decrypt <文件.eso> --key <密钥> --out <文件.iso|文件.vhd|文件.vhdx>
  eso help
""");
        return 0;
    }

    private static string? Option(string[] args, string name)
    {
        for (int i = 1; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    private static string? Positional(string[] args)
        => args.Length > 1 && !args[1].StartsWith("-", StringComparison.Ordinal) ? args[1] : null;

    private static int Create(string[] args)
    {
        var source = Option(args, "--source");
        var output = Option(args, "--out");
        var readKey = Option(args, "--read-key");
        var writeKey = Option(args, "--write-key");
        var recoveryKey = Option(args, "--recovery-key");
        var stub = Option(args, "--stub") ?? FindStub();
        if (source is null || output is null || readKey is null || writeKey is null)
        {
            Console.Error.WriteLine("缺少参数：--source --out --read-key --write-key");
            return 1;
        }
        if (stub is null || !File.Exists(stub))
        {
            Console.Error.WriteLine("找不到宿主存根，请用 --stub 指定 Eso.Host.exe（需为单文件发布版本）。");
            return 1;
        }

        var progress = new Progress<double>(p => Console.Write($"\r生成中… {p * 100,5:0.0}%"));
        var uiPath = Option(args, "--ui");
        if (uiPath is not null && !File.Exists(uiPath))
        {
            Console.Error.WriteLine("界面定义文件不存在：" + uiPath);
            return 1;
        }
        var uiManifest = uiPath is null ? null : File.ReadAllBytes(Path.GetFullPath(uiPath));
        var result = EsoPacker.Create(new EsoPackOptions
        {
            SourceDirectory = Path.GetFullPath(source),
            OutputPath = Path.GetFullPath(output),
            ReadKey = readKey,
            WriteKey = writeKey,
            RecoveryKey = recoveryKey,
            HostStubPath = Path.GetFullPath(stub),
            EnableIsoWriteLayer = args.Contains("--write-layer", StringComparer.OrdinalIgnoreCase),
            EnableIsoStreaming = args.Contains("--stream-iso", StringComparer.OrdinalIgnoreCase),
            VolumeLabel = Option(args, "--label") ?? "ESO VOLUME",
            Iterations = uint.TryParse(Option(args, "--iterations"), out var it) ? it : EsoHeader.DefaultIterations,
            UiManifest = uiManifest,
            Progress = progress,
        });
        Console.WriteLine();
        Console.WriteLine($"完成：{result.Path}");
        Console.WriteLine($"文件数：{result.EntryCount}  镜像大小：{result.PlainLength:N0}  容器大小：{result.FileSize:N0}");
        return 0;
    }

    private static int CreateImage(string[] args)
    {
        var output = Option(args, "--out");
        var readKey = Option(args, "--read-key");
        var writeKey = Option(args, "--write-key");
        var recoveryKey = Option(args, "--recovery-key");
        var stub = Option(args, "--stub") ?? FindStub();
        if (output is null || readKey is null || writeKey is null)
        {
            Console.Error.WriteLine("缺少参数：--out --read-key --write-key");
            return 1;
        }
        if (stub is null || !File.Exists(stub))
        {
            Console.Error.WriteLine("找不到宿主存根，请用 --stub 指定 Eso.Host.exe（需为单文件发布版本）。");
            return 1;
        }
        bool vhdx = args.Contains("--vhdx", StringComparer.OrdinalIgnoreCase);
        long sizeMb = 512;
        long maxSize = vhdx ? EsoBlankVhdx.MaximumSizeMb : EsoBlankVhd.MaximumSizeMb;
        if (!long.TryParse(Option(args, "--size-mb"), out sizeMb) || sizeMb < 64 || sizeMb > maxSize)
        {
            Console.Error.WriteLine($"--size-mb 必须是 64–{maxSize} 之间的整数（{(vhdx ? "VHDX" : "VHD")}）。");
            return 1;
        }
        var uiPath = Option(args, "--ui");
        if (uiPath is not null && !File.Exists(uiPath))
        {
            Console.Error.WriteLine("界面定义文件不存在：" + uiPath);
            return 1;
        }
        var uiManifest = uiPath is null ? null : File.ReadAllBytes(Path.GetFullPath(uiPath));
        var progress = new Progress<double>(p => Console.Write($"\r生成中… {p * 100,5:0.0}%"));
        var result = EsoPacker.CreateImageBlank(new EsoVhdPackOptions
        {
            OutputPath = Path.GetFullPath(output),
            ReadKey = readKey,
            WriteKey = writeKey,
            RecoveryKey = recoveryKey,
            HostStubPath = Path.GetFullPath(stub),
            Format = vhdx ? EsoImageFormat.Vhdx : EsoImageFormat.Vhd,
            SizeMb = sizeMb,
            VolumeLabel = Option(args, "--label") ?? "ESO VOLUME",
            Iterations = uint.TryParse(Option(args, "--iterations"), out var it) ? it : EsoHeader.DefaultIterations,
            UiManifest = uiManifest,
            Progress = progress,
        });
        Console.WriteLine();
        Console.WriteLine($"完成：{result.Path}");
        Console.WriteLine($"载荷：动态 {(vhdx ? "VHDX" : "VHD")}（最大 {sizeMb} MB，按写入增长）  容器大小：{result.FileSize:N0}");
        Console.WriteLine("首次打开后请用磁盘管理把虚拟磁盘格式化为 NTFS 或 exFAT。");
        return 0;
    }

    private static int Info(string[] args)
    {
        var path = Positional(args);
        if (path is null) { Console.Error.WriteLine("用法：eso info <文件.eso>"); return 1; }
        using var container = EsoContainer.Open(Path.GetFullPath(path));
        Console.WriteLine($"文件：{container.FilePath}");
        Console.WriteLine($"文件大小：{container.FileLength:N0}");
        Console.WriteLine($"PE 镜像结束：{container.ImageEnd:N0}");
        Console.WriteLine($"载荷偏移：{container.PayloadOffset:N0}  载荷长度：{container.PayloadLength:N0}");
        Console.WriteLine($"版本：{container.Header.Version}  分块：{container.Header.ChunkSize:N0} × {container.Header.ChunkCount}");
        string payload = container.Header.IsVhdxPayload ? "VHDX 镜像"
            : container.Header.IsVhdPayload ? "VHD 镜像"
            : container.Header.HasIsoWriteLayer ? "ISO 卷（COW 写入层）" : "ISO 卷（只读）";
        Console.WriteLine($"明文载荷大小：{container.Header.PlainLength:N0}（{payload}）");
        Console.WriteLine($"KDF 迭代：{container.Header.Iterations:N0}");
        Console.WriteLine($"卷标识：{Convert.ToHexString(container.Header.VolumeId)}");
        Console.WriteLine($"界面清单：{(container.UiManifest is { Length: > 0 } ? $"{container.UiManifest.Length} 字节" : "无（固定安全壳）")}");
        Console.WriteLine($"只读密钥校验：{Convert.ToHexString(container.Header.ReadVerifier)[..16]}…");
        Console.WriteLine($"写入密钥校验：{Convert.ToHexString(container.Header.WriteVerifier)[..16]}…");
        Console.WriteLine($"恢复密钥块：{(container.Header.HasRecovery ? "有（鼠标轨迹恢复密钥）" : "无")}");
        return 0;
    }

    private static int Verify(string[] args)
    {
        var path = Positional(args);
        var key = Option(args, "--key");
        if (path is null || key is null) { Console.Error.WriteLine("用法：eso verify <文件.eso> --key <密钥>"); return 1; }
        using var container = EsoContainer.Open(Path.GetFullPath(path));
        var unlocked = EsoCrypto.Unlock(container.Header, key);
        container.VerifySample(unlocked.Dek);
        Console.WriteLine($"密钥有效。角色：{RoleText(unlocked.Role)}");
        return 0;
    }

    private static int Extract(string[] args)
    {
        var path = Positional(args);
        var key = Option(args, "--key");
        var output = Option(args, "--out");
        if (path is null || key is null || output is null)
        {
            Console.Error.WriteLine("用法：eso extract <文件.eso> --key <密钥> --out <目录>");
            return 1;
        }

        var fullOut = Path.GetFullPath(output);
        Directory.CreateDirectory(fullOut);
        using var container = EsoContainer.Open(Path.GetFullPath(path));
        if (container.Header.IsImagePayload)
        {
            Console.Error.WriteLine("该容器是 VHD/VHDX 镜像载荷，不能按 ISO 导出；请用 eso decrypt --out <文件.vhd|文件.vhdx> 导出镜像。");
            return 1;
        }
        var unlocked = EsoCrypto.Unlock(container.Header, key);
        var isoFile = Path.Combine(fullOut, ".eso-extract-" + Guid.NewGuid().ToString("N") + ".iso");
        try
        {
            container.DecryptTo(isoFile, unlocked.Dek);
            Iso9660Reader.Extract(isoFile, fullOut);
            var indexFile = Path.Combine(fullOut, DiskTree.ReservedDirectory, VfsIndex.IndexFileName);
            if (File.Exists(indexFile))
            {
                VfsIndex.Apply(fullOut, File.ReadAllBytes(indexFile));
                try { Directory.Delete(Path.Combine(fullOut, DiskTree.ReservedDirectory), true); } catch { }
            }
            Console.WriteLine($"已导出到：{fullOut}（角色：{RoleText(unlocked.Role)}）");
            return 0;
        }
        finally
        {
            try { File.Delete(isoFile); } catch { }
        }
    }

    private static int Decrypt(string[] args)
    {
        var path = Positional(args);
        var key = Option(args, "--key");
        var output = Option(args, "--out");
        if (path is null || key is null || output is null)
        {
            Console.Error.WriteLine("用法：eso decrypt <文件.eso> --key <密钥> --out <文件.iso|文件.vhd>");
            return 1;
        }
        using var container = EsoContainer.Open(Path.GetFullPath(path));
        var unlocked = EsoCrypto.Unlock(container.Header, key);
        container.DecryptTo(Path.GetFullPath(output), unlocked.Dek);
        Console.WriteLine($"已解密载荷：{Path.GetFullPath(output)}（{RoleText(unlocked.Role)}）");
        return 0;
    }

    private static string RoleText(EsoKeyRole role) => role switch
    {
        EsoKeyRole.Write => "写入密钥（可读可写）",
        EsoKeyRole.Recovery => "恢复密钥（只读恢复）",
        _ => "只读密钥",
    };

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"未知命令：{command}");
        return Help();
    }

    private static string? FindStub()
    {
        string baseDirectory = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDirectory, "Eso.Host.exe"),
            Path.GetFullPath(Path.Combine(baseDirectory, "..", "Eso.Host", "bin", "Release", "net9.0", "win-x64", "publish", "Eso.Host.exe")),
            Path.GetFullPath(Path.Combine(baseDirectory, "..", "..", "..", "..", "src", "Eso.Host", "bin", "Release", "net9.0", "win-x64", "publish", "Eso.Host.exe")),
        };
        return candidates.FirstOrDefault(File.Exists);
    }
}
