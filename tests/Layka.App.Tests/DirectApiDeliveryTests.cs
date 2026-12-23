using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Layka.AI;
using Layka.App.AI;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class DirectApiDeliveryTests
{
    private static readonly Uri Api = new("https://gateway.test/v1");
    private static readonly WebProxy Bypass = new();
    private static readonly WebProxy Proxy = new("http://127.0.0.1:3128");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Result_retries_one_transient_get_and_follows_public_redirects_without_headers()
    {
        var requests = new List<string>();
        using var client = Client((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Empty(request.Headers);
            requests.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(requests.Count switch
            {
                1 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                2 => Redirect("/relative?signature=fixture"),
                3 => Redirect("https://cdn.test/final?signature=fixture"),
                _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Image()) }
            });
        });
        using var bitmap = await DirectImageHttp.ReadImageAsync("https://images.test/start", Api, 4096, null, Token, client, Bypass);
        Assert.Equal(7, bitmap.Width);
        Assert.Equal(["https://images.test/start", "https://images.test/start", "https://images.test/relative?signature=fixture",
            "https://cdn.test/final?signature=fixture"], requests);
    }

    [Theory]
    [InlineData("http://images.test/file")]
    [InlineData("https://images.test:444/file")]
    [InlineData("https://images.test/start")]
    [InlineData("https://localhost/file")]
    [InlineData("https://192.168.0.2/file")]
    [InlineData("https://[::ffff:192.168.0.2]/file")]
    [InlineData("https://user:secret@images.test/file")]
    public async Task Blocked_redirect_is_never_requested(string location)
    {
        int requests = 0;
        using var client = Client((_, _) =>
        {
            requests++;
            return Task.FromResult(Redirect(location));
        });
        await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadImageAsync(
            "https://images.test/start", Api, 4096, null, Token, client, Bypass));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task Redirect_limit_and_retry_budget_hold_for_the_entire_download()
    {
        var requests = 0;
        using var client = Client((_, _) => Task.FromResult(Redirect($"/{++requests}")));
        await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadImageAsync(
            "https://images.test/start", Api, 4096, null, Token, client, Bypass));
        Assert.Equal(4, requests);
        requests = 0;
        using var transient = Client((_, _) =>
        {
            requests++;
            throw new HttpRequestException(HttpRequestError.ResponseEnded, "fixture-secret");
        });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadImageAsync(
            "https://images.test/start", Api, 4096, null, Token, transient, Bypass));
        Assert.Equal(2, requests);
        Assert.DoesNotContain("fixture-secret", error.ToString());
    }

    [Fact]
    public async Task Proxy_route_is_scoped_to_the_service_and_refuses_redirects()
    {
        var host = new Uri("https://cdn.aimlapi.com/file");
        var service = new Uri("https://api.aimlapi.com/v1");
        Assert.Equal(DirectImageHttp.DownloadRoute.Proxy, DirectImageHttp.ResultRoute(host, service, Proxy));
        Assert.Equal(DirectImageHttp.DownloadRoute.PinnedProxy, DirectImageHttp.ResultRoute(host, Api, Proxy));
        Assert.Throws<InvalidDataException>(() => DirectImageHttp.ResultRoute(new("https://10.10.10.1/"), Api, Proxy));
        Assert.Throws<InvalidDataException>(() => DirectImageHttp.ResultRoute(new("https://images.test/"), service, Proxy));
        int requests = 0;
        using var client = Client((_, _) =>
        {
            requests++;
            return Task.FromResult(Redirect("https://cdn.aimlapi.com/other"));
        });
        await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadImageAsync(host.AbsoluteUri,
            service, 4096, null, Token, client, Proxy));
        Assert.Equal(1, requests);
        Assert.True(DirectImageHttp.AllowsResultAddress(new("http://127.0.0.1:1234/result"), new("http://127.0.0.1:1234/v1")));
        Assert.False(DirectImageHttp.AllowsResultAddress(new("http://127.0.0.1:1235/result"), new("http://127.0.0.1:1234/v1")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void System_proxy_can_select_direct_access_even_when_IsBypassed_is_false(bool returnDestination)
    {
        var result = new Uri("https://images.test/result");
        Assert.Equal(DirectImageHttp.DownloadRoute.Direct, DirectImageHttp.ResultRoute(result, Api,
            new DirectPolicy(returnDestination)));
    }

    [Fact]
    public async Task Result_retry_keeps_the_proxy_route_selected_for_the_original_url()
    {
        int requests = 0;
        var proxy = new ChangingPolicy(Proxy.Address, null);
        using var client = Client((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });
        await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadImageAsync("https://imgen.x.ai/result",
            new("https://api.grok.com/v1"), 4096, null, Token, client, proxy));
        Assert.Equal(2, requests);
        Assert.Equal(1, proxy.Lookups);
    }

    [Fact]
    public async Task A_direct_retry_stops_if_the_system_now_requires_a_proxy()
    {
        int requests = 0;
        var proxy = new ChangingPolicy(null, Proxy.Address);
        using var client = Client((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadImageAsync(
            "https://images.test/start", Api, 4096, null, Token, client, proxy));
        Assert.Equal("The system proxy route changed during the image download.", error.Message);
        Assert.Equal(1, requests);
        Assert.Equal(2, proxy.Lookups);
    }

    [Fact]
    public async Task Result_server_rejection_is_sanitized_and_permanent()
    {
        int requests = 0;
        using var client = Client((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
                { Content = new StringContent("fixture-key https://images.test/signed?token=private") });
        });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadImageAsync(
            "https://images.test/signed?token=private", Api, 4096, null, Token, client, Bypass));
        Assert.Equal($"{Locale.T("The result server refused access to the image.")} (HTTP 403)", error.Message);
        Assert.DoesNotContain("private", error.ToString());
        Assert.DoesNotContain("fixture-key", error.ToString());
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task Download_retry_keeps_the_charge_and_uses_only_anonymous_get_requests()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = $"http://{listener.LocalEndpoint}";
        using var deadline = DirectImageHttp.StartDeadline(Token, TimeSpan.FromSeconds(10));
        int posts = 0;
        using var apiTransport = Client((request, _) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("fixture-key", request.Headers.Authorization?.Parameter);
            posts++;
            return Task.FromResult(Json($$$"""
                {"usage":{"cost":0.42,"currency":"EUR"},"data":[{"url":"{{{address}}}/image?signature=fixture"}]}
                """));
        });
        var costs = new List<ImageApiRate>();
        var generation = DirectImageApi.Parse(address + "/v1").GenerateAsync("fixture-key", "fixture-model", "fixture-prompt",
            1024, 1024, null, deadline.Token, costs.Add, transport: apiTransport);
        foreach (var status in new[] { "503 Service Unavailable", "410 Gone" })
        {
            using var connection = await listener.AcceptTcpClientAsync(deadline.Token);
            await using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, leaveOpen: true);
            Assert.Equal("GET /image?signature=fixture HTTP/1.1", await reader.ReadLineAsync(deadline.Token));
            while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 } header)
            {
                Assert.False(header.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase));
                Assert.False(header.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase));
            }
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), deadline.Token);
        }
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => generation);
        Assert.Contains("HTTP 410", error.Message);
        Assert.Contains(Locale.T("The provider reported a cost for this request."), error.Message);
        Assert.DoesNotContain("fixture", error.ToString());
        Assert.Equal(new ImageApiRate(.42m, .42m, "EUR"), Assert.Single(costs));
        Assert.Equal(1, posts);
    }

    [Theory]
    [InlineData("imgen.x.ai", "https://api.grok.com/v1")]
    [InlineData("8.8.8.8", "https://api.openai.com/v1")]
    public async Task Result_uses_the_proxy_tunnel_and_sends_no_result_credentials_to_it(string host, string endpoint)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        // A second lookup would select a direct route. The actual handler must use the first proxy.
        var proxy = new ChangingPolicy(new Uri($"http://{listener.LocalEndpoint}"), null);
        using var deadline = DirectImageHttp.StartDeadline(Token, TimeSpan.FromSeconds(10));
        var download = DirectImageHttp.ReadImageAsync($"https://{host}/result?signature=fixture-only", new(endpoint),
            4096, null, deadline.Token, proxy: proxy);
        using var connection = await listener.AcceptTcpClientAsync(deadline.Token);
        await using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        Assert.Equal($"CONNECT {host}:443 HTTP/1.1", await reader.ReadLineAsync(deadline.Token));
        var headers = new List<string>();
        while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 } header) headers.Add(header);
        Assert.DoesNotContain(headers, header => header.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase) ||
            header.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase) || header.Contains("fixture-only"));
        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), deadline.Token);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => download);
        Assert.Equal("The image download failed through the selected system proxy.", error.Message);
        Assert.DoesNotContain("fixture-only", error.ToString());
        Assert.Equal(1, proxy.Lookups);
    }

    [Fact]
    public async Task Jpg_data_uri_uses_the_byte_and_pixel_limits_and_real_decoder()
    {
        var bytes = Image(SKEncodedImageFormat.Jpeg);
        var uri = "data:image/jpg;base64," + Convert.ToBase64String(bytes);
        using var bitmap = await DirectImageHttp.ReadImageAsync(uri, Api, 4096, null, Token);
        Assert.Equal((7, 5), (bitmap.Width, bitmap.Height));
        await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadImageAsync(uri, Api, 32, null, Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadImageAsync("data:image/jpg;base64,AAAA", Api, 4096, null, Token));
        byte[] large = Image(width: 256, height: 256);
        await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadImageAsync(
            "data:image/png;base64," + Convert.ToBase64String(large), Api, 4096, null, Token));
    }

    [Theory]
    [InlineData("https://api.grok.com/v1", 40)]
    [InlineData("https://external.api.recraft.ai/v1", 35)]
    [InlineData("https://gateway.test/v1", null)]
    public async Task Failed_result_preserves_scoped_reported_cost_and_does_not_repeat_post(string endpoint, int? usdMills)
    {
        int posts = 0;
        using var client = Client(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("fixture-key", request.Headers.Authorization?.Parameter);
            posts++;
            // A fresh upload is allowed. The same paid body cannot be serialized again after a transport failure.
            await request.Content!.CopyToAsync(Stream.Null, token);
            await Assert.ThrowsAnyAsync<Exception>(() => request.Content!.CopyToAsync(Stream.Null, token));
            return Json("""{"usage":{"cost_in_usd_ticks":400000000},"credits":35,"data":[{"url":"https://localhost/secret-fixture"}]}""");
        });
        var reported = new List<ImageApiRate>();
        var api = DirectImageApi.Parse(endpoint);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => api.GenerateAsync(" \tfixture-key\r\n", "model", "private-fixture",
            1024, 1024, null, Token, reported.Add, transport: client));
        Assert.DoesNotContain("fixture", error.ToString());
        Assert.Contains(Locale.T(usdMills.HasValue ? "The provider reported a cost for this request." :
            "Layka could not verify whether the provider charged for this request."), error.Message);
        Assert.Equal(1, posts);
        if (usdMills is { } mills) Assert.Equal(new ImageApiRate(mills / 1000m, mills / 1000m, "USD"), Assert.Single(reported));
        else Assert.Empty(reported);
    }

    [Theory]
    [InlineData(400, "organization_verification_required", "The image provider requires organization verification for this model.")]
    [InlineData(422, "prompt_too_long", "The prompt exceeds the image provider's length limit.")]
    [InlineData(403, "unsupported_country_region_territory", "The image provider does not offer this request in your region.")]
    public async Task Provider_errors_use_known_codes_and_never_display_payload(int status, string code, string message)
    {
        using var response = Json($$$"""
            {"error":{"code":"{{{code}}}","message":"private-prompt and https://test.invalid/signed?secret=1",
            "param":"quality","allowed_values":["xhigh","max","private-key","data:image/jpg;base64,AAAA"]}}
            """);
        response.StatusCode = (HttpStatusCode)status;
        var exception = await DirectImageHttp.FailureAsync(response, Token);
        Assert.Contains(Locale.T(message), exception.Message);
        if (status is 400 or 422) Assert.Contains("xhigh / max", exception.Message);
        foreach (var secret in new[] { "private-", "signed", "test.invalid", "base64", "AAAA" })
            Assert.DoesNotContain(secret, exception.ToString());
    }

    [Fact]
    public async Task Result_body_limit_and_caller_cancellation_stop_download_without_retry()
    {
        int attempts = 0;
        using var client = Client((_, _) =>
        {
            attempts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[2048]) });
        });
        await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadImageAsync("https://cdn.test/image", Api,
            1024, null, Token, client, Bypass));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DirectImageHttp.ReadImageAsync("https://cdn.test/image", Api,
            1024, null, cancel.Token, client, Bypass));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task Deadline_continues_into_download_after_redirect()
    {
        int requests = 0;
        var redirected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = Client(async (_, token) =>
        {
            if (++requests == 1) return Redirect("/redirected");
            redirected.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        });
        using var deadline = DirectImageHttp.StartDeadline(Token, TimeSpan.FromSeconds(10));
        var download = DirectImageHttp.ReadImageAsync("https://images.test/start", Api, 4096, null, deadline.Token, client, Bypass);
        await redirected.Task.WaitAsync(deadline.Token);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(10));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.Equal(2, requests);
    }

    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) => new(new Stub(handler));

    private static HttpResponseMessage Redirect(string target)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new(target, UriKind.RelativeOrAbsolute);
        return response;
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
        { Content = new StringContent(body, new MediaTypeHeaderValue("application/json")) };

    private static byte[] Image(SKEncodedImageFormat format = SKEncodedImageFormat.Png, int width = 7, int height = 5)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Blue);
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    private sealed class DirectPolicy(bool returnDestination) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public Uri? GetProxy(Uri destination) => returnDestination ? destination : null;
        public bool IsBypassed(Uri host) => false;
    }

    private sealed class ChangingPolicy(Uri? first, Uri? later) : IWebProxy
    {
        internal int Lookups { get; private set; }
        public ICredentials? Credentials { get; set; }
        public Uri? GetProxy(Uri destination) => ++Lookups == 1 ? first : later;
        public bool IsBypassed(Uri host) => false;
    }

    [Fact]
    public async Task Unlisted_provider_pins_public_proxy_destination_but_keeps_origin_and_signature()
    {
        int calls = 0;
        using var client = Client((request, _) =>
        {
            calls++;
            Assert.Equal("https://8.8.8.8/result?token=a%2Fb", request.RequestUri!.AbsoluteUri);
            Assert.Equal("cdn.test", request.Headers.Host);
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Image()) });
        });
        const string url = "https://cdn.test/result?token=a%2Fb";
        using var image = await DirectImageHttp.ReadImageAsync(url, Api, 4096, null, Token, client, Proxy,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("8.8.8.8") }));
        await Assert.ThrowsAsync<InvalidDataException>(() => DirectImageHttp.ReadImageAsync(url, Api, 4096, null, Token, client, Proxy,
            (_, _) => Task.FromResult(new[] { IPAddress.Loopback })));
        Assert.Equal(1, calls);
    }
}
