using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;

namespace Layka.App;

public sealed partial class MainWindow
{
    private static readonly Lazy<Bitmap> DarkWordmark = new(() => LoadWordmark("dark"));
    private static readonly Lazy<Bitmap> LightWordmark = new(() => LoadWordmark("light"));

    protected override Control CreateCaptionContent()
    {
        var wordmark = new Image
        {
            Name = "LaykaWordmark",
            Width = 44,
            Height = 17,
            Margin = new Thickness(12, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        void UpdateWordmark() => wordmark.Source =
            wordmark.ActualThemeVariant == ThemeVariant.Light ? LightWordmark.Value : DarkWordmark.Value;
        wordmark.ActualThemeVariantChanged += (_, _) => UpdateWordmark();
        UpdateWordmark();
        return wordmark;
    }

    private static Bitmap LoadWordmark(string theme)
    {
        // High-DPI renders of the lettering in packaging/layka-wordmark.svg.
        using var asset = AssetLoader.Open(new Uri($"avares://layka/Assets/layka-wordmark-{theme}.png"));
        return new Bitmap(asset);
    }
}
