using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Layka.IO;
using Layka.AI;
using SkiaSharp;

namespace Layka.App.AI;

public enum ImageApiProvider { Automatic, OpenAiImages, OpenRouter, Polza, Gemini }
public enum ImageModelFamily { Automatic, Basic, NanoBanana3 }

internal sealed class DirectImageApi
{
    private readonly ImageApiProvider format;
    private readonly Uri baseAddress;
    private readonly string configuredPath;
    internal string Host => baseAddress.IdnHost;
    private const string GenerationPath = "/images/generations";
    private const string EditPath = "/images/edits";
    private const string PngPrefix = "data:image/png;base64,";
    internal const int MaximumResponseBytes = 64 * 1024 * 1024;
    private const int MaximumLargeImageResponseBytes = 256 * 1024 * 1024;
    internal ImageApiProvider Provider => format;
    internal bool UsesNativeMask => format == ImageApiProvider.OpenAiImages;

    internal static bool SupportsNativeImageRequest(string address, ImageApiProvider provider = ImageApiProvider.Automatic)
    {
        try { return Parse(address, provider).UsesNativeMask; }
        catch (FormatException) { return false; }
    }
    internal Uri CredentialEndpoint => Endpoint(edit: false);
    internal Uri CatalogEndpoint
    {
        get
        {
            var prefix = baseAddress.AbsoluteUri.TrimEnd('/');
            if (DirectImageProtocols.IsBetterToken(this)) return new(baseAddress.GetLeftPart(UriPartial.Authority) + "/v1/models");
            return format switch
            {
                ImageApiProvider.Gemini => new(prefix + "/models?pageSize=1000"),
                ImageApiProvider.OpenRouter => new(prefix + "/images/models"),
                _ => new(prefix + "/models")
            };
        }
    }
    internal string Protocol => format switch
    {
        ImageApiProvider.Polza => "Polza Images",
        ImageApiProvider.OpenRouter => "OpenRouter Images",
        ImageApiProvider.Gemini => "Google Gemini",
        _ => "OpenAI Images"
    };

    private DirectImageApi(Uri address, ImageApiProvider format, string configuredPath)
    {
        baseAddress = address;
        this.format = format;
        this.configuredPath = configuredPath;
    }

    internal static DirectImageApi Parse(string value, ImageApiProvider provider = ImageApiProvider.Automatic)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.Scheme == "http" && !uri.IsLoopback || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new FormatException("Enter an HTTPS image API address, or an HTTP loopback address, without credentials or query parameters.");
        var path = uri.AbsolutePath.TrimEnd('/');
        var configuredPath = path;
        var modelIndex = path.LastIndexOf("/models/", StringComparison.Ordinal);
        var isGenerateContent = modelIndex >= 0 && path.EndsWith(":generateContent", StringComparison.Ordinal);
        if (isGenerateContent) path = path[..modelIndex];
        if (path.EndsWith("/models", StringComparison.Ordinal) && !path.EndsWith("/images/models", StringComparison.Ordinal))
            path = path[..^"/models".Length];
        var format = provider != ImageApiProvider.Automatic ? provider : GeminiImageProfile.IsNativeAddress(uri) || isGenerateContent
            ? ImageApiProvider.Gemini : uri.IdnHost.Equals("polza.ai", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/media", StringComparison.OrdinalIgnoreCase)
                ? ImageApiProvider.Polza : uri.IdnHost.Equals("openrouter.ai", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/images", StringComparison.OrdinalIgnoreCase)
                    ? ImageApiProvider.OpenRouter : ImageApiProvider.OpenAiImages;
        if (format == ImageApiProvider.Gemini)
        {
            foreach (var suffix in new[] { "/interactions", "/models" })
                if (path.EndsWith(suffix, StringComparison.Ordinal)) path = path[..^suffix.Length];
            if (!HasApiVersion(path)) path += "/v1beta";
            return new(new Uri(uri.GetLeftPart(UriPartial.Authority) + path), format, configuredPath);
        }
        foreach (var suffix in new[] { GenerationPath, EditPath, "/images/models", "/images", "/media", "/chat/completions" })
        {
            if (!path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            path = path[..^suffix.Length];
            break;
        }
        if (format is ImageApiProvider.Polza or ImageApiProvider.OpenRouter && path is "" or "/api") path = "/api/v1";
        if (uri.IdnHost == "bettertoken.ai" && path.EndsWith("/v1beta", StringComparison.Ordinal)) path = path[..^4];
        if (format == ImageApiProvider.Polza && path.EndsWith("/v2", StringComparison.OrdinalIgnoreCase)) path = path[..^1] + "1";
        if (uri.IdnHost.Equals("api.selectel.ru", StringComparison.OrdinalIgnoreCase) && path is "" or "/aig") path = "/aig/v1";
        return new(new Uri(uri.GetLeftPart(UriPartial.Authority) + (path.Length == 0 ? "/v1" : path)), format, configuredPath);
    }

    private static bool HasApiVersion(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(path, @"/v[0-9]+(?:beta[0-9]*|alpha[0-9]*)?$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal DirectImageProtocol PreferredProtocol(string model)
    {
        if (configuredPath.EndsWith(":generateContent", StringComparison.Ordinal)) return DirectImageProtocol.GeminiContent;
        if (configuredPath.EndsWith("/chat/completions", StringComparison.Ordinal)) return DirectImageProtocol.ImageChat;
        return format switch
        {
            ImageApiProvider.Gemini when configuredPath.EndsWith("/interactions", StringComparison.Ordinal) ||
                GeminiImageProfile.IsNanoBanana3Model(model) => DirectImageProtocol.GeminiInteractions,
            ImageApiProvider.Gemini => DirectImageProtocol.GeminiContent,
            ImageApiProvider.OpenRouter => DirectImageProtocol.OpenRouterImages,
            ImageApiProvider.Polza => DirectImageProtocol.Polza,
            _ => DirectImageProtocol.Images
        };
    }

    internal Uri GeminiContentEndpoint(string model)
    {
        var path = baseAddress.AbsolutePath.TrimEnd('/');
        if (!HasApiVersion(path) || DirectImageProtocols.IsBetterToken(this) && !path.EndsWith("/v1beta", StringComparison.Ordinal) ||
            format != ImageApiProvider.Gemini &&
            !configuredPath.EndsWith(":generateContent", StringComparison.Ordinal))
        {
            if (HasApiVersion(path)) path = path[..path.LastIndexOf('/')];
            path += "/v1beta";
        }
        return new(baseAddress.GetLeftPart(UriPartial.Authority) + path + "/models/" + Uri.EscapeDataString(model) + ":generateContent");
    }

    internal Uri GeminiModelEndpoint(string model) =>
        new(baseAddress.AbsoluteUri + "/models/" + Uri.EscapeDataString(model));

    internal Uri OpenRouterImageEndpoints(string model) =>
        new(baseAddress.AbsoluteUri.TrimEnd('/') + "/images/models/" +
            string.Join("/", model.Split('/').Select(Uri.EscapeDataString)) + "/endpoints");

    internal Uri Endpoint(bool edit)
    {
        var prefix = baseAddress.AbsoluteUri.TrimEnd('/');
        return format switch
        {
            ImageApiProvider.Gemini => new(prefix + "/interactions"),
            ImageApiProvider.OpenRouter => new(prefix + "/images"),
            ImageApiProvider.Polza when edit => new(prefix + "/media"),
            ImageApiProvider.Polza => new((prefix.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? prefix[..^1] + "2" : prefix) + GenerationPath),
            _ => new(prefix + (edit ? EditPath : GenerationPath))
        };
    }

    internal async Task<Dictionary<string, string[]>?> ReadModelParametersAsync(string model, string key, CancellationToken token)
    {
        using var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseProxy = ComfyServerAddress.UseProxy(CatalogEndpoint)
        }) { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        using var request = new HttpRequestMessage(HttpMethod.Get, CatalogEndpoint);
        if (format == ImageApiProvider.Gemini && !DirectImageProtocols.IsBetterToken(this))
            request.Headers.Add("x-goog-api-key", key);
        else request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await client.SendAsync(request, token);
        if (!response.IsSuccessStatusCode) return null;
        using var json = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: token);
        if (json?.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
        foreach (var entry in data.EnumerateArray())
            if (TryProperty(entry, "id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() == model)
            {
                var parameters = ImageApiOptions.Read(entry);
                if (TryProperty(entry, DirectImageProtocols.AdvertisedEndpoints, out var types) && types.ValueKind == JsonValueKind.Array)
                {
                    parameters ??= new(StringComparer.Ordinal);
                    parameters[DirectImageProtocols.AdvertisedEndpoints] = types.EnumerateArray()
                        .Where(type => type.ValueKind == JsonValueKind.String).Select(type => type.GetString()!)
                        .Where(type => type.Length is > 0 and <= 64).Distinct(StringComparer.Ordinal).Take(32).ToArray();
                }
                return parameters;
            }
        return null;
    }

    internal static string DataUrl(byte[] image) => PngPrefix + Convert.ToBase64String(image);

    internal static HttpContent CreateUpscaleBody(byte[] png, int factor, string model = "topaz/image-upscale") => JsonContent.Create(new
    {
        model,
        @async = true,
        input = new { prompt = "", upscale_factor = factor.ToString(System.Globalization.CultureInfo.InvariantCulture),
            images = new[] { new { type = "base64", data = DataUrl(png) } } }
    });

    internal HttpContent CreateBody(string model, string prompt, int width, int height, DirectImageFiles? files,
        IReadOnlyDictionary<string, object?>? settings = null, IReadOnlyDictionary<string, string[]>? advertised = null,
        (int Width, int Height)? target = null, DirectImageProtocol? protocol = null)
    {
        if (files?.Mask != null && (protocol != DirectImageProtocol.Images &&
            (protocol != null || format != ImageApiProvider.OpenAiImages) || DirectImageProtocols.IsBetterTokenNano(this, model)))
            throw new AiOperationUnavailableException("The selected image transport does not accept a native mask.");
        if (protocol == DirectImageProtocol.ImageChat)
        {
            var parts = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = prompt });
            foreach (var image in files?.Images ?? [])
                parts.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = DataUrl(image) } });
            return JsonContent.Create(new JsonObject
            {
                ["model"] = model, ["modalities"] = new JsonArray("image", "text"),
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = parts })
            });
        }
        var requestProvider = protocol switch
        {
            DirectImageProtocol.OpenRouterImages => ImageApiProvider.OpenRouter,
            DirectImageProtocol.Polza => ImageApiProvider.Polza,
            DirectImageProtocol.Images => ImageApiProvider.OpenAiImages,
            _ => format
        };
        var betterNano = DirectImageProtocols.IsBetterTokenNano(this, model);
        var nano = GeminiImageProfile.GatewayEngineId(requestProvider) != null && GeminiImageProfile.IsNanoBanana3Model(model);
        var size = $"{width}x{height}";
        var aspect = width == height ? "1:1" : width > height ? "3:2" : "2:3";
        var options = ImageApiOptions.For(requestProvider, model, advertised);
        var requested = target ?? (width, height);
        if (settings?.GetValueOrDefault(ImageApiOptions.TargetWidth) is int targetWidth &&
            settings.GetValueOrDefault(ImageApiOptions.TargetHeight) is int targetHeight)
            requested = (targetWidth, targetHeight);
        if (options.ResolutionField == "size" && options.ResolutionChoices.Length == 0)
            requested = (width, height);
        var parameters = options.Request(model, requested.Width, requested.Height, settings);
        var input = new JsonObject { ["prompt"] = prompt };
        foreach (var (field, value) in parameters) input[field] = value;
        if (settings?.GetValueOrDefault("upscale_factor") is string factor &&
            advertised?.ContainsKey("upscale_factor") == true) input["upscale_factor"] = factor;
        if (settings?.GetValueOrDefault(GeminiImageProfile.BackgroundSetting) is "transparent" &&
            DirectImageProtocols.Resolve(this, model, AiTaskKind.ObjectSelection, advertised)?.Transparent == true)
            input["background"] = "transparent";
        if (betterNano)
        {
            input.Remove("size");
            input.Remove("quality");
            input["image_size"] = NanoBanana.Resolution(settings?.GetValueOrDefault("apiQuality") as string,
                NanoBanana.Model3, requested.Width, requested.Height, ["1K", "2K", "4K"]);
            input["aspect_ratio"] = NanoBanana.Aspect(width, height);
            input["response_format"] = "b64_json";
        }
        if (requestProvider == ImageApiProvider.OpenRouter ||
            requestProvider == ImageApiProvider.Polza && (nano || files is { Images.Count: > 0 }))
        {
            if (advertised == null && !input.ContainsKey("aspect_ratio")) input["aspect_ratio"] = aspect;
            if (files is { Images.Count: > 0 })
            {
                var images = new JsonArray();
                foreach (var bytes in files.Images)
                    images.Add(requestProvider == ImageApiProvider.Polza
                        ? new JsonObject { ["type"] = "base64", ["data"] = DataUrl(bytes) }
                        : new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = DataUrl(bytes) } });
                input[requestProvider == ImageApiProvider.Polza ? "images" : "input_references"] = images;
            }
            if (requestProvider == ImageApiProvider.Polza)
                return JsonContent.Create(new JsonObject { ["model"] = model, ["async"] = true, ["input"] = input });
            input["model"] = model;
            return JsonContent.Create(input);
        }
        if (!betterNano && advertised == null && !input.ContainsKey("size")) input["size"] = size;
        if (files is not { Images.Count: > 0 })
        {
            input["model"] = model;
            if (advertised == null || advertised.ContainsKey("n")) input["n"] = 1;
            if (requestProvider == ImageApiProvider.Polza) input["response_format"] = "b64_json";
            else if (!betterNano && !input.ContainsKey("output_format") && advertised?.ContainsKey("output_format") == true)
                input["output_format"] = "png";
            return JsonContent.Create(input);
        }

        var form = new MultipartFormDataContent();
        form.Add(new StringContent(model), "model");
        foreach (var (field, value) in input)
            if (value?.GetValue<string>() is { } text) form.Add(new StringContent(text), field);
        if (!betterNano && !input.ContainsKey("output_format") && advertised?.ContainsKey("output_format") == true)
            form.Add(new StringContent("png"), "output_format");
        var imageField = files.Images.Count > 1 || advertised?.ContainsKey("image[]") == true ? "image[]" : "image";
        for (var i = 0; i < files.Images.Count; i++)
            AddPng(files.Images[i], imageField, $"image-{i + 1}.png");
        if (files.Mask != null) AddPng(files.Mask, "mask", "mask.png");
        return form;

        void AddPng(byte[] bytes, string field, string fileName)
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new("image/png");
            form.Add(content, field, fileName);
        }
    }

    internal async Task<SKBitmap> GenerateAsync(string key, string model, string prompt, int width, int height, DirectImageFiles? files,
        CancellationToken token, Action<ImageApiRate>? onCharge = null, IProgress<TransferProgress>? progress = null,
        IReadOnlyDictionary<string, object?>? settings = null, IReadOnlyDictionary<string, string[]>? advertised = null,
        (int Width, int Height)? target = null, DirectImageProtocol? protocol = null, HttpClient? transport = null)
    {
        var polza = protocol == DirectImageProtocol.Polza || protocol == null && format == ImageApiProvider.Polza;
        var nano = (polza || protocol == DirectImageProtocol.OpenRouterImages || format == ImageApiProvider.OpenRouter) &&
            GeminiImageProfile.IsNanoBanana3Model(model);
        var edit = files is { Images.Count: > 0 } || polza && nano;
        return await GenerateAsync(key, edit, CreateBody(model, prompt, width, height, files, settings, advertised, target, protocol),
            token, onCharge, progress, nano ? MaximumLargeImageResponseBytes : MaximumResponseBytes, protocol, transport);
    }

    internal Task<SKBitmap> UpscaleAsync(string key, byte[] png, int factor, CancellationToken token, IProgress<TransferProgress>? progress = null) =>
        GenerateAsync(key, true, CreateUpscaleBody(png, factor), token, progress: progress);

    internal Task<SKBitmap> UpscaleAsync(string key, string model, byte[] png, int factor, int width, int height,
        CancellationToken token, Action<ImageApiRate>? onCharge, IProgress<TransferProgress>? progress = null,
        IReadOnlyDictionary<string, string[]>? advertised = null, DirectImageProtocol? protocol = null)
    {
        if (protocol == DirectImageProtocol.Polza || protocol == null && format == ImageApiProvider.Polza)
            return GenerateAsync(key, true, CreateUpscaleBody(png, factor, model), token, onCharge, progress, protocol: protocol);
        if (protocol != DirectImageProtocol.Images || advertised?.ContainsKey("upscale_factor") != true)
            throw new AiOperationUnavailableException("This image API model does not offer upscaling.");
        var selectedFactor = factor.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (advertised["upscale_factor"] is { Length: > 0 } factors && !factors.Contains(selectedFactor))
            throw new AiOperationUnavailableException("The image API model does not offer the requested upscale factor.");
        if (advertised.GetValueOrDefault("size") is { Length: > 0 } sizes &&
            !sizes.Contains($"{width}x{height}", StringComparer.OrdinalIgnoreCase))
            throw new AiOperationUnavailableException("The image API model does not offer the requested upscale dimensions.");
        var settings = new Dictionary<string, object?> { ["upscale_factor"] = selectedFactor };
        return GenerateAsync(key, model, "Upscale the source image. Preserve its content and framing.",
            width, height, new DirectImageFiles([png]), token, onCharge, progress, settings, advertised, protocol: protocol);
    }

    private async Task<SKBitmap> GenerateAsync(string key, bool edit, HttpContent body, CancellationToken token,
        Action<ImageApiRate>? onCharge = null, IProgress<TransferProgress>? progress = null,
        int maximumBytes = MaximumResponseBytes, DirectImageProtocol? protocol = null, HttpClient? transport = null)
    {
        var prefix = baseAddress.AbsoluteUri.TrimEnd('/');
        var endpoint = protocol switch
        {
            DirectImageProtocol.ImageChat => new Uri(prefix + "/chat/completions"),
            DirectImageProtocol.Images => new Uri(prefix + (edit ? EditPath : GenerationPath)),
            DirectImageProtocol.OpenRouterImages => new Uri(prefix + "/images"),
            DirectImageProtocol.Polza when edit => new Uri(prefix + "/media"),
            DirectImageProtocol.Polza => new Uri((prefix.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? prefix[..^1] + "2" : prefix) + GenerationPath),
            _ => Endpoint(edit)
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = progress == null ? body : new MeasuredHttpContent(body, progress, "Waiting for image provider…")
        };
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = ComfyServerAddress.UseProxy(endpoint) })
        {
            MaxResponseContentBufferSize = maximumBytes,
            Timeout = Timeout.InfiniteTimeSpan
        };
        using var deadline = DirectImageHttp.StartDeadline(token);
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
            var http = transport ?? client;
            using var response = await SendAsync(http, request, deadline.Token);
            using var bodyStream = await DirectImageHttp.ReadBoundedAsync(response.Content, progress, maximumBytes, deadline.Token);
            if (response.Content.Headers.ContentType?.MediaType is "image/png" or "image/jpeg" or "image/webp" or "application/octet-stream")
                return DirectImageGenerator.Decode(bodyStream, pngOnly: false, maximumBytes: maximumBytes);
            using var json = await JsonDocument.ParseAsync(bodyStream, cancellationToken: deadline.Token);
            if (edit && (protocol == DirectImageProtocol.Polza || protocol == null && format == ImageApiProvider.Polza))
                return await ReadPolzaMediaAsync(http, endpoint, json.RootElement, key, deadline.Token, onCharge, progress, maximumBytes);
            ReportCharge(json.RootElement, onCharge, protocol);
            return await ReadImageAsync(json.RootElement, deadline.Token, progress, maximumBytes, protocol);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException("The image API request timed out."); }
        catch (HttpRequestException) { throw new InvalidOperationException("Could not reach the image API or read its response."); }
        catch (JsonException) { throw new InvalidDataException("The image API returned an invalid image response."); }
        catch (FormatException) { throw new InvalidDataException("The image API returned invalid image data."); }
    }

    private void ReportCharge(JsonElement result, Action<ImageApiRate>? onCharge, DirectImageProtocol? protocol = null)
    {
        var openRouter = protocol == DirectImageProtocol.OpenRouterImages || format == ImageApiProvider.OpenRouter;
        if (onCharge != null && ImageApiRate.FromResponse(result, openRouter ? "USD" : null) is { } charge)
            onCharge(charge);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken token)
    {
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.IsSuccessStatusCode) return response;
        using (response) throw await DirectImageHttp.FailureAsync(response, token);
    }

    private async Task<SKBitmap> ReadPolzaMediaAsync(HttpClient client, Uri endpoint, JsonElement reply, string key, CancellationToken token,
        Action<ImageApiRate>? onCharge, IProgress<TransferProgress>? progress, int maximumBytes)
    {
        if (TryProperty(reply, "data", out var ready) && (ready.ValueKind == JsonValueKind.Object ||
            ready.ValueKind == JsonValueKind.Array && ready.GetArrayLength() > 0))
        {
            ReportCharge(reply, onCharge);
            return await ReadImageAsync(reply, token, progress, maximumBytes);
        }
        if (!TryProperty(reply, "id", out var idNode) || idNode.ValueKind != JsonValueKind.String || idNode.GetString() is not { Length: > 0 and <= 128 } id
            || id.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
            throw new InvalidDataException("The image API returned no generation identifier.");
        var statusUrl = new Uri(endpoint.AbsoluteUri + "/" + id);
        progress?.Report(new("Waiting for image provider…"));
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(3), token);
            using var request = new HttpRequestMessage(HttpMethod.Get, statusUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
            using var response = await SendAsync(client, request, token);
            using var body = await DirectImageHttp.ReadBoundedAsync(response.Content, null, maximumBytes, token);
            using var detail = await JsonDocument.ParseAsync(body, cancellationToken: token);
            if (!TryProperty(detail.RootElement, "status", out var state) || state.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("The image API returned no generation status.");
            if (state.GetString() is "pending" or "processing" or "queued" or "running") continue;
            if (state.GetString() is "completed" or "succeeded" or "success")
            {
                ReportCharge(detail.RootElement, onCharge);
                return await ReadImageAsync(detail.RootElement, token, progress, maximumBytes);
            }
            throw new InvalidOperationException("The image provider did not complete the request.");
        }
    }

    private async Task<SKBitmap> ReadImageAsync(JsonElement response, CancellationToken token,
        IProgress<TransferProgress>? progress, int maximumBytes, DirectImageProtocol? protocol = null)
    {
        if (protocol == DirectImageProtocol.ImageChat)
        {
            if (TryProperty(response, "choices", out var choices) && choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0 && TryProperty(choices[0], "message", out var msg) &&
                TryProperty(msg, "images", out var images) && images.ValueKind == JsonValueKind.Array && images.GetArrayLength() == 1 &&
                TryProperty(images[0], "image_url", out var url) && TryProperty(url, "url", out var value) &&
                value.ValueKind == JsonValueKind.String)
                return await DirectImageHttp.ReadImageAsync(value.GetString()!, baseAddress, maximumBytes, progress, token);
            throw new InvalidDataException("The image chat API returned no single image.");
        }
        if (!TryProperty(response, "data", out var entry)) throw new InvalidDataException("The image API returned no image.");
        if (entry.ValueKind == JsonValueKind.Array)
        {
            if (entry.GetArrayLength() != 1) throw new InvalidDataException("The image API did not return exactly one image.");
            entry = entry[0];
        }
        if (TryProperty(entry, "b64_json", out var encoded) && encoded.ValueKind == JsonValueKind.String && encoded.GetString() is { Length: > 0 } base64)
            return base64.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? await DirectImageHttp.ReadImageAsync(base64, baseAddress, maximumBytes, progress, token)
                : DirectImageHttp.DecodeBase64(base64, maximumBytes);
        if (TryProperty(entry, "url", out var raw) && raw.ValueKind == JsonValueKind.String)
            return await DirectImageHttp.ReadImageAsync(raw.GetString()!, baseAddress, maximumBytes, progress, token);
        throw new InvalidDataException("The image API returned no supported image data.");
    }

    private static bool TryProperty(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }
}
