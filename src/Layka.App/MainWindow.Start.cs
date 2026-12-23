using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace Layka.App;

public sealed partial class MainWindow
{
    internal RecentPreviews? Previews { get; init; } = Settings.Persist
        ? new RecentPreviews(Path.Combine(AppPaths.Cache, "recent-previews")) : null;

    private Panel BuildWelcome()
    {
        var title = Ui.Label("Layka", size: 30, weight: FontWeight.SemiBold);
        var actions = Ui.Row(8, Ui.TextButton("Open…", () => _ = Open(), accent: true),
            Ui.TextButton("New Canvas…", () => _ = NewCanvas()));
        foreach (var button in actions.Children) button.MinHeight = 32;
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { title } };
        AddAt(header, actions, 1);

        var heading = Ui.Label(Locale.T("Recent files"), size: 15, weight: FontWeight.SemiBold);
        var drop = Ui.Label(Locale.T("Drop an image or project here"), Palette.Secondary);
        var tiles = new UniformGrid { Name = "RecentDocuments", Columns = 1, Margin = new Thickness(-8, 0) };
        var recent = Ui.Column(4, heading, tiles);
        var content = Ui.Column(22, header, drop, recent);
        content.Margin = new Thickness(Ui.OverlayScrollBarGutter, 0);
        var scroll = new ScrollViewer
        {
            Content = content, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 20),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var panel = new Panel { Children = { scroll } };
        CancellationTokenSource? loading = null;

        void Fit()
        {
            var count = tiles.Children.Count;
            var across = Math.Clamp((int)((panel.Bounds.Width - 2 * Ui.OverlayScrollBarGutter) / 176), 1, 4);
            tiles.Columns = Math.Min(across, Math.Max(2, count));
            scroll.MaxWidth = (count == 0 ? 390 : tiles.Columns * 192) + 2 * Ui.OverlayScrollBarGutter;
            // Use only spare height to lift the block, so the offset never forces a scrollbar.
            var spare = Math.Clamp(panel.Bounds.Height - content.DesiredSize.Height - 40, 0, 72);
            scroll.Margin = new Thickness(0, 20, 0, 20 + spare);
        }

        void Clear()
        {
            loading?.Cancel();
            loading?.Dispose();
            loading = null;
            foreach (var image in tiles.GetVisualDescendants().OfType<Image>())
                if (image.Source is Bitmap bitmap) { image.Source = null; bitmap.Dispose(); }
            tiles.Children.Clear();
        }

        void RefreshRecent()
        {
            Clear();
            drop.IsVisible = availableRecentPaths.Length == 0;
            recent.IsVisible = !drop.IsVisible;
            loading = new CancellationTokenSource();
            foreach (var path in availableRecentPaths.Take(Settings.RecentFileLimit))
                tiles.Children.Add(RecentDocument(path, loading.Token));
            Fit();
            scroll.ScrollToHome();
        }

        void ShowRecent()
        {
            if (!panel.IsVisible || !panel.IsAttachedToVisualTree()) return;
            RefreshRecent();
            _ = RefreshRecentPaths();
        }
        RecentPathsChanged += () => { if (panel.IsEffectivelyVisible && panel.IsAttachedToVisualTree()) RefreshRecent(); };
        panel.SizeChanged += (_, _) => Fit();
        content.SizeChanged += (_, _) => Fit();
        panel.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (panel.IsVisible) ShowRecent(); else Clear();
        };
        panel.AttachedToVisualTree += (_, _) => ShowRecent();
        panel.DetachedFromVisualTree += (_, _) => Clear();
        return panel;
    }

    private Button RecentDocument(string path, CancellationToken cancellation)
    {
        var tile = new Border
        {
            Height = 112, CornerRadius = Palette.FieldRadius, Background = Palette.PanelRaised, ClipToBounds = true,
            Child = Icons.Create(Icons.Layers, 24, Palette.Secondary)
        };
        var file = Path.TrimEndingDirectorySeparator(path);
        var name = Ui.Label(Path.GetFileName(file), weight: FontWeight.SemiBold);
        var directory = Path.GetDirectoryName(file);
        var folder = Ui.Label(Path.GetFileName(directory) is { Length: > 0 } leaf ? leaf : directory ?? "", Palette.Secondary, 12);
        name.TextTrimming = folder.TextTrimming = TextTrimming.CharacterEllipsis;
        var open = new Button
        {
            Name = "RecentDocument", Classes = { "flat" }, Content = Ui.Column(7, tile, Ui.Column(2, name, folder)),
            Padding = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(open, name.Text);
        ToolTip.SetTip(open, path);
        open.Click += (_, _) => _ = OpenPaths([path]);
        if (Previews != null) _ = LoadPreview(Previews);
        return open;

        async Task LoadPreview(RecentPreviews previews)
        {
            var preview = await previews.Load(path, cancellation);
            if (preview == null) return;
            if (cancellation.IsCancellationRequested) { preview.Dispose(); return; }
            tile.Child = new Image { Source = preview, Stretch = Stretch.UniformToFill };
        }
    }
}
