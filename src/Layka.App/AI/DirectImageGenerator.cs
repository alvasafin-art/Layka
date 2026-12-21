using Layka.AI;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.AI;

public enum ImageGenerationRoute { ComfyWorkflow, LocalCodex, DirectApi, BuiltIn, RemoteCodex }

internal sealed partial record DirectImageGenerator(ImageGenerationRoute Route, string CodexPath, string ApiAddress, string ApiModel)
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

    internal DirectImageContract? Contract(AiTaskKind task, bool references = false, bool? masked = null, bool transparent = false)
    {
        if (Route != ImageGenerationRoute.DirectApi ||
            ModelFamily == ImageModelFamily.Basic && IsNanoBanana3 && GeminiImageProfile.IsSpecialOperation(task)) return null;
        try
        {
            return DirectImageProtocols.Resolve(Api, Model, task, AdvertisedParameters, references,
                masked ?? task is AiTaskKind.GenerativeFill or AiTaskKind.RemoveObject or AiTaskKind.GenerativeExpand, transparent);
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
            ApiProvider = settings.ImageApiProvider, ModelFamily = settings.ImageModelFamily, ModelParameters = settings.ImageApiParameters };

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
        Tasks = Operations.Where(task => Route != ImageGenerationRoute.DirectApi || Contract(task) != null ||
            task == AiTaskKind.GenerativeExpand && Contract(task, masked: false) != null)
            .Select(task => new EngineTaskBinding { Task = task,
                SupportsReferenceImages = task is not (AiTaskKind.DecomposeImage or AiTaskKind.Upscale) &&
                    SupportsAdvertisedReferences(task) }).ToList()
    };

    private bool SupportsAdvertisedReferences(AiTaskKind task)
    {
        if (Route != ImageGenerationRoute.DirectApi) return true;
        try
        {
            return Contract(task, references: true) != null;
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
}
