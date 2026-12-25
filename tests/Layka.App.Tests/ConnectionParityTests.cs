using System.Net;
using System.Text.Json;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Dialogs;

namespace Layka.App.Tests;

public sealed class ConnectionParityTests
{
    [Theory]
    [InlineData("https://ai.api.cloud.yandex.net/v1", "art://folder/aliceai-image-art-3.0", true)]
    [InlineData("https://ai.api.cloud.yandex.net/foundationModels/v1", "art://folder/yandex-art/latest", true)]
    [InlineData("https://api.vsegpt.ru/v1", "dall-e-3", false)]
    [InlineData("https://api.proxyapi.ru/v1", "qwen/qwen-image-3", false)]
    public void Retired_services_keep_saved_connection_scope_without_offering_a_preset(string address, string model, bool native)
    {
        Assert.DoesNotContain(ImageProtocolPicker.Services, item => item.Url == address);
        Assert.DoesNotContain(ImageApiProviders.Services, item => item.Address == address);
        var profile = new ImageApiConnection("saved", "My studio", address, ImageApiProvider.OpenAiImages);
        var endpoint = profile.Api.CredentialEndpoint;
        var settings = new Settings { ImageApiConnections = [profile], ImageApiConnectionsConfigured = true };
        settings.ImageApiCatalogs[profile.CatalogScope(endpoint)] = new() { [model] = "Saved model" };
        var restored = Settings.FromJson(JsonSerializer.Serialize(settings));
        var saved = Assert.Single(ImageApiConnection.All(restored));
        Assert.Equal(profile, saved);
        Assert.Equal(profile.KeyTarget(endpoint), saved.KeyTarget(saved.Api.CredentialEndpoint));
        Assert.Equal("Saved model", restored.ImageApiCatalogs[saved.CatalogScope(saved.Api.CredentialEndpoint)][model]);
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", address, model) { Connection = saved };
        Assert.Equal(native ? DirectImageProtocol.Service : DirectImageProtocol.Images, generator.Contract(AiTaskKind.GenerateImage)?.Protocol);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("https://queue.fal.run", "fal-ai/flux/schnell", "image_size")]
    [InlineData("https://api.bfl.ai/v1", "flux-2-pro-preview", "width")]
    [InlineData("https://api.replicate.com/v1", "black-forest-labs/flux-schnell", "input")]
    [InlineData("https://api.ideogram.ai/v2", "ideogram-4-6", "size")]
    [InlineData("https://api.ideogram.ai/v2", "ideogram-4-5", "preset")]
    [InlineData("https://api.fireworks.ai/inference/v1", "flux-kontext-pro", "aspect_ratio")]
    [InlineData("https://api.stability.ai/v2beta", "stable-image/generate/core", "form")]
    [InlineData("https://queue.fal.run", "other/project", "prompt")]
    [InlineData("https://api.replicate.com/v1", "other/project", "custom")]
    public async Task Portrait_is_preserved_on_the_wire_and_an_ambiguous_error_never_repeats_the_post(
        string address, string model, string shape)
    {
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", address, model)
            { Task = AiTaskKind.GenerateImage };
        var calls = 0;
        using var http = new HttpClient(new ImageRuntimeHandler(async (request, ct) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            var raw = await request.Content!.ReadAsStringAsync(ct);
            if (shape == "form") Assert.Contains("name=aspect_ratio\r\n\r\n9:16", raw.Replace("\"", ""));
            else
            {
                using var body = JsonDocument.Parse(raw);
                var row = body.RootElement;
                if (shape is "input" or "custom") row = row.GetProperty("input");
                Assert.Equal("portrait", row.GetProperty("prompt").GetString());
                switch (shape)
                {
                    case "prompt" or "custom": Assert.Single(row.EnumerateObject()); break;
                    case "preset": Assert.Equal("1440x2560", row.GetProperty("size").GetString()); break;
                    case "size": Assert.Equal("576x1024", row.GetProperty("size").GetString()); break;
                    case "input" or "aspect_ratio": Assert.Equal("9:16", row.GetProperty("aspect_ratio").GetString()); break;
                    default:
                        if (shape == "image_size") row = row.GetProperty(shape);
                        Assert.Equal(576, row.GetProperty("width").GetInt32());
                        Assert.Equal(1024, row.GetProperty("height").GetInt32());
                        break;
                }
            }
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        }));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => generator.GenerateAsync("portrait", 576, 1024,
            Token, draftKey: "test", transport: http));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("https://queue.fal.run", "fal-ai/flux/schnell", 3072, 1536, null, "3072x1536")]
    [InlineData("https://api.bfl.ai/v1", "flux-2-pro-preview", 3072, 1024, null, "3072x1024")]
    [InlineData("https://api.bfl.ai/v1", "flux-2-pro-preview", 4096, 4096, null, "2048x2048")]
    [InlineData("https://api.ideogram.ai/v2", "ideogram-4-6", 4096, 4096, "high", "4096x4096")]
    [InlineData("https://api.ideogram.ai/v2", "ideogram-4-6", 8192, 2048, null, "8192x2048")]
    [InlineData("https://api.ideogram.ai/v2", "ideogram-4-6", 4096, 4096, "very_low", "2048x2048")]
    [InlineData("https://api.ideogram.ai/v2", "ideogram-4-5", 4096, 4096, "high", "2048x2048")]
    [InlineData("https://api.ideogram.ai/v2", "ideogram-4-5", 1536, 512, null, "1536x512")]
    public async Task Generation_keeps_the_requested_frame_up_to_the_method_and_quality_limits(
        string address, string model, int width, int height, string? quality, string expected)
    {
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", address, model)
            { Task = AiTaskKind.GenerateImage };
        string? sent = null;
        using var http = new HttpClient(new ImageRuntimeHandler(async (request, ct) =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var row = body.RootElement;
            if (quality != null) Assert.Equal(quality, row.GetProperty("quality").GetString());
            if (row.TryGetProperty("image_size", out var nested)) row = nested;
            sent = row.TryGetProperty("size", out var preset) ? preset.GetString()
                : $"{row.GetProperty("width")}x{row.GetProperty("height")}";
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        }));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => generator.GenerateAsync("frame", width, height,
            Token, draftKey: "test", settings: new Dictionary<string, object?> { [ImageApiOptions.QualitySetting] = quality },
            transport: http));
        Assert.Equal(expected, sent);
    }

    [Fact]
    public void Quality_choices_follow_the_model_and_operation()
    {
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "https://api.ideogram.ai/v2", "ideogram-4-5")
            { Task = AiTaskKind.GenerateImage };
        Assert.DoesNotContain("very_low", generator.OptionsForTask.Choices("quality"));
        Assert.Contains("very_low", (generator with { Task = AiTaskKind.ImageEdit }).OptionsForTask.Choices("quality"));
        Assert.Empty(ImageServiceLayout.Ideogram.Options(false, new Dictionary<string, string[]>
            { ["quality"] = ["unknown"] }).Choices("quality"));
    }

    [Fact]
    public void Catalog_grid_uses_declared_steps_and_the_document_surface_limits()
    {
        using var schema = JsonDocument.Parse("""
            {"input_schema":{"properties":{
                "width":{"type":"integer","minimum":1,"maximum":32768,"multipleOf":2048},
                "height":{"type":"integer","minimum":1,"maximum":32768,"multipleOf":2048}
            }}}
            """);
        var frame = Assert.IsType<ImageFramePolicy>(ImageFramePolicy.FromCatalog(ImageApiOptions.Read(schema.RootElement)));
        Assert.Equal((20480, 4096), frame.Fit(20480, 4096));
        var (w, h) = frame.Fit(30000, 30000);
        Assert.True((long)w * h <= Layka.Model.DocumentLimits.MaxSurfacePixels);
        Assert.Equal(w, h);
    }

    [Fact]
    public async Task Edit_keeps_the_source_frame_quality_background_and_checks_reference_slots_before_posting()
    {
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "https://api.ideogram.ai/v2", "ideogram-4-6")
            { Task = AiTaskKind.ImageEdit };
        Assert.Equal(5, generator.ReferenceLimit(AiTaskKind.GenerateImage));
        Assert.Equal(4, generator.ReferenceLimit(AiTaskKind.ImageEdit));
        Assert.Equal(3, generator.ReferenceLimit(AiTaskKind.GenerativeFill));
        Assert.Equal(4, generator.ReferenceLimit(AiTaskKind.GenerativeExpand, masked: false));
        Assert.False(generator.UsesNativeMask);
        var options = new Dictionary<string, object?> { [ImageApiOptions.QualitySetting] = "low",
            [GeminiImageProfile.BackgroundSetting] = "transparent" };
        var calls = 0;
        using var http = new HttpClient(new ImageRuntimeHandler(async (request, ct) =>
        {
            calls++;
            var raw = (await request.Content!.ReadAsStringAsync(ct)).Replace("\"", "");
            Assert.Contains("name=size\r\n\r\nsource", raw);
            Assert.Contains("name=quality\r\n\r\nlow", raw);
            Assert.Contains("name=background\r\n\r\ntransparent", raw);
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        }));
        Task Run(int count) => generator.GenerateAsync("edit", 1024, 1024, Token, draftKey: "test",
            files: new(Enumerable.Repeat(new byte[] { 1 }, count).ToArray()), edit: true, settings: options, transport: http);
        await Assert.ThrowsAsync<AiOperationUnavailableException>(() => Run(6));
        Assert.Equal(0, calls);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Run(2));
        Assert.Equal(1, calls);
        options[ImageApiOptions.QualitySetting] = "invalid";
        await Assert.ThrowsAsync<AiOperationUnavailableException>(() => Run(1));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Unknown_compatible_endpoint_uses_declared_grid_without_guessing_the_model_family()
    {
        using var schema = JsonDocument.Parse("""
            {"input_schema":{"type":"object","properties":{
                "width":{"type":"integer","minimum":256,"maximum":2048,"multipleOf":32},
                "height":{"type":"integer","minimum":256,"maximum":2048,"multipleOf":32},
                "quality":{"type":"string","enum":["draft","final"]},"private_token":{"type":"string"}
            }}}
            """);
        var fields = ImageApiOptions.Read(schema.RootElement)!;
        var api = DirectImageApi.Parse("https://studio.example/v1");
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", api.CredentialEndpoint.AbsoluteUri, "any-id")
        {
            Task = AiTaskKind.GenerateImage,
            ModelParameters = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>
            { [api.CredentialEndpoint.AbsoluteUri] = new() { ["any-id"] = fields } }
        };
        Assert.Equal(["draft", "final"], generator.OptionsForTask.Choices("quality"));
        Assert.Equal((1920, 1088), generator.GenerationSize(1920, 1080));
        using var body = api.CreateBody(generator.Model, "tree", 1920, 1080, null,
            new Dictionary<string, object?> { [ImageApiOptions.QualitySetting] = "final" }, fields);
        using var json = JsonDocument.Parse(await body.ReadAsStringAsync(Token));
        var row = json.RootElement;
        Assert.Equal(1920, row.GetProperty("width").GetInt32());
        Assert.Equal(1088, row.GetProperty("height").GetInt32());
        Assert.Equal("final", row.GetProperty("quality").GetString());
        Assert.False(row.TryGetProperty("size", out _));
        Assert.False(row.TryGetProperty("private_token", out _));
        fields[ImageApiOptions.Unsupported] = ["height"];
        Assert.Null(generator.Options.Frame);
    }

    [Theory]
    [InlineData(1024, 1024)]
    [InlineData(12345, 345)]
    [InlineData(16, 20000)]
    [InlineData(4096, 4096)]
    [InlineData(702, 1268)]
    public void Quantized_frame_respects_the_budget_in_both_orientations(int width, int height)
    {
        var grid = ImageServiceLayout.Flux.Frame!;
        var (w, h) = grid.Fit(width, height);
        Assert.Equal((h, w), grid.Fit(height, width));
        Assert.True(w * h <= grid.PixelBudget && w % 32 == 0 && h % 32 == 0);
        Assert.True(Math.Min(w, h) >= grid.Minimum && Math.Max(w, h) <= Math.Min(w, h) * grid.MaxRatio);
        Assert.Equal((w, h), grid.Fit(w, h));
    }

    [Fact]
    public void Legacy_loras_follow_the_original_server_while_shared_preferences_follow_the_operation()
    {
        const string engine = "z-image";
        const AiTaskKind task = AiTaskKind.GenerateImage;
        var settings = Settings.FromJson("""
            {"ComfyServerUrl":"http://localhost:8188/","AiOperations":{"z-image/GenerateImage":{
            "LorasEnabled":true,"Loras":[{"Name":"portrait.safetensors","Strength":0.6}],"Seed":123}}}
            """);
        var local = settings.OperationFor(engine, task);
        Assert.True(local.LorasEnabled);
        settings.ComfyServerUrl = ComfyServerAddress.Cloud;
        var cloud = settings.OperationFor(engine, task);
        Assert.False(cloud.LorasEnabled);
        Assert.Empty(cloud.Loras);
        settings.SetOperation(engine, task, cloud with { Megapixels = 3, LorasEnabled = true, Loras = [new("other.safetensors")] });
        var restored = Settings.FromJson(JsonSerializer.Serialize(settings));
        Assert.Equal("other.safetensors", Assert.Single(restored.OperationFor(engine, task).Loras).Name);
        restored.ComfyServerUrl = "http://LOCALHOST:8188";
        var prior = restored.OperationFor(engine, task);
        Assert.Equal(3, prior.Megapixels);
        Assert.Equal(123, prior.Seed);
        Assert.Equal(local.Loras, prior.Loras);
        restored.ComfyServerUrl = "https://another.example";
        Assert.Empty(restored.OperationFor(engine, task).Loras);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Cloud_folder_supplements_empty_loader_choices_without_overwriting_an_explicit_list(bool available, bool listed)
    {
        using var http = new HttpClient(new ImageRuntimeHandler((request, _) =>
        {
            var json = request.RequestUri!.AbsolutePath switch
            {
                "/api/user" => "{}",
                "/api/object_info" when listed => """{"LoraLoaderModelOnly":{"input":{"required":{"lora_name":[["from-node.safetensors"]]}}}}""",
                "/api/object_info" => """{"LoraLoaderModelOnly":{"input":{"required":{"lora_name":[[]]}}}}""",
                "/api/experiment/models/loras" when available => """[{"name":"style.safetensors","pathIndex":0}]""",
                "/api/experiment/models/loras" when !listed => "[]",
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }));
        using var client = new ComfyClient(ComfyServerAddress.Cloud, http, () => "test");
        var (_, capabilities) = await client.TestConnectionAsync(Token);
        var files = capabilities.ModelChoices.GetValueOrDefault("LoraLoaderModelOnly.lora_name") ?? [];
        Assert.Equal(available, files.Contains("style.safetensors"));
        Assert.Equal(listed, files.Contains("from-node.safetensors"));
    }
}
