using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Controls;
using Layka.Editing;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed partial class DirectImageEditTests
{
    [AvaloniaFact]
    public void Toolbar_run_and_variants_have_the_same_rendered_fill_for_each_interface_accent()
    {
        var app = (App)Application.Current!;
        var previous = (app.CurrentTheme, app.CurrentAccent);
        var run = Ui.TextButton("Run", () => { });
        var action = new AiInlineRun(run, _ => { }, () => { }, () => { });
        var variants = action.View.Children.OfType<Button>().Single(b => b.Name == "AiRunVariants");
        var host = new Window { Width = 180, Height = 65, Background = Palette.Panel, Content = action.View };
        try
        {
            host.Show();
            using var pixel = Pixels.NewColor(1, 1);
            foreach (var theme in Enum.GetValues<EditorTheme>())
            foreach (var accent in new[] { "neutral", "blue", "mint", "lilac", "terracotta" })
            foreach (var enabled in new[] { true, false })
            {
                app.ApplyTheme(theme, accent);
                action.Configure(enabled, true, "Run");
                Screenshots.WaitForCanvas(host);
                using var frame = host.CaptureRenderedFrame()!;
                SKColor Fill(Button button)
                {
                    var position = button.TranslatePoint(new Point(6, button.Bounds.Height / 2), host)!.Value;
                    frame.CopyPixels(new PixelRect((int)(position.X * host.RenderScaling), (int)(position.Y * host.RenderScaling), 1, 1),
                        pixel.GetPixels(), pixel.ByteCount, pixel.RowBytes);
                    return pixel.GetPixel(0, 0);
                }
                Assert.Equal(enabled, variants.IsEnabled);
                Assert.Equal(Fill(run), Fill(variants));
            }
        }
        finally
        {
            host.Close();
            app.ApplyTheme(previous.CurrentTheme, previous.CurrentAccent);
        }
    }

    [AvaloniaTheory]
    [InlineData("ru", EditorTheme.Classic, 1380, ColorDepth.Eight, true)]
    [InlineData("en", EditorTheme.LightNeutral, 940, ColorDepth.Sixteen, false)]
    public async Task Native_mask_is_clipped_to_the_asymmetric_soft_selection_and_undoes(
        string language, EditorTheme theme, int width, ColorDepth depth, bool betterToken)
    {
        var app = (App)Application.Current!;
        var previousTheme = app.CurrentTheme;
        var previousLanguage = Locale.Language;
        var previousKey = Environment.GetEnvironmentVariable("LAYKA_IMAGE_API_KEY");
        Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", "fixture-key");
        Locale.Language = language;
        var window = new MainWindow();
        try
        {
            app.ApplyTheme(theme);
            window.Width = width;
            window.Height = 760;
            window.Settings.AiToolbar = false;
            window.Show();
            var dock = window.GetVisualDescendants().OfType<SideDock>().Single();
            dock.SetVisible(dock.Section("AI Generation"), false);
            var model = betterToken ? "nano-banana-3" : "workshop/ink-v5";
            var address = betterToken ? "https://bettertoken.ai/v1/models" : "https://images.example.test/tenant/image/v3";
            var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", address, model)
            {
                Task = AiTaskKind.GenerativeFill,
                ModelParameters = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>
                {
                    [DirectImageGenerator.Endpoint(address).AbsoluteUri] = new()
                    {
                        [model] = new()
                        {
                            ["supported_endpoint_types"] = ["openai_images", "gemini"],
                            ["mask_protocols"] = ["gemini"]
                        }
                    }
                }
            };

            var called = 0;
            using var client = new HttpClient(new ImageRuntimeHandler(async (request, token) =>
            {
                Assert.Equal(1, Interlocked.Increment(ref called));
                Assert.Equal(betterToken ? "/v1beta/models/nano-banana-3:generateContent" :
                    "/tenant/image/v1beta/models/workshop%2Fink-v5:generateContent", request.RequestUri!.AbsolutePath);
                Assert.Equal("fixture-key", Assert.Single(request.Headers.GetValues("x-goog-api-key")));
                Assert.False(request.Headers.Contains("Api-Revision"));
                Assert.Null(request.Headers.Authorization);
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var root = json.RootElement;
                Assert.False(root.TryGetProperty("supported_endpoint_types", out _));
                var parts = root.GetProperty("contents")[0].GetProperty("parts");
                Assert.Equal(4, parts.GetArrayLength());
                Assert.Contains("Recolor", parts[0].GetProperty("text").GetString());
                Assert.Equal("BASE_IMAGE", parts[1].GetProperty("imageMetadata").GetProperty("referenceType").GetString());
                Assert.Equal("MASK", parts[2].GetProperty("imageMetadata").GetProperty("referenceType").GetString());
                Assert.False(parts[3].TryGetProperty("imageMetadata", out _));
                using var source = ReadPart(parts[1]);
                using var mask = ReadPart(parts[2]);
                Assert.Equal(source.Info.Size, mask.Info.Size);
                var side = betterToken ? 1024 : 2048;
                Assert.Equal(new SKSizeI(side, side), mask.Info.Size);
                Assert.Equal(betterToken ? "1K" : "2K",
                    root.GetProperty("generationConfig").GetProperty("imageConfig").GetProperty("imageSize").GetString());
                Assert.Equal(SKColors.Black, mask.GetPixel(0, 0));
                Assert.Contains(SKColors.White, mask.Pixels);
                Assert.All(mask.Pixels.Distinct(), pixel => Assert.True(pixel == SKColors.White || pixel == SKColors.Black));
                using var result = Pixels.NewColor(source.Width, source.Height);
                result.Erase(SKColors.OrangeRed);
                return ImageRuntimeHandler.Gemini(result, receipt: true);
            }));
            window.AiTasks.NanoBananaTransport = client;
            window.Settings.ImageGenerationRoute = ImageGenerationRoute.DirectApi;
            window.Settings.ImageGenerationApiUrl = address;
            window.Settings.ImageGenerationApiModel = model;
            window.Settings.ImageApiParameters = generator.ModelParameters.ToDictionary();
            var document = EditorSession.NewCanvas(320, 224, SKColors.CornflowerBlue);
            if (depth == ColorDepth.Sixteen) document.ChangeColorDepth(depth);
            document.SelectRect(new(71, 47, 197, 131));
            document.SelectRect(new(163, 86, 214, 149), Layka.Selections.SelectionMode.Add);
            document.FeatherSelection(4);
            using var original = document.Composite();
            var before = document.History.CurrentId;
            window.AddSession(document);
            window.Canvas.Fit();
            var prefix = $"api-runtime-{language}-{theme}";
            Dispatcher.UIThread.RunJobs();
            Assert.True(Screenshots.Save(window, prefix + "-before"));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), item => item.Name == "AiMaskNotice");
            Assert.True(Assert.Single(window.AiFloatingPanel.GetVisualDescendants().OfType<Button>(),
                item => item.Name == "AiRun").IsEnabled);

            window.ApplyEditorArrangement(EditorLayoutPreset.Modern, AiPanelPlacement.Toolbar);
            Dispatcher.UIThread.RunJobs();
            void Press(string name)
            {
                window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name && b.IsEffectivelyVisible)
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            }
            Press("AiToolsToggle");
            Press("AiPrimary");
            var prompt = window.GetVisualDescendants().OfType<AiPromptField>().Single(field => field.IsEffectivelyVisible);
            prompt.Text = language == "ru" ? "Перекрась выделенную область в оранжевый" : "Recolor the selected area in orange";
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), item => item.IsEffectivelyVisible && item.Text?.Contains("1K") == true);
            Assert.True(Screenshots.Save(window, prefix + "-toolbar"));
            var profile = DirectImageGenerator.For(window.Settings, AiTaskKind.GenerativeFill).OptionsProfileId;
            var options = window.Settings.OperationFor(profile, AiTaskKind.GenerativeFill);
            window.Settings.SetOperation(profile, AiTaskKind.GenerativeFill, options with { ApiResolution = "4K", ApiQuality = "4K" });
            prompt.Text += ".";
            Dispatcher.UIThread.RunJobs();
            Assert.True(Screenshots.Save(window, prefix + "-blocked"));
            var run = window.GetVisualDescendants().OfType<Button>().Single(item => item.Name == "AiRun" && item.IsEffectivelyVisible);
            Assert.False(run.IsEnabled);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), item => item.IsEffectivelyVisible &&
                item.Text?.Contains("1K") == true && item.TranslatePoint(default, window)?.Y < window.Bounds.Height / 2);
            Assert.Equal(0, called);
            window.Settings.SetOperation(profile, AiTaskKind.GenerativeFill, options);
            prompt.Text = prompt.Text.TrimEnd('.');
            Dispatcher.UIThread.RunJobs();
            Assert.True(run.IsEnabled);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), item => item.IsEffectivelyVisible && item.Text?.Contains("1K") == true);
            using var reference = Pixels.NewColor(23, 31);
            reference.Erase(SKColors.Bisque);
            await window.AiTasks.RunDirectImageAsync(new EditorCommandService(document), generator,
                new AiTaskRequest
                {
                    Task = AiTaskKind.GenerativeFill, Prompt = "Recolor the selected area.", ReferenceImages = [reference],
                    AlignMaskedEdits = false, ReferenceMegapixels = null,
                    Settings = new() { Values = new Dictionary<string, object?> { ["apiQuality"] = betterToken ? "1K" : "2K" } }
                }, () => window.Sessions.Contains(document), TestContext.Current.CancellationToken);
            Assert.Equal(1, called);
            Assert.Equal(AiOperationStatus.Completed, window.AiTasks.OperationFor(document)?.Status);
            Assert.Equal(new ImageApiRate(0.125m, 0.125m, "USD"), window.AiTasks.DirectChargeFor(document)?.Rate);
            using var composite = document.Composite();
            var selection = document.Selection!;
            var fringe = false;
            for (var y = 0; y < composite.Height; y++)
            for (var x = 0; x < composite.Width; x++)
            {
                var alpha = selection.GetPixel(x, y).Alpha;
                var color = composite.GetPixel(x, y);
                if (alpha == 0) Assert.Equal(original.GetPixel(x, y), color);
                else if (alpha is > 32 and < 224 && color.Red > 105 && color.Red < 249) fringe = true;
            }
            Assert.True(fringe);
            Assert.True(composite.GetPixel(120, 100).Red > 245);
            Assert.True(Screenshots.Save(window, prefix + "-after"));
            document.Undo();
            Assert.Equal(before, document.History.CurrentId);
            Assert.DoesNotContain(document.Document.AllLayers(), layer => layer.Tags.Contains("ai-generated"));
        }
        finally
        {
            foreach (var document in window.Sessions) document.MarkEmbeddedSaved();
            window.Close();
            app.ApplyTheme(previousTheme);
            Locale.Language = previousLanguage;
            Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", previousKey);
        }

        static SKBitmap ReadPart(JsonElement part)
        {
            var data = part.GetProperty("inlineData");
            Assert.Equal("image/png", data.GetProperty("mimeType").GetString());
            return SKBitmap.Decode(data.GetProperty("data").GetBytesFromBase64());
        }
    }

    [AvaloniaTheory]
    [InlineData(AiTaskKind.DecomposeImage)]
    [InlineData(AiTaskKind.GenerateSvg)]
    public async Task BetterToken_native_extended_output_applies_layers_or_svg_in_one_undo(AiTaskKind task)
    {
        var previous = Environment.GetEnvironmentVariable("LAYKA_IMAGE_API_KEY");
        Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", "fixture-key");
        try
        {
            var svg = task == AiTaskKind.GenerateSvg;
            using var preview = Pixels.NewColor(128, 128);
            preview.Erase(SKColors.CornflowerBlue);
            var png = Convert.ToBase64String(DirectImageEdit.EncodePng(preview));
            const string vector = """<svg xmlns="http://www.w3.org/2000/svg" width="128" height="128"><rect x="10" y="12" width="52" height="60" fill="#ef3b25"/></svg>""";
            using var foreground = Pixels.NewColor(128, 128);
            using (var canvas = new SKCanvas(foreground))
            using (var paint = new SKPaint { Color = SKColors.OrangeRed })
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawRect(10, 12, 52, 60, paint);
            }
            var second = svg ? Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(vector))
                : Convert.ToBase64String(DirectImageEdit.EncodePng(foreground));
            var count = 0;
            using var http = new HttpClient(new ImageRuntimeHandler(async (request, token) =>
            {
                Assert.Equal(1, ++count);
                Assert.Equal("/v1beta/models/nano-banana-3:generateContent", request.RequestUri!.AbsolutePath);
                Assert.Equal(svg ? "1" : "6", Assert.Single(request.Headers.GetValues("X-BetterToken-Max-Images")));
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var config = json.RootElement.GetProperty("generationConfig").GetProperty("imageConfig");
                var modalities = json.RootElement.GetProperty("generationConfig").GetProperty("responseModalities")
                    .EnumerateArray().Select(value => value.GetString()).ToArray();
                Assert.Equal(svg ? new[] { "TEXT", "IMAGE" } : new[] { "IMAGE" }, modalities);
                if (svg) Assert.Equal("SVG_LAYERING", config.GetProperty("task").GetString());
                else
                {
                    Assert.False(config.TryGetProperty("task", out _));
                    var text = json.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString();
                    Assert.Equal(GeminiImageProfile.DecompositionPrompt("Only the orange sign."), text);
                }
                Assert.False(json.RootElement.TryGetProperty("mask", out _));
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { candidates = new[] { new { content = new { parts = new[]
                    {
                        new { inlineData = new { mimeType = "image/png", data = png } },
                        new { inlineData = new { mimeType = svg ? "image/svg+xml" : "image/png", data = second } }
                    } } } } })
                };
            }));
            var service = new AiTaskService(() => "http://127.0.0.1:1", Path.Combine(AppContext.BaseDirectory, "ai", "engines"))
                { NanoBananaTransport = http };
            var document = EditorSession.NewCanvas(128, 128, SKColors.CornflowerBlue);
            var before = document.History.CurrentId;
            var countBefore = document.Document.AllLayers().Count();
            var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "https://bettertoken.ai/v1", "nano-banana-3")
                { Task = task };
            await service.RunDirectImageAsync(new EditorCommandService(document), generator,
                new AiTaskRequest { Task = task, Prompt = svg ? "Make a simple sign." : "Only the orange sign." },
                () => true, TestContext.Current.CancellationToken);
            Assert.Equal(1, count);
            Assert.Equal(AiOperationStatus.Completed, service.OperationFor(document)?.Status);
            Assert.True(document.Document.AllLayers().Count() > countBefore);
            var group = document.ActiveLayer!;
            Assert.True(group.IsGroup);
            if (svg)
            {
                Assert.NotNull(Assert.Single(group.Children).Shape?.Path);
                Assert.Equal(vector, System.Text.Encoding.UTF8.GetString(group.OriginalSvg.Span));
            }
            else
            {
                using var rendered = DocumentRenderer.Flatten(document.Document);
                Assert.Equal(new[] { "Background", "Layer 1" }, group.Children.Select(layer => layer.Name));
                Assert.Equal(SKColors.OrangeRed, rendered.GetPixel(30, 30));
                Assert.Equal(SKColors.CornflowerBlue, rendered.GetPixel(120, 120));
            }
            document.Undo();
            Assert.Equal(before, document.History.CurrentId);
            Assert.Equal(countBefore, document.Document.AllLayers().Count());
        }
        finally { Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", previous); }
    }

    [Theory]
    [InlineData(AiTaskKind.GenerateSvg)]
    [InlineData(AiTaskKind.DecomposeImage)]
    public async Task Catalog_declared_Images_artwork_uses_native_source_and_layer_order(AiTaskKind task)
    {
        var draft = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "https://example.invalid/v1", "vendor/art")
            { ApiProvider = ImageApiProvider.OpenAiImages, Task = task };
        Assert.Null(draft.Contract(task));
        var generator = draft with
        {
            ModelParameters = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>
            {
                [draft.CatalogScope] = new() { [draft.Model] = new()
                {
                    ["supported_endpoint_types"] = ["images"], ["layers_protocols"] = ["images"],
                    ["output_format"] = ["png", "svg"], ["image_input"] = ["true"]
                } }
            }
        };
        var svg = task == AiTaskKind.GenerateSvg;
        using var background = Pixels.NewColor(60, 40);
        background.Erase(SKColors.Navy);
        using var top = Pixels.NewColor(60, 40);
        top.Erase(SKColors.Transparent);
        top.Erase(SKColors.Gold, SKRectI.Create(10, 10, 20, 20));
        using var http = new HttpClient(new ImageRuntimeHandler(async (request, token) =>
        {
            Assert.Equal(svg ? "/v1/images/generations" : "/v1/images/edits", request.RequestUri!.AbsolutePath);
            if (svg)
            {
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("svg", json.RootElement.GetProperty("output_format").GetString());
                return new(HttpStatusCode.OK) { Content = new StringContent(
                    "<svg viewBox='0 0 60 40'><circle cx='20' cy='20' r='10' fill='gold'/></svg>",
                    System.Text.Encoding.UTF8, "image/svg+xml") };
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
            {
                data = new[] { background, top }.Select(image =>
                    new { b64_json = Convert.ToBase64String(DirectImageEdit.EncodePng(image)) })
            }) };
        }));
        var token = TestContext.Current.CancellationToken;
        var session = EditorSession.NewCanvas(60, 40, svg ? SKColors.Transparent : SKColors.Navy);
        var previous = Environment.GetEnvironmentVariable("LAYKA_IMAGE_API_KEY");
        Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", "fixture-key");
        try
        {
            Assert.Contains(ImageOperationModels.DirectChoices(generator, [(draft.Model, "Art")], "Test", true),
                model => model.Direct?.Model == draft.Model);
            var service = new AiTaskService(() => "http://127.0.0.1:1", Path.Combine(AppContext.BaseDirectory, "ai", "engines"))
                { NanoBananaTransport = http };
            await service.RunDirectImageAsync(new EditorCommandService(session), generator,
                new AiTaskRequest { Task = task, Prompt = "Gold" }, () => true, token);
            Assert.Equal(AiOperationStatus.Completed, service.OperationFor(session)?.Status);
        }
        finally { Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", previous); }
        using var frame = DocumentRenderer.Flatten(session.Document);
        Assert.Equal(SKColors.Gold, frame.GetPixel(20, 20));
        Assert.Equal(svg ? 1 : 2, session.ActiveLayer!.Children.Count);
        Assert.Equal(svg, session.ActiveLayer.Children.Last().Shape != null);
    }

    [AvaloniaFact]
    public async Task Queued_reference_remains_readable_and_a_stale_document_never_reaches_the_transport()
    {
        var previousKey = Environment.GetEnvironmentVariable("LAYKA_IMAGE_API_KEY");
        Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", "fixture-key");
        using var deadline = DirectImageHttp.StartDeadline(TestContext.Current.CancellationToken, TimeSpan.FromSeconds(15));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var count = 0;
            using var http = new HttpClient(new ImageRuntimeHandler(async (request, token) =>
            {
                if (++count == 1)
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(token);
                }
                else
                {
                    Assert.Equal(2, count);
                    Assert.Equal("/v1/images/edits", request.RequestUri!.AbsolutePath);
                    var form = System.Text.Encoding.Latin1.GetString(await request.Content!.ReadAsByteArrayAsync(token));
                    Assert.Contains("image-1.png", form);
                    Assert.Contains("\u0089PNG", form);
                }
                using var result = Pixels.NewColor(64, 64);
                result.Erase(SKColors.Green);
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { data = new[] { new { b64_json = DirectImageApi.DataUrl(DirectImageEdit.EncodePng(result)) } } })
                };
            }));
            var ai = new AiTaskService(() => "http://127.0.0.1:1", Path.Combine(AppContext.BaseDirectory, "ai", "engines"))
                { NanoBananaTransport = http };
            var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "https://fixture.example.test/v1", "fixture/image");
            var first = EditorSession.NewCanvas(64, 64, SKColors.Blue);
            var second = EditorSession.NewCanvas(64, 64, SKColors.MistyRose);
            var stale = EditorSession.NewCanvas(64, 64, SKColors.Gray);
            var firstRun = Run(first, []);
            await entered.Task.WaitAsync(deadline.Token);
            Task<bool> secondRun;
            using (var reference = Pixels.NewColor(32, 32))
            {
                reference.Erase(SKColors.Gold);
                secondRun = Run(second, [reference]);
            }
            var staleRun = Run(stale, []);
            Assert.Equal(AiOperationStatus.Queued, ai.OperationFor(stale)?.Status);
            stale.SelectRect(new(1, 2, 14, 19));
            release.TrySetResult();
            await firstRun;
            await secondRun;
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => staleRun);
            Assert.Contains("in the queue", error.Message);
            Assert.Equal(2, count);
            Assert.Equal(AiOperationStatus.Completed, ai.OperationFor(second)?.Status);
            Assert.DoesNotContain(stale.Document.AllLayers(), layer => layer.Tags.Contains("ai-generated"));

            Task<bool> Run(EditorSession session, IReadOnlyList<SKBitmap> references) =>
                ai.RunDirectImageAsync(new EditorCommandService(session), generator,
                    new AiTaskRequest { Task = AiTaskKind.GenerateImage, Prompt = "Synthetic image.", ReferenceImages = references },
                    () => true, deadline.Token);
        }
        finally
        {
            release.TrySetResult();
            deadline.Cancel();
            Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", previousKey);
        }
    }

    [AvaloniaTheory]
    [InlineData("en", EditorTheme.Classic, 1180, "balance")]
    [InlineData("ru", EditorTheme.LightNeutral, 940, "Недостаточно средств")]
    public async Task Queue_cancels_closed_tab_without_sending_and_isolates_provider_errors(
        string language, EditorTheme theme, int width, string expectedError)
    {
        var app = (App)Application.Current!;
        var previousTheme = app.CurrentTheme;
        var previousLanguage = Locale.Language;
        Locale.Language = language;
        var previousKey = Environment.GetEnvironmentVariable("LAYKA_IMAGE_API_KEY");
        Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", "fixture-key");
        var window = new MainWindow();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            app.ApplyTheme(theme);
            window.Width = width;
            window.Height = 760;
            window.Show();
            var first = EditorSession.NewCanvas(160, 96, SKColors.SteelBlue);
            var second = EditorSession.NewCanvas(160, 96, SKColors.Bisque);
            window.AddSession(first);
            window.Settings.ImageGenerationRoute = ImageGenerationRoute.DirectApi;
            window.Settings.ImageGenerationApiUrl = "https://fixture.example.test/v1";
            window.Settings.ImageGenerationApiModel = "fixture/image";
            var generator = DirectImageGenerator.For(window.Settings, AiTaskKind.GenerateImage) with { Route = ImageGenerationRoute.DirectApi };
            var beforeFirst = first.History.CurrentId;
            var beforeSecond = second.History.CurrentId;
            var sent = 0;
            using var client = new HttpClient(new ImageRuntimeHandler(async (_, token) =>
            {
                Interlocked.Increment(ref sent);
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
                return new HttpResponseMessage(HttpStatusCode.PaymentRequired)
                {
                    Content = JsonContent.Create(new { error = new { message = "private-prompt", code = "insufficient_quota" } })
                };
            }));
            window.AiTasks.NanoBananaTransport = client;
            var firstRun = window.RunAiForTests(AiTaskKind.GenerateImage, "Synthetic image.");
            await entered.Task.WaitAsync(deadline.Token);
            window.AddSession(second);
            var secondRun = Run(second);
            Assert.Equal(AiOperationStatus.Running, window.AiTasks.OperationFor(first)?.Status);
            Assert.Equal(AiOperationStatus.Queued, window.AiTasks.OperationFor(second)?.Status);
            var toggle = window.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Name == "AiToolsToggle");
            toggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(Screenshots.Save(window, $"api-runtime-{language}-{theme}-queue"));

            second.MarkEmbeddedSaved();
            var tab = Assert.Single(window.GetVisualDescendants().OfType<Border>(), border => ReferenceEquals(border.Tag, second));
            var close = Assert.Single(tab.GetVisualDescendants().OfType<Button>());
            close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => secondRun).WaitAsync(deadline.Token);
            release.TrySetResult();
            await firstRun.WaitAsync(deadline.Token);
            var error = Assert.IsType<string>(window.AiTasks.OperationFor(first)?.Error);
            Assert.Contains(expectedError, error);
            Assert.DoesNotContain("private-prompt", error);
            Assert.Equal(1, sent);
            Assert.Equal(beforeFirst, first.History.CurrentId);
            Assert.Equal(beforeSecond, second.History.CurrentId);
            Assert.Equal(AiOperationStatus.Cancelled, window.AiTasks.OperationFor(second)?.Status);
            Assert.Equal(AiOperationStatus.Failed, window.AiTasks.OperationFor(first)?.Status);
            Assert.DoesNotContain(second, window.Sessions);
            Assert.True(Screenshots.Save(window, $"api-runtime-{language}-{theme}-error"));

            Task<bool> Run(EditorSession session) => window.AiTasks.RunDirectImageAsync(new EditorCommandService(session), generator,
                new AiTaskRequest { Task = AiTaskKind.GenerateImage, Prompt = "Synthetic image." },
                () => window.Sessions.Contains(session), deadline.Token);
        }
        finally
        {
            release.TrySetResult();
            deadline.Cancel();
            foreach (var document in window.Sessions) document.MarkEmbeddedSaved();
            window.Close();
            app.ApplyTheme(previousTheme);
            Locale.Language = previousLanguage;
            Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", previousKey);
        }
    }
}

internal sealed class ImageRuntimeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);

    internal static HttpResponseMessage Gemini(SKBitmap bitmap, bool receipt = false)
    {
        var body = new
        {
            candidates = new[] { new { content = new { parts = new[] { new { inlineData = new
                { mimeType = "image/png", data = Convert.ToBase64String(DirectImageEdit.EncodePng(bitmap)) } } } } } },
            bettertoken_image_billing = receipt ? new { settled_amount = "0.125", currency = "USD" } : null
        };
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    }
}
