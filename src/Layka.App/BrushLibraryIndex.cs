using System.Runtime.CompilerServices;
using Layka.Editing;
using Layka.Painting;

namespace Layka.App;

/// <summary>Navigation and size overrides are local to the tool. Export resolves the override into preset metadata.</summary>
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

    // Remember which preset supplied the brush even after its diameter or
    // colour changes. Two open documents may be using different presets.
    private sealed record Selection(string Key, bool DefaultSize);
    private readonly ConditionalWeakTable<EditorSession, Selection> selected = new();

    internal BrushSettings Select(EditorSession session, BrushPreset preset, bool saved)
    {
        var key = Key(preset.Name, saved);
        selected.AddOrUpdate(session, new(key, preset.RestoreSize));
        Use(key);
        return Resolve(preset, saved, session.Brush);
    }

    internal BrushPreset ExportCurrent(EditorSession session, string name, BrushSettings settings) =>
        new(name, settings, !selected.TryGetValue(session, out var choice) ||
            UsePresetSize.GetValueOrDefault(choice.Key, choice.DefaultSize));

    internal BrushPreset ExportSaved(string name, BrushSettings brush) =>
        new(name, brush, UsePresetSize.GetValueOrDefault(Key(name, true), true));

    internal void Import(BrushPreset preset)
    {
        UsePresetSize[Key(preset.Name, true)] = preset.RestoreSize;
    }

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
        foreach (var (session, choice) in selected.Where(e => e.Value.Key == key).ToArray())
        {
            if (renamed == null) selected.Remove(session);
            else selected.AddOrUpdate(session, choice with { Key = next });
        }
        if (Favorites.Remove(key) && renamed != null) Favorites.Add(next);
        if (Collections.Remove(key, out var group) && renamed != null) Collections[next] = group;
        if (UsePresetSize.Remove(key, out var restore) && renamed != null) UsePresetSize[next] = restore;
        var i = Recent.IndexOf(key);
        if (i < 0) return;
        if (renamed == null) Recent.RemoveAt(i);
        else Recent[i] = next;
    }
}
