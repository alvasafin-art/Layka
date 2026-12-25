using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using Layka.AI;
using Layka.IO;
using Layka.Model;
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

    internal static string[] ContentSizes(DirectImageContract contract, AiTaskKind task, bool masked) =>
        masked || task == AiTaskKind.GenerateSvg ? MaskSizes : task == AiTaskKind.Upscale ? UpscaleSizes :
        contract.Supports8K ? ["1K", "2K", "4K", "8K"] : ["1K", "2K", "4K"];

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
            ["image_size"] = NanoBanana.Resolution(resolution, NanoBanana.Model3, width, height, available)
        };
        // SVG layering returns both the editable source and a preview.
        if (!svg) output["mime_type"] = "image/png";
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
        var upscale = task == AiTaskKind.Upscale;
        if (upscale && (!contract.Upscale || files is not { Images.Count: > 0 } || masked))
            throw new AiOperationUnavailableException("Upscaling requires a supported source image.");
        var parts = new JsonArray();
        if (!upscale) parts.Add(new JsonObject { ["text"] = prompt });
        if (files is { Images.Count: > 0 })
        {
            parts.Add(Part(files.Images[0], masked ? "BASE_IMAGE" : null));
            if (masked) parts.Add(Part(files.Mask!, "MASK"));
            foreach (var image in files.Images.Skip(1)) parts.Add(Part(image, null));
        }
        var sizes = upscale ? GeminiImageProfile.AvailableUpscaleSizes(width, height)
            : GeminiImageProfile.ContentSizes(contract, task, masked);
        DirectImageRequestOptions.ValidateTier(settings, sizes);
        var selected = DirectImageRequestOptions.RequestedTier(settings);
        if (model.StartsWith("gemini-2.5-flash-image", StringComparison.Ordinal) && selected != null)
            throw new AiOperationUnavailableException("This Gemini model has a fixed output resolution.");
        var config = new JsonObject { ["aspectRatio"] = NanoBanana.Aspect(Math.Max(1, width), Math.Max(1, height)) };
        // Legacy Flash Image only accepts aspect ratio. Its output size is fixed.
        if (!model.StartsWith("gemini-2.5-flash-image", StringComparison.Ordinal))
            config["imageSize"] = NanoBanana.Resolution(selected, NanoBanana.Model3, width, height, sizes);
        if (upscale) config.Remove("aspectRatio");
        if (svg) config["task"] = "SVG_LAYERING";
        if (upscale) config["task"] = "UPSCALE";
        if (!upscale && !GeminiImageProfile.IsLayered(task) && DirectImageRequestOptions.IsExplicit(settings, GeminiImageProfile.BackgroundSetting))
        {
            var background = (string)settings![GeminiImageProfile.BackgroundSetting]!;
            if (!contract.Transparent || !GeminiImageProfile.Backgrounds.Contains(background))
                throw new AiOperationUnavailableException("The selected Gemini transport does not support this background setting.");
            config["background"] = background;
        }
        if (DirectImageRequestOptions.IsExplicit(settings, ImageApiOptions.QualitySetting) ||
            DirectImageRequestOptions.IsExplicit(settings, ImageApiOptions.ReasoningSetting))
            throw new AiOperationUnavailableException("The selected Gemini transport does not support the selected quality or reasoning setting.");
        var modalities = svg ? new JsonArray("TEXT", "IMAGE") : new JsonArray("IMAGE");
        return new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = parts }),
            ["generationConfig"] = new JsonObject { ["responseModalities"] = modalities, ["imageConfig"] = config }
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
            else if (task is not (AiTaskKind.Upscale or AiTaskKind.GenerateSvg) && files?.Mask == null && settings?.GetValueOrDefault(ImageApiOptions.AspectSetting) is string chosen &&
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
        DirectImageHttp.Authorize(request, key, gemini: true);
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
                throw new InvalidDataException(Locale.T("Gemini returned an invalid image response."));
            if (response.TryGetProperty("promptFeedback", out var feedback) &&
                feedback.ValueKind == JsonValueKind.Object && feedback.TryGetProperty("blockReason", out _))
                throw new InvalidOperationException("The image provider blocked this request with its content filter.");
            if (response.TryGetProperty("candidates", out var candidates) && candidates.ValueKind == JsonValueKind.Array)
                foreach (var candidate in candidates.EnumerateArray())
                {
                    if (candidate.ValueKind != JsonValueKind.Object) continue;
                    if (task == AiTaskKind.DecomposeImage && candidates.GetArrayLength() > 1)
                        throw new InvalidDataException(Locale.T("Expected separate layers with the same canvas size."));
                    if (candidate.TryGetProperty("finishReason", out var reason) && reason.ValueKind == JsonValueKind.String &&
                        reason.GetString() is "SAFETY" or "IMAGE_SAFETY")
                        throw new InvalidOperationException("The image provider blocked this request with its content filter.");
                }
            var parts = CollectResponseParts(response);
            var svg = ExtractSvg(parts, out var sawRaster, task == AiTaskKind.GenerateSvg);
            if (svg != null) result.Svg = svg;
            if (task != AiTaskKind.GenerateSvg)
                foreach (var part in parts)
                {
                    if (!TryInlineData(part, out var mime, out var data) || mime is not ("image/png" or "image/jpeg" or "image/webp")) continue;
                    if (result.Images.Count >= 6) throw new InvalidDataException(Locale.T("Gemini returned too many image parts."));
                    result.Images.Add(DirectImageHttp.DecodeBase64(data.AsSpan(), 192 * 1024 * 1024));
                }
            if (task == AiTaskKind.GenerateSvg && result.Svg == null)
            {
                if (sawRaster)
                    throw new InvalidDataException(Locale.T("The selected provider returned a raster image instead of SVG. Choose a model that supports editable SVG output."));
                throw new InvalidDataException(Locale.T("The provider returned no SVG source."));
            }
            if (result.Svg == null && result.Images.Count == 0)
                throw new InvalidDataException(Locale.T("Gemini returned no image."));
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private const string SvgMimeType = "image/svg+xml";
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private static readonly string[] CallFields = ["toolCall", "tool_call", "functionCall", "function_call"];
    private static readonly string[] SvgArgumentFields = ["svg_code", "svgCode", "svg"];

    /// <summary>
    /// Extracts the single SVG source from parsed response parts. Strict priority: inline
    /// image/svg+xml parts, then tool/function call arguments, then SVG fragments in text parts
    /// (raw or in a fenced block). Lower tiers are ignored when a higher tier yields a source;
    /// conflicting distinct sources within the chosen tier are refused.
    /// </summary>
    private static byte[]? ExtractSvg(IReadOnlyList<JsonElement> parts, out bool sawRaster, bool includeCallsAndText)
    {
        sawRaster = false;
        var inline = new List<string>();
        foreach (var part in parts)
        {
            if (!TryInlineData(part, out var mime, out var data)) continue;
            if (mime == SvgMimeType) inline.Add(data);
            else if (mime.StartsWith("image/", StringComparison.Ordinal)) sawRaster = true;
        }
        if (inline.Count > 0) return ResolveSvg(inline.Select(DecodeInlineSvg));
        // Only SVG generation interprets tool calls and prose as artwork. Ordinary image
        // responses may mention <svg> in explanatory text without returning artwork.
        if (!includeCallsAndText) return null;

        var calls = new List<string>();
        foreach (var part in parts) AddCallSvg(part, calls);
        if (calls.Count > 0) return ResolveSvg(calls.Select(EncodeAndValidateSvg));

        var texts = new List<byte[]>();
        foreach (var part in parts)
            if (TryText(part, out var text))
                ExtractSvgFromText(text, texts);
        return texts.Count > 0 ? ResolveSvg(texts) : null;
    }

    private static byte[] ResolveSvg(IEnumerable<byte[]> sources)
    {
        byte[]? chosen = null;
        foreach (var source in sources)
        {
            if (chosen == null)
            {
                chosen = source;
                continue;
            }
            if (!chosen.AsSpan().SequenceEqual(source))
                throw new InvalidDataException(Locale.T("Expected one SVG source from the provider."));
        }
        return chosen ?? throw new InvalidDataException(Locale.T("The provider returned no SVG source."));
    }

    private static byte[] DecodeInlineSvg(string data)
    {
        // 8 MiB of SVG is at most about 10.7 million base64 characters; the looser
        // transport guard avoids decoding an unreasonable response before the size check.
        const int maximumSvgBase64Characters = 16 * 1024 * 1024;
        if (data.Length > maximumSvgBase64Characters) throw OversizedSvg();
        byte[] bytes;
        try { bytes = Convert.FromBase64String(data); }
        catch (FormatException) { throw InvalidSvg(); }
        if (bytes.Length > SmartObjectSource.MaxOriginalSvgBytes) throw OversizedSvg();
        string xml;
        try { xml = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { throw InvalidSvg(); }
        if (!IsSvgDocument(xml)) throw InvalidSvg();
        return bytes;
    }

    private static byte[] EncodeAndValidateSvg(string xml)
    {
        if (Encoding.UTF8.GetByteCount(xml) > SmartObjectSource.MaxOriginalSvgBytes) throw OversizedSvg();
        if (!IsSvgDocument(xml)) throw InvalidSvg();
        return Encoding.UTF8.GetBytes(xml);
    }

    private static InvalidDataException InvalidSvg() =>
        new(Locale.T("The provider returned an invalid SVG source."));

    private static InvalidDataException OversizedSvg() =>
        new(Locale.T("Gemini returned an SVG that exceeds the response size limit."));

    private static bool IsSvgDocument(string xml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = SmartObjectSource.MaxOriginalSvgBytes,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true
            });
            var root = XDocument.Load(reader, LoadOptions.None).Root;
            return root != null && root.Name.LocalName == "svg" &&
                root.Name.NamespaceName is "" or SvgNamespace;
        }
        catch (Exception error) when (error is XmlException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private static bool TryInlineData(JsonElement part, out string mime, out string data)
    {
        mime = "";
        data = "";
        if (part.ValueKind != JsonValueKind.Object) return false;
        JsonElement blob;
        if (!part.TryGetProperty("inlineData", out blob) || blob.ValueKind != JsonValueKind.Object)
            if (!part.TryGetProperty("inline_data", out blob) || blob.ValueKind != JsonValueKind.Object)
                blob = default;
        if (blob.ValueKind == JsonValueKind.Object && blob.TryGetProperty("data", out var content) &&
            content.ValueKind == JsonValueKind.String)
        {
            var declared = blob.TryGetProperty("mimeType", out var camel) ? camel :
                blob.TryGetProperty("mime_type", out var snake) ? snake : default;
            if (declared.ValueKind != JsonValueKind.String) return false;
            mime = NormalizeMime(declared.GetString());
            data = content.GetString() ?? "";
            return mime.Length > 0 && data.Length > 0;
        }
        // Interactions media blocks carry type, data and mime_type directly.
        if (!part.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
            !part.TryGetProperty("data", out var inline) || inline.ValueKind != JsonValueKind.String) return false;
        var kind = type.GetString() ?? "";
        string? mediaType = part.TryGetProperty("mime_type", out var mediaSnake) && mediaSnake.ValueKind == JsonValueKind.String ? mediaSnake.GetString()
            : part.TryGetProperty("mimeType", out var mediaCamel) && mediaCamel.ValueKind == JsonValueKind.String ? mediaCamel.GetString()
            : null;
        if (mediaType == null && kind.Contains('/', StringComparison.Ordinal)) mediaType = kind;
        if (!kind.Equals("image", StringComparison.OrdinalIgnoreCase) &&
            mediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true) return false;
        mime = NormalizeMime(mediaType);
        data = inline.GetString() ?? "";
        return mime.Length > 0 && data.Length > 0;
    }

    private static string NormalizeMime(string? value) =>
        value?.Split(';', 2)[0].Trim().ToLowerInvariant() ?? "";

    private static bool TryText(JsonElement part, out string text)
    {
        text = "";
        if (part.ValueKind == JsonValueKind.String)
        {
            text = part.GetString() ?? "";
            return text.Length > 0;
        }
        if (part.ValueKind != JsonValueKind.Object) return false;
        if (part.TryGetProperty("text", out var value) && value.ValueKind == JsonValueKind.String)
        {
            text = value.GetString() ?? "";
            return text.Length > 0;
        }
        if (part.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
        {
            text = content.GetString() ?? "";
            return text.Length > 0;
        }
        return false;
    }

    private static void AddCallSvg(JsonElement part, List<string> candidates)
    {
        if (part.ValueKind != JsonValueKind.Object) return;
        foreach (var name in CallFields)
            if (part.TryGetProperty(name, out var call) && call.ValueKind == JsonValueKind.Object)
                AddCallArguments(call, candidates);
        if (IsCallType(part)) AddCallArguments(part, candidates);
    }

    private static bool IsCallType(JsonElement part) =>
        part.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
        type.GetString()?.Replace("_", "", StringComparison.Ordinal)
            .Replace("-", "", StringComparison.Ordinal).ToLowerInvariant() is "toolcall" or "functioncall";

    private static void AddCallArguments(JsonElement call, List<string> candidates)
    {
        if (call.TryGetProperty("args", out var args)) AddSvgArguments(args, candidates);
        if (call.TryGetProperty("arguments", out args)) AddSvgArguments(args, candidates);
    }

    private static void AddSvgArguments(JsonElement args, List<string> candidates)
    {
        if (args.ValueKind == JsonValueKind.String)
        {
            var json = args.GetString();
            if (string.IsNullOrWhiteSpace(json)) return;
            try
            {
                using var parsed = JsonDocument.Parse(json);
                AddSvgArguments(parsed.RootElement, candidates);
            }
            catch (JsonException) { }
            return;
        }
        if (args.ValueKind != JsonValueKind.Object) return;
        foreach (var name in SvgArgumentFields)
            if (args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
                value.GetString() is { Length: > 0 } xml)
            {
                candidates.Add(xml);
                return;
            }
    }

    private static void ExtractSvgFromText(string text, List<byte[]> results)
    {
        var before = results.Count;
        foreach (var block in FencedBlocks(text)) FindSvgFragments(block, results);
        if (results.Count > before) return;
        FindSvgFragments(text, results);
    }

    private static IEnumerable<string> FencedBlocks(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].TrimStart();
            if (!line.StartsWith("```", StringComparison.Ordinal)) continue;
            var language = line[3..].Trim();
            if (!language.Equals("svg", StringComparison.OrdinalIgnoreCase) &&
                !language.Equals("xml", StringComparison.OrdinalIgnoreCase)) continue;
            var body = new StringBuilder();
            for (index++; index < lines.Length; index++)
            {
                if (lines[index].TrimStart().StartsWith("```", StringComparison.Ordinal)) break;
                if (body.Length > 0) body.Append('\n');
                body.Append(lines[index]);
            }
            yield return body.ToString();
        }
    }

    private static void FindSvgFragments(string text, List<byte[]> results)
    {
        var position = 0;
        while (position < text.Length)
        {
            var start = text.IndexOf("<svg", position, StringComparison.Ordinal);
            if (start < 0) break;
            if (!IsSvgOpenBoundary(text, start))
            {
                position = start + 4;
                continue;
            }
            var openEnd = FindTagEnd(text, start + 4);
            if (openEnd < 0) break;
            if (text[openEnd - 2] == '/')
            {
                position = TryAddSvgFragment(text, start, openEnd, results) ? openEnd : start + 4;
                continue;
            }
            // The common case is one well-formed root, possibly with nested <svg> elements.
            var end = FindSvgEnd(text, start);
            if (end > 0 && TryAddSvgFragment(text, start, end, results))
            {
                position = end;
                continue;
            }
            // Tag depth alone is fooled by prose mentioning <svg> or by a literal "<svg>" in a
            // CDATA/style block. Try each closing tag until a fragment parses as a complete root.
            var search = openEnd;
            var found = false;
            while (true)
            {
                var close = text.IndexOf("</svg>", search, StringComparison.Ordinal);
                if (close < 0) break;
                var candidateEnd = close + "</svg>".Length;
                if (TryAddSvgFragment(text, start, candidateEnd, results))
                {
                    position = candidateEnd;
                    found = true;
                    break;
                }
                search = candidateEnd;
            }
            if (!found) position = start + 4;
        }
    }

    private static bool TryAddSvgFragment(string text, int start, int end, List<byte[]> results)
    {
        var xml = text[start..end];
        if (Encoding.UTF8.GetByteCount(xml) > SmartObjectSource.MaxOriginalSvgBytes) throw OversizedSvg();
        if (!IsSvgDocument(xml)) return false;
        results.Add(Encoding.UTF8.GetBytes(xml));
        return true;
    }

    private static bool IsSvgOpenBoundary(string text, int start)
    {
        var after = start + 4;
        return after < text.Length && (char.IsWhiteSpace(text[after]) || text[after] is '>' or '/');
    }

    private static int FindSvgEnd(string text, int start)
    {
        var openEnd = FindTagEnd(text, start + 4);
        if (openEnd < 0) return -1;
        if (text[openEnd - 2] == '/') return openEnd;
        var depth = 1;
        var position = openEnd;
        while (position < text.Length)
        {
            var nextClose = text.IndexOf("</svg>", position, StringComparison.Ordinal);
            if (nextClose < 0) return -1;
            var nextOpen = text.IndexOf("<svg", position, StringComparison.Ordinal);
            while (nextOpen >= 0 && nextOpen < nextClose && !IsSvgOpenBoundary(text, nextOpen))
                nextOpen = text.IndexOf("<svg", nextOpen + 4, StringComparison.Ordinal);
            if (nextOpen >= 0 && nextOpen < nextClose)
            {
                var nestedEnd = FindTagEnd(text, nextOpen + 4);
                if (nestedEnd < 0) return -1;
                if (text[nestedEnd - 2] != '/') depth++;
                position = nestedEnd;
                continue;
            }
            depth--;
            position = nextClose + "</svg>".Length;
            if (depth == 0) return position;
        }
        return -1;
    }

    private static int FindTagEnd(string text, int from)
    {
        var quote = '\0';
        for (var index = from; index < text.Length; index++)
        {
            var character = text[index];
            if (quote != '\0')
            {
                if (character == quote) quote = '\0';
            }
            else if (character is '"' or '\'') quote = character;
            else if (character == '>') return index + 1;
        }
        return -1;
    }

    private static List<JsonElement> CollectResponseParts(JsonElement response)
    {
        var parts = new List<JsonElement>();
        if (response.ValueKind != JsonValueKind.Object) return parts;
        if (response.TryGetProperty("candidates", out var candidates) && candidates.ValueKind == JsonValueKind.Array)
            foreach (var candidate in candidates.EnumerateArray())
            {
                if (candidate.ValueKind != JsonValueKind.Object) continue;
                var before = parts.Count;
                if (candidate.TryGetProperty("content", out var content)) CollectContent(content, parts);
                if (parts.Count == before && candidate.TryGetProperty("parts", out var candidateParts)) CollectContent(candidateParts, parts);
            }
        if (response.TryGetProperty("steps", out var steps)) CollectItems(steps, parts);
        if (response.TryGetProperty("outputs", out var outputs)) CollectItems(outputs, parts);
        if (response.TryGetProperty("content", out var topContent)) CollectContent(topContent, parts);
        if (response.TryGetProperty("parts", out var topParts)) CollectContent(topParts, parts);
        return parts;
    }

    private static void CollectItems(JsonElement items, List<JsonElement> parts)
    {
        if (items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray()) CollectItem(item, parts);
            return;
        }
        if (items.ValueKind != JsonValueKind.Object) return;
        if (IsResponseItem(items))
        {
            CollectItem(items, parts);
            return;
        }
        // outputs/content wrappers may be arrays of items or named maps; descend through both.
        foreach (var property in items.EnumerateObject()) CollectItems(property.Value, parts);
    }

    private static bool IsResponseItem(JsonElement item) =>
        item.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String ||
        item.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String ||
        item.TryGetProperty("parts", out var nested) && nested.ValueKind == JsonValueKind.Array ||
        item.TryGetProperty("content", out var content) &&
            content.ValueKind is JsonValueKind.Array or JsonValueKind.Object or JsonValueKind.String ||
        item.TryGetProperty("inlineData", out var inline) && inline.ValueKind == JsonValueKind.Object ||
        item.TryGetProperty("inline_data", out var inlineSnake) && inlineSnake.ValueKind == JsonValueKind.Object ||
        item.TryGetProperty("toolCall", out var tool) && tool.ValueKind == JsonValueKind.Object ||
        item.TryGetProperty("tool_call", out var toolSnake) && toolSnake.ValueKind == JsonValueKind.Object ||
        item.TryGetProperty("functionCall", out var function) && function.ValueKind == JsonValueKind.Object ||
        item.TryGetProperty("function_call", out var functionSnake) && functionSnake.ValueKind == JsonValueKind.Object;

    private static void CollectContent(JsonElement content, List<JsonElement> parts)
    {
        switch (content.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in content.EnumerateArray()) CollectItem(item, parts);
                break;
            case JsonValueKind.String:
                parts.Add(content);
                break;
            case JsonValueKind.Object:
                if (content.TryGetProperty("parts", out var nested) && nested.ValueKind == JsonValueKind.Array)
                    foreach (var item in nested.EnumerateArray()) CollectItem(item, parts);
                else CollectItem(content, parts);
                break;
        }
    }

    private static void CollectItem(JsonElement item, List<JsonElement> parts)
    {
        if (item.ValueKind == JsonValueKind.String)
        {
            parts.Add(item);
            return;
        }
        if (item.ValueKind != JsonValueKind.Object || IsThought(item)) return;
        if (item.TryGetProperty("content", out var content) &&
            content.ValueKind is JsonValueKind.Array or JsonValueKind.Object) CollectContent(content, parts);
        if (item.TryGetProperty("parts", out var nested) && nested.ValueKind == JsonValueKind.Array)
            foreach (var part in nested.EnumerateArray()) CollectItem(part, parts);
        parts.Add(item);
    }

    private static bool IsThought(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return false;
        if (item.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True) return true;
        if (!item.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
            type.GetString() is not { } kind) return false;
        return kind.Equals("thought", StringComparison.OrdinalIgnoreCase) ||
            kind.Equals("thinking", StringComparison.OrdinalIgnoreCase) ||
            kind.StartsWith("thought_", StringComparison.OrdinalIgnoreCase);
    }
}
