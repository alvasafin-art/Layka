using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.Editing;
using Layka.Model;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class RecentPreviewTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("layka-recent-");
    private string Cache => Path.Combine(root.FullName, "cache");
    private string Input(string name) => Path.Combine(root.CreateSubdirectory("Studio").FullName, name);

    public void Dispose()
    {
        foreach (var directory in root.EnumerateDirectories())
        {
            foreach (var file in directory.EnumerateFiles()) file.Delete();
            directory.Delete();
        }
        root.Delete();
    }

    [AvaloniaFact]
    public async Task Recent_grid_recovers_missing_thumbnails_and_fills_up_to_four_columns()
    {
        var app = Assert.IsType<App>(Application.Current);
        var language = Locale.Language;
        var theme = app.CurrentTheme;
        var window = new MainWindow { Width = 1280, Height = 800, Previews = new(Cache) };
        string[] sources = ["src/Layka.App/Assets/AiSetup/balloon.jpg", "tests/Layka.App.Tests/SelectionFixtures/birefnet-source.png",
            "src/Layka.App/Assets/AiSetup/balloon-mockup.jpg", "packaging/icons/layka-256.png", "src/Layka.App/Assets/AiSetup/balloon-fog.jpg"];
        string[] names = ["Flight.jpg", "Ceramics.png", "Packaging concept – December revision.jpg", "Layka.png", "Morning.jpg"];
        for (var i = 0; i < names.Length; i++)
        {
            File.Copy(Path.Combine(Screenshots.Root, sources[i]), Input(names[i]));
            window.Settings.RecentFiles.Add(Input(names[i]));
        }
        window.Show();
        try
        {
            var grid = window.GetVisualDescendants().OfType<UniformGrid>().Single(c => c.Name == "RecentDocuments");
            await WaitFor(() => grid.GetVisualDescendants().OfType<Image>().Count(i => i.Source != null) == names.Length);
            Assert.Equal(names.Length, grid.Children.Count);
            Assert.Equal(Input(names[0]), ToolTip.GetTip(grid.Children[0]));
            var files = new DirectoryInfo(Cache).GetFiles("*.webp");
            Assert.Equal(names.Length, files.Length);
            foreach (var file in files)
            {
                using var image = SKBitmap.Decode(file.FullName);
                Assert.InRange(Math.Max(image.Width, image.Height), 1, 192);
                using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                TestContext.Current.TestOutputHelper!.WriteLine($"{image.Width}x{image.Height}: WebP {file.Length} bytes, PNG {png.Size} bytes");
            }
            foreach (var (choice, code) in new[] { (EditorTheme.Classic, "ru"), (EditorTheme.LightNeutral, "en") })
            {
                window.ApplyWorkspace(window.CaptureWorkspace() with { ToolsPosition = code == "ru" ? "Bottom" : "Left" });
                app.ApplyTheme(choice);
                Locale.Apply(code, window, null);
                foreach (var width in new[] { 1280, 560 })
                {
                    window.Width = width;
                    window.Height = width == 560 ? 580 : 800;
                    Pump();
                    CheckEditorBars(window, visible: false);
                    Assert.True(Screenshots.Save(window, $"recent-{code}-{width}"));
                    Assert.Equal(width == 560 ? 2 : 4, grid.Columns);
                    Assert.All(grid.GetVisualDescendants().OfType<Image>(), image =>
                        Assert.Equal(Avalonia.Media.Stretch.UniformToFill, image.Stretch));
                    Assert.All(grid.Children, tile => Assert.True(tile.Bounds.Right <= grid.Bounds.Width + 1));
                }
            }
            window.Width = 1280;
            window.Height = 800;
            ((Button)grid.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => window.Session != null);
            Assert.Empty(grid.Children);
            CheckEditorBars(window, visible: true);
            Assert.Equal("Flight", window.Session!.SuggestedName);
            Assert.True(Screenshots.Save(window, "recent-open-editor"));
        }
        finally
        {
            window.Close();
            Locale.Language = language;
            app.ApplyTheme(theme);
        }
    }

    [AvaloniaFact]
    public async Task Closing_immediately_after_save_displays_the_saved_project()
    {
        var window = new MainWindow { Width = 900, Height = 620, Previews = new(Cache) };
        window.Show();
        try
        {
            var session = EditorSession.NewCanvas(320, 640, SKColors.Coral, ColorDepth.Sixteen);
            window.SetCanvasOnly(true);
            window.AddSession(session);
            CheckEditorBars(window, visible: false);
            window.SetCanvasOnly(false);
            CheckEditorBars(window, visible: true);
            var path = Input("Poster.lk");
            Assert.Null(await window.SaveTo(session, path));
            var close = window.GetLogicalDescendants().OfType<MenuItem>().Single(item => Equals(item.Header, "Close Project"));
            close.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var grid = window.GetVisualDescendants().OfType<UniformGrid>().Single(c => c.Name == "RecentDocuments");
            await WaitFor(() => grid.GetVisualDescendants().OfType<Image>().Any(i => i.Source != null));
            Assert.Null(window.Session);
            CheckEditorBars(window, visible: false);
            using var saved = SKBitmap.Decode(Assert.Single(Directory.GetFiles(Cache, "*.webp")));
            Assert.Equal((96, 192), (saved.Width, saved.Height));
            Assert.InRange(saved.GetPixel(40, 80).Green, 120, 135);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            using var stale = await window.Previews.Load(path, TestContext.Current.CancellationToken);
            Assert.Null(stale);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Changed_images_and_corrupt_cache_entries_are_replaced()
    {
        var previews = new RecentPreviews(Cache);
        var path = Input("Layer.png");
        void Write(int width)
        {
            using var bitmap = new SKBitmap(width, 200);
            bitmap.Erase(SKColors.Transparent);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
        }
        var token = TestContext.Current.CancellationToken;
        Write(400);
        using var first = await previews.Load(path, token);
        Assert.Equal(new PixelSize(192, 96), first!.PixelSize);
        var cached = Assert.Single(Directory.GetFiles(Cache, "*.webp"));
        using var stored = SKBitmap.Decode(cached);
        Assert.Equal(0, stored.GetPixel(0, 0).Alpha);
        File.WriteAllBytes(cached, [1, 2, 3]);
        using var recovered = await previews.Load(path, token);
        Assert.Equal(first.PixelSize, recovered!.PixelSize);
        Write(100);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        using var changed = await previews.Load(path, token);
        Assert.Equal(new PixelSize(96, 192), changed!.PixelSize);
        Assert.Single(Directory.GetFiles(Cache, "*.webp"));
        File.Delete(path);
        Assert.Null(await previews.Load(path, token));
    }

    private static void CheckEditorBars(MainWindow window, bool visible)
    {
        var controls = window.GetVisualDescendants().OfType<Control>().ToArray();
        Assert.True(controls.Single(c => c.Name == "EditorMenu").IsEffectivelyVisible);
        foreach (var name in new[] { "EditorTools", "DocumentTabBar", "DocumentZoom", "ToolOptionsPanel" })
            Assert.Equal(visible, controls.Single(c => c.Name == name).IsEffectivelyVisible);
    }

    private static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task WaitFor(Func<bool> ready)
    {
        for (var i = 0; !ready() && i < 250; i++)
        {
            Pump();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.True(ready());
    }
}
