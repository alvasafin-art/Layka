using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App;

internal sealed class RecentPreviews(string folder)
{
    private const int Side = 192;
    private const int Capacity = 24;
    private readonly SemaphoreSlim worker = new(1);

    private static string Key(string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));

    internal async Task<Bitmap?> Load(string path, CancellationToken cancellation = default)
    {
        try
        {
            await worker.WaitAsync(cancellation).ConfigureAwait(false);
            try { return await Task.Run(() => Read(path), cancellation).ConfigureAwait(false); }
            finally { worker.Release(); }
        }
        catch (Exception) { return null; } // Removable media, cancellation or a damaged cache entry.
    }

    private Bitmap? Read(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists) return null;
        var cache = CachePath(file);
        if (ReadCached(cache) is { } hit) return hit;

        if (Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif" or ".ico")
        {
            using var sample = ImageFiles.LoadPreview(path, Side);
            if (sample != null && CachePath(new FileInfo(path)) == cache)
            {
                try { Store(cache, sample); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return Ui.ToAvaloniaBitmap(sample, Side);
            }
        }

        // Older versions saved a 96px PNG. Keep those projects visible until their next open.
        var legacy = Path.Combine(folder, Key(Normalized(file)) + ".png");
        return File.GetLastWriteTimeUtc(legacy) == file.LastWriteTimeUtc ? ReadCached(legacy) : null;
    }

    private static string Normalized(FileInfo file) =>
        OperatingSystem.IsWindows() ? file.FullName.ToUpperInvariant() : file.FullName;

    // Include the source revision, leaving the cache's own timestamp available for eviction.
    private string CachePath(FileInfo file) =>
        Path.Combine(folder, $"{Key(Normalized(file))}-{file.Length:x}-{file.LastWriteTimeUtc.Ticks:x}.webp");

    private static Bitmap? ReadCached(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > 128 * 1024) return null;
            using var codec = SKCodec.Create(stream);
            if (codec == null || codec.Info.Width > Side || codec.Info.Height > Side) return null;
            using var sample = Pixels.NewColor(codec.Info.Width, codec.Info.Height);
            return codec.GetPixels(sample.Info, sample.GetPixels()) == SKCodecResult.Success
                ? Ui.ToAvaloniaBitmap(sample, Side) : null;
        }
        catch (Exception) { return null; }
    }

    internal async Task Remember(string path, Document snapshot)
    {
        try
        {
            // Capture the file revision before waiting for prior renders. A quick close and return
            // to the start screen queues Load behind this write, even for a brand new project.
            var revision = Task.Run(() => CachePath(new FileInfo(path)));
#if CANVAS_PERFORMANCE
            var queued = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            await worker.WaitAsync().ConfigureAwait(false);
            try
            {
                var cache = await revision.ConfigureAwait(false);
                await Task.Run(() =>
                {
#if CANVAS_PERFORMANCE
                    CanvasPerformanceTrace.StageCompleted("Recent preview queue", queued);
#endif
                    using var existing = ReadCached(cache);
                    if (existing != null || CachePath(new FileInfo(path)) != cache) return;
                    var scale = Math.Min(1, (double)Side / Math.Max(snapshot.Width, snapshot.Height));
#if CANVAS_PERFORMANCE
                    var renderStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                    using var sample = Pixels.NewColor(Math.Max(1, (int)Math.Round(snapshot.Width * scale)),
                        Math.Max(1, (int)Math.Round(snapshot.Height * scale)));
                    DocumentRenderer.Render(snapshot, sample, sample.Info.Rect, new RenderView((float)scale, SKPoint.Empty));
#if CANVAS_PERFORMANCE
                    CanvasPerformanceTrace.StageCompleted("Recent preview render", renderStart);
#endif
                    Store(cache, sample);
                }).ConfigureAwait(false);
            }
            finally { worker.Release(); }
        }
        catch (Exception) { /* A preview must never turn a successful save into an error. */ }
    }

    private void Store(string cache, SKBitmap sample)
    {
        using var encoded = sample.Encode(SKEncodedImageFormat.Webp, 72);
        Directory.CreateDirectory(folder);
        var temp = cache + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Create(temp)) encoded.SaveTo(output);
            File.Move(temp, cache, true);
        }
        finally { File.Delete(temp); }
        // Repeated saves of one project should never displace the other recent documents.
        var kept = new HashSet<string>();
        foreach (var entry in new DirectoryInfo(folder).EnumerateFiles()
            .Where(f => f.Extension is ".webp" or ".png").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            var key = Path.GetFileNameWithoutExtension(entry.Name).Split('-')[0];
            if (key.Length == 64 && (!kept.Add(key) || kept.Count > Capacity)) entry.Delete();
        }
    }
}
