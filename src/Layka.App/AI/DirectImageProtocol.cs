using Layka.AI;

namespace Layka.App.AI;

internal enum DirectImageProtocol { Images, GeminiContent, GeminiInteractions, ImageChat, OpenRouterImages, Polza }

internal sealed record DirectImageContract(DirectImageProtocol Protocol, bool Edit = true, bool Mask = false,
    bool Transparent = false, bool Upscale = false, bool Layers = false, bool Svg = false)
{
    internal bool IsGemini => Protocol is DirectImageProtocol.GeminiContent or DirectImageProtocol.GeminiInteractions;

    internal bool Supports(AiTaskKind task, bool hasInputs) => task switch
    {
        AiTaskKind.Upscale => Upscale,
        AiTaskKind.SelectSubject or AiTaskKind.ObjectSelection => Edit && Transparent,
        AiTaskKind.DecomposeImage => Edit && Layers,
        AiTaskKind.GenerateSvg => Svg,
        AiTaskKind.GenerateImage => !hasInputs || Edit,
        _ => Edit
    };
}

/// <summary>Resolves a transport inside the configured connection before any generation request.</summary>
internal static class DirectImageProtocols
{
    internal const string AdvertisedEndpoints = "supported_endpoint_types";
    private static readonly HashSet<string> BetterTokenNanoModels = new(StringComparer.Ordinal)
        { "nano-banana-2", "nano-banana-2.1", "nano-banana-3", "nano-banana-pro" };

    internal static bool IsBetterToken(DirectImageApi api) => api.Host == "bettertoken.ai";
    internal static bool IsBetterTokenNano(DirectImageApi api, string model) =>
        IsBetterToken(api) && BetterTokenNanoModels.Contains(model);

    internal static DirectImageContract? Resolve(DirectImageApi api, string model, AiTaskKind task,
        IReadOnlyDictionary<string, string[]>? advertised, bool hasInputs = false, bool masked = false)
    {
        var betterNano = IsBetterTokenNano(api, model);
        var betterNb3 = betterNano && model == "nano-banana-3";
        var googleNb3 = GeminiImageProfile.IsNanoBanana3Model(model);
        var candidates = new List<DirectImageContract>();
        var declared = advertised?.GetValueOrDefault(AdvertisedEndpoints)?.Select(Parse)
            .OfType<DirectImageProtocol>().ToHashSet();
        if (declared?.Contains(DirectImageProtocol.Images) == true)
        {
            if (api.Provider == ImageApiProvider.OpenRouter) declared.Add(DirectImageProtocol.OpenRouterImages);
            if (api.Provider == ImageApiProvider.Polza) declared.Add(DirectImageProtocol.Polza);
        }

        bool Has(string field) => advertised?.ContainsKey(field) == true;
        var acceptsInputs = advertised?.GetValueOrDefault("image_input")?.Contains("false") != true;
        var operations = advertised?.GetValueOrDefault("operations")?.Select(Normalize).ToHashSet();
        bool Allows(params string[] names) => operations != null && names.Any(operations.Contains);
        bool Permits(DirectImageProtocol protocol, bool byDefault) =>
            declared is { Count: > 0 } ? declared.Contains(protocol) : byDefault;
        bool Flags(string name, DirectImageProtocol protocol) =>
            advertised?.GetValueOrDefault(name)?.Select(Parse).Contains(protocol) == true;
        var baseline = api.PreferredProtocol(model);
        if (baseline == DirectImageProtocol.GeminiContent && declared == null &&
            api.Host == GeminiImageProfile.Host && !model.Contains("-image", StringComparison.Ordinal) &&
            !GeminiImageProfile.IsNanoBanana3Model(model) && model != "gemini-nano-banana-2.1") return null;
        if (Permits(DirectImageProtocol.GeminiContent, betterNano || baseline == DirectImageProtocol.GeminiContent))
            candidates.Add(new(DirectImageProtocol.GeminiContent, Mask: betterNb3 || Flags("mask_protocols", DirectImageProtocol.GeminiContent),
                Transparent: betterNb3 || Flags("transparent_protocols", DirectImageProtocol.GeminiContent),
                Layers: betterNb3 || Flags("layers_protocols", DirectImageProtocol.GeminiContent),
                Svg: betterNb3 || Flags("svg_protocols", DirectImageProtocol.GeminiContent)));

        if (baseline == DirectImageProtocol.GeminiInteractions ||
            Permits(DirectImageProtocol.GeminiInteractions, false))
            candidates.Add(new(DirectImageProtocol.GeminiInteractions, Mask: googleNb3, Transparent: googleNb3,
                Upscale: googleNb3, Layers: googleNb3, Svg: googleNb3));

        if (Permits(DirectImageProtocol.Images, betterNano || baseline == DirectImageProtocol.Images))
        {
            var openAiImage = model.StartsWith("gpt-image-", StringComparison.Ordinal) || model == "chatgpt-image-latest";
            var transparent = advertised?.GetValueOrDefault("background")?.Contains("transparent") == true ||
                (Has("background") && advertised!["background"].Length == 0) ||
                model is "gpt-image-1" or "gpt-image-1.5" or "gpt-image-1-mini" || betterNb3;
            candidates.Add(new(DirectImageProtocol.Images, Edit: model is not ("dall-e-3" or "dall-e-2-hd"),
                Mask: !betterNano && (Has("mask") || openAiImage || model == "dall-e-2"),
                Transparent: transparent, Upscale: Has("upscale_factor")));
        }

        if (Permits(DirectImageProtocol.OpenRouterImages, baseline == DirectImageProtocol.OpenRouterImages))
            candidates.Add(new(DirectImageProtocol.OpenRouterImages, Edit: advertised == null || Has("input_references") ||
                advertised.Count == 1 && declared?.Contains(DirectImageProtocol.OpenRouterImages) == true,
                Transparent: advertised?.GetValueOrDefault("background")?.Contains("transparent") == true));

        if (Permits(DirectImageProtocol.Polza, baseline == DirectImageProtocol.Polza))
            candidates.Add(new(DirectImageProtocol.Polza, Mask: false,
                Transparent: advertised?.GetValueOrDefault("background")?.Contains("transparent") == true,
                Upscale: model.Equals("topaz/image-upscale", StringComparison.Ordinal) || Has("upscale_factor") || Allows("upscale", "image-upscale")));

        if (Permits(DirectImageProtocol.ImageChat, baseline == DirectImageProtocol.ImageChat))
            candidates.Add(new(DirectImageProtocol.ImageChat));

        return candidates.Where(candidate => (acceptsInputs ? candidate : candidate with { Edit = false }).Supports(task, hasInputs))
            .OrderByDescending(candidate => masked && candidate.Mask)
            .ThenByDescending(candidate => candidate.Protocol == baseline)
            .FirstOrDefault();
    }

    private static string Normalize(string name) => name.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');

    private static DirectImageProtocol? Parse(string name) => Normalize(name) switch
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
