using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Dialogs;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class DirectApiProviderContractTests
{
    [Theory]
    [InlineData("OpenAI", "gpt-image-2", "https://api.openai.com/v1/images/generations")]
    [InlineData("Google Gemini", "gemini-nano-banana-3", "https://generativelanguage.googleapis.com/v1beta/interactions")]
    [InlineData("OpenRouter", "google/gemini-nano-banana-3", "https://openrouter.ai/api/v1/images")]
    [InlineData("BetterToken", "nano-banana-3", "https://bettertoken.ai/v1/images/generations")]
    [InlineData("Grok", "grok-imagine-image-2.0", "https://api.grok.com/v1/images/generations")]
    [InlineData("BytePlus ModelArk", "seedream-5-0-260128", "https://ark.ap-southeast.bytepluses.com/api/v3/images/generations")]
    [InlineData("AI/ML API", "flux/schnell", "https://api.aimlapi.com/v1/images/generations")]
    [InlineData("Recraft", "recraftv4_1", "https://external.api.recraft.ai/v1/images/generations")]
    [InlineData("DeepInfra", "black-forest-labs/FLUX-1-schnell", "https://api.deepinfra.com/v1/openai/images/generations")]
    [InlineData("SiliconFlow", "black-forest-labs/FLUX.1-schnell", "https://api.siliconflow.cn/v1/images/generations")]
    [InlineData("Selectel AI Router", "fixture/image-model", "https://api.selectel.ru/aig/v1/images/generations")]
    [InlineData("Polza AI", "openai/gpt-image-2", "https://polza.ai/api/v2/images/generations")]
    [InlineData("ProxyAPI", "qwen/qwen-image-3", "https://api.proxyapi.ru/v1/images/generations")]
    [InlineData("VseGPT", "dall-e-3", "https://api.vsegpt.ru/v1/images/generations")]
    [InlineData("Yandex AI Studio", "art://fixture-folder/aliceai-image-art-3.0", "https://ai.api.cloud.yandex.net/v1/images/generations")]
    public async Task Named_presets_send_the_image_contract_and_decode_a_fixture(string service, string model, string endpoint)
    {
        var preset = Assert.Single(ImageApiProviders.Services, item => item.Name == service);
        var api = DirectImageApi.Parse(preset.Address, preset.Provider);
        var png = SamplePng();
        var base64 = Convert.ToBase64String(png);
        bool gemini = preset.Provider == ImageApiProvider.Gemini;
        bool project = service == "Yandex AI Studio";
        var imageUrl = service switch
        {
            "AI/ML API" => "https://cdn.aimlapi.com/eagle/files/fixture.png",
            "SiliconFlow" => "https://api.siliconflow.cn/v1/fixture.png",
            _ => null
        };
        var requests = new List<HttpMethod>();
        using var client = new HttpClient(new Stub(async (http, token) =>
        {
            requests.Add(http.Method);
            if (http.Method == HttpMethod.Get)
            {
                Assert.Equal(imageUrl, http.RequestUri!.AbsoluteUri);
                Assert.Null(http.Headers.Authorization);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) };
            }
            Assert.Equal(HttpMethod.Post, http.Method);
            Assert.Equal(endpoint, http.RequestUri!.AbsoluteUri);
            if (gemini)
            {
                Assert.Equal("fixture-only", Assert.Single(http.Headers.GetValues("x-goog-api-key")));
                Assert.Null(http.Headers.Authorization);
            }
            else
            {
                Assert.Equal(project ? "Api-Key" : "Bearer", http.Headers.Authorization!.Scheme);
                Assert.Equal("fixture-only", http.Headers.Authorization.Parameter);
                if (project) Assert.Equal("fixture-folder", Assert.Single(http.Headers.GetValues("OpenAI-Project")));
            }
            using var body = JsonDocument.Parse(await http.Content!.ReadAsStringAsync(token));
            var root = body.RootElement;
            Assert.Equal(model, root.GetProperty("model").GetString());
            if (!gemini) Assert.Equal("A sample", root.GetProperty("prompt").GetString());
            if (service is "Grok" or "BetterToken" or "Recraft" or "BytePlus ModelArk")
                Assert.Equal("b64_json", root.GetProperty("response_format").GetString());
            var response = gemini
                ? $$"""{"steps":[{"type":"model_output","content":[{"type":"image","mime_type":"image/png","data":"{{base64}}"}]}]}"""
                : imageUrl != null ? $$"""{"images":[{"url":"{{imageUrl}}"}]}"""
                : $$"""{"data":[{"b64_json":"{{base64}}"}]}""";
            return Json(response);
        }));
        var cancel = TestContext.Current.CancellationToken;
        if (gemini)
        {
            using var result = await GeminiImageApi.SendAsync(api.CredentialEndpoint, "fixture-only", model,
                AiTaskKind.GenerateImage, "A sample", 1024, 1024, null, null, cancel, transport: client);
            using var image = result.TakeFirst();
            Assert.Equal(SKColors.Blue, image.GetPixel(0, 0));
        }
        else
        {
            using var image = await api.GenerateAsync("fixture-only", model, "A sample", 1024, 1024, null, cancel,
                advertised: ImageApiProviders.Describe(api, model), transport: client);
            Assert.Equal(SKColors.Blue, image.GetPixel(0, 0));
        }
        Assert.Equal(imageUrl == null ? [HttpMethod.Post] : [HttpMethod.Post, HttpMethod.Get], requests.ToArray());
    }

    [Fact]
    public async Task Large_catalog_keeps_unknown_ids_and_recommends_only_a_small_supported_set()
    {
        var catalog = new JsonArray();
        for (int i = 0; i < 300; i++) catalog.Add(new JsonObject { ["id"] = $"unknown-{i:D3}" });
        catalog.Add(JsonNode.Parse("""{"id":"custom-image","output_modalities":["image"]}"""));
        catalog.Add(JsonNode.Parse("""{"id":"custom-text","output_modalities":["text"]}"""));
        using var client = new HttpClient(new Stub((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://gateway.test/team/v3/models", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(Json(new JsonObject { ["data"] = catalog }.ToJsonString()));
        }));
        var api = DirectImageApi.Parse("https://gateway.test/team/v3/images/edits");
        var found = await ImageApiCatalog.ReadAsync(api, "fixture-only", TestContext.Current.CancellationToken, client, includeUnknown: true);
        Assert.Equal(302, found.Length);
        Assert.Null(found[0].ProducesImages);
        var engines = new EngineCatalog(Path.Combine(AppContext.BaseDirectory, "ai", "engines"));
        Assert.Equal("custom-image", Assert.Single(ImageApiModelPicker.Recommend(found, api.Provider, engines)).Id);
    }

    [Fact]
    public async Task Parameter_schema_applies_typed_allowed_values_and_rejects_out_of_range_or_reserved_values()
    {
        using var descriptor = JsonDocument.Parse("""
            {"parameter_schema":{"properties":{
                "seed":{"type":"integer","minimum":1,"maximum":500},
                "strength":{"type":"number","minimum":0,"maximum":1,"multipleOf":0.05},
                "guidance_scale":{"type":"number","maximum":25},
                "steps":{"type":"integer","minimum":5,"maximum":100,"default":20},
                "negative_prompt":{"type":"string"},
                "sampler":{"type":"string","enum":["euler","dpm"]},
                "watermark":{"type":"boolean"},
                "upscale_factor":{"type":"integer","enum":[2,4],"operations":["upscale"]},
                "model":{"type":"string"},"url":{"type":"string"},"api_key":{"type":"string"},
                "parameters":{"properties":{"creativity":{"type":"number","minimum":0,"maximum":1}}}
            }}}
            """);
        var options = ImageApiOptions.Read(descriptor.RootElement);
        var settings = new Dictionary<string, object?>
        {
            [ImageApiFields.Setting] = new Dictionary<string, string>
            {
                ["seed"] = "42", ["strength"] = "0.45", ["guidance_scale"] = "8.5", ["steps"] = "110",
                ["negative_prompt"] = "clouds", ["sampler"] = "dpm", ["watermark"] = "false",
                ["creativity"] = "0.2", ["upscale_factor"] = "4", ["model"] = "other-model",
                ["url"] = "https://example.invalid", ["api_key"] = "ignored"
            }
        };
        var api = DirectImageApi.Parse("https://gateway.test/design/v3");
        using var request = api.CreateBody("exact-id", "A sample", 1024, 1024, null, settings, options);
        using var json = JsonDocument.Parse(await request.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var body = json.RootElement;
        Assert.Equal("exact-id", body.GetProperty("model").GetString());
        Assert.Equal(42, body.GetProperty("seed").GetInt32());
        Assert.Equal(0.45m, body.GetProperty("strength").GetDecimal());
        Assert.Equal(8.5m, body.GetProperty("guidance_scale").GetDecimal());
        Assert.Equal("clouds", body.GetProperty("negative_prompt").GetString());
        Assert.Equal("dpm", body.GetProperty("sampler").GetString());
        Assert.False(body.GetProperty("watermark").GetBoolean());
        Assert.Equal(0.2m, body.GetProperty("parameters").GetProperty("creativity").GetDecimal());
        foreach (var field in new[] { "url", "api_key", "upscale_factor", "steps" }) Assert.False(body.TryGetProperty(field, out _));
        Assert.Equal("20", ImageApiFields.Read(options).Single(field => field.Name == "steps").Default);
    }

    [Fact]
    public void Legacy_unix_key_stays_readable_when_locked_and_moves_only_after_secure_write()
    {
        var directory = Directory.CreateTempSubdirectory("layka-test-keyring-");
        var legacy = Path.Combine(directory.FullName, "fixture");
        try
        {
            File.WriteAllText(legacy, "legacy fixture");
            Assert.Equal("legacy fixture", UserApiKeys.ReadAndMigrateUnix(legacy, () => throw new ApiKeyringUnavailableException(),
                _ => throw new InvalidOperationException("The write should not be attempted.")));
            Assert.Equal("legacy fixture", UserApiKeys.ReadAndMigrateUnix(legacy, () => null, _ => throw new ApiKeyringUnavailableException()));
            Assert.True(File.Exists(legacy));
            string? secured = null;
            Assert.Equal("legacy fixture", UserApiKeys.ReadAndMigrateUnix(legacy, () => null, value => secured = value));
            Assert.False(File.Exists(legacy));
            Assert.Equal("legacy fixture", UserApiKeys.ReadAndMigrateUnix(legacy, () => secured,
                _ => throw new InvalidOperationException("Migration already completed.")));
        }
        finally
        {
            File.Delete(legacy);
            directory.Delete();
        }
    }

    private static byte[] SamplePng()
    {
        using var image = new SKBitmap(2, 2);
        image.Erase(SKColors.Blue);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static HttpResponseMessage Json(string value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
