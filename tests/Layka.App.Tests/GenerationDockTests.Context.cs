using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.Editing;
using Layka.Model;
using SkiaSharp;

namespace Layka.App.Tests;

public partial class GenerationDockTests
{
    [Fact]
    public void Context_preferences_preserve_opt_out_and_round_trip()
    {
        Assert.Equal(AiContextDisplay.Never, Settings.FromJson("""{"AiShowContextBounds":false}""").AiContextMode);
        Assert.Equal(AiContextDisplay.Preparing, Settings.FromJson("""{"AiShowContextBounds":true}""").AiContextMode);
        var settings = new Settings();
        Assert.True(settings.AiCollapseOnEdit);
        Assert.Equal(AiContextDisplay.Preparing, settings.AiContextMode);
        settings.AiCollapseOnEdit = false;
        settings.AiContextMode = AiContextDisplay.Always;
        var copy = settings.CopyPreferences();
        Assert.False(copy.AiCollapseOnEdit);
        Assert.Equal(AiContextDisplay.Always, copy.AiContextMode);
    }

    [AvaloniaTheory]
    [InlineData(1366, "ru", EditorTheme.Classic)]
    [InlineData(980, "en", EditorTheme.LightNeutral)]
    public async Task Toolbar_manual_editing_keeps_the_draft_and_does_not_move_a_zoomed_photo(int width, string language, EditorTheme theme)
    {
        var app = (App)Application.Current!;
        var before = (app.CurrentTheme, Locale.Language);
        Locale.Language = language;
        var w = new MainWindow { Width = width, Height = 768 };
        app.ApplyTheme(theme);
        w.Settings.ShowToolTipsOnFirstUse = false;
        w.Show();
        try
        {
            var photo = Layka.IO.ProjectFile.Load(Onboarding.TutorialCatalog.PathOf("03-meadow.lk")).Layers.Single(l => l.Name == "Луг").Pixels!;
            var doc = new Document(photo.Width, photo.Height);
            doc.Layers.Add(Layer.Raster("Meadow", photo));
            var s = new EditorSession(doc);
            s.SelectLayer(doc.Layers[0].Id);
            w.AddSession(s);
            w.ApplyEditorArrangement(EditorLayoutPreset.Modern, AiPanelPlacement.Toolbar);
            ConnectFixture(w);
            w.Canvas.Fit();
            Pump();
            var panel = OpenEditPrompt(w);
            var field = panel.GetVisualDescendants().OfType<AiPromptField>().Single();
            field.Text = language == "ru" ? "Сделай платок красным" : "Make the scarf red";
            var draft = field.Text;
            var smaller = w.Canvas.Zoom;
            if (width == 1366)
            {
                var crop = w.RailButton(Tool.Crop);
                var point = crop.TranslatePoint(new Point(12, 12), w)!.Value;
                w.MouseDown(point, MouseButton.Left);
                w.MouseUp(point, MouseButton.Left);
            }
            else w.SelectTool(Tool.Crop);
            Pump();
            Assert.Equal(Tool.Crop, s.Tool);
            Assert.False(panel.IsEffectivelyVisible);
            Assert.True(w.Canvas.Zoom > smaller);
            Assert.True(Screenshots.Save(w, $"prompt-crop-{width}"));
            w.SelectTool(Tool.Move);
            Assert.False(panel.IsEffectivelyVisible);
            ClickToolbar(w, "AiPrimary");
            Assert.Equal(draft, field.Text);
            w.Canvas.ZoomTo(1);
            w.Canvas.CenterOn(new(photo.Width / 2, photo.Height / 2));
            w.Canvas.Focus();
            Pump();
            var manual = (w.Canvas.Zoom, w.Canvas.ToScreen(default));
            w.KeyPressQwerty(PhysicalKey.B, RawInputModifiers.None);
            Pump();
            Assert.Equal(Tool.Brush, s.Tool);
            Assert.False(panel.IsEffectivelyVisible);
            Assert.Equal(manual, (w.Canvas.Zoom, w.Canvas.ToScreen(default)));
            Assert.True(Screenshots.Save(w, $"prompt-brush-{width}"));
            ClickToolbar(w, "AiPrimary");
            w.SelectTool(Tool.Brush);
            Assert.True(panel.IsEffectivelyVisible);
            ClickToolbar(w, "AiRegions");
            w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Pump();
            Assert.Equal(Tool.Brush, s.Tool);
            Assert.True(panel.IsEffectivelyVisible);
            foreach (var tool in new[] { Tool.Move, Tool.Hand, Tool.Zoom, Tool.Eyedropper, Tool.Marquee,
                Tool.Lasso, Tool.Wand, Tool.SelectionBrush, Tool.ObjectSelectionAi })
            {
                w.SelectTool(tool);
                Assert.True(panel.IsEffectivelyVisible, tool.ToString());
            }
            w.Canvas.Focus();
            w.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
            Pump();
            Assert.NotNull(s.FreeTransform);
            Assert.False(panel.IsEffectivelyVisible);
            w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            ClickToolbar(w, "AiPrimary");
            Assert.Equal(draft, field.Text);
            var pending = w.ShowAiSettings(page: 3);
            Pump();
            var dialog = Assert.Single(w.OwnedWindows);
            dialog.Width = width == 980 ? 850 : 1100;
            dialog.Height = 680;
            Pump();
            var mode = dialog.GetVisualDescendants().OfType<ComboBox>().Single(x => x.Name == "AiContextMode");
            var collapse = dialog.GetVisualDescendants().OfType<CheckBox>().Single(x => x.Name == "AiCollapseOnEdit");
            Assert.True(collapse.IsChecked);
            Assert.Equal(0, mode.SelectedIndex);
            mode.BringIntoView();
            Pump();
            Assert.True(Screenshots.Save(dialog, $"prompt-preferences-{width}"));
            collapse.IsChecked = false;
            mode.SelectedIndex = 1;
            dialog.Close(true);
            await pending;
            Assert.False(w.Settings.AiCollapseOnEdit);
            Assert.Equal(AiContextDisplay.Always, w.Settings.AiContextMode);
            w.SelectTool(Tool.Text);
            Assert.True(panel.IsEffectivelyVisible);
            ClickToolbar(w, "CloseAiPrompt");
            s.SelectRect(new(120, 200, 220, 300));
            Assert.NotNull(w.Canvas.AiContextBounds);
        }
        finally
        {
            w.Session?.MarkSaved("photo.lk");
            w.Close();
            app.ApplyTheme(before.CurrentTheme);
            Locale.Language = before.Language;
        }
    }

    [AvaloniaFact]
    public void Toolbar_only_previews_explicit_local_actions_without_a_prompt()
    {
        var w = new MainWindow { Width = 1366, Height = 768 };
        w.Show();
        var s = EditorSession.NewCanvas(500, 360, SKColors.SeaGreen);
        try
        {
            w.AddSession(s);
            w.ApplyEditorArrangement(EditorLayoutPreset.Modern, AiPanelPlacement.Toolbar);
            ConnectFixture(w);
            Pump();
            ClickToolbar(w, "AiToolsToggle");
            w.Canvas.Fit();
            w.SelectTool(Tool.SelectionBrush);
            var at = w.Canvas.TranslatePoint(w.Canvas.ToScreen(new SKPoint(200, 180)), w)!.Value;
            w.MouseDown(at, MouseButton.Left);
            Assert.True(s.IsPaintingSelection);
            Assert.Null(w.Canvas.AiContextBounds);
            w.MouseUp(at, MouseButton.Left);
            Pump();
            Assert.NotNull(s.Selection);
            Assert.Null(w.Canvas.AiContextBounds);
            ClickToolbar(w, "AiExpand");
            Assert.NotNull(w.Canvas.AiContextBounds);
            ClickToolbar(w, "CloseAiParameters");
            Assert.Null(w.Canvas.AiContextBounds);
            s.Deselect();
            Pump();
            ClickToolbar(w, "AiRemove");
            Assert.Equal(Tool.RemoveObject, s.Tool);
            w.MouseDown(at, MouseButton.Left);
            Assert.True(s.IsPaintingSelection);
            Assert.NotNull(w.Canvas.AiContextBounds);
            Assert.False(w.Canvas.AiContextLabelVisible);
            w.Canvas.CancelInteraction();
            Pump();
            Assert.Null(w.Canvas.AiContextBounds);
            Assert.Null(s.Selection);
            w.SelectTool(Tool.Move);
            s.SelectRect(new(0, 0, 500, 360));
            Pump();
            ClickToolbar(w, "AiPrimary");
            Assert.Equal(s.Document.Bounds, w.Canvas.AiContextBounds);
            w.Settings.AiCollapseOnEdit = false;
            w.SelectTool(Tool.Brush);
            Assert.Null(w.Canvas.AiContextBounds);
            Assert.Contains(w.GetVisualDescendants().OfType<AiPromptField>(), field => field.IsEffectivelyVisible);
        }
        finally { s.MarkSaved("local.lk"); w.Close(); }
    }

    [AvaloniaFact]
    public async Task Toolbar_context_follows_fill_from_selection_to_review_and_back()
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connection = new PartnerImageTests.Connection { BeforeResult = token => pending.Task.WaitAsync(token) };
        var w = new MainWindow(null, _ => connection) { Width = 1280, Height = 820 };
        w.Settings.ComfyServerUrl = connection.Address.ToString();
        w.Settings.AiTaskEngineIds[AiTaskKind.GenerativeFill.ToString()] = "chatgpt-image-2.5";
        w.Settings.ShowToolTipsOnFirstUse = false;
        w.AiTasks.ApiKey = () => "test-only";
        w.Show();
        var s = EditorSession.NewCanvas(600, 400, SKColors.White);
        DrawCoffee(s.ActiveLayer!.Pixels!);
        try
        {
            w.AddSession(s);
            w.ApplyEditorArrangement(EditorLayoutPreset.Modern, AiPanelPlacement.Toolbar);
            w.AiTasks.SetConnectedForTests(connection.Server);
            Pump();
            ClickToolbar(w, "AiToolsToggle");
            w.SelectTool(Tool.Marquee);
            var area = new SKRect(220, 130, 330, 230);
            s.SelectRect(area);
            Assert.Null(w.Canvas.AiContextBounds);
            s.Deselect();
            Pump();
            ClickToolbar(w, "AiPrimary");
            var field = w.GetVisualDescendants().OfType<AiPromptField>().Single(t => t.IsEffectivelyVisible);
            field.Text = "Blue cup";
            s.SelectRect(area);
            Pump();
            Assert.Equal("Blue cup", field.Text);
            var context = w.Canvas.AiContextBounds;
            Assert.NotNull(context);
            Assert.True(w.Canvas.AiContextLabelVisible);
            await Task.Delay(2200, TestContext.Current.CancellationToken);
            Pump();
            Assert.False(w.Canvas.AiContextLabelVisible);
            Assert.Equal(context, w.Canvas.AiContextBounds);
            field.Text = "Red cup";
            s.Deselect();
            Assert.Equal("Blue cup", field.Text);
            Assert.Null(w.Canvas.AiContextBounds);
            s.SelectRect(area);
            Assert.Equal("Red cup", field.Text);
            ClickToolbar(w, "CollapseAiPrompt");
            Assert.Null(w.Canvas.AiContextBounds);
            Assert.NotNull(s.Selection);
            ClickToolbar(w, "AiPrimary");
            Assert.Equal(context, w.Canvas.AiContextBounds);
            Assert.True(Screenshots.Save(w, "prompt-fill-context"));
            ClickToolbar(w, "AiRun");
            Assert.True(w.AiTasks.Operation?.Status is AiOperationStatus.Running or AiOperationStatus.Queued);
            Assert.Null(w.Canvas.AiContextBounds);
            pending.TrySetResult();
            var end = DateTime.UtcNow.AddSeconds(15);
            while (w.AiTasks.Operation?.Status is AiOperationStatus.Queued or AiOperationStatus.Running && DateTime.UtcNow < end)
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
                Pump();
            }
            Pump();
            Assert.Equal(AiOperationStatus.Completed, w.AiTasks.Operation?.Status);
            Assert.NotNull(s.AiVariantGroup);
            Assert.True(field.IsEffectivelyVisible);
            Assert.Null(w.Canvas.AiContextBounds);
            Assert.True(Screenshots.Save(w, "prompt-fill-review"));
            w.Canvas.Focus();
            field.Focus();
            Pump();
            Assert.Equal(context, w.Canvas.AiContextBounds);
            w.SelectTool(Tool.CloneStamp);
            Assert.False(field.IsEffectivelyVisible);
            Assert.Null(w.Canvas.AiContextBounds);
            ClickToolbar(w, "AiPrimary");
            Assert.Equal("Red cup", field.Text);
            Assert.Equal(context, w.Canvas.AiContextBounds);
        }
        finally { pending.TrySetResult(); s.MarkSaved("cup.lk"); w.Close(); }
    }
}
