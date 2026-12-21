using Layka.AI;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.AI;

public enum ImageGenerationRoute { ComfyWorkflow, LocalCodex, DirectApi, BuiltIn, RemoteCodex }

internal sealed record DirectImageGenerator(ImageGenerationRoute Route, string CodexPath, string ApiAddress, string ApiModel)
{
    internal static readonly AiTaskKind[] Operations = Enum.GetValues<AiTaskKind>().Where(task => task != AiTaskKind.SelectSubject).ToArray();
    internal static readonly ImageGenerationRoute[] Connections = [ImageGenerationRoute.ComfyWorkflow, ImageGenerationRoute.LocalCodex,
        ImageGenerationRoute.DirectApi, ImageGenerationRoute.RemoteCodex];
    internal AiTaskKind Task { get; init; }
    internal string UtilityPath { get; init; } = "";
    internal string UtilityModel { get; init; } = "";
    internal string CodexDisplayName { get; init; } = "";
    internal string CodexLanguageModel { get; init; } = "";
    internal string CodexReasoningEffort { get; init; } = "default";
    internal string ComfyServer { get; init; } = "";
    internal string RemoteLanguageModel { get; init; } = "";
    internal string RemoteReasoningEffort { get; init; } = "default";
    internal ImageApiProvider ApiProvider { get; init; }
    internal ImageModelFamily ModelFamily { get; init; }
    internal IReadOnlyDictionary<string, Dictionary<string, Dictionary<string, string[]>>> ModelParameters { get; init; } =
        new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>();

    internal IReadOnlyDictionary<string, string[]>? AdvertisedParameters =>
        ModelParameters.GetValueOrDefault(Api.CredentialEndpoint.AbsoluteUri)?.GetValueOrDefault(Model);

    internal IReadOnlyDictionary<string, HashSet<string>> CatalogCutouts { get; init; } =
        new Dictionary<string, HashSet<string>>();
    internal string? DeclaredCutoutModel { get; init; }

    private IReadOnlyDictionary<string, string[]>? ExecutionParameters
    {
        get
        {
            var advertised = AdvertisedParameters;
            var scope = Api.CredentialEndpoint.AbsoluteUri;
            if (advertised?.ContainsKey("background") == true ||
                DeclaredCutoutModel != Model && CatalogCutouts.GetValueOrDefault(scope)?.Contains(Model) != true)
                return advertised;
            return new Dictionary<string, string[]>(advertised ?? new Dictionary<string, string[]>())
            {
                ["background"] = ["transparent"]
            };
        }
    }

    internal ImageApiOptions Options => ImageApiOptions.For(Api.Provider, Model, AdvertisedParameters);

    internal async Task RefreshModelParametersAsync(Settings settings, CancellationToken token)
    {
        if (Route != ImageGenerationRoute.DirectApi || UsesGeminiProtocol) return;
        try
        {
            var api = Api;
            var scope = api.CredentialEndpoint.AbsoluteUri;
            if (AdvertisedParameters != null || ReadKey(api.CredentialEndpoint) is not { Length: > 0 } key ||
                await api.ReadModelParametersAsync(Model, key, token) is not { } fields) return;
            if (!settings.ImageApiParameters.TryGetValue(scope, out var catalog))
                settings.ImageApiParameters[scope] = catalog = new(StringComparer.Ordinal);
            catalog[Model] = fields;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or System.Text.Json.JsonException or
            FormatException or OperationCanceledException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // Keep the protocol defaults when a provider has no compatible catalog.
        }
    }

    internal string Model => Route switch
    {
        ImageGenerationRoute.LocalCodex => "gpt-image-2",
        ImageGenerationRoute.RemoteCodex => "image_generation",
        _ => ApiModel.Trim()
    };
    internal bool UsesConfiguredCutout => Task is AiTaskKind.ObjectSelection or AiTaskKind.SelectSubject && Route == ImageGenerationRoute.DirectApi && Model.Length > 0;
    internal bool UsesConfiguredUpscaler => Task == AiTaskKind.Upscale && Route == ImageGenerationRoute.DirectApi && Model.Length > 0;
    internal bool IsGemini => Contract(Task)?.IsGemini == true;
    internal bool IsGeminiInteractions => Contract(Task)?.Protocol == DirectImageProtocol.GeminiInteractions;

    internal DirectImageContract? Contract(AiTaskKind task, bool references = false, bool? masked = null)
    {
        if (Route != ImageGenerationRoute.DirectApi ||
            ModelFamily == ImageModelFamily.Basic && IsNanoBanana3 && GeminiImageProfile.IsSpecialOperation(task)) return null;
        try
        {
            return DirectImageProtocols.Resolve(Api, Model, task, ExecutionParameters, references,
                masked ?? task is AiTaskKind.GenerativeFill or AiTaskKind.RemoveObject or AiTaskKind.GenerativeExpand);
        }
        catch (FormatException) { return null; }
    }
    internal bool UsesGeminiProtocol => ApiProvider == ImageApiProvider.Gemini ||
        ApiProvider == ImageApiProvider.Automatic && Uri.TryCreate(ApiAddress, UriKind.Absolute, out var address) &&
        GeminiImageProfile.IsNativeAddress(address);
    internal bool HasGeminiProfile => IsGemini && IsNanoBanana3 && ModelFamily != ImageModelFamily.Basic &&
        !DirectImageProtocols.IsBetterToken(Api);
    internal bool IsNanoBanana3 => Route == ImageGenerationRoute.DirectApi &&
        (GeminiImageProfile.IsNanoBanana3Model(Model) || Model == "nano-banana-3");
    internal DirectImageApi Api => DirectImageApi.Parse(ApiAddress, ApiProvider);
    internal string? GatewayProfileId
    {
        get
        {
            if (Route != ImageGenerationRoute.DirectApi || ModelFamily == ImageModelFamily.Basic ||
                Model != GeminiImageProfile.GatewayModel) return null;
            try { return GeminiImageProfile.GatewayEngineId(Api.Provider); }
            catch (FormatException) { return null; }
        }
    }
    internal int ReferenceLimit(AiTaskKind task) => IsNanoBanana3 && Contract(task)?.IsGemini == true || GatewayProfileId != null
        ? 14 - NanoBanana.ImageSlots(NanoBanana.Model3, task)
        : 6;
    internal string Id => Route switch
    {
        ImageGenerationRoute.LocalCodex => "direct-codex-image",
        ImageGenerationRoute.RemoteCodex => "server-codex-image",
        _ when HasGeminiProfile => GeminiImageProfile.EngineId,
        _ => GatewayProfileId ?? "direct-api-image"
    };
    internal string OptionsProfileId => Id == "direct-api-image"
        ? $"{Id}:{ApiProvider}:{ApiAddress.Trim().TrimEnd('/')}:{Model}" : Id;

    internal const string CodexImageName = "GPT Image CLI";
    internal string Label => Task switch
    {
        AiTaskKind.Upscale => Route == ImageGenerationRoute.LocalCodex ? "Real-ESRGAN · CLI" : UsesConfiguredUpscaler ? Model : "Polza AI · Topaz Upscale",
        AiTaskKind.ObjectSelection => Route == ImageGenerationRoute.LocalCodex ? "rembg · CLI" : UsesConfiguredCutout ? Model : "BiRefNet · fal API",
        _ when Route == ImageGenerationRoute.LocalCodex => string.IsNullOrWhiteSpace(CodexDisplayName) ? CodexImageName : CodexDisplayName,
        _ when Route == ImageGenerationRoute.RemoteCodex => CodexImageName,
        _ => Model.Length > 0 ? $"{Model} · API" : "Direct image API"
    };

    internal static DirectImageGenerator From(Settings settings) =>
        new(settings.ImageGenerationRoute, settings.ImageGenerationCodexPath, settings.ImageGenerationApiUrl, settings.ImageGenerationApiModel)
        { CodexDisplayName = settings.ImageCodexDisplayName, CodexLanguageModel = settings.ImageCodexLanguageModel,
            CodexReasoningEffort = settings.ImageCodexReasoningEffort, ComfyServer = settings.ComfyServerUrl,
            RemoteLanguageModel = settings.ImageRemoteCodexModel, RemoteReasoningEffort = settings.ImageRemoteCodexEffort,
            ApiProvider = settings.ImageApiProvider, ModelFamily = settings.ImageModelFamily, ModelParameters = settings.ImageApiParameters,
            CatalogCutouts = settings.ImageApiCutouts };

    internal static DirectImageGenerator For(Settings settings, AiTaskKind task) => From(settings) with
    {
        Task = task,
        Route = settings.ImageRouteFor(task),
        ApiModel = settings.ImageOperationApiModels.GetValueOrDefault(task) ?? DefaultApiModel(settings, task),
        UtilityPath = task == AiTaskKind.Upscale ? settings.UpscaleCliPath : settings.SegmentationCliPath,
        UtilityModel = settings.SegmentationCliModel
    };

    private static string DefaultApiModel(Settings settings, AiTaskKind task)
    {
        var editingModel = settings.ImageOperationApiModels.GetValueOrDefault(AiTaskKind.ImageEdit) ?? settings.ImageGenerationApiModel;
        if (GeminiImageProfile.IsSpecialOperation(task) && settings.ImageRouteFor(task) == ImageGenerationRoute.DirectApi)
        {
            if (editingModel is NanoBanana.Model3 or GeminiImageProfile.GatewayModel) return editingModel;
            if (task == AiTaskKind.Upscale && From(settings).UsesGeminiProtocol && settings.ImageModelFamily != ImageModelFamily.Basic)
                return NanoBanana.Model3;
        }
        return ImageOperationModels.IsUtility(task) ? "" : settings.ImageGenerationApiModel;
    }

    internal EngineProfile PromptProfile() => new()
    {
        Id = Id, DisplayName = HasGeminiProfile ? "Nano Banana 3" : GatewayProfileId != null ? "Nano Banana 3 · " + Api.Protocol : Label,
        ModelName = Model, ApiModel = Model,
        Tasks = Operations.Where(task => Route != ImageGenerationRoute.DirectApi || Contract(task) != null)
            .Select(task => new EngineTaskBinding { Task = task,
                SupportsReferenceImages = task is not (AiTaskKind.DecomposeImage or AiTaskKind.Upscale) &&
                    SupportsAdvertisedReferences() }).ToList()
    };

    private bool SupportsAdvertisedReferences()
    {
        if (Route != ImageGenerationRoute.DirectApi) return true;
        try
        {
            return DirectImageProtocols.Resolve(Api, Model, Task, AdvertisedParameters, hasInputs: true) != null;
        }
        catch (FormatException) { return true; }
    }

    internal static string RouteLabel(ImageGenerationRoute route) => route switch
    {
        ImageGenerationRoute.LocalCodex => "CLI on this computer",
        ImageGenerationRoute.RemoteCodex => "CLI on ComfyUI server",
        ImageGenerationRoute.DirectApi => "API directly",
        ImageGenerationRoute.BuiltIn => "Built-in",
        _ => "ComfyUI workflow"
    };

    internal static bool IsDirect(ImageGenerationRoute route) => route is ImageGenerationRoute.LocalCodex or ImageGenerationRoute.DirectApi
        or ImageGenerationRoute.RemoteCodex;

    internal static Uri Endpoint(string value) => DirectImageApi.Parse(value).CredentialEndpoint;
    internal bool UsesNativeMask => Contract(Task, masked: true)?.Mask == true;

    internal bool SupportsCustomSize => (Model is "gpt-image-2" or "gpt-image-2.5-sunburst" or "gpt-image-2.5-flare"
        or "gpt-image-2.6-sunburst" or "gpt-image-2.6-flare" ||
        Model.StartsWith("gpt-image-2-20", StringComparison.Ordinal) ||
        Model.StartsWith("gpt-image-2.5-sunburst-20", StringComparison.Ordinal) ||
        Model.StartsWith("gpt-image-2.5-flare-20", StringComparison.Ordinal)) &&
        Route == ImageGenerationRoute.DirectApi && DirectImageApi.SupportsNativeImageRequest(ApiAddress, ApiProvider);

    internal (int Width, int Height) GenerationSize(int width, int height)
    {
        if (!SupportsCustomSize || width <= 0 || height <= 0) return RequestSize(width, height);
        // Preserve the requested pixel budget when an extreme source aspect needs letterboxing.
        if (width > 3L * height || height > 3L * width)
        {
            var longEdge = (int)Math.Round(Math.Sqrt(3.0 * width * height));
            var shortEdge = (longEdge + 2) / 3;
            (width, height) = width > height ? (longEdge, shortEdge) : (shortEdge, longEdge);
        }
        return PartnerImageSize.Plan(width, height, DocumentLimits.MinimumGenerationPixels);
    }

    internal static (int Width, int Height) RequestSize(int width, int height) =>
        width > height * 1.2 ? (1536, 1024) : height > width * 1.2 ? (1024, 1536) : (1024, 1024);

    internal static string? ReadKey(Uri endpoint) =>
        (Settings.Persist ? UserApiKeys.Read(UserApiKeys.Target("ImageApi", endpoint)) : null)
        ?? Environment.GetEnvironmentVariable("LAYKA_IMAGE_API_KEY");

    internal string? Availability(AiTaskKind task, int references = 0)
    {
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

        var maxReferences = ReferenceLimit(task);
        if (references > maxReferences) return $"Choose at most {maxReferences} reference images.";
        if (Route == ImageGenerationRoute.LocalCodex)
            return LocalCodex.FindExecutable(CodexPath) != null ? null : "Codex CLI was not found. Select its executable in AI Settings → Image generation.";
        if (string.IsNullOrWhiteSpace(ApiModel)) return "Choose the image model in AI Settings → Image generation.";

        // The provider's live model check runs when the operation starts.
        try
        {
            var api = Api;
            if (Contract(task, references > 0) == null)
                return task switch
                {
                    AiTaskKind.Upscale => "This image API model does not offer upscaling. Choose an upscaling model.",
                    AiTaskKind.ObjectSelection or AiTaskKind.SelectSubject => "This image API model does not offer transparent image editing.",
                    AiTaskKind.DecomposeImage or AiTaskKind.GenerateSvg => "This image API model does not offer the requested layered output.",
                    _ => "This image API model does not support this operation or its reference images."
                };
            return string.IsNullOrWhiteSpace(ReadKey(api.CredentialEndpoint))
                ? "Add the image API key in AI Settings → Image generation." : null;
        }
        catch (FormatException error) { return error.Message; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return "Layka could not read the saved image API key."; }
    }

    internal async Task<SKBitmap> GenerateAsync(string prompt, int width, int height, CancellationToken token,
        string? draftKey = null, DirectImageFiles? files = null, Action<ImageApiRate>? onCharge = null, bool edit = false,
        IProgress<Layka.IO.TransferProgress>? progress = null, IReadOnlyDictionary<string, object?>? settings = null,
        HttpClient? transport = null)
    {
        if (string.IsNullOrWhiteSpace(prompt)) throw new InvalidOperationException("Enter a prompt to generate an image.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(DirectImageHttp.Deadline);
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
            var contract = Contract(Task, files is { Images.Count: > 0 }, files?.Mask != null)
                ?? throw new AiOperationUnavailableException("This image API model does not support the requested operation.");
            if (files?.Mask != null && !contract.Mask)
                throw new AiOperationUnavailableException("The selected image transport does not accept a native mask.");
            if (contract.IsGemini)
            {
                using var output = await RunGeminiAsync(Task, prompt, width, height, files, settings,
                    timeout.Token, progress, draftKey, transport, onCharge, contract);
                return output.TakeFirst();
            }
            var api = Api;
            if (string.IsNullOrWhiteSpace(Model)) throw new InvalidOperationException("Choose the image model in AI Settings → Image generation.");
            var key = draftKey ?? ReadKey(api.CredentialEndpoint);
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Add the image API key in AI Settings → Image generation.");
            return await api.GenerateAsync(key, Model, prompt, requestWidth, requestHeight, files, timeout.Token, onCharge, progress,
                settings, ExecutionParameters, (width, height), contract.Protocol, transport);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("The image generator timed out.");
        }
    }

    internal Task<GeminiImageResult> RunGeminiAsync(AiTaskKind task, string prompt, int width, int height,
        DirectImageFiles? files, IReadOnlyDictionary<string, object?>? settings, CancellationToken token,
        IProgress<Layka.IO.TransferProgress>? progress = null, string? draftKey = null, HttpClient? transport = null,
        Action<ImageApiRate>? onCharge = null, DirectImageContract? contract = null)
    {
        var api = Api;
        contract ??= Contract(task, files is { Images.Count: > 0 }, files?.Mask != null);
        if (contract?.IsGemini != true) throw new AiOperationUnavailableException("The selected connection does not offer a Gemini transport for this operation.");
        var endpoint = contract.Protocol == DirectImageProtocol.GeminiContent ? api.GeminiContentEndpoint(Model)
            : api.CredentialEndpoint;
        var key = draftKey ?? ReadKey(api.CredentialEndpoint);
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Add the image API key in AI Settings → Image generation.");
        return GeminiImageApi.SendAsync(endpoint, key.Trim(), Model, task, prompt, width, height, files, settings, token,
            progress, transport, contract, DirectImageProtocols.IsBetterToken(api), onCharge);
    }

    internal static SKBitmap Decode(Stream file, bool pngOnly = true, int maximumBytes = DirectImageApi.MaximumResponseBytes)
    {
        if (file.CanSeek && file.Length > maximumBytes) throw new InvalidDataException("The generated image exceeds the response size limit.");
        using var codec = SKCodec.Create(file, out var status);
        if (codec == null || status != SKCodecResult.Success || (pngOnly ? codec.EncodedFormat != SKEncodedImageFormat.Png
                : codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
            || !DocumentLimits.FitsSurface(codec.Info.Width, codec.Info.Height)
            || (long)codec.Info.Width * codec.Info.Height * 4 > 2L * maximumBytes)
            throw new InvalidDataException("The generator returned an unreadable image or unsupported dimensions.");
        var bitmap = Pixels.NewColor(codec.Info.Width, codec.Info.Height);
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success) return bitmap;
        bitmap.Dispose();
        throw new InvalidDataException("The generated image could not be decoded.");
    }
}
