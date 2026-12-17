using System.IO;
using System.Text.Json;

namespace Eso.Studio.Services;

public sealed class AuthWhitelistEntry
{
    public string Device { get; set; } = "";
    public string Image { get; set; } = "";
    public bool ReadOnly { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// Studio 侧的白名单持久化。驱动白名单是易失的；Studio 重放这里保存的条目。
/// </summary>
public sealed class AuthPolicyStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _path;
    private readonly List<AuthWhitelistEntry> _entries = new();

    public AuthPolicyStore()
    {
        _path = EsoStudioPaths.AuthWhitelistFile;
        EsoStudioPaths.EnsureDataDirectory();
    }

    public IReadOnlyList<AuthWhitelistEntry> Entries => _entries;

    public void Load()
    {
        _entries.Clear();
        try
        {
            if (!File.Exists(_path))
                return;
            var json = File.ReadAllText(_path);
            var entries = JsonSerializer.Deserialize<List<AuthWhitelistEntry>>(json, JsonOptions);
            if (entries is not null)
                _entries.AddRange(entries.Where(e =>
                    !string.IsNullOrWhiteSpace(e.Device) && !string.IsNullOrWhiteSpace(e.Image)));
        }
        catch
        {
            // 配置损坏不应阻止 Studio 启动；保留空列表。
            _entries.Clear();
        }
    }

    public AuthWhitelistEntry? Find(string device, string image)
    {
        return _entries.FirstOrDefault(e =>
            string.Equals(e.Device, device, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(e.Image, image, StringComparison.OrdinalIgnoreCase));
    }

    public void Remember(string device, string image, bool readOnly)
    {
        if (string.IsNullOrWhiteSpace(image))
            return;

        var entry = Find(device, image);
        if (entry is null)
        {
            entry = new AuthWhitelistEntry
            {
                Device = device,
                Image = image,
            };
            _entries.Add(entry);
        }

        entry.ReadOnly = readOnly;
        entry.UpdatedAt = DateTime.UtcNow;
        Save();
    }

    public void ClearDevice(string device)
    {
        _entries.RemoveAll(e =>
            string.Equals(e.Device, device, StringComparison.OrdinalIgnoreCase));
        Save();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(_entries, JsonOptions);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path, overwrite: true);
        }
        catch
        {
            // 持久化失败不能阻断授权流程。
        }
    }
}
