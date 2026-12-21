using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
            Margin = new Thickness(12, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        void UpdateWordmark() => wordmark.Source =
            wordmark.ActualThemeVariant == ThemeVariant.Light ? LightWordmark.Value : DarkWordmark.Value;
        wordmark.ActualThemeVariantChanged += (_, _) => UpdateWordmark();
        UpdateWordmark();
        var menu = new ScrollViewer
        {
            Content = commandMenu, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalAlignment = HorizontalAlignment.Left
        };
        var strip = ScrollStrip(menu, "Scroll menu left", "Scroll menu right", "CommandMenu");
        strip.HorizontalAlignment = HorizontalAlignment.Left;
        strip.VerticalAlignment = VerticalAlignment.Center;
        var caption = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,32") };
        caption.Children.Add(CaptionDragArea(wordmark));
        // The unoccupied part of the middle column remains draggable at wide window sizes.
        AddAt(caption, CaptionDragArea(), 1);
        AddAt(caption, strip, 1);
        AddAt(caption, CaptionDragArea(), 2);
        return caption;
    }

    private static Bitmap LoadWordmark(string theme)
    {
        // High-DPI renders of the lettering in packaging/layka-wordmark.svg.
        using var asset = AssetLoader.Open(new Uri($"avares://layka/Assets/layka-wordmark-{theme}.png"));
        return new Bitmap(asset);
    }
}
