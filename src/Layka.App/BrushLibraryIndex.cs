using Layka.Painting;

namespace Layka.App;

/// <summary>Library navigation is local to a tool. Exported brushes contain only painting parameters.</summary>
public sealed class BrushLibraryIndex
{
    public HashSet<string> Favorites { get; init; } = [];
    public List<string> Recent { get; init; } = [];
    public Dictionary<string, string> Collections { get; init; } = [];

    public Dictionary<string, bool> UsePresetSize { get; set; } = [];

    internal bool RestoresSize(BrushPreset preset, bool saved) =>
        UsePresetSize.GetValueOrDefault(Key(preset.Name, saved), preset.RestoreSize);

    internal BrushSettings Resolve(BrushPreset preset, bool saved, BrushSettings current) =>
        (RestoresSize(preset, saved) ? preset.Settings : preset.Settings with { Size = current.Size }).ForEditor();

    internal static string Key(string name, bool saved) => (saved ? "user/" : "factory/") + name;

    internal void Use(string id)
    {
        Recent.Remove(id);
        Recent.Insert(0, id);
        if (Recent.Count > 16) Recent.RemoveRange(16, Recent.Count - 16);
    }

    internal void Remove(string name, string? renamed = null)
    {
        var key = Key(name, true);
        var next = Key(renamed ?? "", true);
        if (Favorites.Remove(key) && renamed != null) Favorites.Add(next);
        if (Collections.Remove(key, out var group) && renamed != null) Collections[next] = group;
        if (UsePresetSize.Remove(key, out var restore) && renamed != null) UsePresetSize[next] = restore;
        var i = Recent.IndexOf(key);
        if (i < 0) return;
        if (renamed == null) Recent.RemoveAt(i);
        else Recent[i] = next;
    }
}
