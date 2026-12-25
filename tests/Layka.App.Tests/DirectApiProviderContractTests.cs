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
    public async Task Named_presets_send_the_image_contract_and_decode_a_fixture(string service, string model, string endpoint)
    {
        var preset = Assert.Single(ImageApiProviders.Services, item => item.Name == service);
        var api = DirectImageApi.Parse(preset.Address, preset.Provider);
        var png = SamplePng();
        var base64 = Convert.ToBase64String(png);
        bool gemini = preset.Provider == ImageApiProvider.Gemini;
        var resultUrl = service is "AI/ML API" or "SiliconFlow" ? $"data:image/png;base64,{base64}" : null;
        var requests = new List<HttpMethod>();
        using var client = new HttpClient(new Stub(async (http, token) =>
        {
            requests.Add(http.Method);
            Assert.Equal(HttpMethod.Post, http.Method);
            Assert.Equal(endpoint, http.RequestUri!.AbsoluteUri);
            if (gemini)
            {
                Assert.Equal("fixture-only", Assert.Single(http.Headers.GetValues("x-goog-api-key")));
                Assert.Null(http.Headers.Authorization);
            }
            else
            {
                Assert.Equal("Bearer", http.Headers.Authorization!.Scheme);
                Assert.Equal("fixture-only", http.Headers.Authorization.Parameter);
            }
            using var body = JsonDocument.Parse(await http.Content!.ReadAsStringAsync(token));
            var root = body.RootElement;
            Assert.Equal(model, root.GetProperty("model").GetString());
            if (!gemini) Assert.Equal("A sample", root.GetProperty("prompt").GetString());
            if (service is "Grok" or "BetterToken" or "Recraft" or "BytePlus ModelArk" or "DeepInfra")
                Assert.Equal("b64_json", root.GetProperty("response_format").GetString());
            var response = gemini
                ? $$"""{"steps":[{"type":"model_output","content":[{"type":"image","mime_type":"image/png","data":"{{base64}}"}]}]}"""
                : resultUrl != null ? $$"""{"images":[{"url":"{{resultUrl}}"}]}"""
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
        Assert.Equal(HttpMethod.Post, Assert.Single(requests));
    }

    [Theory]
    [InlineData("https://api.proxyapi.ru/v1", "qwen/qwen-image-3")]
    [InlineData("https://api.vsegpt.ru/v1", "dall-e-3")]
    public async Task Saved_compatible_profiles_continue_sending_images_without_a_preset(string url, string model)
    {
        var api = DirectImageApi.Parse(url);
        var calls = 0;
        using var client = new HttpClient(new Stub(async (request, token) =>
        {
            Assert.Equal(1, ++calls);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(url + "/images/generations", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer fixture-only", request.Headers.Authorization!.ToString());
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal(model, body.RootElement.GetProperty("model").GetString());
            Assert.Equal("A sample", body.RootElement.GetProperty("prompt").GetString());
            return Json(JsonSerializer.Serialize(new { data = new[] { new { b64_json = Convert.ToBase64String(SamplePng()) } } }));
        }));
        using var image = await api.GenerateAsync("fixture-only", model, "A sample", 1024, 1024, null,
            TestContext.Current.CancellationToken, advertised: ImageApiProviders.Describe(api, model), transport: client);
        Assert.Equal(SKColors.Blue, image.GetPixel(0, 0));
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
        Assert.Equal("custom-image", Assert.Single(ImageApiModelPicker.Recommend(found, api, engines)).Id);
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
                ["seed"] = "42", ["strength"] = "0.45", ["guidance_scale"] = "8.5",
                ["negative_prompt"] = "clouds", ["sampler"] = "dpm", ["watermark"] = "false",
                ["creativity"] = "0.2"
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
        var steps = ImageApiFields.Read(options).Single(field => field.Name == "steps");
        Assert.Equal("20", steps.Default);
        Assert.Null(steps.Value("110"));
        Assert.DoesNotContain(ImageApiFields.Read(options), field => field.Name is "model" or "url" or "api_key");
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

    [Fact]
    public void Presets_offer_documented_seedream_sizes_and_keep_older_openai_ids_manual()
    {
        var ark = DirectImageApi.Parse("https://ark.ap-southeast.bytepluses.com/api/v3");
        Assert.Equal(["1K", "1.5K", "2K"], ImageApiProviders.Describe(ark, "dola-seedream-5-0-pro-260628")!["size"]);
        Assert.Equal(["2K", "3K", "4K"], ImageApiProviders.Describe(ark, "seedream-5-0-lite-260128")!["size"]);
        var openAi = DirectImageApi.Parse("https://api.openai.com/v1");
        foreach (var model in new[] { "gpt-image-1", "gpt-image-1-mini", "gpt-image-1.5" })
        {
            Assert.Null(ImageApiProviders.Describe(openAi, model));
            Assert.Equal(DirectImageProtocol.Images, openAi.PreferredProtocol(model));
        }
    }

    [Fact]
    public async Task Catalog_normalizes_keys_and_keeps_the_missing_catalog_diagnostic()
    {
        var api = DirectImageApi.Parse("https://gateway.test/v1");
        var requests = 0;
        using var client = new HttpClient(new Stub((request, _) =>
        {
            requests++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("fixture-key", request.Headers.Authorization?.Parameter);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal(api.CatalogEndpoint, request.RequestUri);
            return Task.FromResult(Json("""{"data":[]}"""));
        }));
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<FormatException>(() => ImageApiCatalog.ReadAsync(api, "fixture\r\n-key", token, client));
        Assert.Equal(0, requests);
        await ImageApiCatalog.ReadAsync(api, " \r\nfixture-key\t ", token, client);
        Assert.Equal(1, requests);

        using var noCatalog = new HttpClient(new Stub((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ImageApiCatalog.ReadAsync(api, "fixture-key", token, noCatalog));
        Assert.Equal("This API has no model catalog. Add a model by ID.", missing.Message);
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
