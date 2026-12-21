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
    private static readonly HttpClient PublicResults = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        ConnectCallback = ConnectPublicAsync,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly HttpClient LocalResults = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        ConnectCallback = (context, token) => ConnectAsync(context, IPAddress.IsLoopback, token)
    }) { Timeout = Timeout.InfiniteTimeSpan };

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
        try
        {
            using var body = await ReadBoundedAsync(response.Content, null, ErrorLimit, token);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: token);
            var descriptions = new List<string>();
            ReadError(json.RootElement, descriptions, ref parameter, ref options);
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
            _ when Contains("model_not_found", "no_eligible_image_service", "endpoint_not_supported") || status is 404 or 405 => "The image provider does not offer this endpoint or model at the configured address.",
            _ when status is 401 or 403 => "The image API refused the credentials or model access.",
            _ when status == 429 => "The image provider rate limit was reached.",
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
        "watermark", "thinking_level", "reasoning_effort"
    };

    private static void ReadError(JsonElement node, List<string> descriptions, ref string? parameter,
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
                ReadError(child, descriptions, ref parameter, ref options, depth + 1);
            return;
        }
        if (node.ValueKind != JsonValueKind.Object) return;
        foreach (var field in node.EnumerateObject())
        {
            switch (field.Name)
            {
                case "error" or "errors" or "message" or "detail" or "details" or "reason" or "code" or "status" or "msg" or "type":
                    ReadError(field.Value, descriptions, ref parameter, ref options, depth + 1);
                    break;
                case "param" or "parameter" or "field" when field.Value.ValueKind == JsonValueKind.String:
                    var name = field.Value.GetString()?.Split('.').Last();
                    if (name != null && ErrorFields.Contains(name)) parameter ??= name;
                    break;
                case "loc" when field.Value.ValueKind == JsonValueKind.Array:
                    var last = field.Value.EnumerateArray().LastOrDefault();
                    if (last.ValueKind == JsonValueKind.String && ErrorFields.Contains(last.GetString()!)) parameter ??= last.GetString();
                    break;
                case "allowed_values" or "enum" when field.Value.ValueKind == JsonValueKind.Array:
                    options = field.Value.EnumerateArray().Take(16).Where(value => value.ValueKind == JsonValueKind.String)
                        .Select(value => value.GetString()!).Where(KnownValue).Distinct().Take(8).ToArray();
                    break;
            }
        }
    }

    private static bool KnownValue(string value) => value is
        "auto" or "low" or "medium" or "high" or "standard" or "hd" or "opaque" or "transparent" or
        "png" or "jpeg" or "webp" or "b64_json" or "1K" or "2K" or "4K" or "8K" or "1:1" or "3:2" or
        "2:3" or "4:3" or "3:4" or "16:9" or "9:16" or "true" or "false" or "1" or "2" or "4" or "8" or
        "1024x1024" or "1024x1536" or "1536x1024" or "2048x2048";

    internal static async Task<SKBitmap> ReadImageAsync(string value, Uri configuredEndpoint, int maximumBytes,
        IProgress<TransferProgress>? progress, CancellationToken token)
    {
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = value.IndexOf(',');
            if (comma < 0 || value[..comma].ToLowerInvariant() is not
                ("data:image/png;base64" or "data:image/jpeg;base64" or "data:image/webp;base64"))
                throw new InvalidDataException("The image API returned an unsupported data URI.");
            return DecodeBase64(value.AsSpan(comma + 1), maximumBytes);
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !AllowsResultAddress(uri, configuredEndpoint))
            throw new InvalidDataException("The image API returned an unsafe image download address.");

        var client = uri.IsLoopback ? LocalResults : PublicResults;
        try
        {
            using var result = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            if (!result.IsSuccessStatusCode) throw new InvalidDataException("The generated image could not be downloaded.");
            using var stream = await ReadBoundedAsync(result.Content, progress, maximumBytes, token);
            return DirectImageGenerator.Decode(stream, pngOnly: false, maximumBytes: maximumBytes);
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            throw new InvalidDataException("The generated image could not be downloaded.");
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
