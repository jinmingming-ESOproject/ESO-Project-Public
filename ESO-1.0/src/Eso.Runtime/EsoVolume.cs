using Eso.Core.Crypto;
using Eso.Core.Format;
using Eso.Core.Iso;
using Eso.Core.Vfs;

namespace Eso.Core.Packing;

/// <summary>
/// 宿主进程内挂载的 ESO 卷：把加密 ISO 解密、解包到会话临时目录，
/// 所有文件操作直接走 Windows 文件系统（即 NTFS 语义），保存时重新生成 ISO 并加密回写。
/// </summary>
public sealed class EsoVolume : IDisposable
{
    private EsoHeader _header;
    private readonly byte[] _dek;
    private EsoVirtualDisk? _virtualDisk;

    public string TargetPath { get; }
    public string SessionDirectory { get; }
    public string RootDirectory { get; private set; }
    public string HostImagePath { get; }
    public long PayloadOffset { get; }
    public EsoKeyRole Role { get; }
    /// <summary>"iso"、"vhd" 或 "vhdx"。</summary>
    public string PayloadKind { get; }
    /// <summary>当前卷是否真的允许写入：写入密钥 + 可写载荷（镜像或带 COW 层的 ISO）。</summary>
    public bool Writable => Role == EsoKeyRole.Write && (Header.IsImagePayload || Header.HasIsoWriteLayer);
    /// <summary>A 版 VHD/VHDX 镜像的明文路径；ISO 载荷为空。</summary>
    public string ImagePath { get; }
    public bool ImageNeedsFormat { get; private set; }
    public string ImageDriveLetter => _virtualDisk?.DriveLetter ?? "";
    public EsoHeader Header => _header;
    public long PlainLength => _header.PlainLength;
    public byte[]? UiManifest { get; }

    private EsoVolume(string targetPath, string sessionDirectory, string rootDirectory,
        string hostImagePath, long payloadOffset, EsoKeyRole role, EsoHeader header, byte[] dek,
        byte[]? uiManifest, string payloadKind = "iso", string imagePath = "",
        EsoVirtualDisk? virtualDisk = null, bool imageNeedsFormat = false)
    {
        TargetPath = targetPath;
        SessionDirectory = sessionDirectory;
        RootDirectory = rootDirectory;
        HostImagePath = hostImagePath;
        PayloadOffset = payloadOffset;
        Role = role;
        _header = header;
        _dek = dek;
        UiManifest = uiManifest;
        PayloadKind = payloadKind;
        ImagePath = imagePath;
        _virtualDisk = virtualDisk;
        ImageNeedsFormat = imageNeedsFormat;
    }

    public static EsoVolume Mount(string esoPath, string key, string sessionRoot,
        string hostImagePath, IProgress<double>? progress = null, string? targetPath = null)
    {
        string saveTarget = string.IsNullOrEmpty(targetPath) ? esoPath : targetPath;
        var container = EsoContainer.Open(esoPath);
        EsoUnlockedKey unlocked;
        try
        {
            unlocked = EsoCrypto.Unlock(container.Header, key);
            container.VerifySample(unlocked.Dek);
        }
        catch
        {
            container.Dispose();
            throw;
        }

        string session = Path.Combine(sessionRoot, "s-" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(session, "root");
        var header = container.Header;
        bool isImage = header.IsImagePayload;
        string payloadKind = header.IsVhdPayload ? "vhd" : header.IsVhdxPayload ? "vhdx" : "iso";
        long payloadOffset = container.PayloadOffset;
        var uiManifest = container.UiManifest;
        string imageFile = Path.Combine(session,
            payloadKind == "vhdx" ? "volume.vhdx" : isImage ? "volume.vhd" : "volume.iso");
        Directory.CreateDirectory(session);
        try
        {
            container.DecryptTo(imageFile, unlocked.Dek, progress);
            container.Dispose();
            progress?.Report(0.55);

            if (unlocked.Role == EsoKeyRole.None)
                throw new EsoKeyException("当前密钥没有有效权限。");

            if (isImage)
            {
                // A 版：载荷是一块 VHD/VHDX，不解析文件系统；由 Windows 虚拟磁盘驱动附加。
                var disk = EsoVirtualDisk.Attach(imageFile, unlocked.Role == EsoKeyRole.Write,
                    EsoVirtualDisk.ResolveMountFolder(esoPath));
                progress?.Report(1.0);
                return new EsoVolume(saveTarget, session, disk.VolumeRoot, hostImagePath,
                    payloadOffset, unlocked.Role, header, unlocked.Dek, uiManifest,
                    payloadKind, imageFile, disk, disk.NeedsFormat);
            }

            Iso9660Reader.Extract(imageFile, root, new Progress<double>(p => progress?.Report(0.55 + p * 0.4)));

            var indexFile = Path.Combine(root, DiskTree.ReservedDirectory, VfsIndex.IndexFileName);
            if (File.Exists(indexFile))
                VfsIndex.Apply(root, File.ReadAllBytes(indexFile));
            var reservedDir = Path.Combine(root, DiskTree.ReservedDirectory);
            if (Directory.Exists(reservedDir))
            {
                try { Directory.Delete(reservedDir, true); } catch { }
            }
            try { File.Delete(imageFile); } catch { }

            progress?.Report(1.0);
            return new EsoVolume(saveTarget, session, root, hostImagePath, payloadOffset,
                unlocked.Role, header, unlocked.Dek, uiManifest);
        }
        catch
        {
            container.Dispose();
            try { if (Directory.Exists(session)) Directory.Delete(session, true); } catch { }
            throw;
        }
    }

    public void RefreshImageMount()
    {
        if (!Header.IsImagePayload || _virtualDisk is null)
            throw new EsoFormatException("当前容器不是 VHD/VHDX 可写镜像。");
        _virtualDisk.Refresh();
        RootDirectory = _virtualDisk.VolumeRoot;
        ImageNeedsFormat = _virtualDisk.NeedsFormat;
    }

    public void Save(IProgress<double>? progress = null)
    {
        if (!Writable) throw new EsoKeyException("当前为只读权限，不能写入该 ESO 文件。");

        if (Header.IsImagePayload)
        {
            if (_virtualDisk is null)
                throw new EsoFormatException("虚拟磁盘未就绪，无法保存。");
            if (ImageNeedsFormat || string.IsNullOrWhiteSpace(RootDirectory))
                throw new EsoFormatException("镜像尚未格式化，不能保存。请先格式化为 NTFS/exFAT，再按 F5 刷新。");

            var disk = _virtualDisk;
            string mountFolder = disk.MountFolder;

            // 先尝试“盘保持在线”的保存：刷卷缓存后直接读镜像文件回写 .eso。
            // VHD/VHDX 驱动是否允许共享读由系统决定；被独占时回退到卸载-保存-重挂。
            disk.Flush();
            try
            {
                EsoWriter.SaveFromFile(HostImagePath, PayloadOffset, TargetPath, ImagePath,
                    _header, _dek, "ESO VOLUME", progress, UiManifest);
                progress?.Report(1.0);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 在线读镜像被虚拟磁盘驱动拒绝，进入兼容路径。
            }

            disk.Unmount();
            disk.Detach();
            _virtualDisk = null;
            try
            {
                EsoWriter.SaveFromFile(HostImagePath, PayloadOffset, TargetPath, ImagePath,
                    _header, _dek, "ESO VOLUME", progress, UiManifest);
            }
            catch
            {
                // 保存失败也要把卷重新挂回去，避免用户当前会话直接断掉。
                try
                {
                    _virtualDisk = EsoVirtualDisk.Attach(ImagePath, true, mountFolder);
                    RootDirectory = _virtualDisk.VolumeRoot;
                    ImageNeedsFormat = _virtualDisk.NeedsFormat;
                }
                catch { RootDirectory = ""; ImageNeedsFormat = true; }
                throw;
            }

            _virtualDisk = EsoVirtualDisk.Attach(ImagePath, true, mountFolder);
            RootDirectory = _virtualDisk.VolumeRoot;
            ImageNeedsFormat = _virtualDisk.NeedsFormat;
            progress?.Report(1.0);
            return;
        }

        var rootNode = DiskTree.FromDirectory(RootDirectory);
        var indexJson = VfsIndex.Capture(RootDirectory);
        var reserved = rootNode.AddDirectory(DiskTree.ReservedDirectory);
        reserved.Attributes = FileAttributes.Directory | FileAttributes.Hidden;
        var indexNode = reserved.AddFile(VfsIndex.IndexFileName, indexJson);
        indexNode.Attributes = FileAttributes.Hidden;

        var iso = Iso9660Writer.Build(rootNode, "ESO VOLUME");
        EsoWriter.Save(HostImagePath, PayloadOffset, TargetPath, iso, _header, _dek, "ESO VOLUME", progress, UiManifest);
        progress?.Report(1.0);
    }

    public void Dispose()
    {
        try { _virtualDisk?.Dispose(); } catch { }
        _virtualDisk = null;
        try
        {
            if (Directory.Exists(SessionDirectory))
                Directory.Delete(SessionDirectory, true);
        }
        catch { }
    }
}
