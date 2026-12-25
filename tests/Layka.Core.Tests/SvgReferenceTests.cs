using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Core.Tests;

public class SvgReferenceTests
{
    // Optional local corpus. No downloads or writes outside the explicit comparison folder.
    [Fact]
    public void Compare_local_svg_corpus()
    {
        if (Environment.GetEnvironmentVariable("LAYKA_SVG_COMPARISON") is not { Length: > 0 } directory) return;
        var rows = new List<string> { "file,width,height,shapes,text,rasters,approximate,export,roundtrip,reimport" };
        var errors = new List<string>();
        var export = Directory.CreateDirectory(Path.Combine(directory, "export")).FullName;
        void Check(Document document, string stage)
        {
            if (document.AllLayers().Any(l => l.HasPixels && (!l.IsVector || l.CachedPixels != null)))
                errors.Add(stage + " created a raster");
        }
        foreach (var file in Directory.GetFiles(directory, "*.svg").Order())
        {
            var name = Path.GetFileNameWithoutExtension(file);
            foreach (var scale in name.EndsWith("_color") || name.StartsWith("flutter-mask-") || name.StartsWith("figma-") ? new[] { 1, 10 } : new[] { 1 })
            {
                var key = name + "-" + scale;
                var doc = SvgImporter.LoadEditable(file, out var approx, long.MaxValue, scale: scale);
                if (scale == 10)
                {
                    var native = SvgImporter.LoadEditable(file, out var reduced, long.MaxValue);
                    using var zoomed = Pixels.NewColor(doc.Width, doc.Height);
                    new Layka.Editing.EditorSession(native).RenderView(zoomed, zoomed.Info.Rect, new RenderView(10, SKPoint.Empty));
                    File.WriteAllBytes(Path.Combine(directory, key + ".zoom.png"), ImageFiles.Encode(zoomed, ExportFormat.Png));
                    if (reduced || !native.HasSvgVectors) errors.Add(key + " zoom");
                    Check(native, key + " zoom");
                    foreach (var layer in native.AllLayers()) layer.CachedPixels?.Dispose();
                }
                var leaves = doc.AllLayers().Where(l => l.HasPixels).ToList();
                using var frame = DocumentRenderer.Flatten(doc);
                File.WriteAllBytes(Path.Combine(directory, key + ".layka.png"), ImageFiles.Encode(frame, ExportFormat.Png));
                using var project = new MemoryStream();
                ProjectFile.Write(doc, project);
                project.Position = 0;
                var reopened = ProjectFile.Read(project);
                using var after = DocumentRenderer.Flatten(reopened);
                File.WriteAllBytes(Path.Combine(directory, key + ".project.png"), ImageFiles.Encode(after, ExportFormat.Png));
                var same = frame.GetPixelSpan().SequenceEqual(after.GetPixelSpan());
                var bytes = SvgExport.TryEncode(reopened, doc.Width, doc.Height,
                    new(ExportFormat.Svg, doc.Width, doc.Height, 90, ExportBackground.Transparent, true, true));
                var vector = bytes != null && !System.Text.Encoding.UTF8.GetString(bytes).Contains("<image");
                var reimport = false;
                if (bytes != null)
                {
                    File.WriteAllBytes(Path.Combine(export, key + ".svg"), bytes);
                    using var input = new MemoryStream(bytes);
                    if (SvgImporter.ReadVectors(input) is { } exported)
                    {
                        reimport = exported.AllLayers().Count(l => l.Shape != null || l.Text != null) == leaves.Count;
                        using var again = DocumentRenderer.Flatten(exported);
                        File.WriteAllBytes(Path.Combine(directory, key + ".reimport.png"), ImageFiles.Encode(again, ExportFormat.Png));
                        if (Environment.GetEnvironmentVariable("LAYKA_SVG_EXACT") == "1" &&
                            !frame.GetPixelSpan().SequenceEqual(again.GetPixelSpan())) errors.Add(key + " SVG roundtrip");
                        Check(exported, key + " reimport");
                        foreach (var layer in exported.AllLayers()) layer.CachedPixels?.Dispose();
                    }
                }
                Check(doc, key + " original");
                Check(reopened, key + " project");
                if (scale == 1 && Environment.GetEnvironmentVariable("LAYKA_SVG_VIEWS") == "1")
                {
                    var views = Directory.CreateDirectory(Path.Combine(directory, "views")).FullName;
                    var editor = new Layka.Editing.EditorSession(doc.Clone());
                    foreach (var (label, factor) in new[] { ("33", 1f / 3), ("67", 2f / 3), ("125", 1.25f), ("150", 1.5f), ("200", 2f) })
                    {
                        using var target = Pixels.NewColor((int)Math.Ceiling(doc.Width * factor), (int)Math.Ceiling(doc.Height * factor));
                        editor.RenderView(target, target.Info.Rect, new RenderView(factor, SKPoint.Empty));
                        File.WriteAllBytes(Path.Combine(views, name + "-" + label + ".png"), ImageFiles.Encode(target, ExportFormat.Png));
                    }
                    Check(editor.Document, key + " views");
                    var layer = editor.Document.AllLayers().First(l => l.IsVector);
                    editor.SelectLayer(layer.Id);
                    editor.GroupSelectedLayers();
                    using var grouped = editor.Flatten();
                    if (!frame.GetPixelSpan().SequenceEqual(grouped.GetPixelSpan())) errors.Add(key + " grouping");
                    editor.Undo();
                    var original = editor.Document.Find(layer.Id)!;
                    editor.SetTransform(original, original.Transform.Translated(3, 5));
                    editor.Undo();
                    using var restored = editor.Flatten();
                    if (!frame.GetPixelSpan().SequenceEqual(restored.GetPixelSpan())) errors.Add(key + " history");
                    Check(editor.Document, key + " edits");
                    editor.ResizeImage(doc.Width * 2, doc.Height * 2, null, Layka.Editing.ImageInterpolation.Lanczos);
                    using var resized = editor.Flatten();
                    File.WriteAllBytes(Path.Combine(views, name + "-resized.png"), ImageFiles.Encode(resized, ExportFormat.Png));
                    Check(editor.Document, key + " resize");
                    if (Environment.GetEnvironmentVariable("LAYKA_SVG_EXACT") == "1")
                    {
                        using var zoom = Pixels.NewColor(resized.Width, resized.Height);
                        new Layka.Editing.EditorSession(doc).RenderView(zoom, zoom.Info.Rect, new RenderView(2, SKPoint.Empty));
                        if (!resized.GetPixelSpan().SequenceEqual(zoom.GetPixelSpan())) errors.Add(key + " resize vs zoom");
                    }
                }
                var shapes = leaves.Count(l => l.Shape != null);
                var text = leaves.Count(l => l.Text != null);
                if (leaves.Count != shapes + text || !same || !vector || !reimport || approx) errors.Add(key);
                rows.Add($"{key},{doc.Width},{doc.Height},{shapes},{text},{leaves.Count - shapes - text},{approx},{vector},{same},{reimport}");
                foreach (var layer in leaves) layer.CachedPixels?.Dispose();
                foreach (var layer in reopened.AllLayers()) layer.CachedPixels?.Dispose();
            }
        }
        File.WriteAllLines(Path.Combine(directory, "layers.csv"), rows);
        Assert.True(rows.Count > 1);
        Assert.True(errors.Count == 0, string.Join(", ", errors));
    }
}
