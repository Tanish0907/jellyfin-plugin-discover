using System.Text.Json;
using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.ForYou;

/// <summary>Titles each person marked "not interested", kept in one small file.</summary>
public class HiddenTitles
{
    private readonly string _file;
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, HashSet<string>> _all;

    public HiddenTitles(IApplicationPaths paths)
    {
        _file = Path.Combine(paths.PluginConfigurationsPath, "Jellyfin.Plugin.ForYou.hidden.json");
        try { _all = File.Exists(_file) ? JsonSerializer.Deserialize<Dictionary<Guid, HashSet<string>>>(File.ReadAllText(_file)) ?? [] : []; }
        catch (JsonException) { _all = []; }
    }

    public HashSet<string> Of(Guid user)
    {
        lock (_lock) return _all.TryGetValue(user, out var s) ? [.. s] : [];
    }

    public void Set(Guid user, string key, bool hidden)
    {
        lock (_lock)
        {
            if (!_all.TryGetValue(user, out var s)) _all[user] = s = [];
            if (!(hidden ? s.Add(key) : s.Remove(key))) return;
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(_all));
            File.Move(_file + ".tmp", _file, true);
        }
    }
}
