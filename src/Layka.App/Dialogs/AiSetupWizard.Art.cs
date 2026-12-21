using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Layka.App.Dialogs;

internal sealed partial class AiSetupWizard
{
    private readonly Dictionary<string, Bitmap> illustrations = [];
    private static Stream Asset(string name) => AssetLoader.Open(new Uri("avares://layka/Assets/" + name));

    // Preserve the proportions of the bundled ComfyUI mark in both themes.
    private static readonly Lazy<Geometry> ComfyMark = new(() =>
    {
        using var stream = Asset("AiSetup/comfy.svg");
        var path = System.Xml.Linq.XElement.Load(stream).Elements().Single();
        return Avalonia.Media.Geometry.Parse(path.Attribute("d")!.Value);
    });

    internal static Control ComfyLogo(double size) => new Avalonia.Controls.Shapes.Path
    {
        Data = ComfyMark.Value, Stretch = Stretch.Uniform, Fill = Palette.IconForeground,
        Width = size * 45 / 48, Height = size,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    private Image ScenePhoto(string mode, int width)
    {
        var asset = mode switch
        {
            "Siax" => "balloon-upscale",
            "Fog" => "balloon-fog",
            "Light" => "balloon-light",
            "Geometry" => "balloon-mockup",
            "region" or "cut" => "balloon",
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        if (!illustrations.TryGetValue(asset, out var bitmap))
        {
            using var stream = Asset($"AiSetup/{asset}.jpg");
            illustrations[asset] = bitmap = new Bitmap(stream);
        }
        var image = new Image { Source = bitmap, Width = width, Height = width * 2 / 3, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
    }

    private Control Example(string mode, string title, int width)
    {
        var photo = ScenePhoto(mode, width);
        Control scene = photo;
        if (mode == "cut")
        {
            // Keep the original left half and reveal transparency around the balloon on the right.
            // The outline is in the source photo's 1248 x 832 coordinate space.
            var clip = Avalonia.Media.Geometry.Parse(
                "M0 0 H624 V105 C765 105 862 192 862 318 C862 452 757 518 657 644 " +
                "L645 663 V692 H653 V730 H624 V832 H0 Z");
            clip.Transform = new ScaleTransform(width / 1248d, width / 1248d);
            photo.Clip = clip;
            scene = new Grid
            {
                Width = width, Height = photo.Height, Background = RasterExportDialog.Checkerboard(),
                Children = { photo, new Border { Width = 1, Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center } }
            };
        }
        var thumbnail = new Border
        {
            Name = "Example_" + mode, Child = scene, ClipToBounds = true, CornerRadius = new CornerRadius(9),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        Avalonia.Automation.AutomationProperties.SetName(thumbnail, title);
        return thumbnail;
    }

    // NVIDIA artwork from ComfyUI_frontend/public/assets/images/nvidia-logo.svg.
    // AMD and Intel marks from Simple Icons 13.21.0. Use the complete SVG viewBox
    // and parse the relative paths with Skia to preserve curves across subpaths.
    private Image VendorLogo(string vendor) => VendorLogo(vendor, illustrations);
    internal static Image VendorLogo(string vendor, Dictionary<string, Bitmap> illustrations)
    {
        var fg = Palette.Foreground.Color;
        var ink = fg.R > 128 ? SKColors.White : new SKColor(fg.R, fg.G, fg.B);
        var key = $"vendor-{vendor}-{ink}";
        var width = vendor == "NVIDIA" ? 79 : 46;
        if (!illustrations.TryGetValue(key, out var bitmap))
        {
            using var stream = Asset("AiSetup/" + vendor.ToLowerInvariant() + ".svg");
            var root = System.Xml.Linq.XElement.Load(stream);
            var box = root.Attribute("viewBox")!.Value.Split(' ').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            using var logo = new SKBitmap(width * 4, 32 * 4);
            using var canvas = new SKCanvas(logo);
            canvas.Clear(SKColors.Transparent);
            var scale = (float)logo.Width / box[2];
            canvas.Translate(0, (logo.Height - box[3] * scale) / 2);
            canvas.Scale(scale);
            using var brush = new SKPaint { IsAntialias = true, Color = ink };
            foreach (var svg in root.Elements().Where(e => e.Name.LocalName == "path"))
            {
                using var path = SKPath.ParseSvgPathData(svg.Attribute("d")!.Value);
                canvas.DrawPath(path, brush);
            }
            illustrations[key] = bitmap = Ui.ToAvaloniaBitmap(logo, logo.Width);
        }
        var image = new Image { Source = bitmap, Width = width, Height = 32, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return image;
    }
}
