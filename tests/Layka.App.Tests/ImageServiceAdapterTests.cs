using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Dialogs;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class ImageServiceAdapterTests
{
    private static byte[] Png()
    {
        using var bitmap = Pixels.NewColor(4, 4);
        bitmap.Erase(SKColors.Red);
        return DirectImageEdit.EncodePng(bitmap);
    }

    private static HttpResponseMessage Json(object data) => new(HttpStatusCode.OK) { Content = JsonContent.Create(data) };

    [Theory]
    [InlineData("https://queue.fal.run", "fal-ai/flux/schnell", "/fal-ai/flux/schnell", "Authorization", "Key test", 3)]
    [InlineData("https://api.replicate.com/v1", "black-forest-labs/flux-schnell", "/v1/models/black-forest-labs/flux-schnell/predictions", "Authorization", "Bearer test", 2)]
    [InlineData("https://api.stability.ai/v2beta", "stable-image/generate/core", "/v2beta/stable-image/generate/core", "Authorization", "Bearer test", 1)]
    [InlineData("https://api.bfl.ai/v1", "flux-2-pro-preview", "/v1/flux-2-pro-preview", "x-key", "test", 2)]
    [InlineData("https://api.ideogram.ai/v2", "ideogram-4-5", "/v2/image/generate/ideogram-4-5", "Api-Key", "test", 1)]
    [InlineData("https://api.fireworks.ai/inference/v1", "flux-kontext-pro", "/inference/v1/workflows/accounts/fireworks/models/flux-kontext-pro", "Authorization", "Bearer test", 2)]
    [InlineData("https://ai.api.cloud.yandex.net/v1", "art://folder/aliceai-image-art-3.0", "/v1/images/generations", "Authorization", "Api-Key test", 1)]
    [InlineData("https://ai.api.cloud.yandex.net/foundationModels/v1", "art://folder/yandex-art/latest", "/foundationModels/v1/imageGenerationAsync", "Authorization", "Api-Key test", 2)]
    [InlineData("https://api.cloudflare.com/client/v4/accounts/abc/ai/run", "@cf/black-forest-labs/flux-1-schnell", "/client/v4/accounts/abc/ai/run/@cf/black-forest-labs/flux-1-schnell", "Authorization", "Bearer test", 1)]
    public async Task Native_service_creates_one_job_and_decodes_the_documented_response(
        string address, string model, string path, string header, string credential, int count)
    {
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", address, model) { Task = AiTaskKind.GenerateImage };
        Assert.Equal(DirectImageProtocol.Service, generator.Contract(generator.Task)?.Protocol);
        var png = Png();
        var url = DirectImageApi.DataUrl(png);
        var image = Convert.ToBase64String(png);
        var calls = 0;
        using var client = new HttpClient(new ImageRuntimeHandler(async (request, token) =>
        {
            Assert.Equal(credential, Assert.Single(request.Headers.GetValues(header)));
            var endpoint = request.RequestUri!;
            if (++calls == 1)
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal(new Uri(address).IdnHost, endpoint.IdnHost);
                Assert.Equal(path, endpoint.PathAndQuery);
                var body = await request.Content!.ReadAsStringAsync(token);
                if (endpoint.Host == "api.stability.ai")
                {
                    Assert.Equal("multipart/form-data", request.Content.Headers.ContentType!.MediaType);
                    Assert.Contains("landscape", body);
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) };
                }
                using var data = JsonDocument.Parse(body);
                var row = data.RootElement;
                if (endpoint.Host == "api.replicate.com") row = row.GetProperty("input");
                if (endpoint.Host == "ai.api.cloud.yandex.net" && path == "/v1/images/generations")
                {
                    Assert.Equal("folder", Assert.Single(request.Headers.GetValues("OpenAI-Project")));
                    Assert.Equal(model, row.GetProperty("model").GetString());
                    return Json(new { data = new[] { new { b64_json = image } } });
                }
                if (endpoint.Host == "ai.api.cloud.yandex.net")
                {
                    Assert.Equal(model, row.GetProperty("modelUri").GetString());
                    Assert.Equal("landscape", row.GetProperty("messages")[0].GetProperty("text").GetString());
                }
                else Assert.Equal("landscape", row.GetProperty("prompt").GetString());
                return endpoint.Host switch
                {
                    "queue.fal.run" or "api.fireworks.ai" => Json(new { request_id = "job-1" }),
                    "api.replicate.com" => Json(new { id = "job-1", status = "starting", urls = new { get = "https://example.org" } }),
                    "api.bfl.ai" => Json(new { id = "job-1", polling_url = "https://api.eu1.bfl.ai/v1/get_result?id=job-1" }),
                    "api.cloudflare.com" => Json(new { result = new { image } }),
                    "api.ideogram.ai" => Json(new { data = new[] { new { url } } }),
                    "ai.api.cloud.yandex.net" => Json(new { id = "job-1", done = false }),
                    _ => throw new InvalidOperationException()
                };
            }
            Assert.True(calls <= count);
            if (endpoint.Host == "api.fireworks.ai")
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal("job-1", json.RootElement.GetProperty("id").GetString());
            }
            else Assert.Equal(HttpMethod.Get, request.Method);
            return endpoint.AbsoluteUri switch
            {
                "https://queue.fal.run/fal-ai/flux/requests/job-1/status" => Json(new { status = "COMPLETED" }),
                "https://queue.fal.run/fal-ai/flux/requests/job-1" => Json(new { images = new[] { new { url } } }),
                "https://api.replicate.com/v1/predictions/job-1" => Json(new { status = "succeeded", output = new[] { url } }),
                "https://operation.api.cloud.yandex.net/operations/job-1" => Json(new { done = true, response = new { image } }),
                "https://api.eu1.bfl.ai/v1/get_result?id=job-1" or
                "https://api.fireworks.ai/inference/v1/workflows/accounts/fireworks/models/flux-kontext-pro/get_result"
                    => Json(new { status = "Ready", result = new { sample = url } }),
                _ => throw new InvalidOperationException(endpoint.AbsoluteUri)
            };
        }));
        var ct = TestContext.Current.CancellationToken;
        var examples = await ImageApiCatalog.ReadAsync(generator.Api, "test", ct, client);
        Assert.DoesNotContain(examples, m => m.Parameters!.ContainsKey(ImageApiCatalog.Discovered));
        Assert.Equal(0, calls);
        using var result = await generator.GenerateAsync("landscape", 1024, 1024, ct, draftKey: "test", transport: client);
        Assert.Equal(SKColors.Red, result.GetPixel(0, 0));
        Assert.Equal(count, calls);
    }

    [Theory]
    [InlineData("https://api.bfl.ai.invalid/v1/get_result?id=1")]
    [InlineData("https://api.bfl.ai/v1/get_result?id=2")]
    [InlineData("https://api.bfl.ai:8080/v1/get_result?id=1")]
    [InlineData("https://api.bfl.ai/v1/flux-2-pro-preview")]
    public async Task Unsafe_job_result_never_receives_a_key_or_repeats_generation(string url)
    {
        int calls = 0;
        using var http = new HttpClient(new ImageRuntimeHandler((_, _) =>
        {
            Assert.Equal(1, ++calls);
            return Task.FromResult(Json(new { id = "1", polling_url = url }));
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageApi.Parse("https://api.bfl.ai/v1")
            .GenerateAsync("test", "flux-2-pro-preview", "x", 512, 512, null, TestContext.Current.CancellationToken, transport: http));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("https://external.api.recraft.ai/v1", "recraftv4_1_vector", false)]
    [InlineData("https://ark.ap-southeast.bytepluses.com/api/v3", "seedream-5-0-lite-260128", true)]
    public async Task Optional_catalog_offers_documented_examples_only_on_missing_endpoint(string address, string model, bool edit)
    {
        var api = DirectImageApi.Parse(address);
        var status = HttpStatusCode.NotFound;
        using var client = new HttpClient(new ImageRuntimeHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(new HttpResponseMessage(status));
        }));
        var token = TestContext.Current.CancellationToken;
        var examples = await ImageApiCatalog.DiscoverAsync(api, "test", token, client);
        Assert.False(examples.FromCatalog);
        var sample = Assert.Single(examples.Models, m => m.Id == model);
        Assert.Equal(edit, sample.AcceptsImages);
        Assert.False(sample.Parameters!.ContainsKey(ImageApiCatalog.Discovered));
        foreach (var code in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests, HttpStatusCode.BadGateway })
        {
            status = code;
            await Assert.ThrowsAsync<InvalidOperationException>(() => ImageApiCatalog.DiscoverAsync(api, "test", token, client));
        }
    }

    [Fact]
    public void Unknown_but_compatible_models_can_be_selected_without_claiming_support()
    {
        var api = DirectImageApi.Parse("http://127.0.0.1:8123/v1");
        var fields = new Dictionary<string, string[]> { [ImageApiCatalog.Discovered] = ["true"] };
        var model = new ImageApiCatalog.Model("local", "Local", null, fields, null);
        Assert.Equal(ImageModelRoles.None, ImageModelCapabilities.Confirmed(api, model));
        Assert.Equal(ImageModelRoles.Generate, ImageModelCapabilities.Defaults(api, model.Id, fields, manual: false));
        fields[ImageApiCatalog.ImageOutput] = ["false"];
        Assert.Equal(ImageModelRoles.None, ImageModelCapabilities.Defaults(api, model.Id, fields, manual: false));
        Assert.Equal(ImageModelRoles.None, ImageModelCapabilities.Available(api, model.Id, fields, ImageModelRoles.Generate));
    }

    [Fact]
    public void Provider_hosts_methods_and_credentials_are_scoped()
    {
        const string azure = "https://tenant.openai.azure.com/openai/deployments/img/images/generations?api-version=2025-04-01-preview";
        var api = DirectImageApi.Parse(azure);
        using var request = new HttpRequestMessage(HttpMethod.Post, api.Endpoint(false));
        DirectImageHttp.Authorize(request, "secret");
        Assert.Equal(azure, request.RequestUri!.AbsoluteUri);
        Assert.Equal("secret", Assert.Single(request.Headers.GetValues("api-key")));
        Assert.Null(request.Headers.Authorization);
        Assert.Throws<FormatException>(() => DirectImageApi.Parse(azure + "&token=abc"));
        Assert.Throws<FormatException>(() => DirectImageApi.Parse(azure.Replace("azure.com", "azure.com.example.org")));
        const string project = "https://us-central1-aiplatform.googleapis.com/v1/projects/demo/locations/us-central1/publishers/google";
        var vertex = DirectImageApi.Parse(project);
        Assert.Equal(DirectImageProtocol.GeminiContent, vertex.RequiredProtocol);
        using var content = new HttpRequestMessage(HttpMethod.Post, vertex.GeminiContentEndpoint("model"));
        DirectImageHttp.Authorize(content, "token", gemini: true);
        Assert.Equal(project + "/models/model:generateContent", content.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer token", content.Headers.Authorization!.ToString());
        Assert.False(content.Headers.Contains("x-goog-api-key"));
        const string together = "https://api.together.ai/v1/deployment-request/flux2-openai/v1";
        Assert.Equal(together + "/images/generations", DirectImageApi.Parse(together).Endpoint(false).AbsoluteUri);
        Assert.Null(DirectImageApi.Parse("https://queue.fal.run.example.com").Adapter);
        Assert.Null(DirectImageApi.Parse("https://api.bfl.ai/v1/custom").Adapter);
        foreach (var id in new[] { "a/../b", "a/b?x=y", "a/b#foo", "//example.org/x", "a/%2f" })
            Assert.Null(DirectImageProtocols.Resolve(DirectImageApi.Parse("https://queue.fal.run"), id, AiTaskKind.GenerateImage, null));
    }
}
