using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.App.Dialogs;
using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Layka.App.Tests;

public class StudioWindowTests
{
    private static T Part<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [AvaloniaTheory]
    [InlineData(EditorTheme.Classic, "ru", 2553, 1.0)]
    [InlineData(EditorTheme.LightNeutral, "en", 760, 1.25)]
    [InlineData(EditorTheme.Classic, "ru", 560, 1.5)]
    public void Editor_header_shows_the_wordmark_and_keeps_document_names_in_tabs(EditorTheme theme, string language, int width, double scaling)
    {
        var app = Assert.IsType<App>(Application.Current);
        var previous = (Locale.Language, app.CurrentTheme);
        Locale.Language = language;
        var window = new MainWindow { Width = width, Height = 680 };
        try
        {
            app.ApplyTheme(theme);
            window.Show();
            window.SetRenderScaling(scaling);
            var document = Layka.Editing.EditorSession.NewCanvas(800, 450);
            document.SuggestedName = language == "ru" ? "Эскиз обложки" : "Cover draft";
            window.AddSession(document);
            Dispatcher.UIThread.RunJobs();
            var wordmark = Part<ShapePath>(window, "LaykaWordmark");
            Assert.NotNull(wordmark.Data);
            Assert.Same(Palette.Foreground, wordmark.Fill);
            Assert.Equal(Avalonia.Media.Stretch.Uniform, wordmark.Stretch);
            Assert.Equal("Layka", window.Title);
            Assert.DoesNotContain(window.GetVisualDescendants(), visual => visual is TextBlock { Name: "WindowCaptionText" });
            Assert.Equal(Palette.Window, Part<Grid>(window, "WindowCaption").Background);
            Assert.Equal(Palette.Window, Part<Grid>(window, "DocumentTabBar").Background);
            Assert.InRange(wordmark.TranslatePoint(default, window)!.Value.X, 10, 14);
            Assert.InRange(wordmark.Bounds.Width, 43.9, 44.1);
            var menu = Part<Menu>(window, "EditorMenu");
            var search = Part<Button>(window, "FindCommandButton");
            var tabs = Part<Grid>(window, "DocumentTabBar");
            var caption = Part<Grid>(window, "WindowCaption");
            Assert.Contains(caption, menu.GetVisualAncestors());
            Assert.Contains(caption, search.GetVisualAncestors());
            Assert.DoesNotContain(tabs, search.GetVisualAncestors());
            Assert.True(search.IsEffectivelyVisible);
            if (width >= 1000)
            {
                var help = menu.Items.OfType<MenuItem>().Last();
                var helpRight = help.TranslatePoint(new Point(help.Bounds.Width, 0), window)!.Value.X;
                Assert.InRange(search.TranslatePoint(default, window)!.Value.X - helpRight, 0, 12);
            }
            Assert.InRange(tabs.TranslatePoint(default, window)!.Value.Y - caption.Bounds.Bottom, 0, 3);
            var activeTab = Part<Border>(window, "ActiveDocumentTab");
            var options = Part<Border>(window, "ToolOptionsPanel");
            Assert.Same(options.Background, activeTab.Background);
            Assert.InRange(activeTab.CornerRadius.TopLeft, 6, 10);
            Assert.Equal(0, activeTab.CornerRadius.BottomLeft);
            Assert.InRange(options.TranslatePoint(default, window)!.Value.Y -
                activeTab.TranslatePoint(new Point(0, activeTab.Bounds.Height), window)!.Value.Y, -.5, .5);
            var joins = Assert.IsType<Grid>(activeTab.Parent).Children.OfType<ShapePath>().ToArray();
            Assert.Equal(2, joins.Length);
            Assert.All(joins, join =>
            {
                Assert.Same(options.Background, join.Fill);
                Assert.False(join.IsHitTestVisible);
                Assert.InRange(options.TranslatePoint(default, window)!.Value.Y -
                    join.TranslatePoint(new Point(0, join.Bounds.Height), window)!.Value.Y, -.5, .5);
            });
            foreach (var id in new[] { "TransformX", "TransformY", "TransformW", "TransformH" })
            {
                var text = Part<NumericUpDown>(window, id).GetVisualDescendants().OfType<TextBox>().Single();
                Assert.Equal(Avalonia.Media.TextAlignment.Right, text.TextAlignment);
                Assert.True(text.Bounds.Width >= 28);
            }
            Assert.True(Screenshots.Save(window, $"layka-editor-header-{language}-{width}"));
        }
        finally
        {
            window.Close();
            Locale.Language = previous.Language;
            app.ApplyTheme(previous.CurrentTheme);
        }
    }

    [AvaloniaTheory]
    [InlineData(EditorTheme.Classic)]
    [InlineData(EditorTheme.LightNeutral)]
    public async Task Caption_close_cancels_canvas_size_and_keeps_the_owner(EditorTheme theme)
    {
        var app = Assert.IsType<App>(Application.Current);
        var before = (Locale.Language, app.CurrentTheme);
        Locale.Language = "ru";
        var owner = new StudioWindow { Width = 840, Height = 640, Title = "Layka" };
        try
        {
            app.ApplyTheme(theme);
            owner.Show();
            var pending = CanvasDialogs.CanvasSize(owner, 1440, 960);
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(owner.OwnedWindows);
            Assert.True(Screenshots.Save(dialog, "studio-canvas-size-" + theme));
            Assert.Equal(StudioWindow.FrameRadius, Part<Border>(dialog, "WindowFrame").CornerRadius);
            Assert.Equal(Locale.T("Canvas Size"), Part<TextBlock>(dialog, "WindowCaptionText").Text);
            Assert.False(Part<Button>(dialog, "WindowMaximize").IsEffectivelyVisible);
            Assert.False(Part<Button>(dialog, "WindowMinimize").IsEffectivelyVisible);
            var close = Part<Button>(dialog, "WindowClose");
            Assert.Equal(Locale.T("Close"), AutomationProperties.GetName(close));
            var center = close.TranslatePoint(new Point(close.Bounds.Width / 2, close.Bounds.Height / 2), dialog)!.Value;
            Assert.InRange(dialog.ClientSize.Width - center.X, 18, 24);
            dialog.MouseDown(center, MouseButton.Left);
            dialog.MouseUp(center, MouseButton.Left);
            Assert.Null(await pending.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.True(owner.IsVisible);
            Assert.Empty(owner.OwnedWindows);
        }
        finally
        {
            owner.Close();
            Locale.Language = before.Language;
            app.ApplyTheme(before.CurrentTheme);
        }
    }

    [AvaloniaFact]
    public void Frame_tracks_the_title_and_respects_close_cancellation()
    {
        var window = new StudioWindow { Title = "Layka", Width = 560, Height = 420 };
        try
        {
            window.Show();
            window.Title = "Document •";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(window.Title, Part<TextBlock>(window, "WindowCaptionText").Text);
            Assert.True(Part<Button>(window, "WindowMinimize").IsEffectivelyVisible);
            Assert.True(Part<Button>(window, "WindowMaximize").IsEffectivelyVisible);
            var attempts = 0;
            window.Closing += (_, e) => e.Cancel = ++attempts == 1;
            var close = Part<Button>(window, "WindowClose");
            close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.IsVisible);
            close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.IsVisible);
            Assert.Equal(2, attempts);
        }
        finally { if (window.IsVisible) window.Close(); }
    }
}
