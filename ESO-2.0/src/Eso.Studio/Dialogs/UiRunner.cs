using System.Windows;
using Eso.Core.Protocol;

namespace Eso.Studio.Dialogs;

/// <summary>按宿主提供的窗口序列收集字段；固定安全壳模式不进入这里。</summary>
public static class UiRunner
{
    public static Dictionary<string, string>? Run(Window owner, UiSpecDto spec, string? error = null)
    {
        var all = new Dictionary<string, string>();
        bool first = true;
        foreach (var window in spec.Windows ?? new List<UiWindowDto>())
        {
            var dialog = new UiSpecWindow(spec, window, first && spec.Mode == "host", first ? error : null) { Owner = owner };
            if (dialog.ShowDialog() != true) return null;
            foreach (var pair in dialog.Values) all[pair.Key] = pair.Value;
            first = false;
        }
        return all;
    }

    public static UiFieldDto? FindKeyField(UiSpecDto spec)
    {
        var fields = (spec.Windows ?? new List<UiWindowDto>()).SelectMany(w => w.Fields ?? new List<UiFieldDto>()).Where(f =>
            f.Type.Equals("password", StringComparison.OrdinalIgnoreCase) && !f.ReadOnly).ToList();
        return fields.FirstOrDefault(f => f.Id.Equals("key", StringComparison.OrdinalIgnoreCase))
            ?? fields.FirstOrDefault(f => f.Id.Equals("unlockKey", StringComparison.OrdinalIgnoreCase))
            ?? fields.FirstOrDefault();
    }

    public static string? GetKey(UiSpecDto spec, Dictionary<string, string> values)
    {
        var field = FindKeyField(spec);
        if (field is null) return null;
        var key = values.TryGetValue(field.Id, out var value) ? value : "";
        return string.IsNullOrWhiteSpace(key) ? null : key;
    }
}
