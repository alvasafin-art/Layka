using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Layka.IO;
using Layka.AI;
using SkiaSharp;

namespace Layka.App.AI;

internal sealed partial class DirectImageApi
{
    internal static string DataUrl(byte[] image) => PngPrefix + Convert.ToBase64String(image);

    internal static HttpContent CreateUpscaleBody(byte[] png, int factor, string model = "topaz/image-upscale") => JsonContent.Create(new
    {
        model,
        @async = true,
        input = new { prompt = "", upscale_factor = factor.ToString(System.Globalization.CultureInfo.InvariantCulture),
            images = new[] { new { type = "base64", data = DataUrl(png) } } }
    });

    private static bool UsePolzaMedia(string model, DirectImageFiles? files, IReadOnlyDictionary<string, string[]>? advertised)
    {
        var routes = advertised?.GetValueOrDefault(ImageApiCatalog.EndpointTypes);
        if (routes?.Contains("polza-media") == true) return true;
        if (routes is ["polza-images"]) return false;
        return files is { Images.Count: > 0 } || GeminiImageProfile.IsNanoBanana3Model(model);
    }

    internal HttpContent CreateBody(string model, string prompt, int width, int height, DirectImageFiles? files,
        IReadOnlyDictionary<string, object?>? settings = null, IReadOnlyDictionary<string, string[]>? advertised = null,
        (int Width, int Height)? target = null, DirectImageProtocol? protocol = null, AiTaskKind? operation = null)
    {
        var task = operation ?? (files is { Images.Count: > 0 } ? AiTaskKind.ImageEdit : AiTaskKind.GenerateImage);
        var count = files?.Images.Count ?? 0;
        if (advertised?.GetValueOrDefault("reference_min") is [var min] && int.TryParse(min, out var required) && count < required ||
            advertised?.GetValueOrDefault("reference_limit") is [var max] && int.TryParse(max, out var limit) && count > limit)
            throw new AiOperationUnavailableException("The number of input images is outside the model’s supported range.");
        if (files is { Images.Count: > 1 } && DirectImageProtocols.Denied(advertised, "image[]"))
            throw new AiOperationUnavailableException("This image API model does not accept multiple input images.");
        if (files?.Mask != null && (DirectImageProtocols.Denied(advertised, "mask") ||
            protocol != DirectImageProtocol.Images && (protocol != null || format != ImageApiProvider.OpenAiImages) ||
            DirectImageProtocols.IsBetterTokenNano(this, model)))
            throw new AiOperationUnavailableException("The selected image transport does not accept a native mask.");
        if (protocol == DirectImageProtocol.ImageChat)
        {
            var parts = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = prompt });
            foreach (var image in files?.Images ?? [])
                parts.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = DataUrl(image) } });
            var chat = new JsonObject
            {
                ["model"] = model,
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = parts })
            };
            var betterTokenChat = DirectImageProtocols.IsBetterTokenNano(this, model);
            if (!betterTokenChat) chat["modalities"] = new JsonArray("image", "text");
            if (betterTokenChat || format == ImageApiProvider.OpenRouter)
            {
                var allowed = ImageApiOptions.ForChat(this, model, advertised).ResolutionChoices;
                DirectImageRequestOptions.ValidateTier(settings, allowed);
                var config = new JsonObject
                {
                    ["image_size"] = NanoBanana.Resolution(DirectImageRequestOptions.RequestedTier(settings),
                        NanoBanana.Model3, width, height, allowed),
                    ["aspect_ratio"] = NanoBanana.Aspect(width, height)
                };
                if (DirectImageProtocols.Denied(advertised, "image_size")) config.Remove("image_size");
                if (DirectImageProtocols.Denied(advertised, "aspect_ratio")) config.Remove("aspect_ratio");
                else if (settings?.GetValueOrDefault(ImageApiOptions.AspectSetting) is string chosen &&
                    NanoBanana.SupportsAspect(chosen) &&
                    (advertised?.GetValueOrDefault("aspect_ratio") is not { Length: > 0 } choices || choices.Contains(chosen)))
                    config["aspect_ratio"] = chosen;
                if (betterTokenChat) chat["google"] = new JsonObject { ["image_config"] = config };
                else chat["image_config"] = config;
            }
            else if (DirectImageRequestOptions.RequestedTier(settings) != null)
                throw new AiOperationUnavailableException("This image chat adapter has no documented size parameter. Choose an image endpoint to set the size.");
            var imageConfig = chat["google"]?["image_config"] as JsonObject ?? chat["image_config"] as JsonObject;
            DirectImageRequestOptions.ValidateLegacy(settings,
                imageConfig?.Where(pair => pair.Value is JsonValue).ToDictionary(pair => pair.Key, pair => pair.Value!.GetValue<string>())
                    ?? new Dictionary<string, string>(), advertised);
            DirectImageRequestOptions.Apply(chat, DirectImageProtocol.ImageChat, task, false, settings, advertised);
            return JsonContent.Create(chat);
        }
        var requestProvider = protocol switch
        {
            DirectImageProtocol.OpenRouterImages => ImageApiProvider.OpenRouter,
            DirectImageProtocol.Polza => ImageApiProvider.Polza,
            DirectImageProtocol.Images => ImageApiProvider.OpenAiImages,
            _ => format
        };
        var profile = WireProfile();
        var betterNano = DirectImageProtocols.IsBetterTokenNano(this, model);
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
        if (requestProvider == ImageApiProvider.OpenAiImages && !betterNano && options.Frame is { } frame)
        {
            var pixels = frame.Fit(width, height);
            input["width"] = pixels.Width;
            input["height"] = pixels.Height;
        }
        if (settings?.GetValueOrDefault("upscale_factor") is string factor &&
            DirectImageProtocols.Offered(advertised, "upscale_factor"))
            input["upscale_factor"] = int.Parse(factor, System.Globalization.CultureInfo.InvariantCulture);
        if (settings?.GetValueOrDefault(GeminiImageProfile.BackgroundSetting) is "transparent" &&
            DirectImageProtocols.Resolve(this, model, task, advertised, transparent: true) is { } cutout &&
            (protocol == null || cutout.Protocol == protocol))
            input["background"] = "transparent";
        else if (protocol != null && input["background"]?.GetValue<string>() == "transparent") input.Remove("background");
        if (betterNano)
        {
            var tiers = new[] { "1K", "2K", "4K" };
            DirectImageRequestOptions.ValidateTier(settings, tiers);
            input.Remove("size");
            input.Remove("quality");
            input.Remove("resolution");
            input.Remove("image_resolution");
            if (!DirectImageProtocols.Denied(advertised, "image_size"))
                input["image_size"] = NanoBanana.Resolution(DirectImageRequestOptions.RequestedTier(settings),
                    NanoBanana.Model3, requested.Width, requested.Height, tiers);
            if (!DirectImageProtocols.Denied(advertised, "aspect_ratio")) input["aspect_ratio"] = NanoBanana.Aspect(width, height);
            if (!DirectImageProtocols.Denied(advertised, "response_format")) input["response_format"] = "b64_json";
            if (model == "nano-banana-3" && !DirectImageProtocols.Denied(advertised, "background") &&
                settings?.GetValueOrDefault(GeminiImageProfile.BackgroundSetting) is "opaque")
                input["background"] = "opaque";
        }
        var wireProtocol = protocol ?? (requestProvider switch
        {
            ImageApiProvider.OpenRouter => DirectImageProtocol.OpenRouterImages,
            ImageApiProvider.Polza => DirectImageProtocol.Polza,
            _ => DirectImageProtocol.Images
        });
        DirectImageRequestOptions.ValidateLegacy(settings, input.Where(entry => entry.Value is JsonValue value &&
            value.TryGetValue<string>(out _)).ToDictionary(entry => entry.Key, entry => entry.Value!.GetValue<string>()), advertised);
        DirectImageRequestOptions.Apply(input, wireProtocol, task,
            wireProtocol == DirectImageProtocol.Images && files is { Images.Count: > 0 } && UsesMultipartEdits, settings, advertised);
        if (task == AiTaskKind.GenerateSvg)
        {
            if (DirectImageProtocols.Offered(advertised, "output_format") && advertised!["output_format"].Contains("svg"))
                input["output_format"] = "svg";
            else input.Remove("output_format");
        }
        if (requestProvider == ImageApiProvider.OpenRouter ||
            requestProvider == ImageApiProvider.Polza && UsePolzaMedia(model, files, advertised))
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
            if (requestProvider == ImageApiProvider.OpenRouter && model == "recraft/remove-background")
            {
                input.Remove("background");
                input.Remove("prompt");
            }
            input["model"] = model;
            return JsonContent.Create(input);
        }
        if (!betterNano && !input.ContainsKey("size") && !DirectImageProtocols.Denied(advertised, "size") &&
            advertised == null && profile.Parameters?.Contains("size") != false) input["size"] = size;
        if (!DirectImageProtocols.Denied(advertised, "response_format") &&
            (profile.InlineResult || requestProvider == ImageApiProvider.Polza)) input["response_format"] = "b64_json";
        if (task != AiTaskKind.GenerateSvg && !betterNano && !input.ContainsKey("output_format") && DirectImageProtocols.Offered(advertised, "output_format"))
        {
            var formats = advertised!["output_format"];
            var selected = new[] { "png", "webp", "jpeg" }.FirstOrDefault(format => formats.Length == 0 || formats.Contains(format));
            if (selected != null) input["output_format"] = selected;
        }
        if (files is { Images.Count: > 0 } && Service?.Kind is ImageServiceKind.Grok or ImageServiceKind.BytePlus)
            return ReferenceBody(Service.Kind, input, model, files);
        if (files is not { Images.Count: > 0 })
        {
            input["model"] = model;
            if (advertised == null && profile.Parameters?.Contains("n") != false ||
                DirectImageProtocols.Offered(advertised, "n")) input["n"] = 1;
            return JsonContent.Create(input);
        }

        var form = new MultipartFormDataContent();
        form.Add(new StringContent(model), "model");
        foreach (var (field, value) in input)
            if (value != null) form.Add(new StringContent(value is JsonValue scalar && scalar.TryGetValue<string>(out var text)
                ? text : value.ToJsonString()), field);
        var imageField = files.Images.Count > 1 || DirectImageProtocols.Offered(advertised, "image[]") ? "image[]" : "image";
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

    internal bool UsesMultipartEdits => Service?.Kind is not (ImageServiceKind.Grok or ImageServiceKind.BytePlus);

    private static HttpContent ReferenceBody(ImageServiceKind kind, JsonObject input, string model, DirectImageFiles files)
    {
        input["model"] = model;
        var images = new JsonArray();
        foreach (var image in files.Images)
            images.Add(kind == ImageServiceKind.Grok
                ? new JsonObject { ["type"] = "image_url", ["url"] = DataUrl(image) }
                : JsonValue.Create(DataUrl(image)));
        if (images.Count == 1) input["image"] = images[0]!.DeepClone();
        else input[kind == ImageServiceKind.Grok ? "images" : "image"] = images;
        return JsonContent.Create(input);
    }

    internal async Task<SKBitmap> GenerateAsync(string key, string model, string prompt, int width, int height, DirectImageFiles? files,
        CancellationToken token, Action<ImageApiRate>? onCharge = null, IProgress<TransferProgress>? progress = null,
        IReadOnlyDictionary<string, object?>? settings = null, IReadOnlyDictionary<string, string[]>? advertised = null,
        (int Width, int Height)? target = null, DirectImageProtocol? protocol = null, HttpClient? transport = null,
        AiTaskKind? operation = null, TimeSpan? requestTimeout = null, string? maskOutput = null)
    {
        if (Adapter is { } adapter)
            return await GenerateServiceImageAsync(adapter, key, model, prompt, files, token, progress, transport,
                requestTimeout, onCharge, target ?? (width, height), settings, advertised, operation);
        var polza = protocol == DirectImageProtocol.Polza || protocol == null && format == ImageApiProvider.Polza;
        var edit = polza ? UsePolzaMedia(model, files, advertised) : files is { Images.Count: > 0 };
        return await GenerateAsync(key, edit, CreateBody(model, prompt, width, height, files, settings, advertised, target, protocol, operation),
            token, onCharge, progress, ResponseLimit(model, protocol), protocol, transport,
            requestTimeout, maskOutput, WireProfile());
    }

    private int ResponseLimit(string model, DirectImageProtocol? protocol) =>
        (protocol is DirectImageProtocol.Polza or DirectImageProtocol.OpenRouterImages ||
            format == ImageApiProvider.OpenRouter || protocol == null && format == ImageApiProvider.Polza) &&
        GeminiImageProfile.IsNanoBanana3Model(model) ? MaximumLargeImageResponseBytes : MaximumResponseBytes;

    internal int UpscaleResponseLimit(string model, DirectImageProtocol protocol) =>
        protocol == DirectImageProtocol.Polza ? MaximumResponseBytes : ResponseLimit(model, protocol);

    internal Task<SKBitmap> UpscaleAsync(string key, byte[] png, int factor, CancellationToken token,
        IProgress<TransferProgress>? progress = null, Action<ImageApiRate>? onCharge = null) =>
        GenerateAsync(key, true, CreateUpscaleBody(png, factor), token, onCharge, progress: progress);

    internal Task<SKBitmap> UpscaleAsync(string key, string model, byte[] png, int factor, int width, int height,
        CancellationToken token, Action<ImageApiRate>? onCharge, IProgress<TransferProgress>? progress = null,
        IReadOnlyDictionary<string, string[]>? advertised = null, DirectImageProtocol? protocol = null,
        IReadOnlyDictionary<string, object?>? executionSettings = null, HttpClient? transport = null)
    {
        if (DirectImageProtocols.Denied(advertised, "upscale_factor"))
            throw new AiOperationUnavailableException("This image API model does not offer upscaling.");
        var selectedFactor = factor.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (advertised?.GetValueOrDefault("upscale_factor") is { Length: > 0 } factors && !factors.Contains(selectedFactor))
            throw new AiOperationUnavailableException("The image API model does not offer the requested upscale factor.");
        if (protocol == DirectImageProtocol.Polza || protocol == null && format == ImageApiProvider.Polza)
        {
            var input = new JsonObject
            {
                ["prompt"] = "", ["upscale_factor"] = selectedFactor,
                ["images"] = new JsonArray(new JsonObject { ["type"] = "base64", ["data"] = DataUrl(png) })
            };
            DirectImageRequestOptions.Apply(input, DirectImageProtocol.Polza, AiTaskKind.Upscale, false, executionSettings, advertised);
            return GenerateAsync(key, true, JsonContent.Create(new JsonObject { ["model"] = model, ["async"] = true, ["input"] = input }),
                token, onCharge, progress, protocol: protocol, transport: transport);
        }
        if (protocol != DirectImageProtocol.Images || !DirectImageProtocols.Offered(advertised, "upscale_factor"))
            throw new AiOperationUnavailableException("This image API model does not offer upscaling.");
        if (advertised!.GetValueOrDefault("size") is { Length: > 0 } sizes &&
            !sizes.Contains($"{width}x{height}", StringComparer.OrdinalIgnoreCase))
            throw new AiOperationUnavailableException("The image API model does not offer the requested upscale dimensions.");
        var settings = new Dictionary<string, object?>(executionSettings ?? new Dictionary<string, object?>())
            { ["upscale_factor"] = selectedFactor };
        return GenerateAsync(key, model, "Upscale the source image. Preserve its content and framing.",
            width, height, new DirectImageFiles([png]), token, onCharge, progress, settings, advertised, protocol: protocol, transport: transport, operation: AiTaskKind.Upscale);
    }

    private async Task<SKBitmap> GenerateAsync(string key, bool edit, HttpContent body, CancellationToken token,
        Action<ImageApiRate>? onCharge = null, IProgress<TransferProgress>? progress = null,
        int maximumBytes = MaximumResponseBytes, DirectImageProtocol? protocol = null, HttpClient? transport = null,
        TimeSpan? requestTimeout = null, string? maskOutput = null, DirectImageWireProfile? profile = null)
    {
        var endpoint = protocol is { } selected ? RequestEndpoint(selected, edit) : Endpoint(edit);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new MeasuredHttpContent(body, progress, "Waiting for image provider…", singleUpload: true)
        };
        key = RequestKey(key);
        using var deadline = DirectImageHttp.StartDeadline(token, requestTimeout);
        var costReported = false;
        var stage = "The image API did not return a response.";
        try
        {
            DirectImageHttp.Authorize(request, key);
            var http = transport ?? DirectImageHttp.ApiClient(endpoint);
            using var response = await SendAsync(http, request, deadline.Token);
            stage = "Could not read the image API response.";
            using var bodyStream = await DirectImageHttp.ReadBoundedAsync(response.Content, progress, maximumBytes, deadline.Token);
            if (response.Content.Headers.ContentType?.MediaType is "image/png" or "image/jpeg" or "image/webp" or "application/octet-stream")
            {
                if (maskOutput != null) throw new InvalidDataException("The image API returned no separate foreground mask.");
                return DirectImageHttp.CompleteImage(DirectImageGenerator.Decode(bodyStream, pngOnly: false, maximumBytes: maximumBytes),
                    deadline.Token);
            }
            using var json = await JsonDocument.ParseAsync(bodyStream, cancellationToken: deadline.Token);
            ReportCharge(json.RootElement);
            stage = "Could not obtain the image API result.";
            var image = edit && (protocol == DirectImageProtocol.Polza || protocol == null && format == ImageApiProvider.Polza)
                ? await ReadPolzaMediaAsync(http, endpoint, json.RootElement, key, deadline.Token, ReportCharge, progress, maximumBytes, maskOutput)
                : await ReadImageAsync(json.RootElement, deadline.Token, progress, maximumBytes, protocol, maskOutput, profile?.ResultArray);
            return DirectImageHttp.CompleteImage(image, deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException(Locale.T("The image API request timed out.") + " " + DirectImageHttp.WithChargeStatus(stage, costReported)); }
        catch (Exception error) when (error is HttpRequestException or IOException)
        { throw new InvalidOperationException(DirectImageHttp.WithChargeStatus(stage, costReported)); }
        catch (JsonException)
        { throw new InvalidDataException(DirectImageHttp.WithChargeStatus("The image API returned an invalid image response.", costReported)); }
        catch (FormatException)
        { throw new InvalidDataException(DirectImageHttp.WithChargeStatus("The image API returned invalid image data.", costReported)); }
        catch (InvalidDataException error)
        { throw new InvalidDataException(DirectImageHttp.WithChargeStatus(error.Message, costReported)); }

        void ReportCharge(JsonElement result)
        {
            var openRouter = protocol == DirectImageProtocol.OpenRouterImages || format == ImageApiProvider.OpenRouter;
            var service = ImageApiProviders.Match(endpoint)?.Name;
            if (costReported || ImageApiRate.FromResponse(result, openRouter ? "USD" : null, service) is not { } charge) return;
            costReported = true;
            onCharge?.Invoke(charge);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, CancellationToken token)
    {
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.IsSuccessStatusCode) return response;
        using (response) throw await DirectImageHttp.FailureAsync(response, token);
    }

    private async Task<SKBitmap> ReadPolzaMediaAsync(HttpClient client, Uri endpoint, JsonElement reply, string key, CancellationToken token,
        Action<JsonElement> reportCharge, IProgress<TransferProgress>? progress, int maximumBytes, string? maskOutput)
    {
        if (TryProperty(reply, "data", out var ready) && (ready.ValueKind == JsonValueKind.Object ||
            ready.ValueKind == JsonValueKind.Array && ready.GetArrayLength() > 0))
            return await ReadImageAsync(reply, token, progress, maximumBytes, maskOutput: maskOutput);
        if (!TryProperty(reply, "id", out var idNode) || idNode.ValueKind != JsonValueKind.String || idNode.GetString() is not { Length: > 0 and <= 128 } id
            || id.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
            throw new InvalidDataException("The image API returned no generation identifier.");
        var statusUrl = new Uri(endpoint.AbsoluteUri + "/" + id);
        progress?.Report(new("Waiting for image provider…"));
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(3), token);
            using var request = new HttpRequestMessage(HttpMethod.Get, statusUrl);
            DirectImageHttp.Authorize(request, key);
            using var response = await SendAsync(client, request, token);
            using var body = await DirectImageHttp.ReadBoundedAsync(response.Content, null, maximumBytes, token);
            using var detail = await JsonDocument.ParseAsync(body, cancellationToken: token);
            reportCharge(detail.RootElement);
            if (!TryProperty(detail.RootElement, "status", out var state) || state.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("The image API returned no generation status.");
            if (state.GetString() is "pending" or "processing" or "queued" or "running") continue;
            if (state.GetString() is "completed" or "succeeded" or "success")
                return await ReadImageAsync(detail.RootElement, token, progress, maximumBytes, maskOutput: maskOutput);
            throw new InvalidDataException("The image provider did not complete the request.");
        }
    }

    private async Task<SKBitmap> ReadImageAsync(JsonElement response, CancellationToken token,
        IProgress<TransferProgress>? progress, int maximumBytes, DirectImageProtocol? protocol = null, string? maskOutput = null,
        string? resultArray = null)
    {
        if (protocol == DirectImageProtocol.ImageChat)
        {
            if (TryProperty(response, "choices", out var choices) && choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0 && TryProperty(choices[0], "message", out var msg) &&
                TryProperty(msg, "images", out var images) && images.ValueKind == JsonValueKind.Array && images.GetArrayLength() == 1 &&
                TryProperty(images[0], "image_url", out var url) && TryProperty(url, "url", out var value) &&
                value.ValueKind == JsonValueKind.String)
                return await DirectImageHttp.ReadImageAsync(value.GetString()!, baseAddress, maximumBytes, progress, token);
            if (TryProperty(response, "choices", out choices) && choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0 && TryProperty(choices[0], "message", out msg) &&
                TryProperty(msg, "content", out var content))
            {
                var dataUrl = ChatImage(content);
                if (dataUrl != null) return await DirectImageHttp.ReadImageAsync(dataUrl, baseAddress, maximumBytes, progress, token);
            }
            throw new InvalidDataException("The image chat API returned no single image.");
        }
        if (!TryProperty(response, "data", out var entry) &&
            (resultArray == null || !TryProperty(response, resultArray, out entry)))
            throw new InvalidDataException("The image API returned no image.");
        if (entry.ValueKind == JsonValueKind.Array)
        {
            if (entry.GetArrayLength() != 1) throw new InvalidDataException("The image API did not return exactly one image.");
            entry = entry[0];
        }
        if (maskOutput != null)
        {
            if (!TryProperty(entry, "mask", out var mask))
                throw new InvalidDataException("The image API returned no separate foreground mask.");
            if (mask.ValueKind == JsonValueKind.String && mask.GetString() is { } maskData)
                return maskData.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || Uri.TryCreate(maskData, UriKind.Absolute, out _)
                    ? await DirectImageHttp.ReadImageAsync(maskData, baseAddress, maximumBytes, progress, token)
                    : DirectImageHttp.DecodeBase64(maskData, maximumBytes);
            entry = mask;
        }
        return await ReadPlaneAsync(entry, maximumBytes, progress, token);
    }

    private async Task<SKBitmap> ReadPlaneAsync(JsonElement entry, int maximumBytes,
        IProgress<TransferProgress>? progress, CancellationToken token)
    {
        if (TryProperty(entry, "b64_json", out var encoded) && encoded.ValueKind == JsonValueKind.String && encoded.GetString() is { Length: > 0 } base64)
            return base64.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? await DirectImageHttp.ReadImageAsync(base64, baseAddress, maximumBytes, progress, token)
                : DirectImageHttp.DecodeBase64(base64, maximumBytes);
        if (TryProperty(entry, "url", out var raw) && raw.ValueKind == JsonValueKind.String)
            return await DirectImageHttp.ReadImageAsync(raw.GetString()!, baseAddress, maximumBytes, progress, token);
        throw new InvalidDataException("The image API returned no supported image data.");
    }

    private static string? ChatImage(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String && content.GetString() is { } text)
        {
            if (text.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return text;
            var start = text.IndexOf("](data:image/", StringComparison.OrdinalIgnoreCase);
            if (start >= 0 && text.IndexOf(')', start + 2) is var end && end > start + 2)
                return text[(start + 2)..end];
        }
        if (content.ValueKind == JsonValueKind.Array)
            foreach (var part in content.EnumerateArray())
                if (TryProperty(part, "image_url", out var image) && TryProperty(image, "url", out var url) &&
                    url.ValueKind == JsonValueKind.String) return url.GetString();
        return null;
    }

    private static bool TryProperty(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }
}
