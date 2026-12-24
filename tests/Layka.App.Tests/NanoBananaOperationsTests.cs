using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;

using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.Editing;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public class NanoBananaOperationsTests
{
    private const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" width="48" height="32"><rect x="2" y="2" width="20" height="20" fill="red"/></svg>""";

    [Fact]
    public void Decomposition_respects_the_requested_subjects_without_a_fixed_layer_count()
    {
        var automatic = GeminiImageProfile.DecompositionPrompt("  ");
        var selected = GeminiImageProfile.DecompositionPrompt("Only the dog.");
        Assert.Contains("Choose the main foreground objects", automatic);
        Assert.DoesNotContain("3 to 6", automatic);
        Assert.DoesNotContain("3 to 6", selected);
        Assert.Contains("only the background and that object", selected);
        Assert.EndsWith("Only the dog.", selected);
    }

    [Theory]
    [InlineData(AiTaskKind.GenerateSvg, PartnerNodes.NanoBananaSvg)]
    [InlineData(AiTaskKind.DecomposeImage, NanoBanana.Node3)]
    [InlineData(AiTaskKind.Upscale, PartnerNodes.NanoBananaUpscale)]
    public async Task Comfy_reuses_cached_capabilities_and_applies_the_native_output(AiTaskKind task, string neededNode)
    {
        var connection = new ComfyConnection(task);
        var service = new AiTaskService(() => "http://localhost:8188",
            Path.Combine(AppContext.BaseDirectory, "ai", "engines"), _ => connection) { ApiKey = () => "test" };
        var session = EditorSession.NewCanvas(48, 32, SKColors.White);
        var request = new AiTaskRequest
        {
            Task = task, EngineId = "nano-banana-3", Prompt = "A red square",
            Settings = new AiGenerationSettings { Values = new() { ["apiQuality"] = "2K" } }
        };
        var token = TestContext.Current.CancellationToken;
        connection.Nodes.Remove(neededNode);
        await service.TestConnectionAsync(token);
        var editor = new EditorCommandService(session);
        var failure = await Assert.ThrowsAsync<AiOperationUnavailableException>(() => service.RunAsync(editor, request, token));
        Assert.Contains(neededNode, failure.Message);
        Assert.Equal(0, connection.Uploads);
        Assert.Null(connection.Graph);
        Assert.Equal(0, session.History.Count);

        Assert.Equal(1, connection.Probes);
        connection.Nodes.Add(neededNode);
        await service.TestConnectionAsync(token);
        await service.RunAsync(editor, request, token);
        Assert.Equal(2, connection.Probes);
        Assert.NotNull(connection.Graph);
        Assert.Equal(1, connection.Uploads);
        Assert.Equal(1, session.History.Count);
        if (task == AiTaskKind.GenerateSvg)
        {
            Assert.Null(connection.Graph["save"]);
            Assert.Equal("SaveSVGNode", connection.Graph["saveSvg"]!["class_type"]!.ToString());
            Assert.Equal(PartnerNodes.NanoBananaSvg, connection.Graph["gpt"]!["class_type"]!.ToString());
            var node = connection.Graph["gpt"]!["inputs"]!;
            Assert.StartsWith("A red square", node["prompt"]!.GetValue<string>());
            Assert.Equal("2K", node["resolution"]!.GetValue<string>());
            Assert.Equal("MINIMAL", node["thinking_level"]!.GetValue<string>());
            Assert.InRange(node["seed"]!.GetValue<long>(), 0, int.MaxValue - 1);
            Assert.Equal("gpt", connection.Graph["saveSvg"]!["inputs"]!["svg"]![0]!.GetValue<string>());
            Assert.True(session.ActiveLayer!.IsGroup);
            Assert.NotNull(Assert.Single(session.ActiveLayer.Children).Shape?.Path);
            Assert.Equal(Svg, Encoding.UTF8.GetString(session.ActiveLayer.OriginalSvg.Span));
        }
        else if (task == AiTaskKind.DecomposeImage)
        {
            Assert.Contains("background first", connection.Graph["gpt"]!["inputs"]!["prompt"]!.ToString());
            Assert.Contains(request.Prompt, connection.Graph["gpt"]!["inputs"]!["prompt"]!.ToString());
            var group = session.Document.Layers.First(layer => layer.Children.Count > 0);
            Assert.Equal(new[] { "Background", "Layer 1", "Layer 2" }, group.Children.Select(layer => layer.Name));
            using var result = DocumentRenderer.Flatten(session.Document);
            Assert.Equal(SKColors.Blue, result.GetPixel(2, 2));
            Assert.Equal(SKColors.Red, result.GetPixel(14, 14));
            Assert.Equal(SKColors.Green, result.GetPixel(23, 15));
        }
        else
        {
            Assert.Equal("2K", connection.Graph["upscale"]!["inputs"]!["resolution"]!.ToString());
            Assert.Equal((96, 64), (session.Document.Width, session.Document.Height));
        }
    }

    [Fact]
    public async Task Direct_preflight_reuses_the_selected_models_cache_across_app_launches()
    {
        using var handler = new CapabilityHandler();
        using var client = new HttpClient(handler);
        var token = TestContext.Current.CancellationToken;
        var google = DirectImageApi.Parse("https://generativelanguage.googleapis.com");
        var folder = Directory.CreateTempSubdirectory("layka-nb3-cache-");
        try
        {
            var providerKey = NanoBananaCapabilityCache.Key("Gemini", google.CredentialEndpoint.AbsoluteUri, NanoBanana.Model3, "fixture");
            async Task<NanoBananaCapabilities> Probe(CancellationToken check) =>
                new(default, await NanoBananaApiCapabilities.ReadAsync(google, NanoBanana.Model3, "fixture", check, client));
            var clock = new TestClock();
            var cache = new NanoBananaCapabilityCache(folder.FullName, clock);
            Assert.True((await cache.GetAsync(providerKey, Probe, token)).Available);
            Assert.Equal("/v1beta/models/gemini-nano-banana-3", handler.Path);
            Assert.Equal("fixture", handler.Key);
            Assert.Equal(1, handler.Requests);

            clock.Now += TimeSpan.FromDays(90);
            var restored = new NanoBananaCapabilityCache(folder.FullName, clock);
            Assert.True((await restored.GetAsync(providerKey, Probe, token, AiTaskKind.GenerateSvg)).Supports(AiTaskKind.GenerateSvg));
            Assert.Equal(1, handler.Requests);

            // The model metadata can still be positive after the operation itself was rejected.
            await restored.RefreshAfterRejectionAsync(providerKey, AiTaskKind.GenerateSvg, Probe);
            var reopened = new NanoBananaCapabilityCache(folder.FullName, clock);
            Assert.False((await reopened.GetAsync(providerKey, Probe, token, AiTaskKind.GenerateSvg)).Supports(AiTaskKind.GenerateSvg));
            Assert.True((await reopened.GetAsync(providerKey, Probe, token, AiTaskKind.Upscale)).Supports(AiTaskKind.Upscale));
            Assert.Equal(2, handler.Requests);

            clock.Now += TimeSpan.FromMinutes(11);
            Assert.True((await reopened.GetAsync(providerKey, Probe, token, AiTaskKind.GenerateSvg)).Supports(AiTaskKind.GenerateSvg));
            Assert.Equal(3, handler.Requests);

            handler.Body = """{"name":"models/another-model"}""";
            var otherKey = NanoBananaCapabilityCache.Key("Gemini", google.CredentialEndpoint.AbsoluteUri, NanoBanana.Model3, "different-key");
            Assert.False((await reopened.GetAsync(otherKey, Probe, token, AiTaskKind.GenerateSvg)).Supports(AiTaskKind.GenerateSvg));
            Assert.Equal(4, handler.Requests);
            Assert.All(folder.GetFiles(), file => Assert.DoesNotContain("fixture", File.ReadAllText(file.FullName)));
        }
        finally { folder.Delete(recursive: true); }

        handler.Body = """{"id":"google/gemini-nano-banana-3","endpoints":[{"supported_parameters":{"resolution":{"values":["1K","8K"]}}}]}""";
        var openRouter = DirectImageApi.Parse("https://openrouter.ai/api/v1");
        Assert.False(await NanoBananaApiCapabilities.ReadAsync(openRouter, GeminiImageProfile.GatewayModel, "fixture", token, client));
        Assert.Equal("/api/v1/images/models/google/gemini-nano-banana-3/endpoints", handler.Path);
        Assert.Equal("fixture", handler.Key);
    }

    [Fact]
    public async Task Concurrent_starts_share_the_probe_and_cancelling_a_caller_preserves_the_result()
    {
        var token = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        var cache = new NanoBananaCapabilityCache(clock: clock);
        var ready = new TaskCompletionSource<NanoBananaCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probes = 0;
        Task<NanoBananaCapabilities> Probe(CancellationToken _)
        {
            Interlocked.Increment(ref probes);
            return ready.Task;
        }
        using var cancelled = new CancellationTokenSource();
        var abandoned = cache.GetAsync("model", Probe, cancelled.Token);
        var waiter = cache.GetAsync("model", Probe, token);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        ready.SetResult(new(default, true));
        Assert.True((await waiter).Available);
        Assert.True((await cache.GetAsync("model", Probe, token)).Available);
        Assert.Equal(1, probes);

        clock.Now += TimeSpan.FromDays(90);
        Assert.True((await cache.GetAsync("model", Probe, token)).Available);
        Assert.Equal(1, probes);
    }

    [Fact]
    public async Task Comfy_keeps_positive_operations_even_when_a_missing_operation_expires()
    {
        var token = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        var cache = new NanoBananaCapabilityCache(clock: clock);
        var probes = 0;
        Task<NanoBananaCapabilities> Probe(CancellationToken _)
        {
            probes++;
            return Task.FromResult(new NanoBananaCapabilities(default, false, new ComfyServerCapabilities
            {
                NodeTypes = [PartnerNodes.NanoBananaSvg, "SaveSVGNode", "LoadImage", "SaveImage", NanoBanana.Node3]
            }));
        }
        Assert.False((await cache.GetAsync("server", Probe, token, AiTaskKind.Upscale)).Supports(AiTaskKind.Upscale));
        Assert.Equal(1, probes);
        clock.Now += TimeSpan.FromDays(90);
        Assert.True((await cache.GetAsync("server", Probe, token, AiTaskKind.GenerateSvg)).Supports(AiTaskKind.GenerateSvg));
        Assert.True((await cache.GetAsync("server", Probe, token, AiTaskKind.DecomposeImage)).Supports(AiTaskKind.DecomposeImage));
        Assert.Equal(1, probes);
        var release = new TaskCompletionSource<NanoBananaCapabilities>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshing = cache.GetAsync("server", _ => release.Task, token, AiTaskKind.Upscale);
        try
        {
            Assert.False(refreshing.IsCompleted);
            var svg = cache.GetAsync("server", Probe, token, AiTaskKind.GenerateSvg);
            Assert.True(svg.IsCompletedSuccessfully);
            Assert.True((await svg).Supports(AiTaskKind.GenerateSvg));
        }
        finally { release.SetResult(await Probe(token)); }
        Assert.False((await refreshing).Supports(AiTaskKind.Upscale));
        Assert.Equal(2, probes);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "GeminiNanoBanana3SVG unavailable due to rate limit", false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "GeminiNanoBanana3SVG missing", false)]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"type":"missing_node_type"}}""", true)]
    [InlineData(HttpStatusCode.BadRequest, "Custom validation failed for GeminiNanoBanana3SVG", false)]
    public void Comfy_distinguishes_missing_nodes_from_transient_errors(HttpStatusCode status, string message, bool unavailable)
    {
        Assert.Equal(unavailable, NanoBananaProviderErrors.ComfyCapabilityUnavailable(new HttpRequestException(message, null, status)));
        Assert.False(NanoBananaProviderErrors.ComfyCapabilityUnavailable(new IOException("Connection closed.")));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "SVG endpoint unavailable", true)]
    [InlineData(HttpStatusCode.TooManyRequests, "SVG endpoint unavailable due to rate limit", false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "SVG endpoint temporarily unavailable", false)]
    public async Task Gemini_rechecks_only_when_the_operation_is_unavailable(HttpStatusCode status, string message, bool unavailable)
    {
        var token = TestContext.Current.CancellationToken;
        const string keyName = "LAYKA_IMAGE_API_KEY";
        var previous = Environment.GetEnvironmentVariable(keyName);
        Environment.SetEnvironmentVariable(keyName, "fixture");
        using var handler = new RejectingGeminiHandler(status, message, unavailable);
        using var client = new HttpClient(handler);
        try
        {
            var service = new AiTaskService(() => "http://localhost:8188",
                Path.Combine(AppContext.BaseDirectory, "ai", "engines")) { NanoBananaTransport = client };
            var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "",
                "https://generativelanguage.googleapis.com", NanoBanana.Model3) { Task = AiTaskKind.GenerateSvg };
            var request = new AiTaskRequest { Task = AiTaskKind.GenerateSvg, Prompt = "A red square" };
            var session = EditorSession.NewCanvas(48, 32, SKColors.White);
            var editor = new EditorCommandService(session);

            await service.WarmNanoBananaConnectionsAsync([generator], comfy: false);
            Assert.Equal(1, handler.Checks);
            var rejection = await Assert.ThrowsAsync<AiOperationUnavailableException>(() =>
                service.RunDirectImageAsync(editor, generator, request, () => true, token));
            Assert.Contains($"HTTP {(int)status}", rejection.Message);
            Assert.DoesNotContain(message, rejection.Message);
            if (unavailable)
                Assert.Contains(Locale.T("The image provider does not support this image operation."), rejection.Message);
            Assert.Equal(1, handler.Submissions);

            // This is a new user launch. A transient refusal keeps the positive cache.
            var next = await Assert.ThrowsAsync<AiOperationUnavailableException>(() =>
                service.RunDirectImageAsync(editor, generator, request, () => true, token));
            if (unavailable) await handler.Rechecked.Task.WaitAsync(token);
            else Assert.Equal(rejection.Message, next.Message);
            Assert.Equal(unavailable ? 2 : 1, handler.Checks);
            Assert.Equal(unavailable ? 1 : 2, handler.Submissions);
            Assert.Equal(0, session.History.Count);
        }
        finally { Environment.SetEnvironmentVariable(keyName, previous); }
    }

    private sealed class RejectingGeminiHandler(HttpStatusCode status, string message, bool unavailable) : HttpMessageHandler
    {
        internal int Checks { get; private set; }
        internal int Submissions { get; private set; }
        internal TaskCompletionSource Rechecked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("fixture", Assert.Single(request.Headers.GetValues("x-goog-api-key")));
            if (request.Method == HttpMethod.Post)
            {
                Submissions++;
                return Response(status, JsonSerializer.Serialize(new { error = new { message } }));
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            Checks++;
            if (Checks == 2) Rechecked.TrySetResult();
            return Submissions == 0 || !unavailable
                ? Response(HttpStatusCode.OK, """{"name":"models/gemini-nano-banana-3"}""")
                : Response(HttpStatusCode.NotFound, "{}");
        }

        private static Task<HttpResponseMessage> Response(HttpStatusCode status, string body) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    private sealed class TestClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    [AvaloniaTheory]
    [InlineData("en", "AI operation unavailable")]
    [InlineData("ru", "Операция ИИ недоступна")]
    public async Task Rejection_shows_the_standard_warning_then_refreshes_the_server_cache(string language, string title)
    {
        var previousLanguage = Locale.Language;
        Locale.Language = language;
        var connection = new ComfyConnection(AiTaskKind.GenerateSvg);
        var window = new MainWindow(null, _ => connection) { Width = 900, Height = 650 };
        try
        {
            window.Settings.ComfyServerUrl = connection.Address.ToString();
            window.Settings.AiTaskEngineIds[AiTaskKind.GenerateSvg.ToString()] = "nano-banana-3";
            window.AiTasks.ApiKey = () => "fixture";
            window.Show();
            var session = EditorSession.NewCanvas(48, 32, SKColors.White);
            window.AddSession(session);
            var token = TestContext.Current.CancellationToken;
            await window.AiTasks.TestConnectionAsync(token);
            connection.Nodes.Remove(PartnerNodes.NanoBananaSvg);

            var launch = window.RunAiForTests(AiTaskKind.GenerateSvg, "A red square");
            for (var attempt = 0; !window.OwnedWindows.Any() && !launch.IsCompleted && attempt < 60; attempt++)
                await Task.Delay(15, token);
            var warning = Assert.Single(window.OwnedWindows);
            Assert.IsType<Layka.App.Dialogs.DialogWindow>(warning);
            Assert.Equal(title, warning.Title);
            Assert.Contains(warning.GetVisualDescendants().OfType<TextBlock>(), text =>
                text.Text?.Contains(PartnerNodes.NanoBananaSvg, StringComparison.Ordinal) == true);
            Assert.Null(connection.Graph);
            Assert.Equal(1, connection.Uploads);
            warning.Close();
            await launch;

            var retry = window.RunAiForTests(AiTaskKind.GenerateSvg, "A red square");
            for (var attempt = 0; !window.OwnedWindows.Any() && !retry.IsCompleted && attempt < 60; attempt++)
                await Task.Delay(15, token);
            Assert.Single(window.OwnedWindows).Close();
            await retry;
            Assert.Equal(1, connection.Uploads);
            Assert.Equal(2, connection.Probes);
        }
        finally
        {
            foreach (var warning in window.OwnedWindows.ToArray()) warning.Close();
            window.Close();
            Locale.Language = previousLanguage;
        }
    }

    private sealed class CapabilityHandler : HttpMessageHandler
    {
        internal string Body { get; set; } = """{"name":"models/gemini-nano-banana-3"}""";
        internal int Requests { get; private set; }
        internal string? Path { get; private set; }
        internal string? Key { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Path = request.RequestUri!.AbsolutePath;
            Key = request.Headers.Authorization?.Parameter ??
                request.Headers.GetValues("x-goog-api-key").Single();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json")
            });
        }
    }

    [Theory]
    [InlineData(AiTaskKind.GenerateSvg)]
    [InlineData(AiTaskKind.DecomposeImage)]
    public async Task Assigned_workflow_delivers_artwork_without_a_partner_node(AiTaskKind task)
    {
        var connection = new ComfyConnection(task) { Custom = true };
        var settings = new WorkflowPreferences();
        var graph = JsonNode.Parse("""
            {"in":{"class_type":"LoadImage","inputs":{"image":"test.png"}},
             "custom":{"class_type":"AnyModel","inputs":{"text":"test","source":["in",0]}},
             "out":{"class_type":"SaveImage","inputs":{"images":["custom",0]}}}
            """)!.AsObject();
        if (task == AiTaskKind.GenerateSvg)
            graph["out"] = JsonNode.Parse("""{"class_type":"SaveSVGNode","inputs":{"svg":["custom",0]}}""");
        connection.Nodes.Add("AnyModel");
        settings.Assignments[task] = "mine";
        settings.Workflows["mine"] = new("Other model", graph, new()
        {
            ["prompt"] = new() { NodeId = "custom", Input = "text" },
            ["sourceImage"] = new() { NodeId = "in", Input = "image" }
        });
        var service = new AiTaskService(() => "http://localhost:8188",
            Path.Combine(AppContext.BaseDirectory, "ai", "engines"), _ => connection) { WorkflowSettings = () => settings };
        var session = EditorSession.NewCanvas(48, 32, SKColors.White);
        await service.RunAsync(new EditorCommandService(session), new() { Task = task, Prompt = "A red square" },
            TestContext.Current.CancellationToken);
        Assert.True(session.ActiveLayer!.IsGroup);
        Assert.Equal(task == AiTaskKind.GenerateSvg ? 1 : 3, session.ActiveLayer.Children.Count);
        Assert.Single(session.Document.Layers.Where(l => l.IsGroup));
        Assert.Equal(1, session.History.Count);
    }

    [Fact]
    public void Output_discovery_includes_svg_files_and_ignores_unrelated_downloads()
    {
        using var response = JsonDocument.Parse("""
            {"outputs":{"custom":{"files":[{"filename":"graph.json"},{"filename":"vector.svg","subfolder":"art"}]},
                        "next":{"svg":[{"filename":"layer.SVG"}]}}}
            """);
        var images = ComfyClient.FindImages(response.RootElement, "prompt");
        Assert.Equal(["vector.svg", "layer.SVG"], images.Select(i => i.Filename));
        Assert.Equal("art", images[0].Subfolder);
    }

    [Fact]
    public void Output_discovery_reads_svgs_files_images_and_nested_ui_for_svg_save_nodes()
    {
        using var response = JsonDocument.Parse("""
            {"outputs":{
              "topSvg":{"svg":[{"filename":"top.svg","subfolder":"a","type":"output"},{"filename":"preview.png"}]},
              "topSvgs":{"svgs":[{"filename":"plural.SVG","subfolder":"b"},{"filename":"ignored.png"}]},
              "files":{"files":[{"filename":"graph.json"},{"filename":"listed.svg","type":"temp"}]},
              "images":{"images":[{"filename":"plain.svg"},{"filename":"raster.png"}]},
              "nestedUi":{"ui":{"images":[{"filename":"ui-raster.png"},{"filename":"ui-image.svg"}],
                                "svgs":[{"filename":"ui-svgs.svg"}],
                                "svg":[{"filename":"ui-svg.svg"}],
                                "files":[{"filename":"ui-files.svg"},{"filename":"notes.txt"}]}},
              "duplicates":{"images":[{"filename":"same.svg"}],"ui":{"images":[{"filename":"same.svg"},{"filename":"same.svg"}]}}
            }}
            """);
        var images = ComfyClient.FindImages(response.RootElement, "prompt");
        Assert.Equal(["top.svg", "plural.SVG", "listed.svg", "plain.svg", "raster.png",
            "ui-image.svg", "ui-svgs.svg", "ui-svg.svg", "ui-files.svg", "same.svg"],
            images.Select(image => image.Filename));
        Assert.Equal(("topSvg", "a", "output"), (images[0].NodeId, images[0].Subfolder, images[0].Type));
        Assert.Equal(("topSvgs", "b", "output"), (images[1].NodeId, images[1].Subfolder, images[1].Type));
        Assert.Equal(("files", "", "temp"), (images[2].NodeId, images[2].Subfolder, images[2].Type));
        Assert.Equal("nestedUi", Assert.Single(images, image => image.Filename == "ui-image.svg").NodeId);
        Assert.Equal("duplicates", Assert.Single(images, image => image.Filename == "same.svg").NodeId);
        Assert.DoesNotContain(images, image => image.Filename is "preview.png" or "ignored.png" or "ui-raster.png" or
            "graph.json" or "notes.txt");

        using var wrapped = JsonDocument.Parse("""
            {"job":{"outputs":{"save":{"ui":{"images":[{"filename":"wrapped.svg","subfolder":"x","type":"output"},{"filename":"ignored.png"}]}}}}}
            """);
        var insidePrompt = Assert.Single(ComfyClient.FindImages(wrapped.RootElement, "job"));
        Assert.Equal(("wrapped.svg", "x", "output", "save"),
            (insidePrompt.Filename, insidePrompt.Subfolder, insidePrompt.Type, insidePrompt.NodeId));
    }

    [Theory]
    [InlineData("Draw a red square", 1024, 1024, "2K", "HIGH", 123456789L, 123456789L, "2K")]
    [InlineData("Draw a red square", 1024, 1024, "Auto", "MEDIUM", 42L, 42L, "1K")]
    [InlineData("Draw a red square", 2048, 1536, "Auto", "MINIMAL", 9223372036854775807L, 1L, "2K")]
    public void Nano_banana_svg_workflow_receives_prompt_resolution_thinking_and_seed(string prompt, int width, int height,
        string quality, string thinking, long seed, long expectedSeed, string expectedResolution)
    {
        var catalog = new EngineCatalog(Path.Combine(AppContext.BaseDirectory, "ai", "engines"));
        var engine = catalog.Find("nano-banana-3")!;
        var workflow = engine.Workflow("svg");
        Assert.Equal("workflows/svg.json", workflow.File);
        var session = EditorSession.NewCanvas(width, height, SKColors.White);
        var request = new AiTaskRequest
        {
            Task = AiTaskKind.GenerateSvg, Prompt = prompt,
            Settings = new AiGenerationSettings
            {
                Values = new Dictionary<string, object?>
                {
                    ["apiQuality"] = quality, [NanoBanana.ThinkingSetting] = thinking
                }
            }
        };
        using var inputs = AiTaskInputPreparer.Prepare(session, request);
        using var api = new PartnerImageInputs(inputs, request, engine.ApiModel);
        Assert.Equal(new[] { "apiSource" }, api.Images.Keys);
        var graph = api.Bind(catalog.ReadWorkflow(engine, workflow), engine,
            api.Images.ToDictionary(image => image.Key, image => image.Key + ".png"), seed, GeminiImageProfile.MaskSizes);
        Assert.Equal(PartnerNodes.NanoBananaSvg, graph["gpt"]!["class_type"]!.GetValue<string>());
        var node = graph["gpt"]!["inputs"]!.AsObject();
        Assert.Equal(prompt, node["prompt"]!.GetValue<string>());
        Assert.Equal(expectedResolution, node["resolution"]!.GetValue<string>());
        Assert.Equal(thinking, node["thinking_level"]!.GetValue<string>());
        Assert.Equal(expectedSeed, node["seed"]!.GetValue<long>());
        Assert.False(node.ContainsKey("resolution.aspect_ratio"));
        Assert.False(node.ContainsKey("background"));
        Assert.Equal("SaveSVGNode", graph["saveSvg"]!["class_type"]!.GetValue<string>());
        Assert.Equal("gpt", graph["saveSvg"]!["inputs"]!["svg"]![0]!.GetValue<string>());
        var loader = node["images.image_1"]![0]!.GetValue<string>();
        Assert.Equal("LoadImage", graph[loader]!["class_type"]!.GetValue<string>());
        Assert.Equal("apiSource.png", graph[loader]!["inputs"]!["image"]!.GetValue<string>());
    }

    [Fact]
    public void Nano_banana_svg_workflow_wires_canvas_source_and_references_in_order()
    {
        var catalog = new EngineCatalog(Path.Combine(AppContext.BaseDirectory, "ai", "engines"));
        var engine = catalog.Find("nano-banana-3")!;
        var session = EditorSession.NewCanvas(1024, 1024, SKColors.White);
        using var reference = Pixels.NewColor(64, 64);
        reference.Erase(SKColors.CornflowerBlue);
        var request = new AiTaskRequest
        {
            Task = AiTaskKind.GenerateSvg, Prompt = "Draw the reference as vector art", ReferenceImages = [reference],
            Settings = new AiGenerationSettings
            {
                Values = new Dictionary<string, object?>
                {
                    ["apiQuality"] = "2K", [NanoBanana.ThinkingSetting] = "HIGH"
                }
            }
        };
        using var inputs = AiTaskInputPreparer.Prepare(session, request);
        using var api = new PartnerImageInputs(inputs, request, engine.ApiModel);
        Assert.Equal(new[] { "apiSource", "referenceImage1" }, api.Images.Keys);
        // Upload order is independent of how the bound graph names the uploaded files.
        var files = api.Images.Reverse().ToDictionary(image => image.Key, image => image.Key + ".png");
        var graph = api.Bind(catalog.ReadWorkflow(engine, engine.Workflow("svg")), engine, files, 7, GeminiImageProfile.MaskSizes);
        var node = graph["gpt"]!["inputs"]!.AsObject();
        Assert.Equal("Draw the reference as vector art", node["prompt"]!.GetValue<string>());
        Assert.Equal("2K", node["resolution"]!.GetValue<string>());
        Assert.Equal("HIGH", node["thinking_level"]!.GetValue<string>());
        Assert.Equal(7, node["seed"]!.GetValue<long>());
        string FileAt(int slot)
        {
            var id = node[$"images.image_{slot}"]![0]!.GetValue<string>();
            Assert.Equal("LoadImage", graph[id]!["class_type"]!.GetValue<string>());
            return graph[id]!["inputs"]!["image"]!.GetValue<string>();
        }
        Assert.Equal("apiSource.png", FileAt(1));
        Assert.Equal("referenceImage1.png", FileAt(2));
        Assert.Equal(2, node.Count(pair => pair.Key.StartsWith("images.image_", StringComparison.Ordinal)));
        Assert.DoesNotContain("apiMask", api.Images.Keys);
    }

    [Fact]
    public void Gemini_distinguishes_duplicate_sources_from_alternatives()
    {
        var code = new { toolCall = new { args = new { svg_code = Svg } } };
        var image = new { inlineData = new { mimeType = "image/svg+xml", data = Encoding.UTF8.GetBytes(Svg) } };
        JsonElement Response(params object[] parts) => JsonSerializer.SerializeToElement(new
            { candidates = new[] { new { content = new { parts } } } });
        using var result = GeminiImageApi.ReadResult(Response(code, image), AiTaskKind.GenerateSvg);
        Assert.Equal(Encoding.UTF8.GetBytes(Svg), result.Svg);
        Assert.Throws<InvalidDataException>(() => GeminiImageApi.ReadResult(
            Response(code, new { toolCall = new { args = new { svg_code = "<svg/>" } } }), AiTaskKind.GenerateSvg));
        using var variants = JsonDocument.Parse("""{"candidates":[{},{}]}""");
        Assert.Throws<InvalidDataException>(() => GeminiImageApi.ReadResult(variants.RootElement, AiTaskKind.DecomposeImage));
    }

    [Fact]
    public async Task Repeated_artwork_operations_create_independent_groups()
    {
        var session = EditorSession.NewCanvas(48, 32);
        var token = TestContext.Current.CancellationToken;
        var bounds = session.Document.Bounds;
        for (int i = 0; i < 2; i++)
            await AiTaskService.ApplyArtworkAsync(session, AiTaskKind.GenerateSvg, Encoding.UTF8.GetBytes(Svg), [], bounds, null, null, token);
        var plane = Pixels.NewColor(48, 32);
        var background = Pixels.NewColor(48, 32);
        background.Erase(SKColors.White);
        plane.Erase(SKColors.Transparent);
        plane.SetPixel(2, 2, SKColors.Green);
        await AiTaskService.ApplyArtworkAsync(session, AiTaskKind.DecomposeImage, null, [background, plane], bounds, null, null, token);
        Assert.Equal(3, session.Document.Layers.Count(l => l.IsGroup));
        Assert.Same(session.ActiveLayer, session.Document.Layers.Last());
        session.Undo();
        Assert.Equal(2, session.Document.Layers.Count(l => l.IsGroup));
    }

    [Fact]
    public async Task Invalid_artwork_and_stale_results_leave_the_document_alone()
    {
        var session = EditorSession.NewCanvas(48, 32);
        var token = TestContext.Current.CancellationToken;
        using var flat = Pixels.NewColor(48, 32);
        flat.Erase(SKColors.White);
        var png = Convert.ToBase64String(DirectImageEdit.EncodePng(flat));
        var raster = Encoding.UTF8.GetBytes($"<svg><image width='48' height='32' href='data:image/png;base64,{png}'/></svg>");
        Task Apply(byte[]? svg, bool fresh) => AiTaskService.ApplyArtworkAsync(session, AiTaskKind.GenerateSvg, svg,
            [flat], session.Document.Bounds, () => fresh, null, token);
        await Assert.ThrowsAsync<InvalidDataException>(() => Apply(raster, true));
        await Assert.ThrowsAsync<InvalidDataException>(() => Apply(null, true));
        await Assert.ThrowsAsync<OperationCanceledException>(() => Apply(Encoding.UTF8.GetBytes(Svg), false));
        await Assert.ThrowsAsync<InvalidDataException>(() => AiTaskService.ApplyArtworkAsync(session, AiTaskKind.DecomposeImage,
            null, [flat, flat], session.Document.Bounds, null, null, token));
        Assert.Equal(0, session.History.Count);
        Assert.Single(session.Document.Layers);
    }

    private sealed class ComfyConnection(AiTaskKind task) : IComfyConnection
    {
        internal bool Custom { get; init; }
        internal readonly HashSet<string> Nodes = ["LoadImage", "SaveImage", "SaveSVGNode",
            PartnerNodes.NanoBananaSvg, NanoBanana.Node3, PartnerNodes.NanoBananaUpscale];
        internal JsonObject? Graph { get; private set; }
        internal int Uploads { get; private set; }
        internal int Probes { get; private set; }
        public ComfyServerAddress Address { get; } = ComfyServerAddress.Parse("http://localhost:8188");
        public TimeSpan ConnectionTimeout { get; set; }

        public Task<(ComfyServerInfo, ComfyServerCapabilities)> TestConnectionAsync(CancellationToken cancellationToken)
        {
            Probes++;
            return Task.FromResult((new ComfyServerInfo("0.50.0", "Windows", null, []), Schema()));
        }

        private ComfyServerCapabilities Schema()
        {
            using var json = JsonDocument.Parse("""
                {"GeminiNanoBanana3":{"input":{"required":{"resolution":["COMBO",{"options":["1K","2K","4K","8K"]}],
                "thinking_level":["COMBO",{"options":["MINIMAL","MEDIUM","HIGH"]}]}}}}
                """);
            return ComfyClient.ParseCapabilities(json.RootElement) with { NodeTypes = [..Nodes] };
        }

        public Task<string> UploadPngAsync(string semantic, SKBitmap image, CancellationToken cancellationToken)
        {
            Uploads++;
            return Task.FromResult("source.png");
        }

        public Task<ComfyExecutionResult> ExecuteAsync(JsonObject workflow, IProgress<AiOperationState>? progress, CancellationToken cancellationToken)
        {
            var missing = workflow.Select(node => node.Value!["class_type"]!.GetValue<string>()).FirstOrDefault(type => !Nodes.Contains(type));
            if (missing != null) throw new InvalidOperationException("The ComfyUI server rejected the workflow. Missing " + missing);
            Graph = workflow;
            IReadOnlyList<ComfyImageReference> files = task switch
            {
                AiTaskKind.GenerateSvg => [new("output.SVG", "", "output", Custom ? "out" : "saveSvg"), Image(0)],
                AiTaskKind.DecomposeImage => [new("preview.png", "", "temp", "save"), Image(0), Image(1), Image(2)],
                _ => [Image(0)]
            };
            return Task.FromResult(new ComfyExecutionResult("prompt", JsonDocument.Parse("{}"), files));
        }

        private static ComfyImageReference Image(int index) => new($"image-{index}.png", "", "output", "save");

        public Task<SKBitmap> DownloadAsync(ComfyImageReference image, CancellationToken cancellationToken)
        {
            Assert.NotEqual(AiTaskKind.GenerateSvg, task);
            var bitmap = Pixels.NewColor(96, 64);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(image.Filename == "image-0.png" ? SKColors.Blue : SKColors.Transparent);
            using var paint = new SKPaint { Color = image.Filename == "image-1.png" ? SKColors.Red : SKColors.Green };
            if (image.Filename != "image-0.png") canvas.DrawRect(image.Filename == "image-1.png" ? 18 : 38, 16, 40, 32, paint);
            return Task.FromResult(bitmap);
        }

        public Task<byte[]> DownloadSvgAsync(ComfyImageReference image, CancellationToken cancellationToken) =>
            Task.FromResult(Encoding.UTF8.GetBytes(Svg));

        public void Dispose() { }
    }
}
