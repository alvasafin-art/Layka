using Layka.AI;

namespace Layka.App.AI;

internal enum DirectImageProtocol { Images, GeminiContent, GeminiInteractions, ImageChat, OpenRouterImages, Polza }

internal sealed record DirectImageContract(DirectImageProtocol Protocol, bool Edit = true, bool Mask = false,
    bool Transparent = false, bool Upscale = false, bool Layers = false, bool Svg = false,
    bool References = true, string? MaskOutput = null, bool Generate = true)
{
    internal bool IsGemini => Protocol is DirectImageProtocol.GeminiContent or DirectImageProtocol.GeminiInteractions;

    internal bool Supports(AiTaskKind task, bool hasReferences, bool masked) => task switch
    {
        AiTaskKind.Upscale => Edit && Upscale,
        AiTaskKind.SelectSubject or AiTaskKind.ObjectSelection => Edit && (Transparent || MaskOutput != null),
        AiTaskKind.DecomposeImage => Edit && Layers,
        AiTaskKind.GenerateSvg => Svg && (hasReferences ? Edit && References : Generate || Edit),
        AiTaskKind.GenerateImage => Generate && (!hasReferences || Edit && References),
        _ => Edit && (!hasReferences || References) && (!masked || Mask || References)
    };
}

/// <summary>Combines documented protocol defaults and the selected model's catalog declarations.</summary>
internal static class DirectImageProtocols
{
    internal const string AdvertisedEndpoints = "supported_endpoint_types";
    internal const string Unsupported = "unsupported_image_parameters";
    internal const string MaskOutput = "mask_output";
    internal static bool IsBetterToken(DirectImageApi api) => api.SharedService?.Name == "BetterToken";
    internal static bool IsBetterTokenNano(DirectImageApi api, string model) =>
        IsBetterToken(api) && api.SharedService!.Generate.Contains(model, StringComparer.Ordinal);

    internal static bool Denied(IReadOnlyDictionary<string, string[]>? fields, string key) =>
        fields?.GetValueOrDefault(Unsupported)?.Contains(key, StringComparer.OrdinalIgnoreCase) == true ||
        fields?.GetValueOrDefault(key) is ["false"] &&
        key is "image_input" or "image_output" or "mask" or "upscale_factor" or "input_references" or "image[]";

    internal static bool Offered(IReadOnlyDictionary<string, string[]>? fields, string key) =>
        fields?.ContainsKey(key) == true && !Denied(fields, key);

    internal static string Operation(AiTaskKind task) => task switch
    {
        AiTaskKind.GenerateImage => "generate",
        AiTaskKind.Upscale => "upscale",
        AiTaskKind.ObjectSelection or AiTaskKind.SelectSubject => "remove-background",
        _ => "edit"
    };

    internal static DirectImageContract? Resolve(DirectImageApi api, string model, AiTaskKind task,
        IReadOnlyDictionary<string, string[]>? advertised, bool hasInputs = false, bool masked = false, bool transparent = false)
    {
        if (Denied(advertised, "image_output") || advertised?.ContainsKey("catalog_missing") == true ||
            !AllowsOperation("operations") || !AllowsOperation("configured_roles"))
            return null;

        var acceptsInput = !Denied(advertised, "image_input");
        var references = !Denied(advertised, "input_references") && !Denied(advertised, "image[]");
        var betterNano = IsBetterTokenNano(api, model);
        var betterNb3 = betterNano && model == api.SharedService?.NanoBanana3Id;
        var googleNb3 = GeminiImageProfile.IsNanoBanana3Model(model);
        var candidates = new List<DirectImageContract>();
        var declared = advertised?.GetValueOrDefault(AdvertisedEndpoints)?.Select(Parse)
            .OfType<DirectImageProtocol>().ToHashSet();
        if (declared?.Contains(DirectImageProtocol.Images) == true)
        {
            if (api.Provider == ImageApiProvider.OpenRouter) declared.Add(DirectImageProtocol.OpenRouterImages);
            if (api.Provider == ImageApiProvider.Polza) declared.Add(DirectImageProtocol.Polza);
        }

        var baseline = api.PreferredProtocol(model);
        if (baseline == DirectImageProtocol.GeminiContent && declared == null &&
            api.Host == GeminiImageProfile.Host && !model.Contains("-image", StringComparison.Ordinal) &&
            !googleNb3 && model != "gemini-nano-banana-2.1" &&
            advertised?.GetValueOrDefault("image_output")?.Contains("true") != true) return null;

        if (Permits(DirectImageProtocol.GeminiContent, betterNano || baseline == DirectImageProtocol.GeminiContent))
            candidates.Add(new(DirectImageProtocol.GeminiContent,
                Mask: Mask(DirectImageProtocol.GeminiContent, betterNb3),
                Transparent: Transparency(DirectImageProtocol.GeminiContent, betterNb3),
                Layers: Feature("layers_protocols", DirectImageProtocol.GeminiContent, betterNb3),
                Svg: Feature("svg_protocols", DirectImageProtocol.GeminiContent, betterNb3)));

        if (Permits(DirectImageProtocol.GeminiInteractions, baseline == DirectImageProtocol.GeminiInteractions))
            candidates.Add(new(DirectImageProtocol.GeminiInteractions,
                Mask: Mask(DirectImageProtocol.GeminiInteractions, googleNb3),
                Transparent: Transparency(DirectImageProtocol.GeminiInteractions, googleNb3),
                Upscale: googleNb3 && !Denied(advertised, "upscale_factor"),
                Layers: Feature("layers_protocols", DirectImageProtocol.GeminiInteractions, googleNb3),
                Svg: Feature("svg_protocols", DirectImageProtocol.GeminiInteractions, googleNb3)));

        var background = advertised?.GetValueOrDefault("background");
        var rgba = background?.Contains("transparent") == true;
        var separateMask = advertised?.GetValueOrDefault(MaskOutput) switch
        {
            ["white_foreground"] => "white_foreground",
            ["black_foreground"] => "black_foreground",
            _ => null
        };
        if (Denied(advertised, MaskOutput)) separateMask = null;

        if (Permits(DirectImageProtocol.Images, betterNano || baseline == DirectImageProtocol.Images))
        {
            var knownMask = model.StartsWith("gpt-image-", StringComparison.Ordinal) ||
                model is "chatgpt-image-latest" or "dall-e-2";
            var knownAlpha = model is "gpt-image-1" or "gpt-image-1.5" or "gpt-image-1-mini";
            candidates.Add(new(DirectImageProtocol.Images,
                Edit: ImagesMethod("edits") && model is not ("dall-e-3" or "dall-e-2-hd"),
                Generate: ImagesMethod("generations") || ImagesMethod("edits") && hasInputs,
                Mask: !betterNano && Mask(DirectImageProtocol.Images, Offered(advertised, "mask") || knownMask),
                Transparent: !betterNano && Transparency(DirectImageProtocol.Images, rgba || background == null && knownAlpha),
                Layers: Feature("layers_protocols", DirectImageProtocol.Images, false),
                Svg: Feature("svg_protocols", DirectImageProtocol.Images, false) ||
                    !Denied(advertised, "svg_protocols") && !Offered(advertised, "svg_protocols") &&
                    Offered(advertised, "output_format") && advertised!["output_format"].Contains("svg"),
                Upscale: Offered(advertised, "upscale_factor"), MaskOutput: separateMask));
        }

        if (Permits(DirectImageProtocol.OpenRouterImages, baseline == DirectImageProtocol.OpenRouterImages))
            candidates.Add(new(DirectImageProtocol.OpenRouterImages,
                Edit: advertised == null || Offered(advertised, "input_references") ||
                    advertised.GetValueOrDefault("image_input")?.Contains("true") == true ||
                    advertised.Count == 1 && declared?.Contains(DirectImageProtocol.OpenRouterImages) == true,
                Transparent: Transparency(DirectImageProtocol.OpenRouterImages, rgba), MaskOutput: separateMask));

        if (Permits(DirectImageProtocol.Polza, baseline == DirectImageProtocol.Polza))
            candidates.Add(new(DirectImageProtocol.Polza,
                Transparent: Transparency(DirectImageProtocol.Polza, rgba),
                Upscale: !Denied(advertised, "upscale_factor") &&
                    (model == "topaz/image-upscale" || Offered(advertised, "upscale_factor")),
                MaskOutput: separateMask));

        if (Permits(DirectImageProtocol.ImageChat, baseline == DirectImageProtocol.ImageChat))
            candidates.Add(new(DirectImageProtocol.ImageChat));

        return candidates.Select(candidate => candidate with
            {
                Edit = candidate.Edit && acceptsInput,
                References = references && !(candidate.Protocol == DirectImageProtocol.Images && model == "dall-e-2"),
                MaskOutput = Feature("mask_output_protocols", candidate.Protocol, true) ? candidate.MaskOutput : null
            })
            .Where(candidate => (!transparent || candidate.Transparent) && candidate.Supports(task, hasInputs, masked))
            .OrderByDescending(candidate => masked && candidate.Mask)
            .ThenByDescending(candidate => candidate.Protocol == baseline)
            .FirstOrDefault();

        bool AllowsOperation(string field) => !Denied(advertised, field) &&
            (advertised?.GetValueOrDefault(field) is not { } values ||
                values.Select(Normalize).Select(OperationAlias).Any(value => value == Operation(task) ||
                    task == AiTaskKind.GenerateSvg && (value is "svg" or "generate-svg" || value == "generate" && !hasInputs) ||
                    task == AiTaskKind.DecomposeImage && value is "layers" or "decompose-image"));
        bool Permits(DirectImageProtocol protocol, bool fallback) =>
            (api.RequiredProtocol is not { } required || required == protocol) &&
            !Denied(advertised, AdvertisedEndpoints) && (declared == null ? fallback : declared.Contains(protocol));
        bool ImagesMethod(string operation) => advertised?.GetValueOrDefault(AdvertisedEndpoints) is not { } endpoints ||
            endpoints.Select(Normalize).Any(endpoint => Parse(endpoint) == DirectImageProtocol.Images &&
                (!endpoint.Contains('/') || endpoint.EndsWith("/" + operation, StringComparison.Ordinal)));
        bool Feature(string field, DirectImageProtocol protocol, bool fallback) =>
            !Denied(advertised, field) && (advertised?.GetValueOrDefault(field) is { } values
                ? values.Select(Parse).Contains(protocol) : fallback);
        bool Mask(DirectImageProtocol protocol, bool fallback) =>
            !Denied(advertised, "mask") && Feature("mask_protocols", protocol, fallback);
        bool Transparency(DirectImageProtocol protocol, bool fallback) =>
            !Denied(advertised, "background") &&
            (advertised?.GetValueOrDefault("background") is not { Length: > 0 } choices || choices.Contains("transparent")) &&
            Feature("transparent_protocols", protocol, fallback);
    }

    private static string OperationAlias(string name) => name switch
    {
        "generate-image" or "image-generation" or "text-to-image" => "generate",
        "image-edit" or "edit-image" or "image-to-image" => "edit",
        "image-upscale" => "upscale",
        "background-removal" or "cutout" or "object-selection" or "select-subject" => "remove-background",
        _ => name
    };

    private static string Normalize(string name) => name.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');

    internal static DirectImageProtocol? Parse(string name) => Normalize(name) switch
    {
        "gemini" or "gemini-native" or "gemini-generate-content" or "google-gemini" or "gemini-generatecontent" or "generatecontent" => DirectImageProtocol.GeminiContent,
        "interactions" or "gemini-interactions" => DirectImageProtocol.GeminiInteractions,
        "openai-images" or "openai-image" or "image-generation" or "image" or "images" or "images/generations" or "images/edits" or "/v1/images/generations" or "/v1/images/edits" => DirectImageProtocol.Images,
        "openai-chat" or "openai-chat-completions" or "chat-completions" or "image-chat" => DirectImageProtocol.ImageChat,
        "openrouter-images" => DirectImageProtocol.OpenRouterImages,
        "polza" or "polza-media" => DirectImageProtocol.Polza,
        _ => null
    };
}
