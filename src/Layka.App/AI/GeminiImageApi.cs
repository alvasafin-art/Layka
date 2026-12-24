using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Layka.AI;
using Layka.IO;
using SkiaSharp;

namespace Layka.App.AI;

internal static class GeminiImageProfile
{
    internal const string Host = "generativelanguage.googleapis.com";
    internal const string EngineId = "gemini-direct-nano-banana-3";
    internal const string OpenRouterEngineId = "openrouter-nano-banana-3";
    internal const string PolzaEngineId = "polza-nano-banana-3";
    internal const string GatewayModel = "google/" + NanoBanana.Model3;
    internal const string BackgroundSetting = "nanoBananaBackground";
    internal const string WebSearchSetting = "geminiWebSearch";
    internal const string ImageSearchSetting = "geminiImageSearch";
    internal static readonly string[] Backgrounds = ["auto", "opaque", "transparent"];
    internal static readonly string[] UpscaleSizes = ["2K", "4K", "8K"];
    internal static readonly string[] MaskSizes = ["1K", "2K"];

    internal static IReadOnlyList<string> AvailableUpscaleSizes(int width, int height) =>
        Math.Max(width, height) >= 4096 || ((width + 31L) / 32) * ((height + 31L) / 32) > 2048
            ? UpscaleSizes : UpscaleSizes[..2];

    internal static bool IsNanoBanana3Model(string? model) => model is NanoBanana.Model3 or GatewayModel;

    internal static bool IsHost(Uri uri) => uri.IdnHost.Equals(Host, StringComparison.OrdinalIgnoreCase);
    internal static bool IsNativeAddress(Uri uri) => IsHost(uri) &&
        !uri.AbsolutePath.Split('/').Contains("openai", StringComparer.OrdinalIgnoreCase);

    internal static string DecompositionPrompt(string prompt)
    {
        const string layout = "Return separate full-canvas PNG layers. Return the reconstructed background first, " +
            "then a transparent layer for each selected object or requested group in stacking order. " +
            "Preserve the original position, scale and framing. Reconstruct only the areas hidden by the selected objects. ";
        return layout + (string.IsNullOrWhiteSpace(prompt)
            ? "Choose the main foreground objects to separate."
            : "Separate only the objects requested below. Keep everything else in the background. " +
              "If a single object is requested, return only the background and that object on its own layer.\n" + prompt.Trim());
    }

    internal static bool IsSpecialOperation(AiTaskKind task) => task == AiTaskKind.Upscale || IsLayered(task);

    internal static bool IsLayered(AiTaskKind task) =>
        task is AiTaskKind.DecomposeImage or AiTaskKind.GenerateSvg;

    internal static string? GatewayEngineId(ImageApiProvider provider) => provider switch
    {
        ImageApiProvider.OpenRouter => OpenRouterEngineId,
        ImageApiProvider.Polza => PolzaEngineId,
        _ => null
    };

    internal static bool IsGatewayEngine(string? engineId) => engineId is OpenRouterEngineId or PolzaEngineId;
}

internal static class GeminiImageApi
{
    internal static JsonObject CreateRequest(string model, AiTaskKind task, string prompt, int width, int height,
        DirectImageFiles? files, IReadOnlyDictionary<string, object?>? settings)
    {
        var upscale = task == AiTaskKind.Upscale;
        var svg = task == AiTaskKind.GenerateSvg;
        var layers = task == AiTaskKind.DecomposeImage;
        var masked = files?.Mask != null;
        var resolution = DirectImageRequestOptions.RequestedTier(settings);
        var input = new JsonArray();
        if (!upscale) input.Add(new JsonObject { ["type"] = "text", ["text"] = prompt });
        if (files is { Images.Count: > 0 })
        {
            input.Add(Image(files.Images[0], files.Mask == null ? null : "base_image"));
            if (files.Mask != null) input.Add(Image(files.Mask, "mask"));
            foreach (var reference in files.Images.Skip(1)) input.Add(Image(reference));
        }

        var available = upscale ? GeminiImageProfile.AvailableUpscaleSizes(width, height) :
            masked || svg ? GeminiImageProfile.MaskSizes : null;
        if (available != null && !NanoBanana.IsAutoResolution(resolution) && !available.Contains(resolution))
            resolution = "2K";
        var output = new JsonObject
        {
            ["type"] = "image",
            ["mime_type"] = "image/png",
            ["image_size"] = NanoBanana.Resolution(resolution, NanoBanana.Model3, width, height, available)
        };
        var config = new JsonObject();
        if (upscale) config["image_config"] = new JsonObject { ["task"] = "upscale" };
        else
        {
            config["thinking_level"] = NanoBanana.ThinkingLevel(settings?.GetValueOrDefault(NanoBanana.ThinkingSetting) as string)
                .ToLowerInvariant();
            if (svg) config["image_config"] = new JsonObject { ["task"] = "svg_layering" };
            else if (!masked && width > 0 && height > 0) output["aspect_ratio"] = NanoBanana.Aspect(width, height);
            if (!svg)
            {
                var background = settings?.GetValueOrDefault(GeminiImageProfile.BackgroundSetting) as string;
                output["background"] = layers || !GeminiImageProfile.Backgrounds.Contains(background) ? "auto" : background;
            }
        }
        var request = new JsonObject
        {
            ["model"] = model, ["input"] = input, ["generation_config"] = config, ["response_format"] = output
        };
        if (svg) request["response_modalities"] = new JsonArray("text", "image");
        var searches = new JsonArray();
        if (settings?.GetValueOrDefault(GeminiImageProfile.WebSearchSetting) is true) searches.Add("web_search");
        if (settings?.GetValueOrDefault(GeminiImageProfile.ImageSearchSetting) is true) searches.Add("image_search");
        if (!upscale && !svg && files?.Mask == null && searches.Count > 0)
            request["tools"] = new JsonArray(new JsonObject { ["type"] = "google_search", ["search_types"] = searches });
        return request;
    }

    private static JsonObject Image(byte[] bytes, string? role = null)
    {
        var part = new JsonObject { ["type"] = "image", ["mime_type"] = "image/png", ["data"] = Convert.ToBase64String(bytes) };
        if (role != null)
            part["annotations"] = new JsonArray(new JsonObject { ["type"] = "image_metadata", ["reference_type"] = role });
        return part;
    }

    internal static JsonObject CreateContentRequest(string model, DirectImageContract contract, AiTaskKind task,
        string prompt, int width, int height, DirectImageFiles? files, IReadOnlyDictionary<string, object?>? settings)
    {
        var masked = files?.Mask != null;
        var svg = task == AiTaskKind.GenerateSvg;
        if (masked && (!contract.Mask || files!.Images.Count == 0 || svg))
            throw new InvalidOperationException("The selected Gemini transport cannot combine these inputs with a native mask.");
        var parts = new JsonArray(new JsonObject { ["text"] = prompt });
        if (files is { Images.Count: > 0 })
        {
            parts.Add(Part(files.Images[0], masked ? "BASE_IMAGE" : null));
            if (masked) parts.Add(Part(files.Mask!, "MASK"));
            foreach (var image in files.Images.Skip(1)) parts.Add(Part(image, null));
        }
        var sizes = masked || svg ? GeminiImageProfile.MaskSizes : new[] { "1K", "2K", "4K" };
        DirectImageRequestOptions.ValidateTier(settings, sizes);
        var selected = DirectImageRequestOptions.RequestedTier(settings);
        if (model.StartsWith("gemini-2.5-flash-image", StringComparison.Ordinal) && selected != null)
            throw new AiOperationUnavailableException("This Gemini model has a fixed output resolution.");
        var config = new JsonObject { ["aspectRatio"] = NanoBanana.Aspect(Math.Max(1, width), Math.Max(1, height)) };
        // Legacy Flash Image only accepts aspect ratio. Its output size is fixed.
        if (!model.StartsWith("gemini-2.5-flash-image", StringComparison.Ordinal))
            config["imageSize"] = NanoBanana.Resolution(selected, NanoBanana.Model3, width, height, sizes);
        if (svg) config["task"] = "SVG_LAYERING";
        if (!GeminiImageProfile.IsLayered(task) && DirectImageRequestOptions.IsExplicit(settings, GeminiImageProfile.BackgroundSetting))
        {
            var background = (string)settings![GeminiImageProfile.BackgroundSetting]!;
            if (!contract.Transparent || !GeminiImageProfile.Backgrounds.Contains(background))
                throw new AiOperationUnavailableException("The selected Gemini transport does not support this background setting.");
            config["background"] = background;
        }
        if (DirectImageRequestOptions.IsExplicit(settings, ImageApiOptions.QualitySetting) ||
            DirectImageRequestOptions.IsExplicit(settings, ImageApiOptions.ReasoningSetting))
            throw new AiOperationUnavailableException("The selected Gemini transport does not support the selected quality or reasoning setting.");
        return new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = parts }),
            ["generationConfig"] = new JsonObject { ["responseModalities"] = new JsonArray("IMAGE"), ["imageConfig"] = config }
        };

        static JsonObject Part(byte[] bytes, string? role)
        {
            var value = new JsonObject { ["inlineData"] = new JsonObject
            { ["data"] = Convert.ToBase64String(bytes), ["mimeType"] = "image/png" } };
            if (role != null) value["imageMetadata"] = new JsonObject { ["referenceType"] = role };
            return value;
        }
    }

    internal static async Task<ImageGenerationResult> SendAsync(Uri endpoint, string key, string model, AiTaskKind task, string prompt,
        int width, int height, DirectImageFiles? files, IReadOnlyDictionary<string, object?>? settings,
        CancellationToken token, IProgress<TransferProgress>? progress = null, HttpClient? transport = null,
        DirectImageContract? contract = null, bool betterToken = false, Action<ImageApiRate>? onCharge = null,
        IReadOnlyDictionary<string, string[]>? advertised = null, TimeSpan? requestTimeout = null)
    {
        var native = contract?.Protocol == DirectImageProtocol.GeminiContent;
        if ((native || files?.Mask != null || task is AiTaskKind.Upscale or AiTaskKind.GenerateSvg) &&
            (settings?.GetValueOrDefault(GeminiImageProfile.WebSearchSetting) is true ||
                settings?.GetValueOrDefault(GeminiImageProfile.ImageSearchSetting) is true))
            throw new AiOperationUnavailableException("This image operation does not support Gemini search options.");
        if (files?.Mask != null && DirectImageProtocols.Denied(advertised, "mask"))
            throw new AiOperationUnavailableException("The selected image transport does not accept a native mask.");
        if (files?.Mask != null || task == AiTaskKind.GenerateSvg)
            DirectImageRequestOptions.ValidateTier(settings, GeminiImageProfile.MaskSizes);
        if (!native && task == AiTaskKind.Upscale)
            DirectImageRequestOptions.ValidateTier(settings, GeminiImageProfile.AvailableUpscaleSizes(width, height));
        var payload = native ? CreateContentRequest(model, contract!, task, prompt, width, height, files, settings)
            : CreateRequest(model, task, prompt, width, height, files, settings);
        if (native && payload["generationConfig"]?["imageConfig"] is JsonObject config)
        {
            if (DirectImageProtocols.Denied(advertised, "image_size"))
            {
                if (DirectImageRequestOptions.RequestedTier(settings) != null)
                    throw new AiOperationUnavailableException("The model does not support a fixed image resolution.");
                config.Remove("imageSize");
            }
            if (DirectImageProtocols.Denied(advertised, "aspect_ratio")) config.Remove("aspectRatio");
            else if (files?.Mask == null && settings?.GetValueOrDefault(ImageApiOptions.AspectSetting) is string chosen &&
                NanoBanana.SupportsAspect(chosen) &&
                (advertised?.GetValueOrDefault("aspect_ratio") is not { Length: > 0 } choices || choices.Contains(chosen)))
                config["aspectRatio"] = chosen;
            DirectImageRequestOptions.ValidateLegacy(settings, new Dictionary<string, string>
            {
                ["image_size"] = config["imageSize"]?.GetValue<string>() ?? "",
                ["background"] = config["background"]?.GetValue<string>() ?? "",
                ["aspect_ratio"] = config["aspectRatio"]?.GetValue<string>() ?? ""
            }, advertised);
        }
        if (!native && payload["response_format"] is JsonObject responseImage)
        {
            DirectImageRequestOptions.ValidateLegacy(settings, new Dictionary<string, string>
            {
                ["image_size"] = responseImage["image_size"]?.GetValue<string>() ?? "",
                ["background"] = responseImage["background"]?.GetValue<string>() ?? "",
                ["aspect_ratio"] = responseImage["aspect_ratio"]?.GetValue<string>() ?? ""
            }, advertised);
        }
        DirectImageRequestOptions.Apply(payload, native ? DirectImageProtocol.GeminiContent : DirectImageProtocol.GeminiInteractions,
            task, false, settings, advertised);
        var body = JsonContent.Create(payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new MeasuredHttpContent(body, progress, "Waiting for Gemini…", singleUpload: true)
        };
        request.Headers.Add("x-goog-api-key", DirectImageHttp.RequireKey(key));
        if (native && betterToken) request.Headers.Add("X-BetterToken-Max-Images", task == AiTaskKind.DecomposeImage ? "6" : "1");
        if (!native) request.Headers.Add("Api-Revision", "2026-05-20");
        using var deadline = DirectImageHttp.StartDeadline(token, requestTimeout);
        var costReported = false;
        var stage = "The image API did not return a response.";
        try
        {
            using var response = await (transport ?? DirectImageHttp.ApiClient(endpoint)).SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode)
                throw await DirectImageHttp.FailureAsync(response, deadline.Token,
                    geminiCapability: !native && GeminiImageProfile.IsSpecialOperation(task));
            stage = "Could not read the image API response.";
            const int maximumBytes = 256 * 1024 * 1024;
            using var stream = await DirectImageHttp.ReadBoundedAsync(response.Content, progress, maximumBytes, deadline.Token);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token);
            if (ImageApiRate.FromResponse(json.RootElement, null) is { } rate)
            {
                costReported = true;
                onCharge?.Invoke(rate);
            }
            var result = ReadResult(json.RootElement, task);
            if (deadline.IsCancellationRequested)
            {
                result.Dispose();
                deadline.Token.ThrowIfCancellationRequested();
            }
            if (result.Images.Count <= (task == AiTaskKind.DecomposeImage ? 6 : 1)) return result;
            result.Dispose();
            throw new InvalidDataException("Gemini returned more images than requested.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException(Locale.T("The image API request timed out.") + " " + DirectImageHttp.WithChargeStatus(stage, costReported)); }
        catch (Exception error) when (error is HttpRequestException or IOException)
        { throw new InvalidOperationException(DirectImageHttp.WithChargeStatus(stage, costReported)); }
        catch (Exception error) when (error is JsonException or FormatException or KeyNotFoundException or ArgumentException)
        { throw new InvalidDataException(DirectImageHttp.WithChargeStatus("Gemini returned an invalid image response.", costReported)); }
        catch (InvalidDataException error)
        { throw new InvalidDataException(DirectImageHttp.WithChargeStatus(error.Message, costReported)); }
    }

    internal static ImageGenerationResult ReadResult(JsonElement response, AiTaskKind? task = null)
    {
        var result = new ImageGenerationResult();
        try
        {
            if (response.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Gemini returned an invalid image response.");
            if (response.TryGetProperty("promptFeedback", out var feedback) &&
                feedback.ValueKind == JsonValueKind.Object && feedback.TryGetProperty("blockReason", out _))
                throw new InvalidOperationException("The image provider blocked this request with its content filter.");
            if (response.TryGetProperty("candidates", out var candidates) && candidates.ValueKind == JsonValueKind.Array)
                foreach (var candidate in candidates.EnumerateArray())
                {
                    if (task == AiTaskKind.DecomposeImage && candidates.GetArrayLength() > 1)
                        throw new InvalidDataException(Locale.T("Expected separate layers with the same canvas size."));
                    if (candidate.TryGetProperty("finishReason", out var reason) && reason.GetString() is "SAFETY" or "IMAGE_SAFETY")
                        throw new InvalidOperationException("The image provider blocked this request with its content filter.");
                    if (!candidate.TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts)) continue;
                    foreach (var part in parts.EnumerateArray())
                    {
                        if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True) continue;
                        if (task == AiTaskKind.GenerateSvg && (part.TryGetProperty("toolCall", out var call) || part.TryGetProperty("tool_call", out call))
                            && call.ValueKind == JsonValueKind.Object && call.TryGetProperty("args", out var args)
                            && args.ValueKind == JsonValueKind.Object && args.TryGetProperty("svg_code", out var code)
                            && code.ValueKind == JsonValueKind.String && code.GetString() is { Length: > 0 } xml)
                        {
                            if (System.Text.Encoding.UTF8.GetByteCount(xml) > Layka.Model.SmartObjectSource.MaxOriginalSvgBytes)
                                throw new InvalidDataException("Gemini returned an SVG that exceeds the response size limit.");
                            SetSource(System.Text.Encoding.UTF8.GetBytes(xml));
                        }
                        if ((!part.TryGetProperty("inlineData", out var blob) && !part.TryGetProperty("inline_data", out blob)) ||
                            !blob.TryGetProperty("data", out var data)) continue;
                        Add(data, blob.TryGetProperty("mimeType", out var mime) ? mime : blob.GetProperty("mime_type"));
                    }
                }
            if (response.TryGetProperty("steps", out var steps))
                foreach (var step in steps.EnumerateArray())
                    if (step.GetProperty("type").GetString() == "model_output" && step.TryGetProperty("content", out var content))
                        foreach (var part in content.EnumerateArray())
                            if (part.GetProperty("type").GetString() == "image" && part.TryGetProperty("data", out var data))
                                Add(data, part.GetProperty("mime_type"));
            if (task == AiTaskKind.GenerateSvg && result.Svg == null)
                throw new InvalidDataException(Locale.T("The provider returned no SVG source."));
            if (result.Svg == null && result.Images.Count == 0) throw new InvalidDataException("Gemini returned no image.");
            return result;
        }
        catch { result.Dispose(); throw; }

        void SetSource(byte[] source)
        {
            if (result.Svg != null && !source.AsSpan().SequenceEqual(result.Svg))
                throw new InvalidDataException(Locale.T("Expected one SVG source from the provider."));
            result.Svg = source;
        }

        void Add(JsonElement data, JsonElement mime)
        {
            var type = mime.GetString()?.Split(';', 2)[0].Trim().ToLowerInvariant();
            if (type == "image/svg+xml")
            {
                const int maximumSvgBase64Characters = 16 * 1024 * 1024;
                if (data.GetString()?.Length > maximumSvgBase64Characters)
                    throw new InvalidDataException("Gemini returned an SVG that exceeds the response size limit.");
                SetSource(data.GetBytesFromBase64());
            }
            else if (task != AiTaskKind.GenerateSvg && type is "image/png" or "image/jpeg" or "image/webp")
            {
                if (result.Images.Count >= 6) throw new InvalidDataException("Gemini returned too many image parts.");
                result.Images.Add(DirectImageHttp.DecodeBase64(data.GetString().AsSpan(), 192 * 1024 * 1024));
            }
        }
    }
}
