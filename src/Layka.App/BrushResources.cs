using System.Collections.Concurrent;
using Layka.IO;
using Layka.Model;
using Layka.Painting;

namespace Layka.App;

/// <summary>Preferences contain only content IDs. Import and studio acceptance persist resources before adoption.</summary>
internal static class BrushResources
{
    private static readonly ConcurrentDictionary<string, WeakReference<BrushMask>> known = new();
    private static string Folder => Path.Combine(AppPaths.Library, "Brushes");

    public static void Store(IEnumerable<BrushSettings> brushes)
    {
        foreach (var mask in brushes.SelectMany(b => new[] { b.Tip, b.Grain, b.Secondary }).OfType<BrushMask>().Distinct())
        {
            if (Settings.Persist)
            {
                Directory.CreateDirectory(Folder);
                var path = Path.Combine(Folder, mask.Id);
                if (!File.Exists(path))
                {
                    var temp = path + "." + Guid.NewGuid().ToString("N");
                    try
                    {
                        using (var writer = new BinaryWriter(File.Create(temp))) BrushFile.WriteMask(writer, mask);
                        File.Move(temp, path, overwrite: true);
                    }
                    finally { File.Delete(temp); }
                }
            }
            known[mask.Id] = new(mask);
        }
    }

    internal static BrushMask? Resolve(string id)
    {
        if (BrushPresets.Resource(id) is { } builtIn) return builtIn;
        if (known.TryGetValue(id, out var reference) && reference.TryGetTarget(out var mask)) return mask;
        if (!Settings.Persist) return null;
        try
        {
            using var reader = new BinaryReader(File.OpenRead(Path.Combine(Folder, id)));
            var budget = DocumentLimits.MaxBrushSamples;
            mask = BrushFile.ReadMask(reader, ref budget);
            if (mask.Id != id) return null;
            known[id] = new(mask);
            return mask;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }
}
