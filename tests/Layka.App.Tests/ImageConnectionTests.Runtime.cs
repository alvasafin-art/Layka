using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Layka.AI;
using Layka.App.AI;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed partial class ImageConnectionTests
{
    [Theory]
    [InlineData("https://bettertoken.ai", "https://bettertoken.ai/v1/models", "https://bettertoken.ai/v1beta/models/nano-banana-3:generateContent")]
    [InlineData("https://bettertoken.ai/v1", "https://bettertoken.ai/v1/models", "https://bettertoken.ai/v1beta/models/nano-banana-3:generateContent")]
    [InlineData("https://bettertoken.ai/v1beta/models/nano-banana-3:generateContent", "https://bettertoken.ai/v1/models", "https://bettertoken.ai/v1beta/models/nano-banana-3:generateContent")]
    [InlineData("https://gateway.example.test/tenant/v2beta/models/model:generateContent", "https://gateway.example.test/tenant/v2beta/models?pageSize=1000", "https://gateway.example.test/tenant/v2beta/models/nano-banana-3:generateContent")]
    public void Catalog_and_execution_address_resolve_independently(string input, string catalog, string generation)
    {
        var api = DirectImageApi.Parse(input);
        Assert.Equal(catalog, api.CatalogEndpoint.AbsoluteUri);
        Assert.Equal(generation, api.GeminiContentEndpoint("nano-banana-3").AbsoluteUri);
    }

    [Fact]
    public async Task BetterToken_NB3_chooses_openai_images_for_plain_edits_and_gemini_for_extended_operations()
    {
        var token = TestContext.Current.CancellationToken;
        const string key = "fixture-key";
        var api = DirectImageApi.Parse("https://bettertoken.ai/v1");
        var seen = 0;
        using var source = Pixels.NewColor(16, 16);
        source.Erase(SKColors.White);
        using var output = Pixels.NewColor(16, 16);
        output.Erase(SKColors.Transparent);
        output.SetPixel(3, 5, SKColors.Orange);
        var images = new DirectImageFiles([DirectImageEdit.EncodePng(source)]);
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "https://bettertoken.ai/v1", "nano-banana-3");
        using var client = new HttpClient(new ImageRuntimeHandler(async (request, cancel) =>
        {
            switch (++seen)
            {
                case 1:
                    Assert.Equal(api.Endpoint(edit: true), request.RequestUri);
                    Assert.Equal(key, request.Headers.Authorization?.Parameter);
                    var form = Assert.IsType<MultipartFormDataContent>(request.Content);
                    var fields = form.ToDictionary(part => part.Headers.ContentDisposition!.Name!.Trim('"'));
                    Assert.Equal("nano-banana-3", await fields["model"].ReadAsStringAsync(cancel));
                    Assert.Equal("image/png", fields["image"].Headers.ContentType!.MediaType);
                    Assert.False(fields.ContainsKey("mask"));
                    Assert.False(fields.ContainsKey("output_format"));
                    return new(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(new { data = new[] { new { b64_json = DirectImageApi.DataUrl(images.Images[0]) } } })
                    };
                case 2:
                    Assert.Equal(api.GeminiContentEndpoint(generator.Model), request.RequestUri);
                    Assert.Equal(key, Assert.Single(request.Headers.GetValues("x-goog-api-key")));
                    using (var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancel)))
                        Assert.Equal("transparent", body.RootElement.GetProperty("generationConfig").GetProperty("imageConfig")
                            .GetProperty("background").GetString());
                    return ImageRuntimeHandler.Gemini(output);
                default:
                    throw new InvalidOperationException("Unexpected or duplicate request.");
            }
        }));
        using var edit = await (generator with { Task = AiTaskKind.ImageEdit }).GenerateAsync("Color", 16, 16, token,
            draftKey: key, files: images, edit: true, transport: client);
        var removeBackground = generator with { Task = AiTaskKind.ObjectSelection };
        // A standalone OpenAI Images contract also produces RGBA. Request the native transport explicitly
        // to verify the Nano Banana imageConfig variant within the same configured origin.
        removeBackground = removeBackground with
        {
            ModelParameters = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>
            {
                [api.CredentialEndpoint.AbsoluteUri] = new() { [generator.Model] = new() { ["supported_endpoint_types"] = ["gemini"] } }
            }
        };
        using var cutout = await removeBackground.GenerateAsync("Remove background", 16, 16, token, draftKey: key, files: images,
            settings: new Dictionary<string, object?> { [GeminiImageProfile.BackgroundSetting] = "transparent" }, transport: client);
        using var mask = DirectImageUtilities.CutoutMask(cutout, token);
        Assert.Equal(0, mask.GetPixel(0, 0).Alpha);
        Assert.Equal(255, mask.GetPixel(3, 5).Alpha);
        Assert.Throws<InvalidDataException>(() => DirectImageUtilities.CutoutMask(source, token));
        Assert.Null(generator.Contract(AiTaskKind.Upscale));
        Assert.Equal(DirectImageProtocol.GeminiContent, generator.Contract(AiTaskKind.DecomposeImage)?.Protocol);
        Assert.Equal(DirectImageProtocol.GeminiContent, generator.Contract(AiTaskKind.GenerateSvg)?.Protocol);
        Assert.Equal(2, seen);
    }

    [Fact]
    public async Task Explicit_image_chat_serializes_reference_and_does_not_send_a_second_request()
    {
        const string address = "https://router.example.test/tenant/api/v3/chat/completions";
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", address, "vendor/painting") { Task = AiTaskKind.ImageEdit };
        using var image = Pixels.NewColor(6, 4);
        image.Erase(SKColors.Gold);
        var png = DirectImageEdit.EncodePng(image);
        var sent = 0;
        using var http = new HttpClient(new ImageRuntimeHandler(async (message, token) =>
        {
            Assert.Equal(1, ++sent);
            Assert.Equal(address, message.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", message.Headers.Authorization?.Scheme);
            using var body = JsonDocument.Parse(await message.Content!.ReadAsStringAsync(token));
            var payload = body.RootElement;
            Assert.Equal("vendor/painting", payload.GetProperty("model").GetString());
            Assert.Equal("image", payload.GetProperty("modalities")[0].GetString());
            Assert.Equal(DirectImageApi.DataUrl(png), payload.GetProperty("messages")[0].GetProperty("content")[1]
                .GetProperty("image_url").GetProperty("url").GetString());
            return new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new
                    { images = new[] { new { image_url = new { url = DirectImageApi.DataUrl(png) } } } } } } })
            };
        }));
        using var result = await generator.GenerateAsync("Recolor", 6, 4, TestContext.Current.CancellationToken,
            draftKey: "fixture-key", files: new([png]), edit: true, transport: http);
        Assert.Equal(SKColors.Gold, result.GetPixel(2, 2));
        Assert.Equal(1, sent);
    }

    [Theory]
    [InlineData(401, "invalid_api_key", "credentials")]
    [InlineData(403, "insufficient_user_quota", "balance")]
    [InlineData(400, "unsupported_output_format", "parameter")]
    [InlineData(422, "content_policy_violation", "content filter")]
    [InlineData(404, "model_not_found", "model")]
    [InlineData(429, "rate_limit_exceeded", "rate limit")]
    [InlineData(503, "upstream_failure", "server error")]
    public async Task Errors_are_classified_without_returning_secrets_or_repeating_post(int status, string code, string reason)
    {
        var calls = 0;
        using var http = new HttpClient(new ImageRuntimeHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(1, ++calls);
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = JsonContent.Create(new { error = new { code, message = "fixture-key https://example.test?secret=123 data:image/png;base64,z" } })
            });
        }));
        var api = DirectImageApi.Parse("https://example.test/v1");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            api.GenerateAsync("fixture-key", "engine", "test", 32, 32, null, TestContext.Current.CancellationToken, transport: http));
        Assert.Contains(reason, error.Message);
        Assert.Contains($"HTTP {status}", error.Message);
        Assert.DoesNotContain("fixture-key", error.Message);
        Assert.DoesNotContain("secret", error.Message);
        Assert.DoesNotContain("base64", error.Message);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("http://public.test/out.png", false)]
    [InlineData("file:///tmp/out.png", false)]
    [InlineData("https://signed:password@cdn.test/out.png", false)]
    [InlineData("https://169.254.169.254/result", false)]
    [InlineData("https://168.63.129.16/result", false)]
    [InlineData("https://[::ffff:10.1.2.3]/result", false)]
    [InlineData("https://[fe80::1]/result", false)]
    [InlineData("https://[2002:7f00:1::1]/result", false)]
    [InlineData("https://127.0.0.1/result", false)]
    [InlineData("http://127.0.0.1:1234/result", true)]
    [InlineData("https://cdn.example.net/result?signature=fixture", true)]
    public void Result_address_checks_use_the_configured_local_origin_or_public_https(string address, bool allowed)
    {
        Assert.Equal(allowed, DirectImageHttp.AllowsResultAddress(new Uri(address), new Uri("http://127.0.0.1:1234/v1")));
    }

    [Fact]
    public async Task Configured_local_result_cannot_redirect_to_a_second_origin()
    {
        using var deadline = DirectImageHttp.StartDeadline(TestContext.Current.CancellationToken, TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        using var destination = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        using var origin = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        destination.Start();
        origin.Start();
        var configured = new Uri($"http://127.0.0.1:{((IPEndPoint)origin.LocalEndpoint).Port}");
        var next = $"http://127.0.0.1:{((IPEndPoint)destination.LocalEndpoint).Port}/internal";
        var download = DirectImageHttp.ReadImageAsync(new Uri(configured, "/signed?fixture=1").AbsoluteUri,
            configured, DirectImageApi.MaximumResponseBytes, null, token);
        using var socket = await origin.AcceptTcpClientAsync(token);
        await using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        Assert.Equal("GET /signed?fixture=1 HTTP/1.1", await reader.ReadLineAsync(token));
        while (await reader.ReadLineAsync(token) is { Length: > 0 } header)
        {
            Assert.False(header.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase));
            Assert.False(header.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase));
        }
        var redirect = $"HTTP/1.1 302 Found\r\nLocation: {next}\r\nSet-Cookie: fixture=private\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(redirect), token);
        await Assert.ThrowsAsync<InvalidDataException>(() => download);
        Assert.False(destination.Pending());
    }

    [Fact]
    public async Task Bounded_read_enforces_its_limit_without_a_progress_observer_and_hung_requests_are_cancelled()
    {
        var token = TestContext.Current.CancellationToken;
        using var body = new StreamContent(new MemoryStream(new byte[1024]));
        await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadBoundedAsync(body, null, 100, token));
        using var deadline = DirectImageHttp.StartDeadline(token, TimeSpan.FromMilliseconds(100));
        var sent = 0;
        using var client = new HttpClient(new ImageRuntimeHandler(async (_, active) =>
        {
            Interlocked.Increment(ref sent);
            await Task.Delay(Timeout.InfiniteTimeSpan, active);
            throw new InvalidOperationException("The test transport must be cancelled.");
        }));
        var api = DirectImageApi.Parse("https://example.test/v1");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            api.GenerateAsync("fixture-key", "engine", "test", 32, 32, null, deadline.Token, transport: client));
        Assert.Equal(1, sent);
    }
}
