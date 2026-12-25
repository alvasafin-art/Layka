using Layka.AI;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.AI;

internal sealed partial record DirectImageGenerator
{
    internal ImageApiOptions? NativeGeminiOptions(AiTaskKind task, AiExpansionMode expansion)
    {
        var masked = UsesSelectionMask(task, expansion);
        if (Contract(task, masked: masked) is not { Protocol: DirectImageProtocol.GeminiContent } contract) return null;
        var advertised = AdvertisedParameters;
        var fields = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (!DirectImageProtocols.Denied(advertised, "image_size") && !Model.StartsWith("gemini-2.5-flash-image", StringComparison.Ordinal))
        {
            var choices = GeminiImageProfile.ContentSizes(contract, task, masked && contract.Mask);
            if (advertised?.GetValueOrDefault("image_size") is { Length: > 0 } allowed)
                choices = choices.Where(choice => allowed.Contains(choice, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (choices.Length > 0) fields["image_size"] = choices;
        }
        if (advertised?.GetValueOrDefault(ImageApiFields.Schema) is { } schema)
        {
            fields[ImageApiFields.Schema] = schema;
            if (advertised.TryGetValue(ImageApiOptions.Unsupported, out var denied)) fields[ImageApiOptions.Unsupported] = denied;
        }
        if (!masked && task is not (AiTaskKind.Upscale or AiTaskKind.GenerateSvg) &&
            advertised?.GetValueOrDefault("aspect_ratio") is { Length: > 0 } ratios && !DirectImageProtocols.Denied(advertised, "aspect_ratio"))
            fields["aspect_ratio"] = ratios.Where(NanoBanana.SupportsAspect).ToArray();
        if (contract.Transparent && !GeminiImageProfile.IsLayered(task))
            fields["background"] = advertised?.GetValueOrDefault("background") ?? GeminiImageProfile.Backgrounds;
        return new(fields);
    }

    internal string? MaskNotice(AiTaskKind task, AiExpansionMode expansion, string? resolution, string? quality, int references)
    {
        if (!UsesSelectionMask(task, expansion) || Contract(task, references > 0, masked: true) is not { } contract)
            return null;
        if (!contract.Mask) return "The API receives the mask as a reference. Layka clips the result to your selection.";
        if (contract.Protocol != DirectImageProtocol.GeminiContent) return null;
        if (MaskResolutionUnavailable(task, expansion, resolution, quality, references))
            return "Native image masks require 1K or 2K. Choose one of these resolutions in AI Settings.";
        return "Native image masks use a matching 1K or 2K source and mask.";
    }

    internal bool MaskResolutionUnavailable(AiTaskKind task, AiExpansionMode expansion, string? resolution, string? quality,
        int references) =>
        UsesSelectionMask(task, expansion) &&
        Contract(task, references > 0, masked: true) is { Protocol: DirectImageProtocol.GeminiContent, Mask: true } &&
        DirectImageRequestOptions.RequestedTier(resolution, quality) is { } tier &&
        !GeminiImageProfile.MaskSizes.Contains(tier, StringComparer.OrdinalIgnoreCase);

    private static bool UsesSelectionMask(AiTaskKind task, AiExpansionMode expansion) =>
        task is AiTaskKind.GenerativeFill or AiTaskKind.RemoveObject ||
        task == AiTaskKind.GenerativeExpand && expansion == AiExpansionMode.MaskedRegion;

    internal string? Availability(AiTaskKind task, int references = 0, bool? masked = null)
    {
        if (Route == ImageGenerationRoute.DirectApi && ConnectionDisabled)
            return "The selected API connection is disabled or was removed. Choose a connection in AI Settings.";
        if (Route == ImageGenerationRoute.DirectApi && Connection != null && Model.Length == 0)
            return "Choose the image model in AI Settings → Image generation.";
        if (GeminiImageProfile.IsLayered(task) && Route != ImageGenerationRoute.DirectApi)
            return "Connect a model that supports the requested layered output.";
        if (Route == ImageGenerationRoute.RemoteCodex)
        {
            if (task is AiTaskKind.Upscale or AiTaskKind.ObjectSelection or AiTaskKind.SelectSubject)
                return "Codex CLI on the ComfyUI server supports generative image operations.";
            if (references > 6) return "Choose at most six reference images.";
            try { _ = ComfyServerAddress.Parse(ComfyServer); return null; }
            catch (FormatException error) { return error.Message; }
        }
        if (task == AiTaskKind.Upscale && !UsesConfiguredUpscaler || !UsesConfiguredCutout && task is AiTaskKind.ObjectSelection or AiTaskKind.SelectSubject)
            return DirectImageUtilities.Availability(this);

        var maxReferences = ReferenceLimit(task, masked);
        if (references > maxReferences) return $"Choose at most {maxReferences} reference images.";
        if (Route == ImageGenerationRoute.LocalCodex)
            return LocalCodex.FindExecutable(CodexPath) != null ? null : "Codex CLI was not found. Select its executable in AI Settings → Image generation.";
        if (string.IsNullOrWhiteSpace(ApiModel)) return "Choose the image model in AI Settings → Image generation.";

        // The provider's live model check runs when the operation starts.
        try
        {
            var api = Api;
            if (Contract(task, references > 0, masked) == null)
                return task switch
                {
                    AiTaskKind.Upscale => "This image API model does not offer upscaling. Choose an upscaling model.",
                    AiTaskKind.ObjectSelection or AiTaskKind.SelectSubject => "This image API model does not offer transparent image editing.",
                    AiTaskKind.DecomposeImage or AiTaskKind.GenerateSvg => "This image API model does not offer the requested layered output.",
                    _ => "This image API model does not support this operation or its reference images."
                };
            return !api.HasAccess(ConnectionKey(api.CredentialEndpoint))
                ? "Add the image API key in AI Settings → Image generation." : null;
        }
        catch (FormatException error) { return error.Message; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return "Layka could not read the saved image API key."; }
    }

    internal async Task<SKBitmap> GenerateAsync(string prompt, int width, int height, CancellationToken token,
        string? draftKey = null, DirectImageFiles? files = null, Action<ImageApiRate>? onCharge = null, bool edit = false,
        IProgress<Layka.IO.TransferProgress>? progress = null, IReadOnlyDictionary<string, object?>? settings = null,
        HttpClient? transport = null, TimeSpan? requestTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(prompt)) throw new InvalidOperationException("Enter a prompt to generate an image.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (Route != ImageGenerationRoute.DirectApi) timeout.CancelAfter(DirectImageHttp.Deadline);
        try
        {
            var gateway = GatewayProfileId != null;
            var (requestWidth, requestHeight) = edit || gateway ? (width, height) : GenerationSize(width, height);
            if (Route == ImageGenerationRoute.LocalCodex)
                return await LocalCodex.GenerateAsync(CodexPath, prompt, requestWidth, requestHeight, timeout.Token,
                    files?.Images, CodexLanguageModel, CodexReasoningEffort);
            if (Route == ImageGenerationRoute.RemoteCodex)
                return await RemoteCodexImage.GenerateAsync(ComfyServer, RemoteLanguageModel, RemoteReasoningEffort,
                    prompt, requestWidth, requestHeight, files, edit, timeout.Token, progress);
            if (Route != ImageGenerationRoute.DirectApi) throw new InvalidOperationException("Choose a direct image connection.");
            if (Task is AiTaskKind.GenerativeFill or AiTaskKind.RemoveObject && files?.HasMask != true)
                throw new AiOperationUnavailableException("The selected operation requires an edit mask.");
            var transparent = settings?.GetValueOrDefault(GeminiImageProfile.BackgroundSetting) is "transparent";
            var contract = Contract(Task, HasReferences(Task, files), files?.HasMask == true, transparent)
                ?? throw new AiOperationUnavailableException(transparent
                    ? "The selected image API model does not support transparent output for this operation."
                    : "This image API model does not support the requested operation.");
            if (files?.Mask != null && !contract.Mask)
                throw new AiOperationUnavailableException("The selected image transport does not accept a native mask.");
            if (contract.IsGemini)
            {
                using var output = await RunGeminiAsync(Task, prompt, width, height, files, settings,
                    token, progress, draftKey, transport, onCharge, contract, requestTimeout);
                return output.TakeFirst();
            }
            var api = Api;
            if (string.IsNullOrWhiteSpace(Model)) throw new InvalidOperationException("Choose the image model in AI Settings → Image generation.");
            var key = api.RequestKey(draftKey ?? ConnectionKey(api.CredentialEndpoint));
            return await api.GenerateAsync(key, Model, prompt, requestWidth, requestHeight, files, token, onCharge, progress,
                settings, AdvertisedParameters, (width, height), contract.Protocol, transport, Task, requestTimeout,
                Task is AiTaskKind.ObjectSelection or AiTaskKind.SelectSubject ? contract.MaskOutput : null);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("The image generator timed out.");
        }
    }

    internal Task<ImageGenerationResult> RunArtworkAsync(AiTaskKind task, string prompt, int width, int height,
        DirectImageFiles? files, IReadOnlyDictionary<string, object?>? settings, CancellationToken token,
        IProgress<Layka.IO.TransferProgress>? progress, string? draftKey, HttpClient? transport, Action<ImageApiRate> onCharge)
    {
        var contract = Contract(task, HasReferences(task, files), false)
            ?? throw new AiOperationUnavailableException("The connection does not support this artwork request.");
        if (contract.IsGemini)
            return RunGeminiAsync(task, prompt, width, height, files, settings, token, progress, draftKey, transport, onCharge, contract);
        var api = Api;
        var key = api.RequestKey(draftKey ?? ConnectionKey(api.CredentialEndpoint));
        return api.GenerateArtworkAsync(key, Model, task, prompt, width, height, files, settings, AdvertisedParameters,
            contract, token, progress, transport, onCharge);
    }

    internal Task<ImageGenerationResult> RunGeminiAsync(AiTaskKind task, string prompt, int width, int height,
        DirectImageFiles? files, IReadOnlyDictionary<string, object?>? settings, CancellationToken token,
        IProgress<Layka.IO.TransferProgress>? progress = null, string? draftKey = null, HttpClient? transport = null,
        Action<ImageApiRate>? onCharge = null, DirectImageContract? contract = null, TimeSpan? requestTimeout = null)
    {
        var api = Api;
        contract ??= Contract(task, HasReferences(task, files), files?.HasMask == true,
            settings?.GetValueOrDefault(GeminiImageProfile.BackgroundSetting) is "transparent");
        if (contract?.IsGemini != true) throw new AiOperationUnavailableException("The selected connection does not offer a Gemini transport for this operation.");
        var endpoint = contract.Protocol == DirectImageProtocol.GeminiContent ? api.GeminiContentEndpoint(Model)
            : api.GeminiInteractionsEndpoint();
        var key = api.RequestKey(draftKey ?? ConnectionKey(api.CredentialEndpoint));
        return GeminiImageApi.SendAsync(endpoint, key, Model, task, prompt, width, height, files, settings, token,
            progress, transport, contract, DirectImageProtocols.IsBetterToken(api), onCharge, AdvertisedParameters, requestTimeout);
    }

    private static bool HasReferences(AiTaskKind task, DirectImageFiles? files) =>
        (files?.Images.Count ?? 0) > (task is AiTaskKind.GenerateImage or AiTaskKind.GenerateSvg ? 0 : 1);

    internal static SKBitmap Decode(Stream file, bool pngOnly = true, int maximumBytes = DirectImageApi.MaximumResponseBytes)
    {
        if (file.CanSeek && file.Length > maximumBytes) throw new InvalidDataException("The generated image exceeds the response size limit.");
        using var codec = SKCodec.Create(file, out var status);
        if (codec == null || status != SKCodecResult.Success || (pngOnly ? codec.EncodedFormat != SKEncodedImageFormat.Png
                : codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
            || !FitsDecodedImage(codec.Info.Width, codec.Info.Height, maximumBytes))
            throw new InvalidDataException("The generator returned an unreadable image or unsupported dimensions.");
        var bitmap = Pixels.NewColor(codec.Info.Width, codec.Info.Height);
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success) return bitmap;
        bitmap.Dispose();
        throw new InvalidDataException("The generated image could not be decoded.");
    }

    internal static bool FitsDecodedImage(int width, int height, int maximumBytes) =>
        DocumentLimits.FitsSurface(width, height, 4) && (long)width * height * 4 <= 2L * maximumBytes;
}
