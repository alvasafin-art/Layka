using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.Editing;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class AiModelRoutingTests
{
    private const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" width="48" height="32"><rect x="2" y="2" width="20" height="20" fill="red"/></svg>""";
    private static readonly AiTaskKind[] NanoBananaTasks = [AiTaskKind.GenerateSvg, AiTaskKind.DecomposeImage, AiTaskKind.Upscale];

    [AvaloniaTheory]
    [InlineData(AiTaskKind.GenerateSvg)]
    [InlineData(AiTaskKind.DecomposeImage)]
    [InlineData(AiTaskKind.Upscale)]
    public void Disconnected_comfyui_and_hidden_nano_banana_route_to_configured_direct_api(AiTaskKind task)
    {
        using var comfy = new RecordingComfyConnection();
        var window = new MainWindow(null, _ => comfy) { Width = 1100, Height = 800 };
        try
        {
            ConfigureDisconnectedComfyWithHiddenModels(window, comfy);
            using var api = new BetterTokenFixture(window, connectTasks: true);
            window.AiTasks.ApiKey = () => null;
            window.Show();
            window.AddSession(EditorSession.NewCanvas(64, 48, SKColors.White));
            Pump();

            var models = window.PanelModelsForTests(task);
            Assert.DoesNotContain(models, IsComfyNanoBanana);
            var chosen = Assert.IsType<ImageModelChoice>(window.PanelChoiceForTests(task));
            Assert.Equal(ImageGenerationRoute.DirectApi, chosen.Route);
            Assert.Equal("BetterToken", chosen.ConnectionLabel);
            Assert.Equal("BetterToken", chosen.Direct?.Connection?.Name);
            Assert.Equal("nano-banana-3", chosen.Identifier);
            Assert.Equal("DirectApi:bettertoken:nano-banana-3", chosen.SelectionKey);
            if (task == AiTaskKind.Upscale)
            {
                Assert.Empty(models);
                Assert.False(chosen.Available);
                Assert.NotNull(chosen.Direct!.Availability(task));
            }
            else
            {
                Assert.Contains(models, choice => choice.SelectionKey == chosen.SelectionKey);
                Assert.Null(chosen.Direct!.Availability(task));
            }
            Assert.DoesNotContain(models, choice => choice.BuiltIn || choice.Engine.PaidApi && choice.Direct == null);
            Assert.Equal(0, comfy.ReadCapabilitiesCalls);
            Assert.Equal(0, comfy.TestConnectionCalls);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Launching_the_direct_nano_banana_route_does_not_probe_comfyui_capabilities()
    {
        using var comfy = new RecordingComfyConnection();
        using var handler = new DirectRouteHandler();
        using var transport = new HttpClient(handler);
        var window = new MainWindow(null, _ => comfy) { Width = 1100, Height = 800 };
        try
        {
            ConfigureDisconnectedComfyWithHiddenModels(window, comfy);
            using var api = new BetterTokenFixture(window, connectTasks: true);
            window.AiTasks.ApiKey = () => null;
            window.AiTasks.NanoBananaTransport = transport;
            window.Show();
            var session = EditorSession.NewCanvas(64, 48, SKColors.White);
            window.AddSession(session);
            Pump();
            var chosen = Assert.IsType<ImageModelChoice>(window.PanelChoiceForTests(AiTaskKind.GenerateSvg));
            Assert.Equal(ImageGenerationRoute.DirectApi, chosen.Route);
            Assert.Equal("BetterToken", chosen.ConnectionLabel);

            await window.RunAiForTests(AiTaskKind.GenerateSvg, "A red square");

            Assert.Equal(0, comfy.ReadCapabilitiesCalls);
            Assert.Equal(0, comfy.TestConnectionCalls);
            Assert.True(handler.Requests > 0, "The direct API transport did not receive the launch.");
            Assert.Contains("bettertoken.ai", handler.LastUri?.Host, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(session.Document.Layers, layer => layer.IsGroup);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(AiTaskKind.GenerateSvg)]
    [InlineData(AiTaskKind.DecomposeImage)]
    public async Task Explicit_direct_api_selection_survives_alongside_a_listed_comfy_route(AiTaskKind task)
    {
        using var connection = new RecordingComfyConnection();
        var window = new MainWindow(null, _ => connection) { Width = 1280, Height = 860 };
        try
        {
            window.Settings.AiToolbar = false;
            window.Settings.ComfyServerUrl = connection.Address.ToString();
            using var api = new BetterTokenFixture(window, connectTasks: false);
            window.AiTasks.ApiKey = () => "test-comfy-credits";
            await window.AiTasks.TestConnectionAsync(TestContext.Current.CancellationToken);
            window.Show();
            window.AddSession(EditorSession.NewCanvas(64, 48, SKColors.White));
            var dock = Assert.Single(window.GetVisualDescendants().OfType<Layka.App.Controls.SideDock>());
            var section = dock.Section("AI Generation");
            dock.SetVisible(section, true);
            dock.Activate(section);
            Pump();
            window.SelectAiTaskForTests(task);
            Pump();

            var picker = Assert.Single(window.GetVisualDescendants().OfType<ComboBox>(),
                combo => combo.Name == "AiModelPicker" && combo.IsEffectivelyVisible);
            var items = picker.Items.OfType<ImageModelChoice>().ToArray();
            var comfy = Assert.Single(items, choice => IsComfyNanoBanana(choice));
            var direct = Assert.Single(items, choice => choice.Name == "Nano Banana 3" &&
                choice.Direct?.Connection?.Name == "BetterToken");
            Assert.Equal("DirectApi:bettertoken:nano-banana-3", direct.SelectionKey);
            Assert.NotEqual(comfy.SelectionKey, direct.SelectionKey);
            Assert.Same(comfy, picker.SelectedItem);
            Assert.Equal(comfy.SelectionKey, window.PanelChoiceForTests(task)?.SelectionKey);

            // Pick the Direct API entry by its identity, not by its colliding display name.
            picker.SelectedItem = direct;
            Pump();
            Assert.Equal(direct.SelectionKey, window.PanelChoiceForTests(task)?.SelectionKey);

            // A model refresh (for example after a connection or settings change) must keep the draft.
            window.SelectAiTaskForTests(task);
            Pump();
            var persisted = Assert.IsType<ImageModelChoice>(window.PanelChoiceForTests(task));
            Assert.Equal(direct.SelectionKey, persisted.SelectionKey);
            Assert.Equal(ImageGenerationRoute.DirectApi, persisted.Route);
            Assert.Equal(direct.SelectionKey, Assert.IsType<ImageModelChoice>(picker.SelectedItem).SelectionKey);
            var labels = picker.GetVisualDescendants().OfType<TextBlock>().Select(label => label.Text).ToArray();
            Assert.True(labels.Contains($"{Locale.T("Nano Banana 3")} · {Locale.T("BetterToken")}"),
                "Compact model label was: " + string.Join(" | ", labels));
            Assert.DoesNotContain(Locale.T("Nano Banana 3"), labels);

            // Switching to another operation and back must keep the explicit Direct API draft.
            window.SelectAiTaskForTests(AiTaskKind.GenerateImage);
            Pump();
            window.SelectAiTaskForTests(task);
            Pump();
            var restored = Assert.IsType<ImageModelChoice>(window.PanelChoiceForTests(task));
            Assert.Equal(direct.SelectionKey, restored.SelectionKey);
            Assert.Equal(ImageGenerationRoute.DirectApi, restored.Route);
            Assert.Equal(direct.SelectionKey, Assert.IsType<ImageModelChoice>(picker.SelectedItem).SelectionKey);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Explicit_comfyui_choice_stays_visible_while_reconnecting_but_not_when_hidden()
    {
        var window = new MainWindow { Width = 1100, Height = 800 };
        try
        {
            var settings = window.Settings;
            settings.AiTaskEngineIds[AiTaskKind.GenerateSvg.ToString()] = "nano-banana-3";
            window.AiTasks.ApiKey = () => null;
            var models = window.PanelModelsForTests(AiTaskKind.GenerateSvg);
            var comfy = Assert.Single(models, IsComfyNanoBanana);
            Assert.Equal("Comfy credits", comfy.ConnectionLabel);
            Assert.Equal(comfy.SelectionKey, window.PanelChoiceForTests(AiTaskKind.GenerateSvg)?.SelectionKey);

            settings.HiddenImageModels.Add(ImageOperationModels.VisibilityKey(settings.ComfyServerUrl, comfy.SelectionKey));
            window.SelectAiTaskForTests(AiTaskKind.GenerateSvg);
            Assert.DoesNotContain(window.PanelModelsForTests(AiTaskKind.GenerateSvg), IsComfyNanoBanana);
            Assert.Null(window.PanelChoiceForTests(AiTaskKind.GenerateSvg));
        }
        finally
        {
            window.Close();
        }
    }

    [Theory]
    [InlineData(AiTaskKind.GenerateSvg)]
    [InlineData(AiTaskKind.DecomposeImage)]
    [InlineData(AiTaskKind.Upscale)]
    public void Unavailable_current_is_never_preferred_over_available_options(AiTaskKind task)
    {
        var direct = DirectApiChoice(task);
        var comfy = ComfyNanoBananaChoice();
        Assert.Same(direct, ImageOperationModels.PreferredChoice(task, [direct], comfy, false));
        Assert.Same(direct, ImageOperationModels.PreferredChoice(task, [direct], comfy, true));
        Assert.Same(comfy, ImageOperationModels.PreferredChoice(task, [comfy], direct, true));
        Assert.Null(ImageOperationModels.PreferredChoice(task, [], comfy, true));
        Assert.Same(direct, ImageOperationModels.PreferredChoice(task, [direct], direct, true));
        Assert.Same(direct, ImageOperationModels.PreferredChoice(task, [comfy, direct], direct, true));
    }

    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Direct_api_launch_check_requires_an_enabled_connection_with_a_key(bool enabled, bool hasKey)
    {
        var window = new MainWindow();
        try
        {
            var settings = window.Settings;
            var connection = new ImageApiConnection("bettertoken", "BetterToken", "https://bettertoken.ai/v1",
                ImageApiProvider.Gemini, ImageModelFamily.NanoBanana3, Enabled: enabled);
            settings.ImageApiConnections.Add(connection);
            settings.ImageApiConnectionsConfigured = true;
            var keyTarget = connection.KeyTarget(connection.Api.CredentialEndpoint);
            if (hasKey) UserApiKeys.WriteSession(keyTarget, "fixture-bettertoken-key");
            try
            {
                settings.ImageApiCatalogs[connection.CatalogScope(connection.Api.CredentialEndpoint)] =
                    new() { ["nano-banana-3"] = "Nano Banana 3" };
                foreach (var task in NanoBananaTasks)
                {
                    settings.ImageOperationRoutes[task] = ImageGenerationRoute.DirectApi;
                    settings.ImageOperationApiModels[task] = "nano-banana-3";
                    settings.ImageOperationApiConnections[task] = connection.Id;
                    settings.HiddenImageModels.Add(ImageOperationModels.VisibilityKey(settings.ComfyServerUrl, "nano-banana-3:False"));
                }
                window.AiTasks.ApiKey = () => null;
                Assert.Empty(window.PanelModelsForTests(AiTaskKind.Upscale));
                Assert.Equal("BetterToken", window.PanelChoiceForTests(AiTaskKind.Upscale)?.ConnectionLabel);
            }
            finally
            {
                UserApiKeys.WriteSession(keyTarget, null);
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static void ConfigureDisconnectedComfyWithHiddenModels(MainWindow window, RecordingComfyConnection comfy)
    {
        var settings = window.Settings;
        settings.ComfyServerUrl = comfy.Address.ToString();
        settings.AiTaskEngineIds[AiTaskKind.Upscale.ToString()] = "nano-banana-3";
        foreach (var key in new[] { "nano-banana-3:False", "nano-banana-3-upscale:False", "GeminiNanoBanana3Upscale:False" })
            settings.HiddenImageModels.Add(ImageOperationModels.VisibilityKey(settings.ComfyServerUrl, key));
    }

    private static bool IsComfyNanoBanana(ImageModelChoice choice) =>
        choice.Name == "Nano Banana 3" && choice.Direct == null && choice.ConnectionLabel == "Comfy credits";

    private static ImageModelChoice ComfyNanoBananaChoice() => new("Nano Banana 3", NanoBanana.Model3,
        new EngineProfile { Id = "nano-banana-3", DisplayName = "Nano Banana 3", ModelName = "Nano Banana 3",
            ApiModel = NanoBanana.Model3, PaidApi = true },
        Connection: "Comfy credits");

    private static ImageModelChoice DirectApiChoice(AiTaskKind task) => ImageOperationModels.DirectChoice(
        new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "https://bettertoken.ai/v1", "nano-banana-3")
        {
            Task = task, ApiProvider = ImageApiProvider.Gemini, ModelFamily = ImageModelFamily.NanoBanana3,
            Connection = new ImageApiConnection("bettertoken", "BetterToken", "https://bettertoken.ai/v1",
                ImageApiProvider.Gemini, ImageModelFamily.NanoBanana3)
        }, "Nano Banana 3", "BetterToken");

    private static void Pump() => Dispatcher.UIThread.RunJobs();

    private sealed class BetterTokenFixture : IDisposable
    {
        private readonly string keyTarget;
        internal BetterTokenFixture(MainWindow window, bool connectTasks)
        {
            var settings = window.Settings;
            var connection = new ImageApiConnection("bettertoken", "BetterToken", "https://bettertoken.ai/v1",
                ImageApiProvider.Gemini, ImageModelFamily.NanoBanana3);
            keyTarget = connection.KeyTarget(connection.Api.CredentialEndpoint);
            UserApiKeys.WriteSession(keyTarget, "fixture-bettertoken-key");
            settings.ImageApiConnections.Add(connection);
            settings.ImageApiConnectionsConfigured = true;
            settings.ImageApiCatalogs[connection.CatalogScope(connection.Api.CredentialEndpoint)] =
                new() { ["nano-banana-3"] = "Nano Banana 3" };
            if (!connectTasks) return;
            settings.ImageGenerationRoute = ImageGenerationRoute.DirectApi;
            settings.ImageGenerationApiUrl = "https://bettertoken.ai/v1";
            settings.ImageGenerationApiModel = "nano-banana-3";
            settings.ImageApiProvider = ImageApiProvider.Gemini;
            settings.ImageModelFamily = ImageModelFamily.NanoBanana3;
            settings.ImageApiDisplayName = "BetterToken";
            foreach (var task in new[] { AiTaskKind.GenerateSvg, AiTaskKind.DecomposeImage, AiTaskKind.Upscale })
            {
                settings.ImageOperationRoutes[task] = ImageGenerationRoute.DirectApi;
                settings.ImageOperationApiModels[task] = "nano-banana-3";
                settings.ImageOperationApiConnections[task] = connection.Id;
            }
        }
        public void Dispose() => UserApiKeys.WriteSession(keyTarget, null);
    }

    private sealed class RecordingComfyConnection : IComfyConnection
    {
        internal int TestConnectionCalls { get; private set; }
        internal int ReadCapabilitiesCalls { get; private set; }
        public ComfyServerAddress Address { get; } = ComfyServerAddress.Parse("http://localhost:8188");
        public TimeSpan ConnectionTimeout { get; set; }

        public Task<(ComfyServerInfo Info, ComfyServerCapabilities Capabilities)> TestConnectionAsync(CancellationToken cancellationToken = default)
        {
            TestConnectionCalls++;
            return Task.FromResult((new ComfyServerInfo("0.50.0", "Windows", null, []), Capabilities()));
        }

        public Task<ComfyServerCapabilities> ReadCapabilitiesAsync(CancellationToken token = default)
        {
            ReadCapabilitiesCalls++;
            return Task.FromResult(Capabilities());
        }

        private static ComfyServerCapabilities Capabilities()
        {
            using var json = JsonDocument.Parse("""
                {"GeminiNanoBanana3":{"input":{"required":{"resolution":["COMBO",{"options":["1K","2K","4K","8K"]}],
                "thinking_level":["COMBO",{"options":["MINIMAL","MEDIUM","HIGH"]}]}}}}
                """);
            return ComfyClient.ParseCapabilities(json.RootElement) with
            {
                NodeTypes = ["LoadImage", "SaveImage", "SaveSVGNode", PartnerNodes.NanoBananaSvg,
                    NanoBanana.Node3, PartnerNodes.NanoBananaUpscale]
            };
        }

        public Task<string> UploadPngAsync(string semantic, SKBitmap image, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ComfyExecutionResult> ExecuteAsync(JsonObject workflow, IProgress<AiOperationState>? progress = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<SKBitmap> DownloadAsync(ComfyImageReference image, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public void Dispose() { }
    }

    private sealed class DirectRouteHandler : HttpMessageHandler
    {
        internal int Requests { get; private set; }
        internal Uri? LastUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            LastUri = request.RequestUri;
            var body = request.Method == HttpMethod.Get
                ? """{"name":"models/nano-banana-3"}"""
                : JsonSerializer.Serialize(new
                {
                    candidates = new[]
                    {
                        new
                        {
                            content = new
                            {
                                parts = new object[]
                                {
                                    new { inlineData = new { mimeType = "image/svg+xml",
                                        data = Convert.ToBase64String(Encoding.UTF8.GetBytes(Svg)) } }
                                }
                            }
                        }
                    }
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
