using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Path = Avalonia.Controls.Shapes.Path;

namespace Layka.App;

public sealed partial class MainWindow
{
    private static readonly Lazy<Geometry> CaptionWordmark = new(LoadWordmark);
    private static readonly Lazy<Geometry> TabJoinLeft = new(() => Geometry.Parse("M6 0 A6 6 0 0 1 0 6 H6 Z"));
    private static readonly Lazy<Geometry> TabJoinRight = new(() => Geometry.Parse("M0 0 A6 6 0 0 0 6 6 H0 Z"));

    private ScrollViewer? captionMenuScroll;

    protected override Control CreateCaptionContent()
    {
        var wordmark = new Path
        {
            Name = "LaykaWordmark",
            Data = CaptionWordmark.Value,
            Fill = Palette.Foreground,
            Stretch = Stretch.Uniform,
            Width = 44,
            Height = 17,
            Margin = new Thickness(12, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        Locale.Refresh(commandMenu);
        if (captionMenuScroll != null) captionMenuScroll.Content = null;
        var menu = captionMenuScroll = new ScrollViewer
        {
            Content = commandMenu, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalAlignment = HorizontalAlignment.Left
        };
        var strip = ScrollStrip(menu, "Scroll menu left", "Scroll menu right", "CommandMenu");
        strip.VerticalAlignment = VerticalAlignment.Center;
        var actions = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        actions.Children.Add(strip);
        AddAt(actions, BuildCommandSearch(), 1);
        var caption = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,32") };
        caption.Children.Add(CaptionDragArea(wordmark));
        // The unoccupied part of the middle column remains draggable at wide window sizes.
        AddAt(caption, CaptionDragArea(), 1);
        AddAt(caption, actions, 1);
        AddAt(caption, CaptionDragArea(), 2);
        return caption;
    }

    private static Geometry LoadWordmark()
    {
        using var asset = AssetLoader.Open(new Uri("avares://layka/Assets/layka-wordmark.svg"));
        var svg = XElement.Load(asset);
        var ns = svg.Name.Namespace;
        var lettering = svg.Elements(ns + "g").Single(group => (string?)group.Attribute("id") == "lettering");
        // The original lettering uses even-odd fill for the counters in both a's.
        return Geometry.Parse("F0 " + string.Join(" ", lettering.Elements(ns + "path")
            .Select(path => path.Attribute("d")!.Value)));
    }

    private static Grid AttachDocumentTab(Control title, Thickness padding)
    {
        var result = new Grid { ColumnDefinitions = new ColumnDefinitions("6,Auto,6") };
        Path Join(Geometry curve) => new()
        {
            Data = curve, Fill = Palette.Panel, Width = 6, Height = 6,
            VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false
        };
        result.Children.Add(Join(TabJoinLeft.Value));
        AddAt(result, new Border
        {
            Name = "ActiveDocumentTab", CornerRadius = new CornerRadius(8, 8, 0, 0),
            Child = title, Padding = padding, Background = Palette.Panel
        }, 1);
        AddAt(result, Join(TabJoinRight.Value), 2);
        return result;
    }
}
