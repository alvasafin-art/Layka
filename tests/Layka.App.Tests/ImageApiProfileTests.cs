using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Layka.AI;
using Layka.App.AI;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class ImageApiProfileTests
{
    [Theory]
    [InlineData("https://api.openai.com/v1/images", "OpenAiImages", "Images", "/v1/models")]
    [InlineData("https://tenant.example/v2/media", "OpenAiImages", "Images", "/v2/media/models")]
    [InlineData("https://tenant.example/v1/images", "OpenAiImages", "Images", "/v1/models")]
    [InlineData("https://openrouter.ai.example/api/v1/images", "OpenAiImages", "Images", "/api/v1/models")]
    [InlineData("https://tenant.example/api/v1/chat/completions", "OpenAiImages", "ImageChat", "/api/v1/models")]
    [InlineData("https://tenant.example/team/interactions", "Gemini", "GeminiInteractions", "/team/models")]
    [InlineData("https://tenant.example/a/v1beta/interactions", "Gemini", "GeminiInteractions", "/a/v1beta/models")]
    [InlineData("https://tenant.example/a/v1beta/models/m:generateContent", "Gemini", "GeminiContent", "/a/v1beta/models")]
    [InlineData("https://openrouter.ai/api/v1/images/models", "OpenRouter", "OpenRouterImages", "/api/v1/images/models")]
    [InlineData("https://polza.ai/api/v1/media", "Polza", "Polza", "/api/v1/models")]
    public void Url_classification_preserves_tenants_and_does_not_invent_brands(
        string url, string provider, string protocol, string catalog)
    {
        var api = DirectImageApi.Parse(url);
        Assert.Equal(provider, api.Provider.ToString());
        Assert.Equal(protocol, api.PreferredProtocol("custom").ToString());
        Assert.Equal(catalog, api.CatalogEndpoint.AbsolutePath);
        if (protocol == "ImageChat") Assert.Contains("Chat Completions", api.Protocol);
    }

    [Theory]
    [InlineData("https://api.openai.com/v1", false)]
    [InlineData("https://tenant.example/studio/v1", false)]
    [InlineData("https://tenant.example/studio/v1", true)]
    public void Same_catalog_preserves_credentials_models_and_assignments_across_restart(string address, bool legacy)
    {
        var original = new ImageApiConnection("studio", "Studio", address, ImageApiProvider.Automatic, Legacy: legacy);
        var endpoint = original.Api.CredentialEndpoint;
        var key = original.KeyTarget(endpoint);
        var scope = original.CatalogScope(endpoint);
        var updated = original.WithEndpoint(address + "/", ImageApiProvider.OpenAiImages);
        var saved = new Settings
        {
            ImageApiConnections = [updated],
            ImageOperationApiConnections = { [AiTaskKind.GenerateImage] = original.Id },
            ImageOperationRoutes = { [AiTaskKind.GenerateImage] = ImageGenerationRoute.DirectApi },
            ImageOperationApiModels = { [AiTaskKind.GenerateImage] = "my-image" },
            ImageApiCatalogs = { [scope] = new() { ["my-image"] = "My model" } }
        }.CopyPreferences();
        var generator = DirectImageGenerator.For(saved, AiTaskKind.GenerateImage);
        var actual = generator.Connection!;
        Assert.Equal(key, actual.KeyTarget(generator.Api.CredentialEndpoint));
        Assert.Equal(scope, generator.CatalogScope);
        Assert.Equal("My model", ImageOperationModels.ApiCatalog(saved, generator)[generator.Model]);
        Assert.False(actual.CanReuse("https://other.example/v1", actual.Provider));
        Assert.False(actual.CanReuse(address + "/other", actual.Provider));
        Assert.False(actual.CanReuse(address, ImageApiProvider.Gemini));
        Assert.Equal(original, actual.WithEndpoint(address, ImageApiProvider.Automatic));
    }

    [Theory]
    [InlineData("images", ImageApiProvider.OpenRouter)]
    [InlineData("media", ImageApiProvider.Polza)]
    public void Existing_gateway_aliases_migrate_once_without_rekeying(string path, ImageApiProvider expected)
    {
        var url = "https://tenant.example/api/v1/" + path;
        var old = new ImageApiConnection("existing", "Saved", url, ImageApiProvider.Automatic, ImageModelFamily.Basic);
        var json = JsonSerializer.Serialize(new { ImageApiConnections = new[] { old }, ImageGenerationApiUrl = url });
        var restored = Settings.FromJson(json).CopyPreferences();
        var connection = Assert.Single(restored.ImageApiConnections);
        Assert.Equal(expected, connection.Provider);
        Assert.Equal(expected, restored.ImageApiProvider);
        Assert.Equal(ImageModelFamily.Basic, connection.ModelFamily);
        var endpoint = DirectImageApi.Parse(url, expected).CredentialEndpoint;
        Assert.Equal(old.KeyTarget(endpoint), connection.KeyTarget(connection.Api.CredentialEndpoint));
        Assert.Equal(old.CatalogScope(endpoint), connection.CatalogScope(connection.Api.CredentialEndpoint));
        var legacy = Settings.FromJson(JsonSerializer.Serialize(new { ImageGenerationApiUrl = url, ImageGenerationApiModel = "fixture",
            ImageGenerationRoute = ImageGenerationRoute.DirectApi })).CopyPreferences();
        var generator = DirectImageGenerator.For(legacy, AiTaskKind.GenerateImage);
        Assert.Equal(expected, generator.Api.Provider);
        Assert.Equal($"direct-api-image:Automatic:{url}:fixture", generator.OptionsProfileId);
        var fresh = new Settings { ImageApiConnections = [old] }.CopyPreferences();
        Assert.Equal(ImageApiProvider.OpenAiImages, Assert.Single(fresh.ImageApiConnections).Api.Provider);
    }

    [Theory]
    [InlineData(ImageApiProtocol.Images, "Images")]
    [InlineData(ImageApiProtocol.ChatCompletions, "ImageChat")]
    [InlineData(ImageApiProtocol.GenerateContent, "GeminiContent")]
    public void Manual_protocol_is_persistent_and_cannot_override_server_denials(ImageApiProtocol preference, string wire)
    {
        const string model = "nano-banana-3";
        var profile = new ImageApiConnection("bt", "Studio", "https://bettertoken.ai/v1", ImageApiProvider.Automatic)
            { Protocol = preference };
        var connection = Assert.Single(new Settings { ImageApiConnections = [profile] }.CopyPreferences().ImageApiConnections);
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "", model).OnConnection(connection);
        Assert.Equal(wire, generator.Contract(AiTaskKind.GenerateImage)?.Protocol.ToString());
        Assert.Equal(preference == ImageApiProtocol.GenerateContent, generator.Contract(AiTaskKind.GenerateSvg) != null);
        Assert.Null(generator.Contract(AiTaskKind.Upscale));
        if (preference == ImageApiProtocol.ChatCompletions)
            Assert.Equal(["1K", "2K", "4K"], generator.OptionsForTask.ResolutionChoices);
        Assert.Null(DirectImageProtocols.Resolve(connection.Api, model, AiTaskKind.GenerateImage,
            new Dictionary<string, string[]> { [ImageApiCatalog.EndpointTypes] = [] }));
    }

    [Fact]
    public async Task Manual_interactions_uses_the_native_catalog_and_a_single_keyless_local_post()
    {
        var profile = new ImageApiConnection("local", "Local", "http://localhost:9988/proxy/v1beta", ImageApiProvider.Automatic)
            { Protocol = ImageApiProtocol.Interactions };
        Assert.Equal("/proxy/v1beta/models", profile.Api.CatalogEndpoint.AbsolutePath);
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "", "gemini-nano-banana-3")
            { Task = AiTaskKind.GenerateImage }.OnConnection(profile);
        using var image = Pixels.NewColor(4, 4);
        image.Erase(SKColors.Green);
        var data = Convert.ToBase64String(DirectImageEdit.EncodePng(image));
        var calls = 0;
        using var client = new HttpClient(new ImageRuntimeHandler((request, _) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/proxy/v1beta/interactions", request.RequestUri!.AbsolutePath);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("x-goog-api-key"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { status = "completed",
                    steps = new[] { new { type = "model_output", content = new[] { new { type = "image", data, mime_type = "image/png" } } } } })
            });
        }));
        using var result = await generator.GenerateAsync("green", 4, 4, TestContext.Current.CancellationToken, transport: client);
        Assert.Equal(SKColors.Green, result.GetPixel(0, 0));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Changing_service_does_not_carry_over_a_gateway_adapter_or_a_hidden_protocol()
    {
        var (provider, protocol) = ImageApiProviders.ForAddressEdit("https://custom.example/v1",
            "https://openrouter.ai/api/v1", ImageApiProvider.Gemini, ImageApiProtocol.Interactions);
        Assert.Equal(ImageApiProvider.OpenRouter, provider);
        Assert.Equal(ImageApiProtocol.Automatic, protocol);
        (provider, protocol) = ImageApiProviders.ForAddressEdit("https://openrouter.ai/api/v1",
            "https://tenant.example/v1", provider, protocol);
        Assert.Equal(ImageApiProvider.Automatic, provider);
        Assert.Equal(ImageApiProvider.OpenAiImages, DirectImageApi.Parse("https://tenant.example/v1", provider, protocol).Provider);
    }

    [Fact]
    public void Custom_edit_roles_are_explicit_and_cannot_override_unsupported_fields()
    {
        var api = DirectImageApi.Parse("https://custom.example/v1");
        var manual = new Dictionary<string, string[]> { [ImageApiCatalog.ConfiguredRoles] = ["upscale"] };
        Assert.Null(ImageModelCapabilities.Supports(api, "studio", manual, ImageModelRoles.Upscale));
        Assert.NotNull(DirectImageProtocols.Resolve(api, "studio", AiTaskKind.Upscale,
            ImageApiCatalog.ParametersFor(api, "studio", manual)));
        manual[DirectImageProtocols.Unsupported] = ["upscale_factor"];
        Assert.False(ImageModelCapabilities.Supports(api, "studio", manual, ImageModelRoles.Upscale));
        Assert.Null(DirectImageProtocols.Resolve(api, "studio", AiTaskKind.Upscale,
            ImageApiCatalog.ParametersFor(api, "studio", manual)));
    }

    [Fact]
    public void Deleted_models_are_not_reintroduced_from_an_assignment_in_a_named_connection()
    {
        var profile = new ImageApiConnection("studio", "Studio", "https://example.com/v1", ImageApiProvider.Automatic);
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "", "removed")
            { Task = AiTaskKind.GenerateImage }.OnConnection(profile);
        Assert.Empty(ImageOperationModels.DirectChoices(generator, [], "Studio", true));
        Assert.Single(ImageOperationModels.DirectChoices(generator.OnConnection(profile with { Legacy = true }), [], "Studio", true));
    }

    [Fact]
    public void A_chat_model_with_optional_size_can_run_at_the_server_default()
    {
        var api = DirectImageApi.Parse("https://custom.example/v1/chat/completions");
        using var request = api.CreateBody("fixture", "hello", 256, 256, null,
            advertised: new Dictionary<string, string[]> { ["size"] = ["1024x1024"] },
            protocol: api.PreferredProtocol("fixture"));
        Assert.IsType<JsonContent>(request);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8080/v1")]
    [InlineData("http://[::1]:8090/tenant/v1")]
    public async Task Loopback_works_without_placeholder_credentials(string url)
    {
        var profile = new ImageApiConnection("local", "Local", url, ImageApiProvider.Automatic);
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "", "fixture")
            { Task = AiTaskKind.GenerateImage }.OnConnection(profile);
        Assert.Null(generator.Availability(generator.Task));
        var calls = 0;
        using var image = Pixels.NewColor(4, 4);
        image.Erase(SKColors.Red);
        using var client = new HttpClient(new ImageRuntimeHandler((request, _) =>
        {
            Assert.True(request.RequestUri!.IsLoopback);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("x-goog-api-key"));
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.Method == HttpMethod.Get
                    ? JsonContent.Create(new { data = new[] { new { id = "fixture", type = "image" } } })
                    : JsonContent.Create(new { data = new[] { new { b64_json = Convert.ToBase64String(DirectImageEdit.EncodePng(image)) } } })
            });
        }));
        var token = TestContext.Current.CancellationToken;
        Assert.Single(await ImageApiCatalog.ReadAsync(profile.Api, null, token, client));
        using var result = await generator.GenerateAsync("red", 4, 4, token, transport: client);
        Assert.Equal(SKColors.Red, result.GetPixel(0, 0));
        var remote = generator.OnConnection(profile with { Address = "https://external.example/v1" });
        Assert.NotNull(remote.Availability(remote.Task));
        await Assert.ThrowsAsync<FormatException>(() => remote.GenerateAsync("red", 4, 4, token, transport: client));
        Assert.Equal(2, calls);
    }
}
