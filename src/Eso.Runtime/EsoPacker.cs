using Eso.Core.Crypto;
using Eso.Core.Format;
using Eso.Core.Iso;
using Eso.Core.Vfs;

namespace Eso.Core.Packing;

public enum EsoImageFormat
{
    Vhd,
    Vhdx,
}

public sealed class EsoPackOptions
{
    public required string SourceDirectory { get; init; }
    public required string OutputPath { get; init; }
    public required string ReadKey { get; init; }
    public required string WriteKey { get; init; }
    /// <summary>可选的鼠标轨迹恢复密钥；提供时写入独立的恢复密钥块。</summary>
    public string? RecoveryKey { get; init; }
    public required string HostStubPath { get; init; }
    /// <summary>ISO 是否带 COW 写入层；关闭时即使持写入密钥也只能只读浏览。</summary>
    public bool EnableIsoWriteLayer { get; init; }
    /// <summary>ISO 是否使用流式写入：按扇区直接落盘，再流式加密，不把整卷放进 byte[]。</summary>
    public bool EnableIsoStreaming { get; init; }
    public string VolumeLabel { get; init; } = "ESO VOLUME";
    public uint Iterations { get; init; } = EsoHeader.DefaultIterations;
    /// <summary>可选的明文界面清单（UiSpec JSON），会附加在容器定位器之后。</summary>
    public byte[]? UiManifest { get; init; }
    public IProgress<double>? Progress { get; init; }
}

public sealed class EsoPackResult
{
    public required string Path { get; init; }
    public required int EntryCount { get; init; }
    public required long PlainLength { get; init; }
    public required long FileSize { get; init; }
    public required EsoHeader Header { get; init; }
    /// <summary>"iso"、"vhd" 或 "vhdx"。</summary>
    public string PayloadKind { get; init; } = "iso";
    public bool Writable => Header.IsImagePayload || Header.HasIsoWriteLayer;
}

public sealed class EsoVhdPackOptions
{
    public required string OutputPath { get; init; }
    public required string ReadKey { get; init; }
    public required string WriteKey { get; init; }
    public string? RecoveryKey { get; init; }
    public required string HostStubPath { get; init; }
    /// <summary>镜像格式：VHD（旧格式，2TB 上限）或 VHDX（最大 64TB）。</summary>
    public EsoImageFormat Format { get; init; } = EsoImageFormat.Vhd;
    /// <summary>空白镜像的虚拟大小；用户挂载后自行格式化为 NTFS 或 exFAT。</summary>
    public long SizeMb { get; init; } = 512;
    public string VolumeLabel { get; init; } = "ESO VOLUME";
    public uint Iterations { get; init; } = EsoHeader.DefaultIterations;
    public byte[]? UiManifest { get; init; }
    public IProgress<double>? Progress { get; init; }
}

/// <summary>新建 .eso：扫描源目录 → 生成 NTFS 式索引 → 生成 ISO → 加密并附加到宿主 EXE。</summary>
public static class EsoPacker
{
    public static EsoPackResult CreateVhdBlank(EsoVhdPackOptions options)
        => CreateImageBlank(new EsoVhdPackOptions
        {
            OutputPath = options.OutputPath,
            ReadKey = options.ReadKey,
            WriteKey = options.WriteKey,
            RecoveryKey = options.RecoveryKey,
            HostStubPath = options.HostStubPath,
            Format = EsoImageFormat.Vhd,
            SizeMb = options.SizeMb,
            VolumeLabel = options.VolumeLabel,
            Iterations = options.Iterations,
            UiManifest = options.UiManifest,
            Progress = options.Progress,
        });

    /// <summary>生成空白 VHD 或 VHDX 容器。VHDX 由 Windows virtdisk 创建，支持更大的虚拟容量。</summary>
    public static EsoPackResult CreateImageBlank(EsoVhdPackOptions options)
    {
        if (!File.Exists(options.HostStubPath))
            throw new FileNotFoundException("缺少宿主存根 Eso.Host.exe。", options.HostStubPath);
        if (string.IsNullOrEmpty(options.ReadKey) || string.IsNullOrEmpty(options.WriteKey))
            throw new EsoKeyException("只读密钥与写入密钥都不能为空。");
        if (EsoCrypto.KeysEquivalent(options.ReadKey, options.WriteKey))
            throw new EsoKeyException("只读密钥与写入密钥不能相同（相同会导致权限无法区分）。");
        if (!string.IsNullOrEmpty(options.RecoveryKey))
        {
            if (EsoCrypto.KeysEquivalent(options.RecoveryKey, options.ReadKey) ||
                EsoCrypto.KeysEquivalent(options.RecoveryKey, options.WriteKey))
                throw new EsoKeyException("恢复密钥不能与只读/写入密钥相同。");
        }
        if (options.UiManifest is { Length: > EsoFooter.MaxUiManifestLength })
            throw new EsoFormatException($"界面清单超过 {EsoFooter.MaxUiManifestLength} 字节上限。");

        bool vhdx = options.Format == EsoImageFormat.Vhdx;
        string work = CreateWorkDirectory(options.OutputPath, vhdx ? "vhdx" : "vhd");
        Directory.CreateDirectory(work);
        string imagePath = Path.Combine(work, vhdx ? "volume.vhdx" : "volume.vhd");
        try
        {
            options.Progress?.Report(0.05);
            if (vhdx)
                EsoBlankVhdx.CreateDynamic(imagePath, options.SizeMb);
            else
                EsoBlankVhd.CreateDynamic(imagePath, options.SizeMb);
            options.Progress?.Report(0.2);
            long physicalLength = new FileInfo(imagePath).Length;

            uint flags = vhdx ? EsoHeader.FlagVhdxPayload : EsoHeader.FlagVhdPayload;
            var header = EsoWriter.CreateNewFromFile(options.HostStubPath, options.OutputPath,
                imagePath, options.ReadKey, options.WriteKey, options.VolumeLabel, options.Iterations,
                new Progress<double>(p => options.Progress?.Report(0.2 + p * 0.8)), options.UiManifest,
                flags, options.RecoveryKey);

            return new EsoPackResult
            {
                Path = options.OutputPath,
                EntryCount = 0,
                PlainLength = physicalLength,
                FileSize = new FileInfo(options.OutputPath).Length,
                Header = header,
                PayloadKind = vhdx ? "vhdx" : "vhd",
            };
        }
        finally
        {
            try { if (File.Exists(imagePath)) File.Delete(imagePath); } catch { }
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
        }
    }

    public static EsoPackResult Create(EsoPackOptions options)
    {
        if (!Directory.Exists(options.SourceDirectory))
            throw new DirectoryNotFoundException($"源目录不存在：{options.SourceDirectory}");
        if (!File.Exists(options.HostStubPath))
            throw new FileNotFoundException("缺少宿主存根 Eso.Host.exe。", options.HostStubPath);
        if (string.IsNullOrEmpty(options.ReadKey) || string.IsNullOrEmpty(options.WriteKey))
            throw new EsoKeyException("只读密钥与写入密钥都不能为空。");
        if (EsoCrypto.KeysEquivalent(options.ReadKey, options.WriteKey))
            throw new EsoKeyException("只读密钥与写入密钥不能相同（相同会导致权限无法区分）。");
        if (!string.IsNullOrEmpty(options.RecoveryKey))
        {
            if (EsoCrypto.KeysEquivalent(options.RecoveryKey, options.ReadKey) ||
                EsoCrypto.KeysEquivalent(options.RecoveryKey, options.WriteKey))
                throw new EsoKeyException("恢复密钥不能与只读/写入密钥相同。");
        }
        if (options.UiManifest is { Length: > EsoFooter.MaxUiManifestLength })
            throw new EsoFormatException($"界面清单超过 {EsoFooter.MaxUiManifestLength} 字节上限。");

        options.Progress?.Report(0.05);
        var root = DiskTree.FromDirectory(options.SourceDirectory);
        long totalBytes = root.TotalBytes();
        if (totalBytes > 1_500_000_000)
            throw new EsoFormatException("源目录总大小超过 1.5GB，当前版本不支持。");

        var indexJson = VfsIndex.Capture(options.SourceDirectory);
        var reserved = root.AddDirectory(DiskTree.ReservedDirectory);
        reserved.Attributes = FileAttributes.Directory | FileAttributes.Hidden;
        var indexNode = reserved.AddFile(VfsIndex.IndexFileName, indexJson);
        indexNode.Attributes = FileAttributes.Hidden;

        options.Progress?.Report(0.2);
        uint flags = (options.EnableIsoWriteLayer ? EsoHeader.FlagIsoWriteLayer : 0)
                     | (options.EnableIsoStreaming ? EsoHeader.FlagIsoStreaming : 0);
        long plainLength;
        EsoHeader header;

        if (options.EnableIsoStreaming)
        {
            string work = CreateWorkDirectory(options.OutputPath, "iso-stream");
            Directory.CreateDirectory(work);
            string isoPath = Path.Combine(work, "volume.iso");
            try
            {
                Iso9660Writer.BuildToFile(root, isoPath, options.VolumeLabel,
                    new Progress<double>(p => options.Progress?.Report(0.2 + p * 0.25)));
                plainLength = new FileInfo(isoPath).Length;
                header = EsoWriter.CreateNewFromFile(options.HostStubPath, options.OutputPath, isoPath,
                    options.ReadKey, options.WriteKey, options.VolumeLabel, options.Iterations,
                    new Progress<double>(p => options.Progress?.Report(0.45 + p * 0.55)), options.UiManifest,
                    flags, options.RecoveryKey);
            }
            finally
            {
                try { if (File.Exists(isoPath)) File.Delete(isoPath); } catch { }
                try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
            }
        }
        else
        {
            var iso = Iso9660Writer.Build(root, options.VolumeLabel);
            options.Progress?.Report(0.45);
            plainLength = iso.Length;
            header = EsoWriter.CreateNew(options.HostStubPath, options.OutputPath, iso,
                options.ReadKey, options.WriteKey, options.VolumeLabel, options.Iterations,
                new Progress<double>(p => options.Progress?.Report(0.45 + p * 0.55)), options.UiManifest,
                flags, options.RecoveryKey);
        }

        int entryCount = root.Descendants().Count(n => !n.IsDirectory) - 1; // 不把内部索引算作条目
        return new EsoPackResult
        {
            Path = options.OutputPath,
            EntryCount = Math.Max(0, entryCount),
            PlainLength = plainLength,
            FileSize = new FileInfo(options.OutputPath).Length,
            Header = header,
            PayloadKind = "iso",
        };
    }

    /// <summary>从 ISO 解密结果构建新的 .eso（供命令行或“另存为”使用）。</summary>
    public static EsoPackResult CreateFromIso(string isoPath, string outputPath, string readKey,
        string writeKey, string hostStubPath, string volumeLabel = "ESO VOLUME",
        uint iterations = EsoHeader.DefaultIterations, IProgress<double>? progress = null)
    {
        var work = CreateWorkDirectory(outputPath, "iso");
        try
        {
            Directory.CreateDirectory(work);
            Iso9660Reader.Extract(isoPath, Path.Combine(work, "root"));
            return Create(new EsoPackOptions
            {
                SourceDirectory = Path.Combine(work, "root"),
                OutputPath = outputPath,
                ReadKey = readKey,
                WriteKey = writeKey,
                HostStubPath = hostStubPath,
                VolumeLabel = volumeLabel,
                Iterations = iterations,
                Progress = progress,
            });
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
        }
    }

    private static string CreateWorkDirectory(string outputPath, string kind)
    {
        var fullPath = Path.GetFullPath(outputPath);
        var parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(parent)) parent = AppContext.BaseDirectory;
        var work = Path.Combine(parent, ".eso-work", kind + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        return work;
    }
}
