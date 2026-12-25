using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Layka.IO;
using SkiaSharp;

namespace Layka.App.AI;

internal static class DirectImageHttp
{
    internal static readonly TimeSpan Deadline = TimeSpan.FromMinutes(6);
    private const int ErrorLimit = 16 * 1024;
    private const int MaxResultRedirects = 3;
    private static readonly HttpClient PublicResults = CreateClient(false, connect: ConnectPublicAsync, suppressTraceHeaders: true);
    private static readonly HttpClient LocalResults = CreateClient(false,
        connect: (context, token) => ConnectAsync(context, IPAddress.IsLoopback, token));
    private static readonly HttpClient ProxiedApi = CreateClient(true);
    private static readonly HttpClient DirectApi = CreateClient(false);
    private static readonly HttpClient ProxiedCatalog = CreateClient(true);
    private static readonly HttpClient DirectCatalog = CreateClient(false);

    internal static HttpClient ApiClient(Uri endpoint) => ComfyServerAddress.UseProxy(endpoint) ? ProxiedApi : DirectApi;
    internal static HttpClient CatalogClient(Uri endpoint) => ComfyServerAddress.UseProxy(endpoint) ? ProxiedCatalog : DirectCatalog;

    private static HttpClient CreateClient(bool useProxy, IWebProxy? proxy = null,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect = null, bool suppressTraceHeaders = false) =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = useProxy, Proxy = proxy,
            ConnectCallback = connect,
            ActivityHeadersPropagator = suppressTraceHeaders ? null : DistributedContextPropagator.Current,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        }) { Timeout = Timeout.InfiniteTimeSpan };

    private static async ValueTask<Stream> ConnectProxyAsync(Uri selectedProxy, SocketsHttpConnectionContext context, CancellationToken token)
    {
        var endpoint = context.DnsEndPoint;
        if (!endpoint.Host.Equals(selectedProxy.IdnHost, StringComparison.OrdinalIgnoreCase) || endpoint.Port != selectedProxy.Port)
            throw new HttpRequestException("The system proxy is unavailable for the image download.");
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endpoint, token);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    internal static string? NormalizeKey(string? key)
    {
        key = key?.Trim();
        if (string.IsNullOrEmpty(key)) return null;
        if (key.Any(character => character <= ' ' || character >= 127))
            throw new FormatException("The API key contains invalid characters. Paste the key again.");
        return key;
    }

    internal static string RequireKey(string? key) => NormalizeKey(key)
        ?? throw new FormatException("Add the image API key in AI Settings → Image generation.");

    internal static void Authorize(HttpRequestMessage request, string? key, bool gemini = false)
    {
        var value = NormalizeKey(key);
        if (value == null && request.RequestUri?.IsLoopback == true) return;
        var endpoint = request.RequestUri!;
        if (ImageServiceAdapter.IsAzure(endpoint) && endpoint.Query.Length > 0) request.Headers.Add("api-key", RequireKey(value));
        else if (gemini && !ImageServiceAdapter.IsVertex(endpoint)) request.Headers.Add("x-goog-api-key", RequireKey(value));
        else request.Headers.Authorization = new("Bearer", RequireKey(value));
    }

    internal static string WithChargeStatus(string message, bool reportedCost = false) => Locale.T(message) + " " +
        Locale.T(reportedCost ? "The provider reported a cost for this request." : "Layka could not verify whether the provider charged for this request.");

    internal static SKBitmap CompleteImage(SKBitmap image, CancellationToken token)
    {
        if (!token.IsCancellationRequested) return image;
        image.Dispose();
        throw new OperationCanceledException(token);
    }

    internal static CancellationTokenSource StartDeadline(CancellationToken token, TimeSpan? duration = null)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        source.CancelAfter(duration ?? Deadline);
        return source;
    }

    internal static async Task<MemoryStream> ReadBoundedAsync(HttpContent content,
        IProgress<TransferProgress>? progress, int maximumBytes, CancellationToken token)
    {
        if (content.Headers.ContentLength > maximumBytes)
            throw new InvalidDataException("The image API response exceeds the allowed size.");
        await using var source = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var result = new MemoryStream();
        try
        {
            await TransferProgress.CopyAsync(source, result, "Downloading result…", content.Headers.ContentLength,
                progress, token, maximumBytes).ConfigureAwait(false);
            result.Position = 0;
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    internal static async Task<InvalidOperationException> FailureAsync(HttpResponseMessage response, CancellationToken token,
        bool geminiCapability = false)
    {
        var status = (int)response.StatusCode;
        var detail = "";
        string? parameter = null;
        string[] options = [];
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var body = await ReadBoundedAsync(response.Content, null, ErrorLimit, token);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: token);
            var descriptions = new List<string>();
            ReadError(json.RootElement, descriptions, codes, ref parameter, ref options);
            detail = string.Join(" ", descriptions).ToLowerInvariant();
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or HttpRequestException or IOException) { }

        // Provider messages may echo credentials, signed URLs, prompts or image bytes.
        // Classify the bounded JSON internally and show only fixed descriptions.
        var capabilityUnavailable = geminiCapability &&
            NanoBananaProviderErrors.GeminiCapabilityUnavailable(response.StatusCode, detail);
        var reason = detail switch
        {
            _ when capabilityUnavailable => "The image provider does not support this image operation.",
            _ when status == 402 || Contains("insufficient_user_quota", "pre_consume_token_quota_failed", "insufficient_quota", "insufficient balance", "billing_hard_limit", "insufficient credits") => "The image API balance or spending limit is insufficient.",
            _ when Contains("content_policy", "safety", "moderation", "responsible_ai") => "The image provider blocked this request with its content filter.",
            _ when status is 400 or 403 or 422 && codes.Overlaps(["organization_verification_required", "organization_not_verified"]) => "The image provider requires organization verification for this model.",
            _ when status is 400 or 403 or 422 or 451 && codes.Overlaps(["unsupported_country_region_territory", "region_not_supported", "model_not_available_in_region"]) => "The image provider does not offer this request in your region.",
            _ when status is 400 or 413 or 422 && (codes.Overlaps(["prompt_too_long", "prompt_length_exceeded"]) ||
                parameter == "prompt" && codes.Overlaps(["string_too_long", "string_above_max_length"])) => "The prompt exceeds the image provider's length limit.",
            _ when Contains("model_not_found", "no_eligible_image_service", "endpoint_not_supported") || status is 404 or 405 => "The image provider does not offer this endpoint or model at the configured address.",
            _ when status is 401 or 403 => "The image API refused the credentials or model access.",
            _ when status == 429 => "The image provider rate limit was reached.",
            _ when status is 408 or 504 => "The image provider timed out while handling the request.",
            _ when status == 413 => "The image API request exceeds the provider's size limit.",
            _ when status is 400 or 422 && (parameter != null || Contains("unsupported", "unknown field", "unrecognized", "invalid parameter")) => "The image API rejected an unsupported or invalid parameter.",
            _ when status is 400 or 422 => "The image API rejected the request. Check the selected model and image settings.",
            _ when status >= 500 => "The image provider reported a server error.",
            _ => "The image API rejected the request."
        };
        var message = $"{Locale.T(reason)} (HTTP {status})";
        if (status is 400 or 422 && parameter != null)
        {
            message += " " + string.Format(Locale.T("Parameter {0}."), parameter);
            if (options.Length > 0) message += " " + string.Format(Locale.T("Allowed values are {0}."), string.Join(" / ", options));
        }
        return geminiCapability ? new AiProviderRejectedException(message, capabilityUnavailable)
            : new InvalidOperationException(message);

        bool Contains(params string[] values) => values.Any(value => detail.Contains(value, StringComparison.Ordinal));
    }

    private static readonly HashSet<string> ErrorFields = new(StringComparer.Ordinal)
    {
        "size", "imageSize", "image_size", "resolution", "aspectRatio", "aspect_ratio", "quality",
        "background", "output_format", "response_format", "mask", "image", "image[]", "seed",
        "strength", "guidance_scale", "steps", "num_inference_steps", "upscale_factor",
        "watermark", "thinking_level", "reasoning_effort", "prompt", "image_resolution"
    };

    private static void ReadError(JsonElement node, List<string> descriptions, HashSet<string> codes, ref string? parameter,
        ref string[] options, int depth = 0)
    {
        if (depth > 5) return;
        if (node.ValueKind == JsonValueKind.String)
        {
            if (node.GetString() is { Length: <= 2048 } text) descriptions.Add(text);
            return;
        }
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in node.EnumerateArray().Take(16))
                ReadError(child, descriptions, codes, ref parameter, ref options, depth + 1);
            return;
        }
        if (node.ValueKind != JsonValueKind.Object) return;
        string? fieldName = null;
        string[] values = [];
        foreach (var field in node.EnumerateObject())
        {
            switch (field.Name)
            {
                case "error" or "errors" or "message" or "detail" or "details" or "reason" or "code" or "status" or "msg" or "type":
                    if (field.Name is "code" or "type" or "reason" or "status" && field.Value.ValueKind == JsonValueKind.String &&
                        field.Value.GetString() is { Length: <= 64 } code) codes.Add(code);
                    ReadError(field.Value, descriptions, codes, ref parameter, ref options, depth + 1);
                    break;
                case "param" or "parameter" or "field" when field.Value.ValueKind == JsonValueKind.String:
                    var name = field.Value.GetString()?.Split('.').Last();
                    if (name != null && ErrorFields.Contains(name)) fieldName ??= name;
                    break;
                case "loc" when field.Value.ValueKind == JsonValueKind.Array:
                    var last = field.Value.EnumerateArray().LastOrDefault();
                    if (last.ValueKind == JsonValueKind.String && ErrorFields.Contains(last.GetString()!)) fieldName ??= last.GetString();
                    break;
                case "allowed_values" or "enum" when field.Value.ValueKind == JsonValueKind.Array:
                    values = field.Value.EnumerateArray().Take(16).Where(value => value.ValueKind == JsonValueKind.String)
                        .Select(value => value.GetString()!).Where(KnownValue).Distinct().Take(8).ToArray();
                    break;
            }
        }
        if (parameter == null && fieldName != null)
        {
            parameter = fieldName;
            options = values;
        }
    }

    private static bool KnownValue(string value) => ImageApiOptions.ExtendedQualities.Contains(value) || value is
        "standard" or "hd" or "opaque" or "transparent" or "png" or "jpeg" or "webp" or "b64_json" or "url" or
        "0.5K" or "1K" or "1.5K" or "2K" or "3K" or "4K" or "8K" or "1:1" or "3:2" or "2:3" or "4:3" or "3:4" or
        "4:5" or "5:4" or "16:9" or "9:16" or "21:9" or "5:2" or "true" or "false" or "1" or "2" or "4" or "8" or
        "256x256" or "512x512" or "1024x1024" or "1024x1536" or "1536x1024" or "1024x1792" or "1792x1024" or
        "2048x2048" or "2048x1536" or "1536x2048" or "1536x1536";

    internal static async Task<SKBitmap> ReadImageAsync(string value, Uri configuredEndpoint, int maximumBytes,
        IProgress<TransferProgress>? progress, CancellationToken token, HttpClient? transport = null,
        IWebProxy? proxy = null, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        token.ThrowIfCancellationRequested();
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = value.IndexOf(',');
            if (comma < 0 || value[..comma].ToLowerInvariant() is not
                ("data:image/png;base64" or "data:image/jpeg;base64" or "data:image/jpg;base64" or "data:image/webp;base64"))
                throw new InvalidDataException("The image API returned an unsupported data URI.");
            return CompleteImage(DecodeBase64(value.AsSpan(comma + 1), maximumBytes), token);
        }

        using var downloaded = await DownloadResultAsync(value, configuredEndpoint, maximumBytes, progress, token, transport, proxy, resolve);
        return CompleteImage(DirectImageGenerator.Decode(downloaded, pngOnly: false, maximumBytes: maximumBytes), token);
    }

    internal static async Task<MemoryStream> DownloadResultAsync(string value, Uri configuredEndpoint, int maximumBytes,
        IProgress<TransferProgress>? progress, CancellationToken token, HttpClient? transport = null,
        IWebProxy? proxy = null, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !AllowsResultAddress(uri, configuredEndpoint))
            throw new InvalidDataException("The image API returned an unsafe image download address.");

        var systemProxy = proxy ?? HttpClient.DefaultProxy;
        var (route, proxyAddress) = ResolveResultRoute(uri, configuredEndpoint, systemProxy);
        // Pin this operation to the system proxy chosen for the original URL. The HTTP handler
        // must not consult PAC again, select a fallback route or send the request directly.
        using var proxyClient = transport == null && proxyAddress != null
            ? CreateClient(true, new WebProxy(proxyAddress) { Credentials = systemProxy.Credentials },
                (context, cancel) => ConnectProxyAsync(proxyAddress, context, cancel), suppressTraceHeaders: true)
            : null;
        var client = transport ?? (route switch
        {
            DownloadRoute.Local => LocalResults,
            DownloadRoute.Direct => PublicResults,
            DownloadRoute.Proxy or DownloadRoute.PinnedProxy => proxyClient!,
            _ => throw new InvalidOperationException("No image download transport is available.")
        });
        var visited = new HashSet<Uri> { uri };
        var retries = 0;
        var first = true;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!first && route == DownloadRoute.Direct && ResultProxy(uri, proxy ?? HttpClient.DefaultProxy) != null)
                throw new InvalidDataException("The system proxy route changed during the image download.");
            first = false;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                if (route == DownloadRoute.PinnedProxy && uri.HostNameType == UriHostNameType.Dns)
                {
                    // Freeze the CONNECT destination. Keep the origin for HTTP Host, SNI and TLS verification.
                    var addresses = await (resolve ?? Dns.GetHostAddressesAsync)(uri.IdnHost, token);
                    var ip = addresses.FirstOrDefault(IsPublic)
                        ?? throw new InvalidDataException("No public address was available for the image download.");
                    request.RequestUri = new UriBuilder(uri) { Host = ip.ToString() }.Uri;
                    request.Headers.Host = uri.IdnHost;
                }
                using var result = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if (IsTransient(result.StatusCode) && retries == 0)
                {
                    retries++;
                    continue;
                }
                if (result.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    var location = result.Headers.Location;
                    if (route != DownloadRoute.Direct || location == null || !Uri.TryCreate(uri, location, out var next) ||
                        next.IsLoopback || !AllowsResultAddress(next, configuredEndpoint) || visited.Count > MaxResultRedirects || !visited.Add(next))
                        throw new InvalidDataException("The image download redirect was blocked.");
                    uri = next;
                    continue;
                }
                if (!result.IsSuccessStatusCode)
                {
                    var reason = result.StatusCode switch
                    {
                        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The result server refused access to the image.",
                        HttpStatusCode.NotFound or HttpStatusCode.Gone => "The result server could not find the generated image.",
                        _ => "The generated image could not be downloaded."
                    };
                    throw new InvalidDataException($"{Locale.T(reason)} (HTTP {(int)result.StatusCode})");
                }
                return await ReadBoundedAsync(result.Content, progress, maximumBytes, token);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or SocketException)
            {
                token.ThrowIfCancellationRequested();
                if (retries == 0 && error is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded }
                    or HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded })
                {
                    retries++;
                    continue;
                }
                throw new InvalidDataException(route is DownloadRoute.Proxy or DownloadRoute.PinnedProxy
                    ? "The image download failed through the selected system proxy."
                    : "The generated image could not be downloaded.");
            }
        }
    }

    private static bool IsTransient(HttpStatusCode status) => status is HttpStatusCode.RequestTimeout or
        HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    internal enum DownloadRoute { Local, Direct, Proxy, PinnedProxy }

    internal static DownloadRoute ResultRoute(Uri uri, Uri configuredEndpoint, IWebProxy proxy) =>
        ResolveResultRoute(uri, configuredEndpoint, proxy).Route;

    private static (DownloadRoute Route, Uri? ProxyAddress) ResolveResultRoute(Uri uri, Uri configuredEndpoint, IWebProxy proxy)
    {
        if (uri.IsLoopback) return (DownloadRoute.Local, null);
        var address = ResultProxy(uri, proxy);
        if (address == null) return (DownloadRoute.Direct, null);

        // The proxy resolves the CONNECT destination. Only the configured service's documented CDN
        // may use that trust boundary. Public redirects always use address-checked direct connections.
        if (ImageApiProviders.Match(configuredEndpoint)?.ResultHost is { } host &&
            uri.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase) &&
            address.IsAbsoluteUri && address.Scheme is "http" or "https" && !address.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase))
            return (DownloadRoute.Proxy, address);

        if (ImageApiProviders.Match(configuredEndpoint)?.ResultHost is null && AllowsResultAddress(uri, configuredEndpoint) &&
            address.IsAbsoluteUri && address.Scheme is "http" or "https" &&
            !address.IdnHost.Equals(uri.IdnHost, StringComparison.OrdinalIgnoreCase))
            return (DownloadRoute.PinnedProxy, address);

        throw new InvalidDataException("The image download address is not approved for the system proxy.");
    }

    private static Uri? ResultProxy(Uri uri, IWebProxy proxy)
    {
        try
        {
            if (proxy.IsBypassed(uri)) return null;
            // Windows can return false from IsBypassed for every URI and report a direct route here.
            var address = proxy.GetProxy(uri);
            return address == uri ? null : address;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or
            HttpRequestException or System.ComponentModel.Win32Exception)
        {
            throw new InvalidDataException("Layka could not determine the system proxy route for the image download.");
        }
    }

    internal static SKBitmap DecodeBase64(ReadOnlySpan<char> text, int maximumBytes)
    {
        if ((long)text.Length > ((maximumBytes + 2L) / 3) * 4)
            throw new InvalidDataException("The generated image exceeds the response size limit.");
        var data = new byte[text.Length / 4 * 3];
        if (!Convert.TryFromBase64Chars(text, data, out var written) || written > maximumBytes)
            throw new InvalidDataException("The image API returned invalid image data.");
        using var stream = new MemoryStream(data, 0, written, writable: false);
        return DirectImageGenerator.Decode(stream, pngOnly: false, maximumBytes: maximumBytes);
    }

    internal static bool AllowsResultAddress(Uri uri, Uri configuredEndpoint)
    {
        if (uri.UserInfo.Length != 0 || uri.Fragment.Length != 0) return false;
        if (uri.IsLoopback)
            return configuredEndpoint.IsLoopback && uri.Scheme == configuredEndpoint.Scheme && uri.Port == configuredEndpoint.Port &&
                uri.IdnHost.Equals(configuredEndpoint.IdnHost, StringComparison.OrdinalIgnoreCase);
        return uri.Scheme == "https" && uri.IsDefaultPort && uri.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6 &&
            (!IPAddress.TryParse(uri.IdnHost, out var ip) || IsPublic(ip));
    }

    private static ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken token) =>
        ConnectAsync(context, IsPublic, token);

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, Func<IPAddress, bool> allowed,
        CancellationToken token)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token);
        foreach (var address in addresses.Where(allowed))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                // The same checked address is used for the actual connection. TLS still validates the original host.
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("No permitted address was available for the image download.");
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 4)
        {
            var (a, b, c) = (bytes[0], bytes[1], bytes[2]);
            return !(a is 0 or 10 or 127 or >= 224 ||
                a == 100 && b is >= 64 and <= 127 ||
                (a, b, c, bytes[3]) == (168, 63, 129, 16) || // Azure host WireServer.
                a == 169 && b == 254 || a == 172 && b is >= 16 and <= 31 ||
                a == 192 && (b == 168 || b == 0 && c is 0 or 2 || b == 88 && c == 99) ||
                a == 198 && (b is 18 or 19 || b == 51 && c == 100) ||
                a == 203 && b == 0 && c == 113);
        }

        return (bytes[0] & 0xe0) == 0x20 && address.ScopeId == 0 &&
            !(bytes[0] == 0x20 && (bytes[1] == 0x02 ||
                bytes[1] == 0x01 && (bytes[2] < 2 || bytes[2] == 0x0d && bytes[3] == 0xb8))) &&
            !(bytes[0] == 0x3f && bytes[1] == 0xff);
    }
}
