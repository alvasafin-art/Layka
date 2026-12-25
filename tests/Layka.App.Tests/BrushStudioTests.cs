using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.App.Controls;
using Layka.App.Dialogs;
using Layka.Editing;
using Layka.Painting;

namespace Layka.App.Tests;

public class BrushStudioTests
{
    [AvaloniaTheory]
    [InlineData("ru", EditorTheme.Classic, 920)]
    [InlineData("en", EditorTheme.LightNeutral, 1500)]
    [InlineData("ru", EditorTheme.LightNeutral, 920)]
    [InlineData("en", EditorTheme.Classic, 1500)]
    public async Task Drawing_and_replaying_in_studio_does_not_edit_the_document(string language, EditorTheme theme, int width)
    {
        var app = Assert.IsType<App>(Application.Current);
        var previousTheme = app.CurrentTheme;
        var previousLanguage = Locale.Language;
        var window = new MainWindow { Width = width, Height = 750 };
        try
        {
            window.Show();
            Locale.Language = language;
            app.ApplyTheme(theme);
            var session = EditorSession.NewCanvas(400, 300);
            window.AddSession(session);
            window.SelectTool(Tool.Brush);
            session.Brush = BrushPresets.All[2].Settings;
            var before = session.Brush;
            var revision = session.Revision;
            var studio = new BrushStudio(session, 1);
            var task = studio.Ask(window);
            Dispatcher.UIThread.RunJobs();
            var step = studio.GetVisualDescendants().OfType<SliderField>().Single(x => x.Label == "Spacing");
            var separate = studio.GetVisualDescendants().OfType<CheckBox>()
                .Single(x => Equals(x.Content, Locale.T("Separate stamps")));
            Assert.False(step.IsEnabled);
            separate.IsChecked = true;
            Assert.True(step.IsEnabled);
            step.Nudge(1);
            Assert.True(studio.Result.SeparateStamps);
            separate.IsChecked = false;
            Assert.False(studio.Result.SeparateStamps);
            Assert.False(step.IsEnabled);
            var pad = studio.GetVisualDescendants().OfType<BrushPad>().Single();
            Screenshots.WaitForCanvas(studio);
            var pos = pad.TranslatePoint(new Point(24, 35), studio)!.Value;
            studio.MouseDown(pos, MouseButton.Left);
            for (int i = 1; i < 120; i++)
                studio.MouseMove(pos + new Vector(2.5 * i, 110 - Math.Cos(.08 * i) * 90));
            studio.MouseUp(pos + new Vector(300, 150), MouseButton.Left);
            Assert.InRange(pad.SampleCount, 118, 122);
            void Page(string label)
            {
                var button = studio.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("segment") && Equals(b.Content, Locale.T(label)));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }
            Page("Pen input");
            var top = studio.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("segment") && Equals(b.Content, Locale.T("Brush tip")));
            var lower = studio.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("segment") && Equals(b.Content, Locale.T("Grain")));
            var response = studio.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("segment") && Equals(b.Content, Locale.T("Size response")));
            Point Location(Control control) => control.TranslatePoint(default, studio)!.Value;
            Assert.Equal(Location(top).X, Location(lower).X);
            Assert.Equal(Location(top).X, Location(response).X);
            Assert.True(Location(lower).Y - Location(top).Y - top.Bounds.Height >= 10);
            Assert.True(Location(response).Y - Location(lower).Y - lower.Bounds.Height >= 20);
            var tabRow = Assert.IsType<Grid>(top.Parent);
            Assert.True(Location(pad).X - Location(tabRow).X - tabRow.Bounds.Width >= 24);
            var field = studio.GetVisualDescendants().OfType<SliderField>().Single(f => f.Label == "Pen sensitivity");
            field.Nudge(1);
            Assert.NotEqual(1, studio.Calibration);
            await Task.Delay(150, TestContext.Current.CancellationToken);
            Assert.True(Screenshots.Save(studio, $"brush-studio-{language}-{theme}"));
            var graph = studio.GetVisualDescendants().OfType<BrushCurve>().Single();
            graph.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
            Assert.NotNull(studio.Result.SizeResponse);
            Page("Flow response");
            Page("Dual tip");
            Assert.True(Screenshots.Save(studio, $"brush-dual-{language}-{theme}"));
            Page("Mixing");
            studio.GetVisualDescendants().OfType<SliderField>().Single(f => f.Label == "Color pickup").Nudge(10);
            Assert.True(studio.Result.Pickup > 0);
            await Task.Delay(150, TestContext.Current.CancellationToken);
            Assert.True(Screenshots.Save(studio, $"brush-mixing-{language}-{theme}"));
            Page("Motion");
            Assert.True(Screenshots.Save(studio, $"brush-motion-{language}-{theme}"));
            Page("Brush tip");
            var tipFields = studio.GetVisualDescendants().OfType<SliderField>().Single(f => f.Label == "Spacing");
            var scroller = tipFields.GetVisualAncestors().OfType<ScrollViewer>().First();
            Assert.True(scroller.Extent.Height <= scroller.Viewport.Height);
            Assert.True(Screenshots.Save(studio, $"brush-tip-{language}-{theme}"));
            studio.Close(false);
            Assert.False(await task);
            Assert.Equal(revision, session.Revision);
            Assert.Equal(before, session.Brush);
        }
        finally
        {
            window.Close();
            app.ApplyTheme(previousTheme);
            Locale.Language = previousLanguage;
        }
    }
}
