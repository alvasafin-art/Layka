using System.Net;
using System.Text.Json;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Dialogs;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class ImageCatalogContractTests
{
    private static async Task<ImageApiCatalog.Model[]> Load(DirectImageApi api, params string[] pages)
    {
        var count = 0;
        using var client = new HttpClient(new ImageRuntimeHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(api.CatalogEndpoint.AbsolutePath, request.RequestUri!.AbsolutePath);
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(pages[count++]) });
        }));
        var rows = await ImageApiCatalog.ReadAsync(api, null, TestContext.Current.CancellationToken, client, includeUnknown: true);
        Assert.Equal(pages.Length, count);
        return rows;
    }

    [Theory]
    [InlineData("https://openrouter.ai/api/v1")]
    [InlineData("https://polza.ai/api/v1")]
    [InlineData("https://api.deepinfra.com/v1/openai")]
    [InlineData("https://api.aimlapi.com/v1")]
    [InlineData("https://api.vsegpt.ru/v1")]
    public async Task Real_catalogs_expose_the_declared_operations_without_promoting_text_models(string url)
    {
        var api = DirectImageApi.Parse(url);
        var path = Path.Combine(AppContext.BaseDirectory, "ImageCatalogFixtures", api.Host + ".json");
        var raw = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        using var json = JsonDocument.Parse(raw);
        var original = json.RootElement.GetProperty("data").EnumerateArray().ToLookup(row => row.GetProperty("id").GetString()!);
        var models = await Load(api, raw);
        Assert.Equal(original.Select(rows => rows.Key), models.Select(m => m.Id));
        var byId = models.ToDictionary(m => m.Id);
        // Optional replay of the unmodified HTTP bodies. Compare all IDs, including
        // text-only and unknown rows, not just the expected generation counts.
        if (Environment.GetEnvironmentVariable("LAYKA_PUBLIC_IMAGE_CATALOGS") is { Length: > 0 } directory)
        {
            var response = await File.ReadAllTextAsync(Path.Combine(directory, api.Host + ".json"),
                TestContext.Current.CancellationToken);
            var originals = await Load(api, response);
            // The provider can reorder its list between downloads. Verify the
            // reader's order against each response, and compare capabilities by ID.
            using var source = JsonDocument.Parse(response);
            var expectedOrder = source.RootElement.GetProperty("data").EnumerateArray()
                .Select(row => row.GetProperty("id").GetString()!).Distinct(StringComparer.Ordinal);
            Assert.Equal(expectedOrder, originals.Select(m => m.Id));
            Assert.Equal(byId.Keys.Order(StringComparer.Ordinal), originals.Select(m => m.Id).Order(StringComparer.Ordinal));
            foreach (var full in originals)
            {
                var snapshot = byId[full.Id];
                Assert.Equal(full.ProducesImages, snapshot.ProducesImages);
                Assert.Equal(full.AcceptsImages, snapshot.AcceptsImages);
                Assert.Equal(ImageModelCapabilities.Confirmed(api, full), ImageModelCapabilities.Confirmed(api, snapshot));
                Assert.Equal(ImageModelCapabilities.Suggested(api, full), ImageModelCapabilities.Suggested(api, snapshot));
            }
        }
        var engines = new EngineCatalog(Path.Combine(AppContext.BaseDirectory, "ai", "engines"));
        var recommended = ImageApiModelPicker.Recommend(models, api, engines);
        Assert.NotEmpty(recommended);
        Assert.All(recommended, item => Assert.True(item.ProducesImages));
        Assert.Equal(original.Count, models.Length);
        foreach (var rows in original)
        {
            var model = byId[rows.Key];
            var roles = ImageModelCapabilities.Confirmed(api, model);
            var row = rows.First();
            switch (api.Host)
            {
                case "openrouter.ai":
                    Assert.True(model.ProducesImages);
                    Assert.Equal(row.GetProperty("architecture").GetProperty("input_modalities").EnumerateArray()
                        .Any(value => value.GetString() == "image"), model.AcceptsImages);
                    Assert.NotEqual(ImageModelRoles.None, roles);
                    break;
                case "polza.ai" when row.GetProperty("type").GetString() == "image":
                    Assert.True(roles.HasFlag(ImageModelRoles.Generate), model.Id);
                    Assert.Equal(DirectImageProtocol.Polza, DirectImageProtocols.Resolve(api, model.Id,
                        AiTaskKind.GenerateImage, model.Parameters)?.Protocol);
                    break;
                case "api.aimlapi.com":
                    var types = rows.Select(r => r.GetProperty("type").GetString()).ToArray();
                    Assert.Equal(types.Contains("openai/image-generations"), roles.HasFlag(ImageModelRoles.Generate));
                    Assert.Equal(types.Contains("openai/image-editing"), roles.HasFlag(ImageModelRoles.Edit));
                    break;
                case "api.deepinfra.com":
                    var tagged = row.TryGetProperty("metadata", out var meta) && meta.TryGetProperty("tags", out var tags) &&
                        tags.ValueKind == JsonValueKind.Array && tags.EnumerateArray().Any(value => value.GetString() == "image-gen");
                    Assert.Equal(tagged, roles.HasFlag(ImageModelRoles.Generate));
                    break;
            }
        }
        if (api.Host == "api.vsegpt.ru")
        {
            Assert.DoesNotContain(recommended, m => m.Inferred);
            Assert.Equal(ImageModelRoles.None, ImageModelCapabilities.Confirmed(api, byId["img2img-recraft/v3-upscale-crisp"]));
            Assert.Equal(ImageModelRoles.Edit, ImageModelCapabilities.Suggested(api, byId["img2img-openai/gpt-image-2-edit-multi"]));
            Assert.Equal(ImageModelRoles.Generate, ImageModelCapabilities.Suggested(api, byId["img-openai/gpt-image-2"]));
            Assert.Equal(ImageModelRoles.Generate, ImageModelCapabilities.Confirmed(api, byId["openai/dall-e-3"]));
        }
    }

    [Theory]
    [InlineData("https://openrouter.ai/api/v1")]
    [InlineData("https://polza.ai/api/v1")]
    [InlineData("https://api.deepinfra.com/v1/openai")]
    [InlineData("https://api.aimlapi.com/v1")]
    [InlineData("https://api.vsegpt.ru/v1")]
    public async Task Selected_catalog_roles_survive_settings_and_produce_a_request_for_each_operation(string url)
    {
        var connection = new ImageApiConnection("replay", "Studio", url, ImageApiProvider.Automatic);
        var api = connection.Api;
        var scope = connection.CatalogScope(api.CredentialEndpoint);
        var rows = await Load(api, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,
            "ImageCatalogFixtures", api.Host + ".json"), TestContext.Current.CancellationToken));
        var selected = rows.Select(model => (model, roles: ImageModelCapabilities.Suggested(api, model)))
            .Where(pair => pair.roles != ImageModelRoles.None).ToArray();
        Assert.NotEmpty(selected);
        var settings = new Settings { ImageApiConnections = [connection], ImageApiConnectionsConfigured = true };
        settings.ImageApiCatalogs[scope] = selected.ToDictionary(item => item.model.Id, item => item.model.Name);
        settings.ImageApiParameters[scope] = selected.ToDictionary(item => item.model.Id,
            item => new Dictionary<string, string[]>(item.model.Parameters!)
            {
                [ImageApiCatalog.ConfiguredRoles] = ImageModelCapabilities.WriteRoles(item.roles)
            });
        var restored = Settings.FromJson(JsonSerializer.Serialize(settings));
        var template = DirectImageGenerator.From(restored).OnConnection(Assert.Single(restored.ImageApiConnections))
            with { Route = ImageGenerationRoute.DirectApi };
        using var bitmap = Pixels.NewColor(8, 8);
        var png = DirectImageEdit.EncodePng(bitmap);
        foreach (var (model, roles) in selected)
        {
            var direct = template with { ApiModel = model.Id };
            Assert.Equal(scope, direct.CatalogScope);
            Assert.Equal(roles, ImageModelCapabilities.ReadRoles(direct.AdvertisedParameters![ImageApiCatalog.ConfiguredRoles]));
            foreach (var (role, _, _) in ImageModelCapabilities.RoleFields.Where(field => roles.HasFlag(field.Role)))
            {
                var task = role switch
                {
                    ImageModelRoles.Edit => AiTaskKind.ImageEdit,
                    ImageModelRoles.Cutout => AiTaskKind.ObjectSelection,
                    ImageModelRoles.Upscale => AiTaskKind.Upscale,
                    _ when direct.Contract(AiTaskKind.GenerateImage) == null => AiTaskKind.GenerateSvg,
                    _ => AiTaskKind.GenerateImage
                };
                var needImage = role != ImageModelRoles.Generate || model.Parameters!.ContainsKey("reference_min");
                if (task == AiTaskKind.GenerateSvg)
                    Assert.Contains("SVG", ImageApiModelPicker.Capabilities(api, model.Id, model.Parameters, roles));
                var contract = direct.Contract(task, task == AiTaskKind.GenerateSvg && needImage);
                Assert.True(contract != null, $"{model.Id} / {task}");
                using var request = api.CreateBody(model.Id, "sample", 1024, 1024, needImage ? new([png]) : null,
                    advertised: direct.AdvertisedParameters, protocol: contract.Protocol, operation: task);
                if (request is MultipartFormDataContent form)
                {
                    Assert.Contains(form, part => part.Headers.ContentDisposition?.Name?.Trim('"') == "image");
                    continue;
                }
                using var json = JsonDocument.Parse(await request.ReadAsStringAsync(TestContext.Current.CancellationToken));
                Assert.Equal(model.Id, json.RootElement.GetProperty("model").GetString());
                if (needImage)
                {
                    var root = json.RootElement;
                    var source = api.Provider == ImageApiProvider.Polza
                        ? root.GetProperty("input").GetProperty("images")[0].GetProperty("data")
                        : root.GetProperty("input_references")[0].GetProperty("image_url").GetProperty("url");
                    Assert.Equal(DirectImageApi.DataUrl(png), source.GetString());
                }
            }
        }
    }

    [Fact]
    public async Task Published_input_limits_are_enforced_and_empty_modality_metadata_cannot_hide_a_valid_image_parameter()
    {
        var polza = DirectImageApi.Parse("https://polza.ai/api/v1");
        var rows = await Load(polza, await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "ImageCatalogFixtures", "polza.ai.json"), TestContext.Current.CancellationToken));
        var image = rows.Single(item => item.Id == "openai/gpt-image-2.5-flare");
        Assert.True(image.AcceptsImages);
        Assert.Equal(["16"], image.Parameters!["reference_limit"]);
        Assert.False(rows.Single(item => item.Id == "tongyi-mai/z-image").AcceptsImages);
        Assert.Contains("8K", rows.Single(item => item.Id == "google/gemini-nano-banana-3").Parameters!["image_resolution"]);
        var partial = Assert.Single(await Load(polza, """
            {"data":[{"id":"new","type":"image","endpoints":["/api/v1/media"],"image_input":false,
               "architecture":{"input_modalities":[]},"parameters":{"images":{"min":0,"max":3}}}]}
            """));
        Assert.False(partial.AcceptsImages);
        Assert.Null(DirectImageProtocols.Resolve(polza, partial.Id, AiTaskKind.ImageEdit, partial.Parameters));
        using var content = polza.CreateBody(partial.Id, "x", 512, 512, null, advertised: partial.Parameters);
        using var json = JsonDocument.Parse(await content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("x", json.RootElement.GetProperty("input").GetProperty("prompt").GetString());

        var router = DirectImageApi.Parse("https://openrouter.ai/api/v1");
        var edit = (await Load(router, await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "ImageCatalogFixtures", "openrouter.ai.json"), TestContext.Current.CancellationToken)))
            .Single(item => item.Id == "krea/k3-edit");
        Assert.Equal(ImageModelRoles.Edit, ImageModelCapabilities.Confirmed(router, edit));
        Assert.Throws<AiOperationUnavailableException>(() => router.CreateBody(edit.Id, "x", 512, 512, null,
            advertised: edit.Parameters));
        Assert.Throws<AiOperationUnavailableException>(() => router.CreateBody(edit.Id, "x", 512, 512,
            new(Enumerable.Repeat(new byte[] { 1 }, 9).ToArray()), advertised: edit.Parameters));
    }

    [Theory]
    [InlineData("https://api.openai.com/v1", "gpt-image-2.6-sunburst", true)]
    [InlineData("https://external.api.recraft.ai/v1", "recraftv4_1_vector", false)]
    public async Task Vector_contract_selects_svg_without_confusing_it_with_bitmap_output(string url, string id, bool bitmap)
    {
        var api = DirectImageApi.Parse(url);
        var fields = ImageApiCatalog.ParametersFor(api, id, new() { ["quality"] = [] });
        var contract = Assert.IsType<DirectImageContract>(DirectImageProtocols.Resolve(api, id, AiTaskKind.GenerateSvg, fields));
        Assert.Equal(bitmap, DirectImageProtocols.Resolve(api, id, AiTaskKind.GenerateImage, fields) != null);
        if (bitmap)
        {
            Assert.Contains("max", fields!["quality"]);
            Assert.Contains("xhigh", fields["quality"]);
            Assert.NotNull(DirectImageProtocols.Resolve(api, id, AiTaskKind.GenerateImage, fields, transparent: true));
        }
        var source = "<svg xmlns=\"http://www.w3.org/2000/svg\"/>";
        using var client = new HttpClient(new ImageRuntimeHandler(async (request, token) =>
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            if (bitmap) Assert.Equal("svg", json.RootElement.GetProperty("output_format").GetString());
            else Assert.False(json.RootElement.TryGetProperty("output_format", out _));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(
                new { data = new[] { new { b64_json = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(source)) } } }) };
        }));
        using var result = await api.GenerateArtworkAsync("test", id, AiTaskKind.GenerateSvg, "sign", 1024, 1024,
            null, null, fields, contract, TestContext.Current.CancellationToken, null, client, _ => { });
        Assert.Equal(source, System.Text.Encoding.UTF8.GetString(result.Svg!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Method_rows_merge_across_pages_and_in_either_order(bool reversed)
    {
        var api = DirectImageApi.Parse("https://api.aimlapi.com/v1");
        string[] types = ["openai/image-editing", "openai/image-generations"];
        if (reversed) Array.Reverse(types);
        var item = Assert.Single(await Load(api,
            $$"""{"data":[{"id":"unseen","type":"openai/chat-completions"},{"id":"unseen","type":"{{types[0]}}"}],"nextPageToken":"next"}""",
            $$"""{"data":[{"id":"unseen","type":"{{types[1]}}"},{"id":"unseen","type":"openai/chat-completions"},{"id":"unseen","type":"{{types[0]}}"}]}"""));
        Assert.Equal(ImageModelRoles.Generate | ImageModelRoles.Edit, ImageModelCapabilities.Confirmed(api, item));
    }

    [Fact]
    public async Task Broken_pagination_does_not_replace_the_saved_catalog_with_a_partial_page()
    {
        var api = DirectImageApi.Parse("https://test.example/v1");
        const string page = """{"data":[{"id":"part"}],"nextPageToken":"repeat"}""";
        await Assert.ThrowsAsync<InvalidDataException>(() => Load(api, page, page));
        await Assert.ThrowsAsync<InvalidDataException>(() => Load(api, """{"data":[],"has_more":true}"""));
    }

    [Fact]
    public async Task Unknown_shapes_keep_unknown_state_and_neighboring_hosts_do_not_inherit_service_rules()
    {
        var api = DirectImageApi.Parse("https://api.vsegpt.ru.example/v1");
        var models = await Load(api, """
            {"data":[
              {"id":"img-new/cat","output_modalities":[{"unknown":1}]},
              {"id":"new","output_modalities":[{"weird":1}],"architecture":{"output_modalities":["image"]}},
              {"id":"mixed","output_modalities":["text",{"type":"image"}],"input_modalities":[{"type":"text"}]},
              {"id":"denied","image_output":false,"output_modalities":[{"type":"image"}]},
              {"id":"path","type":"image","endpoints":["/api/v1/media","https://polza.ai/api/v1/media"]},
              {"id":"other","type":"openai/image-editing","metadata":{"tags":["image-gen"]}}]}
            """);
        Assert.Null(models[0].ProducesImages);
        Assert.True(models[1].ProducesImages);
        Assert.True(models[2].ProducesImages);
        Assert.False(models[2].AcceptsImages);
        Assert.False(models[3].ProducesImages);
        Assert.Equal(ImageModelRoles.None, ImageModelCapabilities.Confirmed(api, models[4]));
        Assert.Null(models[5].ProducesImages);
    }

    [Fact]
    public void Google_content_and_interactions_offer_native_operations_but_do_not_expand_other_gateways()
    {
        foreach (var mode in new[] { ImageApiProtocol.GenerateContent, ImageApiProtocol.Interactions })
        {
            var api = DirectImageApi.Parse("https://generativelanguage.googleapis.com/v1beta", preference: mode);
            var fields = ImageApiProviders.Describe(api, NanoBanana.Model3);
            foreach (var task in new[] { AiTaskKind.GenerateImage, AiTaskKind.ImageEdit, AiTaskKind.GenerateSvg,
                AiTaskKind.DecomposeImage, AiTaskKind.ObjectSelection, AiTaskKind.Upscale })
            {
                var contract = Assert.IsType<DirectImageContract>(DirectImageProtocols.Resolve(api, NanoBanana.Model3, task, fields));
                Assert.Equal(api.RequiredProtocol, contract.Protocol);
                if (mode != ImageApiProtocol.GenerateContent || task != AiTaskKind.Upscale) continue;
                var payload = GeminiImageApi.CreateContentRequest(NanoBanana.Model3, contract, task, "", 1024, 1024,
                    new DirectImageFiles([[1,2]]), new Dictionary<string, object?> { ["apiQuality"] = "4K" });
                var config = payload["generationConfig"]!["imageConfig"]!;
                Assert.Equal("UPSCALE", config["task"]!.GetValue<string>());
                Assert.Equal("4K", config["imageSize"]!.GetValue<string>());
                Assert.Null(config["aspectRatio"]);
                Assert.Single(payload["contents"]![0]!["parts"]!.AsArray());
            }
        }
        var proxy = DirectImageApi.Parse("https://test.example/v1beta", preference: ImageApiProtocol.GenerateContent);
        Assert.Null(DirectImageProtocols.Resolve(proxy, NanoBanana.Model3, AiTaskKind.Upscale, null));
    }

    [Theory]
    [InlineData("https://api.grok.com/v1", "grok-imagine-image-2.0", "/v1/images/edits", true)]
    [InlineData("https://ark.ap-southeast.bytepluses.com/api/v3", "seedream-5-0-lite-260128", "/api/v3/images/generations", false)]
    public async Task Reference_requests_use_the_service_path_and_json_shape(string url, string model, string path, bool grok)
    {
        var api = DirectImageApi.Parse(url);
        var fields = ImageApiProviders.Describe(api, model);
        var contract = Assert.IsType<DirectImageContract>(DirectImageProtocols.Resolve(api, model, AiTaskKind.ImageEdit, fields));
        using var bitmap = Pixels.NewColor(4, 4);
        bitmap.Erase(SKColors.Blue);
        var bytes = DirectImageEdit.EncodePng(bitmap);
        using var client = new HttpClient(new ImageRuntimeHandler(async (request, token) =>
        {
            Assert.Equal(path, request.RequestUri!.AbsolutePath);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var image = json.RootElement.GetProperty("image");
            Assert.Equal(DirectImageApi.DataUrl(bytes), (grok ? image.GetProperty("url") : image).GetString());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(
                new { data = new[] { new { b64_json = Convert.ToBase64String(bytes) } } }) };
        }));
        using var result = await api.GenerateAsync("test", model, "edit", 1024, 1024, new([bytes]),
            TestContext.Current.CancellationToken, advertised: fields, protocol: contract.Protocol, transport: client);
        Assert.Equal(SKColors.Blue, result.GetPixel(0, 0));
    }
}
