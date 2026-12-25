using System.Text;
using Layka.Filters;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.Core.Tests;

public class SvgArtworkTests
{
    private static string FilePath(string name) =>
        Path.Combine(AppContext.BaseDirectory, "../../../../../examples/svg", name + ".svg");

    [Theory]
    [InlineData("09-noise-displacement")]
    [InlineData("10-lighting")]
    public void Lights_and_noise_keep_document_coordinates_across_viewport_tiles(string name)
    {
        var doc = SvgImporter.LoadEditable(FilePath(name), out var simplified, long.MaxValue);
        Assert.False(simplified);
        using var full = Pixels.NewColor(960, 600);
        using var part = Pixels.NewColor(267, 171);
        DocumentRenderer.Render(doc, full, full.Info.Rect, new RenderView(3, SKPoint.Empty));
        DocumentRenderer.Render(doc, part, part.Info.Rect, new RenderView(3, new SKPoint(70, 45)));
        long delta = 0;
        for (int y = 0; y < part.Height; y++)
        {
            var row = full.GetPixelSpan().Slice((135 + y) * full.RowBytes + 210 * 4, part.Width * 4);
            var actual = part.GetPixelSpan().Slice(y * part.RowBytes, part.Width * 4);
            for (int x = 0; x < row.Length; x++) delta += Math.Abs(row[x] - actual[x]);
        }
        Assert.InRange(delta / (4d * part.Width * part.Height), 0, 1);
    }

    [Fact]
    public void Tiny_vector_mask_and_text_redraw_when_zoomed()
    {
        using var input = new MemoryStream("""
            <svg xmlns="http://www.w3.org/2000/svg" width="20" height="20">
              <clipPath id="circle"><circle cx="10" cy="10" r="8.25"/></clipPath>
              <rect width="20" height="20" fill="blue" clip-path="url(#circle)"/>
              <text x="7" y="12" font-size="7" fill="white">X</text>
            </svg>
            """u8.ToArray());
        var doc = Assert.IsType<Document>(SvgImporter.ReadVectors(input));
        using var frame = Pixels.NewColor(400, 400);
        DocumentRenderer.Render(doc, frame, frame.Info.Rect, new RenderView(20, SKPoint.Empty));
        Assert.Equal(0, frame.GetPixel(32, 200).Alpha);
        Assert.Equal(255, frame.GetPixel(38, 200).Alpha);
        Assert.InRange(Enumerable.Range(20, 40).Count(x => frame.GetPixel(x, 200).Alpha is > 0 and < 255), 0, 2);
        Assert.Contains(Enumerable.Range(130, 140), x => frame.GetPixel(x, 190).Red > 220);
    }

    [Fact]
    public void Mask_is_applied_once_after_the_filter_and_stays_live_after_duplication()
    {
        using var input = new MemoryStream("""
            <svg xmlns="http://www.w3.org/2000/svg" width="80" height="50">
              <defs>
                <filter id="shift" x="0" y="0" width="80" height="50" filterUnits="userSpaceOnUse">
                  <feOffset dx="20"/>
                </filter>
                <mask id="coverage" style="mask-type:alpha" maskUnits="userSpaceOnUse" x="24" y="0" width="35" height="50">
                  <rect width="80" height="50" fill="black" opacity=".5"/>
                </mask>
              </defs>
              <g mask="url(#coverage)" filter="url(#shift)">
                <rect width="50" height="50" fill="red"/>
                <rect x="5" width="45" height="50" fill="blue"/>
              </g>
            </svg>
            """u8.ToArray());
        var doc = Assert.IsType<Document>(SvgImporter.ReadVectors(input));
        var original = Assert.Single(doc.Layers);
        var copy = original.Clone(newIds: true);
        doc.Layers[0] = copy;
        var mask = Assert.Single(copy.Children, l => l.Id == copy.SvgCoverage?.Child);
        Assert.NotEqual(original.SvgCoverage!.Child, mask.Id);
        Assert.True(DocumentRenderer.SamplingMargin(doc) >= 20);
        using var first = DocumentRenderer.Flatten(doc);
        Assert.Equal(0, first.GetPixel(22, 20).Alpha);
        Assert.InRange(first.GetPixel(52, 20).Alpha, 126, 129);
        Assert.Equal(255, first.GetPixel(52, 20).Blue);
        Assert.Equal(0, first.GetPixel(62, 20).Alpha);
        Assert.Single(mask.Children).Opacity = .25f;
        using var second = DocumentRenderer.Flatten(doc);
        Assert.InRange(second.GetPixel(52, 20).Alpha, 62, 65);
    }

    [Fact]
    public void Chained_shadow_uses_the_merged_alpha_and_respects_filter_region()
    {
        using var input = new MemoryStream("""
            <svg xmlns="http://www.w3.org/2000/svg" width="100" height="60">
              <filter id="shade" filterUnits="userSpaceOnUse" x="0" y="0" width="75" height="60">
                <feColorMatrix type="hueRotate" values="0" result="source"/>
                <feDropShadow in="source" dx="40" dy="0" stdDeviation="0" flood-color="red" flood-opacity=".5"/>
              </filter>
              <g filter="url(#shade)">
                <rect x="10" y="10" width="24" height="40" fill="blue"/>
                <rect x="20" y="10" width="24" height="40" fill="green"/>
              </g>
            </svg>
            """u8.ToArray());
        var doc = Assert.IsType<Document>(SvgImporter.ReadVectors(input));
        Assert.NotNull(Assert.Single(doc.Layers).SvgFilter);
        using var frame = DocumentRenderer.Flatten(doc);
        Assert.InRange(frame.GetPixel(65, 30).Alpha, 126, 129);
        Assert.Equal(255, frame.GetPixel(65, 30).Red);
        Assert.Equal(0, frame.GetPixel(80, 30).Alpha);
    }

    [Fact]
    public void Curved_labels_survive_small_rotations_as_editable_outlines()
    {
        using var input = new MemoryStream("""
            <svg xmlns="http://www.w3.org/2000/svg" width="540" height="410">
              <defs><path id="guide" d="M465 360 Q500 332 535 360"/></defs>
              <text transform="rotate(72,500,360)" text-anchor="middle">
                <textPath href="#guide" startOffset="50%">Label</textPath>
              </text>
            </svg>
            """u8.ToArray());
        var doc = Assert.IsType<Document>(SvgImporter.ReadVectors(input));
        var label = Assert.Single(doc.Layers);
        Assert.NotNull(label.Shape?.Path);
        Assert.True(label.Bounds.Left > 480 && label.Bounds.Top > 320);
        var svg = SvgExport.TryEncode(doc, 540, 410, new(ExportFormat.Svg, 540, 410, 90, ExportBackground.Transparent, true, true));
        Assert.NotNull(svg);
        Assert.DoesNotContain("<image", Encoding.UTF8.GetString(svg));
    }

    [Fact]
    public void Shipped_svg_assets_open_as_live_artwork()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        var files = Directory.EnumerateFiles(Path.Combine(root, "src/Layka.App/Assets"), "*.svg", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "packaging"), "*.svg"));
        var problems = new List<string>();
        foreach (var path in files)
        {
            try
            {
                var doc = SvgImporter.LoadEditable(path, out var approximate, long.MaxValue);
                if (approximate || !doc.AllLayers().Any(l => l.Shape != null) ||
                    doc.AllLayers().Any(l => l.Pixels != null && !l.IsLive)) problems.Add(path);
                foreach (var layer in doc.AllLayers()) layer.Pixels?.Dispose();
            }
            catch (InvalidDataException error) { problems.Add(path + " " + error.Message); }
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Nested_data_images_keep_paths_and_private_definitions(bool base64)
    {
        const string inner = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10">
              <defs><linearGradient id="ink"><stop stop-color="blue"/></linearGradient></defs>
              <rect width="10" height="10" fill="url(#ink)"/>
            </svg>
            """;
        var data = base64 ? ";base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(inner)) : "," + Uri.EscapeDataString(inner);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes($"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 50">
              <defs><linearGradient id="ink"><stop stop-color="red"/></linearGradient></defs>
              <image x="50" y="5" width="40" height="40" href="data:image/svg+xml{data}"/>
              <rect width="40" height="40" fill="url(#ink)"/>
            </svg>
            """));
        var doc = Assert.IsType<Document>(SvgImporter.ReadVectors(input));
        Assert.Equal(2, doc.AllLayers().Count(l => l.Shape?.Path != null));
        using var image = DocumentRenderer.Flatten(doc);
        Assert.Equal(SKColors.Red, image.GetPixel(20, 20));
        Assert.Equal(SKColors.Blue, image.GetPixel(70, 20));
        Assert.Equal(0, image.GetPixel(45, 20).Alpha);
    }

    [Theory]
    [InlineData("01-lines-and-gradients")]
    [InlineData("02-mask-and-symbol")]
    [InlineData("03-blur-and-type")]
    [InlineData("04-pattern")]
    [InlineData("05-card-shadow")]
    [InlineData("06-markers")]
    [InlineData("07-soft-masks")]
    [InlineData("08-filter-chain")]
    [InlineData("09-noise-displacement")]
    [InlineData("10-lighting")]
    [InlineData("11-type-and-curves")]
    public void Artwork_round_trips_as_vectors(string name)
    {
        using var input = File.OpenRead(FilePath(name));
        var doc = Assert.IsType<Document>(SvgImporter.ReadVectors(input, rasterizer: (_, _) =>
            throw new Xunit.Sdk.XunitException("Unexpected raster conversion")));
        Check(doc);
        using var project = new MemoryStream();
        ProjectFile.Write(doc, project);
        project.Position = 0;
        var reopened = ProjectFile.Read(project);
        Check(reopened);
        using var frame = DocumentRenderer.Flatten(reopened);
        var svg = PageExport.Encode(frame, ExportFormat.Svg, 72, reopened,
            new(ExportFormat.Svg, 320, 200, 90, ExportBackground.Transparent, true, true));
        Assert.DoesNotContain("<image", Encoding.UTF8.GetString(svg));
        using var exported = new MemoryStream(svg);
        Check(Assert.IsType<Document>(SvgImporter.ReadVectors(exported)));

        void Check(Document artwork)
        {
            Assert.Equal((320, 200), (artwork.Width, artwork.Height));
            var layers = artwork.AllLayers().ToArray();
            Assert.All(layers, l => Assert.True(l.IsGroup || l.IsAdjustment || l.Shape?.Path != null || l.Text != null, l.Name));
            using var image = DocumentRenderer.Flatten(artwork);
            SKColor At(int x, int y) => image.GetPixel(x, y);
            switch (name)
            {
                case "01-lines-and-gradients":
                    Assert.Contains(layers, l => l.Shape?.StrokeGradient != null);
                    Assert.Equal(SKColors.White, At(24, 75));
                    Assert.True(At(250, 154).Green > 100);
                    Assert.True(At(118, 180).Red > 230);
                    break;
                case "02-mask-and-symbol":
                    Assert.Equal(2, layers.Count(l => l.VectorMask != null && l.Name is "crescent" or "planet"));
                    Assert.Equal(new SKColor(255, 227, 157), At(40, 100));
                    Assert.Equal(new SKColor(20, 36, 65), At(94, 95));
                    Assert.True(At(118, 72).Red > 230);
                    Assert.Equal(new SKColor(251, 113, 133), At(248, 100));
                    Assert.Equal(new SKColor(20, 36, 65), At(248, 62));
                    break;
                case "03-blur-and-type":
                    Assert.Contains(layers, l => l.Text?.Text == "LAYKA");
                    Assert.Single(layers, l => l.Adjustment is GaussianBlurAdjustment);
                    Assert.InRange(At(60, 94).Blue, 75, 185);
                    Assert.Equal(SKColors.White, At(160, 166));
                    break;
                case "05-card-shadow":
                    Assert.Contains(layers, l => l.Shape != null && l.Effects?.Shadow is { Opacity: .5, Distance: 12 });
                    Assert.Equal(SKColors.White, At(160, 144));
                    Assert.True(At(160, 162).Red < 190);
                    break;
                case "06-markers":
                    Assert.Equal(new SKColor(45, 212, 191), At(56, 148));
                    Assert.Equal(new SKColor(45, 212, 191), At(264, 64));
                    Assert.Equal(new SKColor(251, 191, 36), At(128, 56));
                    Assert.Equal(new SKColor(251, 191, 36), At(128, 140));
                    break;
                case "07-soft-masks":
                    Assert.Equal(2, layers.Count(l => l.SvgCoverage != null));
                    Assert.InRange(At(32, 100).Alpha, 24, 32);
                    Assert.InRange(At(84, 100).Alpha, 188, 195);
                    Assert.InRange(At(236, 100).Alpha, 175, 181);
                    Assert.InRange(At(200, 100).Alpha, 99, 105);
                    break;
                case "08-filter-chain":
                    Assert.Contains(layers, l => l.SvgFilter != null);
                    Assert.InRange(At(160, 161).Alpha, 60, 116);
                    Assert.True(At(160, 33).Green > At(160, 80).Green + 65);
                    Assert.Equal(new SKColor(255, 201, 69), At(215, 92));
                    break;
                case "09-noise-displacement":
                    Assert.Contains(layers, l => l.SvgFilter?.Steps.Any(s => s.Op == SvgOperation.DisplacementMap) == true);
                    Assert.Contains(layers, l => l.SvgFilter?.Steps.Any(s => s.Noise?.Stitch == true) == true);
                    Assert.True(Enumerable.Range(105, 100).Select(x => At(x, 91)).Distinct().Count() > 15);
                    break;
                case "10-lighting":
                    Assert.Equal(3, layers.Where(l => l.SvgFilter != null).SelectMany(l => l.SvgFilter!.Steps).Count(s => s.Light != null));
                    Assert.True(At(99, 63).Blue > At(99, 132).Blue + 40);
                    Assert.True(At(160, 90).Blue > At(10, 190).Blue + 40);
                    break;
                case "11-type-and-curves":
                    var label = Assert.Single(layers, l => l.Text?.Text == "Контур").Text!;
                    Assert.DoesNotContain("Missing", label.FontFamily);
                    Assert.Equal(44, label.Size);
                    Assert.True(label.Bold);
                    Assert.Contains(layers, l => l.Name == "VECTOR" && l.Shape != null);
                    break;
                case "04-pattern":
                    Assert.Equal(new SKColor(249, 115, 22), At(90, 50));
                    Assert.Equal(new SKColor(13, 148, 136), At(270, 110));
                    Assert.Equal(new SKColor(254, 243, 199), At(30, 30));
                    break;
            }
        }
    }
}
