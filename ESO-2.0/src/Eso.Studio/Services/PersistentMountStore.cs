using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Eso.Studio.Xts;

namespace Eso.Studio.Services;

/// <summary>
/// 登录任务可读取的挂载条目。DEK 只以 DPAPI CurrentUser 保护的 Base64 保存，
/// 不写日志，也不把明文放进 JSON。
/// </summary>
public sealed class PersistentMountEntry
{
    public string ContainerPath { get; set; } = "";
    public bool ReadOnly { get; set; }
    public string DekProtected { get; set; } = "";
    public string? MountRoot { get; set; }
    public uint VolumeSerial { get; set; }
    public string? DevicePath { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? LastError { get; set; }
}

public sealed class PersistentMountStore
{
    private sealed class Document
    {
        public int Version { get; set; } = 1;
        public List<PersistentMountEntry> Entries { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _file;

    public PersistentMountStore(string? file = null)
    {
        _file = file ?? EsoStudioPaths.PersistentMountFile;
    }

    public string FilePath => _file;

    public int Count => Load().Entries.Count;

    public IReadOnlyList<PersistentMountEntry> Entries => Load().Entries;

    public bool IsEnabled(string path)
    {
        return Find(path) is not null;
    }

    public PersistentMountEntry? Find(string path)
    {
        string fullPath = NormalizePath(path);
        return Load().Entries.FirstOrDefault(entry =>
            string.Equals(NormalizePath(entry.ContainerPath), fullPath, StringComparison.OrdinalIgnoreCase));
    }

    public bool Enable(
        string path,
        EsoXtsDiskInfo info,
        byte[] dek,
        bool readOnly,
        string? mountRoot,
        string? devicePath,
        out string error)
    {
        error = string.Empty;
        try
        {
            EsoXtsFormatDetector.ValidateKey(info, dek);
            string fullPath = NormalizePath(path);
            string protectedDek = Dpapi.Protect(dek);
            string? root = string.IsNullOrWhiteSpace(mountRoot) ? null : NormalizeRoot(mountRoot);
            uint serial = 0;
            if (root is not null)
                TryGetVolumeSerial(root, out serial);

            var document = Load();
            var entry = document.Entries.FirstOrDefault(item =>
                string.Equals(NormalizePath(item.ContainerPath), fullPath, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
            {
                entry = new PersistentMountEntry { ContainerPath = fullPath };
                document.Entries.Add(entry);
            }

            entry.ReadOnly = readOnly;
            entry.DekProtected = protectedDek;
            entry.MountRoot = root;
            entry.VolumeSerial = serial;
            entry.DevicePath = devicePath;
            entry.UpdatedUtc = DateTimeOffset.UtcNow;
            entry.LastError = null;
            ReleaseDuplicateClaims(document, entry);
            Save(document);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public bool Remove(string path, out string error)
    {
        error = string.Empty;
        try
        {
            string fullPath = NormalizePath(path);
            var document = Load();
            int removed = document.Entries.RemoveAll(entry =>
                string.Equals(NormalizePath(entry.ContainerPath), fullPath, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
                return true;
            Save(document);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public byte[] UnprotectDek(PersistentMountEntry entry)
    {
        return Dpapi.Unprotect(entry.DekProtected);
    }

    public bool TryFindMounted(string path, out string? mountRoot)
    {
        var entry = Find(path);
        return TryFindMounted(entry, out mountRoot);
    }

    public bool TryFindMounted(PersistentMountEntry? entry, out string? mountRoot)
    {
        mountRoot = null;
        if (entry is null)
            return false;

        // 先验证记录的盘符和卷序列号。旧版本可能把两个条目写成同一个
        // DevicePath；只凭“某个槽 Attached=1”会把后一个容器误判成已挂载。
        if (!string.IsNullOrWhiteSpace(entry.MountRoot) &&
            VerifyMountRoot(entry.MountRoot, entry.VolumeSerial, out string verifiedRoot))
        {
            mountRoot = verifiedRoot;
            return true;
        }

        // 驱动槽仍持有子磁盘时优先按设备槽去重：未格式化卷没有卷序列号，
        // 仅靠卷序列号会让每次登录都再附加一遍。若同一槽被另一个更新时间
        // 更晚的条目占用，则不能把这个条目算作已挂载。
        if (!string.IsNullOrWhiteSpace(entry.DevicePath) &&
            EsoXtsDiskClient.IsAttached(entry.DevicePath) &&
            !IsSlotClaimedByNewerEntry(entry))
        {
            mountRoot = null;
            return true;
        }

        if (entry.VolumeSerial == 0)
            return false;

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady)
                    continue;
                if (!TryGetVolumeSerial(drive.Name, out uint serial) || serial != entry.VolumeSerial)
                    continue;
                mountRoot = NormalizeRoot(drive.Name);
                return true;
            }
        }
        catch
        {
            // 枚举卷失败只表示本轮无法确认已有挂载，继续尝试附加。
        }
        return false;
    }

    public bool UpdateRuntime(
        string path,
        string? devicePath,
        string? mountRoot,
        uint volumeSerial,
        out string error)
    {
        error = string.Empty;
        try
        {
            string fullPath = NormalizePath(path);
            var document = Load();
            var entry = document.Entries.FirstOrDefault(item =>
                string.Equals(NormalizePath(item.ContainerPath), fullPath, StringComparison.OrdinalIgnoreCase));
            if (entry is null)
                return true;
            entry.DevicePath = devicePath;
            entry.MountRoot = string.IsNullOrWhiteSpace(mountRoot) ? null : NormalizeRoot(mountRoot);
            entry.VolumeSerial = volumeSerial;
            entry.UpdatedUtc = DateTimeOffset.UtcNow;
            entry.LastError = null;
            ReleaseDuplicateClaims(document, entry);
            Save(document);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public void UpdateError(string path, string message)
    {
        try
        {
            string fullPath = NormalizePath(path);
            var document = Load();
            var entry = document.Entries.FirstOrDefault(item =>
                string.Equals(NormalizePath(item.ContainerPath), fullPath, StringComparison.OrdinalIgnoreCase));
            if (entry is null) return;
            entry.LastError = message.Length > 500 ? message[..500] : message;
            entry.UpdatedUtc = DateTimeOffset.UtcNow;
            Save(document);
        }
        catch
        {
            // 错误记录不能覆盖原始失败。
        }
    }

    public static bool TryGetVolumeSerial(string rootPath, out uint serial)
    {
        serial = 0;
        if (string.IsNullOrWhiteSpace(rootPath)) return false;
        string root = NormalizeRoot(rootPath);
        try
        {
            if (!GetVolumeInformation(
                    root,
                    null,
                    0,
                    out uint value,
                    out _,
                    out _,
                    null,
                    0))
                return false;
            serial = value;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool VerifyMountRoot(
        string rootPath,
        uint expectedSerial,
        out string normalizedRoot)
    {
        normalizedRoot = NormalizeRoot(rootPath);
        try
        {
            if (!Directory.Exists(normalizedRoot))
                return false;
            var drive = new DriveInfo(normalizedRoot);
            if (!drive.IsReady)
                return false;
            if (expectedSerial != 0)
            {
                if (!TryGetVolumeSerial(normalizedRoot, out uint serial) ||
                    serial != expectedSerial)
                    return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool IsSlotClaimedByNewerEntry(PersistentMountEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.DevicePath))
            return false;

        string fullPath = NormalizePath(entry.ContainerPath);
        var newer = Load().Entries
            .Where(other =>
                !string.Equals(NormalizePath(other.ContainerPath), fullPath, StringComparison.OrdinalIgnoreCase) &&
                SameDeviceSlot(other.DevicePath, entry.DevicePath))
            .OrderByDescending(other => other.UpdatedUtc)
            .FirstOrDefault();

        return newer is not null && newer.UpdatedUtc > entry.UpdatedUtc;
    }

    private static void ReleaseDuplicateClaims(Document document, PersistentMountEntry owner)
    {
        if (string.IsNullOrWhiteSpace(owner.DevicePath))
            return;

        foreach (var other in document.Entries)
        {
            if (ReferenceEquals(other, owner))
                continue;
            if (!SameDeviceSlot(other.DevicePath, owner.DevicePath))
                continue;

            // 同一设备槽只能对应一个容器；旧记录继续声称这个槽会让登录
            // 任务误判“already mounted”。清掉它的运行期字段，让它下次
            // 登录重新附加到真正可用的槽。
            other.DevicePath = null;
            other.MountRoot = null;
            other.VolumeSerial = 0;
        }
    }

    private static bool SameDeviceSlot(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
            return true;
        return EsoXtsPdo.TryGetSlot(left, out int leftSlot) &&
            EsoXtsPdo.TryGetSlot(right, out int rightSlot) &&
            leftSlot == rightSlot;
    }

    private Document Load()
    {
        try
        {
            if (!File.Exists(_file))
                return new Document();
            string json = File.ReadAllText(_file, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
                return new Document();
            return JsonSerializer.Deserialize<Document>(json, JsonOptions) ?? new Document();
        }
        catch
        {
            // 损坏的条目文件不应阻止 Studio 启动；登录任务会在下次保存时覆盖。
            return new Document();
        }
    }

    private void Save(Document document)
    {
        string? directory = Path.GetDirectoryName(_file);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string temp = _file + ".tmp";
        try
        {
            File.WriteAllText(
                temp,
                JsonSerializer.Serialize(document, JsonOptions),
                new UTF8Encoding(false));
            File.Move(temp, _file, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch { }
        }
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }

    private static string NormalizeRoot(string root)
    {
        root = root.Trim();
        if (root.Length == 2 && root[1] == ':')
            return root + "\\";
        return root.TrimEnd('\\') + "\\";
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(
        string rootPathName,
        StringBuilder? volumeNameBuffer,
        int volumeNameSize,
        out uint volumeSerialNumber,
        out uint maximumComponentLength,
        out uint fileSystemFlags,
        StringBuilder? fileSystemNameBuffer,
        int fileSystemNameSize);
}
