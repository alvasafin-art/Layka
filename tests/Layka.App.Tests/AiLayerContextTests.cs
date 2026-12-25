using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Controls;
using Layka.Editing;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public class AiLayerContextTests
{
    [Fact]
    public async Task ExpansionUsesTheWholeCompositionAndInsertsAtTheTop()
    {
        var session = EditorSession.NewCanvas(128, 128, SKColors.White);
        var overlay = Layer.Raster("Logo", Pixels.NewColor(128, 128));
        overlay.Pixels!.Erase(SKColors.Red);
        session.Document.Layers.Add(overlay);
        var request = new AiTaskRequest { Task = AiTaskKind.GenerativeExpand, ExpansionBounds = SKRectI.Create(160, 128) };
        using var inputs = await AiTaskService.PrepareInputsAsync(session, request, 0, TestContext.Current.CancellationToken);
        Assert.Equal(SKColors.Red, inputs.ContextImage.GetPixel(40, 40));
        AiTaskService.Insert(new EditorCommandService(session), request.Task, AiOutputMode.NewLayer,
            [Pixels.NewColor(160, 128)], inputs.TargetBounds, inputs);
        Assert.Equal(160, session.Document.Width);
        Assert.Same(session.ActiveLayer, session.Document.Layers[^1]);
        Assert.Equal(overlay.Id, session.Document.Layers[^2].Id);
    }

    [Theory]
    [InlineData(AiTaskKind.ImageEdit)]
    [InlineData(AiTaskKind.GenerativeFill)]
    [InlineData(AiTaskKind.RemoveObject)]
    public async Task EditingIncludesLowerLayersButExcludesOverlaysInsideAndOutsideFolders(AiTaskKind task)
    {
        var session = EditorSession.NewCanvas(128, 128, SKColors.White);
        Layer Solid(string name, SKColor color, int size = 128)
        {
            var pixels = Pixels.NewColor(size, size);
            pixels.Erase(color);
            return Layer.Raster(name, pixels);
        }
        var photo = Solid("Photo", SKColors.Red, 64);
        var folder = Layer.Group("Photos");
        folder.Children.AddRange([photo, Solid("Logo", SKColors.Blue)]);
        session.Document.Layers.AddRange([folder, Solid("Caption", SKColors.Green)]);
        session.Document.SetActive(photo.Id);
        session.SelectRect(new SKRect(32, 32, 84, 84));
        var request = new AiTaskRequest { Task = task };
        using var inputs = await AiTaskService.PrepareInputsAsync(session, request, 0, TestContext.Current.CancellationToken);
        Assert.Equal(SKColors.Red, inputs.ContextImage.GetPixel(16, 16));
        Assert.Equal(SKColors.White, inputs.ContextImage.GetPixel(100, 100));
        Assert.Equal(SKColors.Red, inputs.SourceImage.GetPixel(16, 16));
        Assert.All(session.Document.AllLayers(), l => Assert.True(l.Visible));
        var result = Solid("Result", SKColors.Gold);
        session.InsertAiOutput(task, [new("A", result.Pixels!)], variants: true);
        Assert.Same(folder.Children[1], session.AiVariantGroup);
        using var repeat = await AiTaskService.PrepareInputsAsync(session,
            request with { AppendToVariants = session.AiVariantGroup!.Id, VariantSourceLayer = photo.Id },
            0, TestContext.Current.CancellationToken);
        Assert.Equal(SKColors.Red, repeat.ContextImage.GetPixel(16, 16));
        using var next = await AiTaskService.PrepareInputsAsync(session, request, 0, TestContext.Current.CancellationToken);
        Assert.Equal(SKColors.Gold, next.ContextImage.GetPixel(16, 16));
    }
}

public partial class GenerationDockTests
{
    [AvaloniaTheory]
    [InlineData("ru", EditorTheme.Classic, 1440, true)]
    [InlineData("en", EditorTheme.LightNeutral, 1000, false)]
    public async Task Toolbar_variant_actions_share_the_original_source_and_survive_both_layouts(
        string language, EditorTheme theme, int width, bool align)
    {
        var app = Assert.IsType<App>(Application.Current);
        var previous = Locale.Language;
        Locale.Language = language;
        var ru = language == "ru";
        var directory = Path.Combine(AppContext.BaseDirectory, "tutorial");
        using var photo = SKBitmap.Decode(Path.Combine(directory, "02-studio.png"));
        var session = EditorSession.NewCanvas(photo.Width, photo.Height);
        var source = session.ActiveLayer!;
        source.Name = ru ? "Натюрморт" : "Still life";
        using (var canvas = new SKCanvas(source.Pixels!)) canvas.DrawBitmap(photo, 0, 0);
        var overlay = session.AddText(new(52, 102), new TextStyle
        {
            Text = "forma.", Size = 58, Color = 0xFF552C1E, Bold = true
        });
        overlay.Name = ru ? "Логотип" : "Logo";
        session.Document.SetActive(source.Id);
        var counter = 0;
        var uploads = new List<SKColor>();
        var server = new PartnerImageTests.Connection
        {
            Server = PartnerImageTests.Capabilities("gpt-image-2.5-sunburst"),
            InspectUpload = image => uploads.Add(image.GetPixel(image.Width / 2, image.Height / 2)),
            DrawResult = bitmap =>
            {
                using var output = SKBitmap.Decode(Path.Combine(directory, counter++ == 0 ? "02б-1.jpg" : "02в-1.jpg"));
                using var canvas = new SKCanvas(bitmap);
                canvas.DrawBitmap(output, SKRect.Create(bitmap.Width, bitmap.Height));
            }
        };
        var window = new MainWindow(null, _ => server) { Width = width, Height = ru ? 900 : 760 };
        window.Settings.Theme = theme;
        app.ApplyTheme(theme);
        window.Settings.ShowToolTipsOnFirstUse = false;
        window.Settings.AiAlignMaskedEdits = align;
        window.Settings.AiKeepPrompt = true;
        window.Settings.ComfyServerUrl = server.Address.ToString();
        window.Settings.ComfyAdditionalPromptEnabled = false;
        window.Settings.AiTaskEngineIds[AiTaskKind.ImageEdit.ToString()] = "chatgpt-image-2.5";
        window.AiTasks.ApiKey = () => "test-only";
        try
        {
            window.Show();
            window.AddSession(session);
            window.ApplyEditorArrangement(EditorLayoutPreset.Modern, AiPanelPlacement.Toolbar);
            window.AiTasks.SetConnectedForTests(server.Server);
            Pump();
            ClickToolbar(window, "AiToolsToggle");
            ClickToolbar(window, "AiPrimary");
            var prompt = window.GetVisualDescendants().OfType<AiPromptField>().Single(t => t.IsEffectivelyVisible);
            prompt.Text = ru ? "Красный чайник" : "Red teapot";
            window.Canvas.Fit();
            Pump();
            Button Visible(string name) => window.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Name == name && b.IsEffectivelyVisible);
            async Task Run(string name)
            {
                ClickToolbar(window, name);
                var timeout = DateTime.UtcNow.AddSeconds(30);
                while (window.AiTasks.Operation?.Status is AiOperationStatus.Queued or AiOperationStatus.Running && DateTime.UtcNow < timeout)
                { await Task.Delay(20, TestContext.Current.CancellationToken); Pump(); }
                Pump();
                Assert.True(window.AiTasks.Operation?.Status == AiOperationStatus.Completed, window.AiTasks.Operation?.Error);
            }
            MenuFlyout Actions() => Assert.IsType<MenuFlyout>(Visible("AiResultActions").Flyout);
            MenuItem Delete() => Actions().Items.OfType<MenuItem>().Single(i => i.Name == "AiDeleteOthers");
            await Run("AiRun");
            Assert.Equal(prompt.Text, session.AiVariantGroup!.Name);
            Assert.Same(session.AiVariantGroup, session.Document.Layers[1]);
            Assert.Equal(overlay.Id, session.Document.Layers[^1].Id);
            Assert.True(session.AiVariantGroup.Collapsed);
            Assert.False(Delete().IsEnabled);
            await Run("AiRepeat");
            Assert.Equal(2, session.AiVariantGroup!.AiVariants().Count);
            Assert.Equal(uploads[0], uploads[1]);
            Assert.True(prompt.IsEffectivelyVisible);
            Assert.NotNull(Visible("AiRepeat"));
            Screenshots.Save(window, "ai-related-properties-" + language);
            void DeleteOthers()
            {
                Assert.True(Visible("AiContinue").IsEffectivelyEnabled);
                var button = Visible("AiResultActions");
                Assert.True(button.IsEffectivelyEnabled);
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump();
                var menu = Actions();
                Assert.True(menu.IsOpen);
                Assert.Equal(new[] { "AiReturn", "AiDeleteOthers" }, menu.Items.OfType<MenuItem>().Select(i => i.Name));
                Screenshots.Save(window, "ai-menu-" + (prompt.IsEffectivelyVisible ? "properties-" : "strip-") + language);
                Assert.True(Delete().IsEnabled);
                Delete().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Hide();
                Pump();
                Assert.Single(session.AiVariantGroup!.AiVariants());
                Assert.False(Delete().IsEnabled);
            }
            DeleteOthers();
            session.Undo();
            Pump();
            Assert.Equal(2, session.AiVariantGroup!.AiVariants().Count);
            window.Settings.AiToolbarLabels = !ru;
            window.Settings.AiResultsBelow = true;
            await Run("AiRepeat");
            Assert.False(prompt.IsEffectivelyVisible);
            Assert.NotNull(Visible("AiPrimary"));
            Assert.Equal(3, session.AiVariantGroup!.AiVariants().Count);
            Assert.NotNull(Visible("AiRepeat"));
            Screenshots.Save(window, "ai-related-strip-" + language);
            DeleteOthers();
            await Run("AiRepeat");
            Assert.Equal(2, session.AiVariantGroup!.AiVariants().Select(v => v.Name).Distinct().Count());
            Actions().Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert.True(prompt.IsEffectivelyVisible);
            Assert.Equal(ru ? "Красный чайник" : "Red teapot", prompt.Text);
            session.Undo();
            session.Undo();
            Assert.Equal(3, session.AiVariantGroup!.AiVariants().Count);
        }
        finally
        {
            session.MarkSaved("variants.lk");
            window.Close();
            Locale.Language = previous;
            app.ApplyTheme(EditorTheme.Classic);
        }
    }
}
