using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Layka.AI;
using Layka.App.AI;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed partial class ImageConnectionTests
{
    [Theory]
    [InlineData("""{"supported_parameters":{"mask":false,"upscale_factor":false}}""")]
    [InlineData("""{"parameter_schema":{"properties":{"mask":{"supported":false},"upscale_factor":{"enum":[]}}}}""")]
    [InlineData("""{"input_schema":{"parameters":{"properties":{"mask":[],"upscale_factor":{"values":[]}}}}}""")]
    public void Explicit_catalog_denials_override_protocol_and_model_defaults(string declaration)
    {
        using var json = JsonDocument.Parse(declaration);
        var fields = ImageApiOptions.Read(json.RootElement);
        Assert.True(DirectImageProtocols.Denied(fields, "mask"));
        Assert.True(DirectImageProtocols.Denied(fields, "upscale_factor"));
        var api = DirectImageApi.Parse("https://gateway.example/tenant/v1");
        Assert.False(DirectImageProtocols.Resolve(api, "gpt-image-1", AiTaskKind.GenerativeFill, fields, masked: true)?.Mask);
        Assert.Null(DirectImageProtocols.Resolve(api, "gpt-image-1", AiTaskKind.Upscale, fields));
    }

    [Theory]
    [InlineData("""{"operations":["generate"]}""", AiTaskKind.ImageEdit)]
    [InlineData("""{"operations":["upscale"]}""", AiTaskKind.GenerateImage)]
    [InlineData("""{"operations":false}""", AiTaskKind.GenerateImage)]
    [InlineData("""{"configured_roles":["edit"],"operations":["generate"]}""", AiTaskKind.ImageEdit)]
    [InlineData("""{"image_input":["false"],"supported_parameters":{"upscale_factor":["2"]}}""", AiTaskKind.Upscale)]
    [InlineData("""{"supported_endpoint_types":["future-api"]}""", AiTaskKind.GenerateImage)]
    [InlineData("""{"supported_endpoint_types":[]}""", AiTaskKind.GenerateImage)]
    [InlineData("""{"supported_endpoint_types":["/v1/images/generations"]}""", AiTaskKind.ImageEdit)]
    [InlineData("""{"supported_endpoint_types":["/v1/images/edits"]}""", AiTaskKind.GenerateImage)]
    [InlineData("""{"image_output":false}""", AiTaskKind.GenerateImage)]
    [InlineData("""{"image_input":true}""", AiTaskKind.ObjectSelection)]
    [InlineData("""{"supported_parameters":{"mask":false,"image[]":false}}""", AiTaskKind.GenerativeFill)]
    public async Task Unsupported_contracts_do_not_submit(string declaration, AiTaskKind task)
    {
        using var json = JsonDocument.Parse(declaration);
        var generator = ReviewGenerator(ImageApiOptions.Read(json.RootElement)) with { Task = task };
        using var transport = new HttpClient(new ImageRuntimeHandler((_, _) =>
            throw new InvalidOperationException("An unsupported operation submitted an HTTP request.")));
        Assert.Null(generator.Contract(task));
        await Assert.ThrowsAsync<AiOperationUnavailableException>(() => generator.GenerateAsync("Fixture", 16, 16,
            TestContext.Current.CancellationToken, draftKey: "fixture-key", transport: transport));
    }

    [Fact]
    public async Task A_prefixed_catalog_selects_native_mask_and_transparency_for_an_unrelated_model()
    {
        using var deadline = DirectImageHttp.StartDeadline(TestContext.Current.CancellationToken, TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        const string model = "studio/new-ink.7";
        using var catalog = new TcpListener(IPAddress.Loopback, 0);
        catalog.Start();
        var address = $"http://127.0.0.1:{((IPEndPoint)catalog.LocalEndpoint).Port}/workspace/api/v5";
        var api = DirectImageApi.Parse(address);
        var request = ImageApiCatalog.ReadAsync(api, "fixture-key", token);
        const string catalogJson = """
            {"data":[{"id":"another-model","supported_endpoint_types":["images"]},
                     {"id":"studio/new-ink.7","supported_endpoint_types":["openai-images","gemini"],
                      "image_input":true,"image_output":true,"operations":["generate","edit","remove_background"],
                      "mask_protocols":["gemini"],"transparent_protocols":["gemini"],
                      "supported_parameters":{"background":{"enum":["transparent"]},"upscale_factor":false}}]}
            """;
        await AnswerCatalogAsync(catalog, "/workspace/api/v5/models", catalogJson, token);
        var generator = ReviewGenerator((await request).Single(item => item.Id == model).Parameters, address, model);
        Assert.Equal(DirectImageProtocol.Images, generator.Contract(AiTaskKind.ImageEdit)?.Protocol);
        Assert.Equal(DirectImageProtocol.GeminiContent, generator.Contract(AiTaskKind.GenerativeFill)?.Protocol);
        Assert.Equal(DirectImageProtocol.GeminiContent, generator.Contract(AiTaskKind.ObjectSelection)?.Protocol);
        Assert.Null(generator.Contract(AiTaskKind.Upscale));

        using var image = Pixels.NewColor(8, 8);
        image.Erase(SKColors.Transparent);
        image.SetPixel(5, 2, new SKColor(205, 120, 50, 128));
        image.SetPixel(6, 2, SKColors.Gold);
        var calls = 0;
        using var transport = new HttpClient(new ImageRuntimeHandler(async (message, active) =>
        {
            Assert.Equal(HttpMethod.Post, message.Method);
            Assert.Equal("/workspace/api/v1beta/models/studio%2Fnew-ink.7:generateContent", message.RequestUri!.AbsolutePath);
            Assert.Equal("fixture-key", Assert.Single(message.Headers.GetValues("x-goog-api-key")));
            using var json = JsonDocument.Parse(await message.Content!.ReadAsStringAsync(active));
            var body = json.RootElement;
            if (++calls == 1)
                Assert.Equal("MASK", body.GetProperty("contents")[0].GetProperty("parts")[2]
                    .GetProperty("imageMetadata").GetProperty("referenceType").GetString());
            else
                Assert.Equal("transparent", body.GetProperty("generationConfig").GetProperty("imageConfig")
                    .GetProperty("background").GetString());
            Assert.False(body.TryGetProperty("transparent_protocols", out _));
            return ImageRuntimeHandler.Gemini(image);
        }));
        using var maskedInput = Pixels.NewColor(1024, 1024);
        maskedInput.Erase(SKColors.Black);
        maskedInput.SetPixel(600, 300, SKColors.White);
        var png = DirectImageEdit.EncodePng(maskedInput);
        using var edited = await (generator with { Task = AiTaskKind.GenerativeFill }).GenerateAsync("Recolor", 1024, 1024, token,
            "fixture-key", files: new([png], png), edit: true, transport: transport);
        using var transparent = await (generator with { Task = AiTaskKind.ObjectSelection }).GenerateAsync("Remove background", 8, 8,
            token, "fixture-key", files: new([DirectImageEdit.EncodePng(image)]), edit: true,
            settings: new Dictionary<string, object?> { [GeminiImageProfile.BackgroundSetting] = "transparent" }, transport: transport);
        using var coverage = DirectImageUtilities.CutoutMask(transparent, token);
        Assert.Equal(0, coverage.GetPixel(0, 0).Alpha);
        Assert.Equal(128, coverage.GetPixel(5, 2).Alpha);
        Assert.Equal(255, coverage.GetPixel(6, 2).Alpha);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task BetterToken_catalog_and_images_and_chat_keep_the_literal_model_identifier()
    {
        var token = TestContext.Current.CancellationToken;
        const string model = "nano-banana-3";
        const string address = "https://bettertoken.ai/v1";
        var api = DirectImageApi.Parse(address);
        using var cover = Pixels.NewColor(5, 4);
        cover.Erase(SKColors.Ivory);
        var png = DirectImageEdit.EncodePng(cover);
        var seen = 0;
        using var transport = new HttpClient(new ImageRuntimeHandler(async (message, active) =>
        {
            Assert.Equal("fixture-key", message.Headers.Authorization?.Parameter);
            switch (++seen)
            {
                case 1:
                    Assert.Equal(HttpMethod.Get, message.Method);
                    Assert.Equal("https://bettertoken.ai/v1/models", message.RequestUri!.AbsoluteUri);
                    return new(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new { data = new[] { new
                            { id = model, supported_endpoint_types = new[] { "openai-images", "gemini", "openai-chat" } } } })
                    };
                case 2:
                    Assert.Equal(HttpMethod.Post, message.Method);
                    Assert.Equal("/v1/images/generations", message.RequestUri!.AbsolutePath);
                    using (var json = JsonDocument.Parse(await message.Content!.ReadAsStringAsync(active)))
                    {
                        var root = json.RootElement;
                        Assert.Equal(model, root.GetProperty("model").GetString());
                        Assert.Equal("b64_json", root.GetProperty("response_format").GetString());
                        Assert.False(root.TryGetProperty("supported_endpoint_types", out _));
                    }
                    return new(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new { data = new[] { new { b64_json = Convert.ToBase64String(png) } } })
                    };
                case 3:
                    Assert.Equal(HttpMethod.Post, message.Method);
                    Assert.Equal("/v1/chat/completions", message.RequestUri!.AbsolutePath);
                    using (var json = JsonDocument.Parse(await message.Content!.ReadAsStringAsync(active)))
                    {
                        Assert.Equal(model, json.RootElement.GetProperty("model").GetString());
                        var config = json.RootElement.GetProperty("google").GetProperty("image_config");
                        Assert.Equal("2K", config.GetProperty("image_size").GetString());
                    }
                    return new(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new
                        {
                            choices = new[] { new { message = new { content = DirectImageApi.DataUrl(png) } } }
                        })
                    };
                default:
                    throw new InvalidOperationException("Unexpected repeat.");
            }
        }));
        var fields = (await ImageApiCatalog.ReadAsync(api, "fixture-key", token, transport)).Single(item => item.Id == model).Parameters!;
        var generator = ReviewGenerator(fields, address, model);
        using var result = await generator.GenerateAsync("Fixture", 1024, 1024, token, "fixture-key", transport: transport);
        Assert.Equal(SKColors.Ivory, result.GetPixel(0, 0));
        var chat = ReviewGenerator(fields, address + "/chat/completions", model);
        using var chatResult = await chat.GenerateAsync("Fixture", 1024, 1024, token, "fixture-key",
            settings: new Dictionary<string, object?> { [ImageApiOptions.ResolutionSetting] = "2K" }, transport: transport);
        Assert.Equal(SKColors.Ivory, chatResult.GetPixel(0, 0));
        Assert.Equal(3, seen);
    }

    [Fact]
    public async Task A_chat_adapter_without_documented_dimensions_rejects_them_before_post()
    {
        var generator = ReviewGenerator(new Dictionary<string, string[]> { ["supported_endpoint_types"] = ["image-chat"],
            ["size"] = ["1024x1024", "1536x1024"], ["quality"] = ["high"] });
        using var transport = new HttpClient(new ImageRuntimeHandler((_, _) => throw new InvalidOperationException("Unexpected POST.")));
        var error = await Assert.ThrowsAsync<AiOperationUnavailableException>(() => generator.GenerateAsync("Fixture", 1536, 1024,
            TestContext.Current.CancellationToken, "fixture-key", transport: transport,
            settings: new Dictionary<string, object?> { [ImageApiOptions.ResolutionSetting] = "1536x1024", [ImageApiOptions.QualitySetting] = "high" }));
        Assert.Contains("size", error.Message);
    }

    [Fact]
    public async Task Image_parameters_preserve_types_and_validate_constraints_and_operation()
    {
        var token = TestContext.Current.CancellationToken;
        var api = DirectImageApi.Parse("https://gateway.example/tenant/v1");
        var fields = new Dictionary<string, string[]>
        {
            ["size"] = ["1024x1024", "1536x1024"], ["quality"] = ["high"],
            ["image_parameter_schema"] =
            [
                """{"Name":"seed","Type":"integer","Minimum":0,"Maximum":9,"Step":2,"Operations":["generate"]}""",
                """{"Name":"watermark","Type":"boolean","Container":"parameters","Operations":["generate"]}""",
                """{"Name":"sampler","Type":"string","Values":["a","b"],"Container":"parameters","Operations":["generate"]}"""
            ]
        };
        var advanced = new Dictionary<string, string> { ["seed"] = "4", ["watermark"] = "false", ["sampler"] = "b" };
        var values = new Dictionary<string, object?>
        {
            ["imageApiFields"] = advanced, [ImageApiOptions.ResolutionSetting] = "1536x1024", [ImageApiOptions.QualitySetting] = "high"
        };
        using var json = api.CreateBody("engine", "Fixture", 1536, 1024, null, values, fields);
        using var body = JsonDocument.Parse(await json.ReadAsStringAsync(token));
        Assert.Equal("1536x1024", body.RootElement.GetProperty("size").GetString());
        Assert.Equal("high", body.RootElement.GetProperty("quality").GetString());
        Assert.Equal(4, body.RootElement.GetProperty("seed").GetInt32());
        Assert.False(body.RootElement.GetProperty("parameters").GetProperty("watermark").GetBoolean());
        Assert.Equal("b", body.RootElement.GetProperty("parameters").GetProperty("sampler").GetString());
        advanced["seed"] = "3";
        Assert.Throws<AiOperationUnavailableException>(() => api.CreateBody("engine", "Fixture", 1536, 1024, null, values, fields));
        advanced["seed"] = "20";
        Assert.Throws<AiOperationUnavailableException>(() => api.CreateBody("engine", "Fixture", 1536, 1024, null, values, fields));
        advanced["seed"] = "4";
        advanced["sampler"] = "unlisted";
        Assert.Throws<AiOperationUnavailableException>(() => api.CreateBody("engine", "Fixture", 1536, 1024, null, values, fields));
        advanced.Remove("sampler");
        Assert.Throws<AiOperationUnavailableException>(() => api.CreateBody("engine", "Fixture", 1536, 1024,
            new DirectImageFiles([new byte[1]]), values, fields));
        advanced.Remove("watermark");
        fields["image_parameter_schema"] = ["""{"Name":"seed","Type":"integer","Operations":["edit"]}"""];
        using var multipart = (MultipartFormDataContent)api.CreateBody("engine", "Fixture", 1536, 1024,
            new DirectImageFiles([new byte[1], new byte[1]]), values, fields);
        Assert.Equal("4", await multipart.Single(part => part.Headers.ContentDisposition!.Name == "seed").ReadAsStringAsync(token));
        Assert.Equal(2, multipart.Count(part => part.Headers.ContentDisposition!.Name!.Trim('"') == "image[]"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Request_deadline_distinguishes_timeout_and_cancellation(bool userCancellation)
    {
        using var user = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumed = 0;
        using var transport = new HttpClient(new ImageRuntimeHandler(async (_, token) =>
        {
            Interlocked.Increment(ref consumed);
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("The request was expected to be cancelled.");
        }));
        var request = ReviewGenerator(null).GenerateAsync("Fixture", 32, 32, user.Token, "fixture-key",
            transport: transport, requestTimeout: TimeSpan.FromMilliseconds(userCancellation ? 3000 : 100));
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        if (userCancellation)
        {
            user.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        }
        else await Assert.ThrowsAsync<TimeoutException>(() => request);
        Assert.Equal(1, consumed);
    }

    [Theory]
    [InlineData("1K", false)]
    [InlineData("4K", true)]
    [InlineData("8K", true)]
    public async Task Native_mask_resolution_is_validated_before_sending(string resolution, bool denied)
    {
        var generator = ReviewGenerator(null, "https://bettertoken.ai/v1", "nano-banana-3") with { Task = AiTaskKind.GenerativeFill };
        using var image = Pixels.NewColor(1024, 1024);
        image.Erase(SKColors.White);
        var png = DirectImageEdit.EncodePng(image);
        var calls = 0;
        using var transport = new HttpClient(new ImageRuntimeHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(ImageRuntimeHandler.Gemini(image));
        }));
        var operation = generator.GenerateAsync("Fixture", 1024, 1024, TestContext.Current.CancellationToken,
            "fixture-key", new([png], png), edit: true,
            settings: new Dictionary<string, object?> { [ImageApiOptions.ResolutionSetting] = resolution }, transport: transport);
        if (denied)
        {
            var error = await Assert.ThrowsAsync<AiOperationUnavailableException>(() => operation);
            Assert.Contains("1K / 2K", error.Message);
            Assert.Equal(0, calls);
        }
        else
        {
            using var result = await operation;
            Assert.Equal(1, calls);
        }
    }

    [Theory]
    [InlineData("transparent")]
    [InlineData("opaque")]
    [InlineData("constant-alpha")]
    public void Uniform_alpha_does_not_establish_a_foreground_mask(string kind)
    {
        using var image = Pixels.NewColor(8, 8);
        image.Erase(kind switch
        {
            "transparent" => SKColors.Transparent,
            "opaque" => SKColors.CornflowerBlue,
            _ => new SKColor(0, 0, 0, 128)
        });
        Assert.Throws<InvalidDataException>(() => DirectImageUtilities.CutoutMask(image, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("white_foreground", 0, 80, 255)]
    [InlineData("black_foreground", 255, 175, 0)]
    public async Task Declared_separate_png_mask_preserves_polarity_and_feathering(string polarity, byte background, byte middle, byte foreground)
    {
        var token = TestContext.Current.CancellationToken;
        var generator = ReviewGenerator(new Dictionary<string, string[]>
        {
            ["supported_endpoint_types"] = ["images"], ["operations"] = ["remove_background"], ["mask_output"] = [polarity]
        }) with { Task = AiTaskKind.ObjectSelection };
        using var input = Pixels.NewColor(8, 8);
        input.Erase(SKColors.Orange);
        using var reply = Pixels.NewColor(8, 8);
        reply.Erase(new SKColor(background, background, background));
        reply.SetPixel(4, 3, new SKColor(middle, middle, middle));
        reply.SetPixel(5, 3, new SKColor(foreground, foreground, foreground));
        var oldKey = Environment.GetEnvironmentVariable("LAYKA_IMAGE_API_KEY");
        Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", "fixture-key");
        try
        {
            var sent = 0;
            using var transport = new HttpClient(new ImageRuntimeHandler((message, _) =>
            {
                Assert.Equal("/tenant/v1/images/edits", message.RequestUri!.AbsolutePath);
                Assert.Equal("fixture-key", message.Headers.Authorization?.Parameter);
                Assert.Equal(1, ++sent);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
                {
                    data = new[] { new { mask = new { b64_json = Convert.ToBase64String(DirectImageEdit.EncodePng(reply)) } } }
                }) });
            }));
            using var coverage = await DirectImageUtilities.SelectAsync(generator, input, token, transport: transport);
            Assert.Equal(0, coverage.GetPixel(0, 0).Alpha);
            Assert.Equal(80, coverage.GetPixel(4, 3).Alpha);
            Assert.Equal(255, coverage.GetPixel(5, 3).Alpha);
            Assert.Equal(1, sent);
        }
        finally { Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", oldKey); }
    }

    [Fact]
    public async Task Fal_BiRefNet_v2_mask_only_uses_the_documented_image_url_result()
    {
        var token = TestContext.Current.CancellationToken;
        using var image = Pixels.NewColor(4, 3);
        image.Erase(SKColors.Black);
        image.SetPixel(2, 1, new SKColor(80, 80, 80));
        image.SetPixel(3, 1, SKColors.White);
        var png = DirectImageEdit.EncodePng(image);
        using var transport = new HttpClient(new ImageRuntimeHandler(async (message, active) =>
        {
            Assert.Equal(DirectImageUtilities.FalEndpoint, message.RequestUri);
            Assert.Equal("Key", message.Headers.Authorization?.Scheme);
            Assert.Equal("fixture-fal-key", message.Headers.Authorization?.Parameter);
            Assert.Equal("0", Assert.Single(message.Headers.GetValues("X-Fal-Store-IO")));
            using var json = JsonDocument.Parse(await message.Content!.ReadAsStringAsync(active));
            Assert.True(json.RootElement.GetProperty("mask_only").GetBoolean());
            Assert.True(json.RootElement.GetProperty("sync_mode").GetBoolean());
            Assert.Equal(DirectImageApi.DataUrl(png), json.RootElement.GetProperty("image_url").GetString());
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { image = new { url = DirectImageApi.DataUrl(png) } }) };
        }));
        var oldKey = Environment.GetEnvironmentVariable("FAL_KEY");
        Environment.SetEnvironmentVariable("FAL_KEY", "fixture-fal-key");
        try
        {
            using var result = await DirectImageUtilities.SelectAsync(ReviewGenerator(null, model: "") with { Task = AiTaskKind.ObjectSelection },
                image, token, transport: transport);
            Assert.Equal(0, result.GetPixel(0, 0).Alpha);
            Assert.Equal(80, result.GetPixel(2, 1).Alpha);
            Assert.Equal(255, result.GetPixel(3, 1).Alpha);
        }
        finally { Environment.SetEnvironmentVariable("FAL_KEY", oldKey); }
    }

    [Fact]
    public async Task Structured_error_reports_only_known_parameters_and_values()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.UnprocessableEntity)
        {
            Content = new StringContent("""
                {"detail":[{"loc":["body","image_size"],"msg":"invalid parameter https://cdn.example?sig=private-key",
                 "allowed_values":["1K","2K","data:image/png;base64,private-image","private-prompt"]}]}
                """, Encoding.UTF8, "application/json")
        };
        var error = await DirectImageHttp.FailureAsync(response, TestContext.Current.CancellationToken);
        Assert.Contains("image_size", error.Message);
        Assert.Contains("1K / 2K", error.Message);
        Assert.DoesNotContain("private", error.Message);
        Assert.DoesNotContain("https", error.Message);
    }

    internal static async Task AnswerCatalogAsync(TcpListener listener, string path, string json, CancellationToken token)
    {
        using var socket = await listener.AcceptTcpClientAsync(token);
        await using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        Assert.Equal($"GET {path} HTTP/1.1", await reader.ReadLineAsync(token));
        var authorization = false;
        while (await reader.ReadLineAsync(token) is { Length: > 0 } line)
            authorization |= string.Equals(line, "Authorization: Bearer fixture-key", StringComparison.OrdinalIgnoreCase);
        Assert.True(authorization);
        var body = Encoding.UTF8.GetBytes(json);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), token);
        await stream.WriteAsync(body, token);
    }

    private static DirectImageGenerator ReviewGenerator(Dictionary<string, string[]>? fields,
        string address = "https://gateway.example/tenant/v1", string model = "maker/name")
    {
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", address, model) { Task = AiTaskKind.GenerateImage };
        return fields == null ? generator : generator with
        {
            ModelParameters = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>
            {
                [generator.Api.CredentialEndpoint.AbsoluteUri] = new(StringComparer.Ordinal) { [model] = fields }
            }
        };
    }
}
