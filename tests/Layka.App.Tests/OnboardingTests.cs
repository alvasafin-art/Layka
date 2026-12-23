using System.Net;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Onboarding;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using Layka.Vision;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class OnboardingTests
{
    private static string Material(string name) =>
        Path.Combine(Screenshots.Root, "docs/onboarding/materials", name);

    [Theory]
    [InlineData("01-start.lk", "fresh", "Georgia", 2, 0)]
    [InlineData("01-crunch.lk", "fresh", "Georgia", 2, 0)]
    [InlineData("05-type.lk", "Season", "Times New Roman", 4, 0)]
    [InlineData("05-start.lk", "Season", "Times New Roman", 4, 0)]
    [InlineData("05-market.lk", "Season", "Times New Roman", 4, 1)]
    public void Posters_keep_editable_system_font_references_without_embedding_fonts(
        string file, string title, string family, int texts, int layouts)
    {
        var path = Material(file);
        using var archive = System.IO.Compression.ZipFile.OpenRead(path);
        Assert.All(archive.Entries, entry => Assert.True(entry.FullName == "manifest.json" ||
            entry.FullName.StartsWith("images/", StringComparison.Ordinal) && entry.FullName.EndsWith(".png", StringComparison.Ordinal)));
        var document = ProjectFile.Load(path);
        var layers = document.AllLayers().ToArray();
        Assert.Equal(layouts, layers.Count(l => l.AutoLayout != null));
        var labels = layers.Select(l => l.Text).OfType<TextStyle>().ToArray();
        foreach (var layer in layers.Where(l => l.Text != null))
        {
            var pixels = Assert.IsType<SKBitmap>(layer.Pixels);
            Assert.Equal(layer.Transform.Width / pixels.Width, layer.Transform.Height / pixels.Height, 5);
        }
        Assert.Equal(texts, labels.Length);
        string[] expected = texts == 2 ? ["fresh", "crunch"] : ["Season", "FRUIT MARKET", "16 AUGUST", "CITY GARDEN"];
        Assert.Equal(expected.Order(), labels.Select(label => label.Text).Order());
        Assert.Equal(family, labels.Single(l => l.Text == title).FontFamily);
        Assert.All(labels, label => Assert.Equal(texts == 2 || label.Text == title ? family : "Segoe UI", label.FontFamily));
    }

    [AvaloniaFact]
    public async Task Meadow_reuses_one_saved_fine_map_and_hides_blur_before_fog()
    {
        var template = ProjectFile.Load(Material("03-meadow.lk"));
        var editor = LessonSession.Create(template);
        var window = new MainWindow { Width = 1120, Height = 760 };
        window.Show();
        try
        {
            window.AddSession(editor);
            window.Canvas.Fit();
            var blur = editor.Document.Layers.Single(l => l.SceneDepth?.Kind == SceneDepthKind.FocusBlur);
            var fog = editor.Document.Layers.Single(l => l.SceneDepth?.Kind == SceneDepthKind.Fog);
            var map = blur.SceneDepth!.Map;
            Assert.Same(map, fog.SceneDepth!.Map);
            Assert.Equal(SceneDepthDetail.Fine, RelativeSceneDepth.DetailOf(map));
            Assert.False(blur.Visible || fog.Visible);
            using var original = editor.Flatten();

            async Task Edit(Layer layer)
            {
                editor.SetVisible(layer, true);
                var draft = window.StartSceneDepth(layer.SceneDepth!.Kind, layer, analyze: false)!;
                Assert.True(await window.AnalyzeVisibleSceneDepth());
                Assert.Same(map, draft.Effect!.Map);
                draft.SetControls(draft.Controls with { Focus = .85, Density = 1.8 });
                Dispatcher.UIThread.RunJobs();
                var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DepthApply");
                Assert.True(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Same(map, layer.SceneDepth.Map);
                Assert.True(Screenshots.Save(window, "lesson-03-" + layer.SceneDepth.Kind));
                using var changed = editor.Flatten();
                Assert.False(original.GetPixelSpan().SequenceEqual(changed.GetPixelSpan()));
                editor.SetVisible(layer, false);
                using var restored = editor.Flatten();
                Assert.True(original.GetPixelSpan().SequenceEqual(restored.GetPixelSpan()));
            }

            await Edit(blur);
            await Edit(fog);
            Assert.False(blur.Visible);
            var stale = window.StartSceneDepth(SceneDepthKind.Fog, fog, analyze: false)!;
            stale.SetDetail(SceneDepthDetail.Standard);
            Assert.False(await window.AnalyzeVisibleSceneDepth());
            window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DepthCancel")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        finally { Close(window); }
    }

    [AvaloniaFact]
    public async Task Lamb_command_uses_supplied_transparency_without_installing_models()
    {
        var photo = ImageFiles.Load(Material("07-lamb.png"));
        using var cutout = ImageFiles.Load(Material("07-cutout.png"));
        Assert.Equal(photo.Info.Size, cutout.Info.Size);
        var editor = LessonSession.BackgroundRemoval(photo, cutout, "Lamb");
        var window = new MainWindow();
        window.Show();
        try
        {
            window.AddSession(editor);
            window.Canvas.Fit();
            var before = editor.History.CurrentId;
            await window.RunRemoveBackground();
            Assert.Empty(window.OwnedWindows);
            Assert.NotEqual(before, editor.History.CurrentId);
            Assert.Single(editor.Document.Layers);
            var result = editor.ActiveLayer!.Pixels!;
            Assert.True(result.GetPixelSpan().SequenceEqual(cutout.GetPixelSpan()));
            Assert.Equal(0, result.GetPixel(12, 12).Alpha);
            Assert.InRange(result.GetPixel(400, 420).Alpha, (byte)245, (byte)255);
            Assert.InRange(result.GetPixel(600, 290).Alpha, (byte)245, (byte)255);
            Assert.InRange(result.GetPixel(637, 790).Alpha, (byte)245, (byte)255);
            Assert.True(Screenshots.Save(window, "lesson-07-cutout"));
            editor.Undo();
            Assert.Equal(before, editor.History.CurrentId);
            Assert.True(photo.GetPixelSpan().SequenceEqual(editor.ActiveLayer!.Pixels!.GetPixelSpan()));
            await window.RunRemoveBackground();
            Assert.NotEqual(before, editor.History.CurrentId);
            var unavailable = LessonSession.BackgroundRemoval(photo, null, "Lamb");
            window.AddSession(unavailable);
            await window.RunRemoveBackground();
            Assert.Empty(window.OwnedWindows);
            Assert.Same(photo, unavailable.ActiveLayer!.Pixels);
        }
        finally { Close(window); }
    }

    [AvaloniaFact]
    public async Task Recorded_edit_intercepts_only_the_lesson_before_any_paid_request()
    {
        const string prompt = "Recolor the cup";
        var oldKey = Environment.GetEnvironmentVariable("LAYKA_IMAGE_API_KEY");
        Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", "fixture-key");
        var sent = 0;
        using var mock = new HttpClient(new ImageRuntimeHandler((_, _) =>
        {
            Interlocked.Increment(ref sent);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
        }));
        var window = new MainWindow();
        try
        {
            window.AiTasks.NanoBananaTransport = mock;
            window.Settings.ImageGenerationRoute = ImageGenerationRoute.DirectApi;
            window.Settings.ImageGenerationApiUrl = "https://fixture.example.test/v1";
            window.Settings.ImageGenerationApiModel = "fixture/image";
            window.Show();
            var regular = EditorSession.NewCanvas(160, 96, SKColors.Navy);
            window.AddSession(regular);
            using var response = Pixels.NewColor(160, 96);
            response.Erase(SKColors.OrangeRed);
            var editor = LessonSession.Create(regular.Document.Clone(), prompt, response);
            window.AddSession(editor);
            var before = editor.History.CurrentId;
            await window.RunAiForTests(AiTaskKind.ImageEdit, "Another prompt");
            await window.RunAiForTests(AiTaskKind.GenerateImage, prompt);
            Assert.Equal(before, editor.History.CurrentId);
            await window.RunAiForTests(AiTaskKind.ImageEdit, prompt);
            Assert.NotEqual(before, editor.History.CurrentId);
            using var applied = editor.Flatten();
            Assert.Equal(SKColors.OrangeRed, applied.GetPixel(10, 10));
            editor.Undo();
            Assert.Equal(before, editor.History.CurrentId);
            var request = new AiTaskRequest { Task = AiTaskKind.ImageEdit, Prompt = prompt };
            var generator = DirectImageGenerator.For(window.Settings, request.Task) with { Route = ImageGenerationRoute.DirectApi };
            var commands = new EditorCommandService(editor);
            var token = TestContext.Current.CancellationToken;
            await Assert.ThrowsAsync<InvalidOperationException>(() => window.AiTasks.RunAsync(commands, request, token));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                window.AiTasks.RunDirectImageAsync(commands, generator, request, () => true, token));
            Assert.Null(window.AiTasks.OperationFor(editor));
            Assert.Null(window.AiTasks.DirectChargeFor(editor));
            var missing = LessonSession.Create(regular.Document.Clone(), prompt);
            window.AddSession(missing);
            await window.RunAiForTests(AiTaskKind.ImageEdit, prompt);
            Assert.Single(missing.Document.Layers);
            Assert.Equal(0, sent);
            window.AddSession(regular);
            Assert.Same(regular, window.Session);
            await window.RunAiForTests(AiTaskKind.GenerateImage, "Control");
            Assert.True(sent > 0);
        }
        finally
        {
            Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", oldKey);
            Close(window);
        }
    }

    private static void Close(MainWindow window)
    {
        foreach (var editor in window.Sessions) editor.MarkEmbeddedSaved();
        window.Close();
    }
}
