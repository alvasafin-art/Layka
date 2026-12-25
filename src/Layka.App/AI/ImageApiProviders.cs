namespace Layka.App.AI;

internal enum ImageServiceKind { Compatible, OpenAI, Gemini, BetterToken, Grok, BytePlus, Recraft, Aiml, VseGpt, DeepInfra, SiliconFlow }

internal static class ImageApiProviders
{
    internal sealed record Preset(string Name, string Address, ImageApiProvider Provider, string Reference,
        string[] Generate, string[]? Edit = null, string[]? Parameters = null, bool CatalogMayBeAbsent = false,
        string? ResultArray = null, string? ResultHost = null, bool InlineResult = false,
        ImageApiProvider? AlternateFormat = null, string? CatalogFamily = null, string? NanoBanana3Id = null,
        string? GeminiRoot = null, ImageServiceKind Kind = ImageServiceKind.Compatible, ImageServiceAdapter? Adapter = null)
    {
        internal Uri BaseUri => new(Address);
        internal ImageApiProvider InitialFormat => AlternateFormat.HasValue ? ImageApiProvider.Automatic : Provider;
        internal bool Accepts(ImageApiProvider format) =>
            format == Provider || format == AlternateFormat || format == ImageApiProvider.Automatic;
    }

    internal static readonly Preset[] Services =
    [
        new("OpenAI", "https://api.openai.com/v1", ImageApiProvider.OpenAiImages,
            "https://developers.openai.com/api/docs/guides/image-generation",
            ["gpt-image-2", "gpt-image-2.6-sunburst", "gpt-image-2.6-flare", "gpt-image-2.5-sunburst", "gpt-image-2.5-flare"],
            ["gpt-image-2", "gpt-image-2.6-sunburst", "gpt-image-2.6-flare", "gpt-image-2.5-sunburst", "gpt-image-2.5-flare"],
            ["size", "quality", "background", "output_format", "n", "mask"], Kind: ImageServiceKind.OpenAI),
        new("Google Gemini", "https://generativelanguage.googleapis.com/v1beta", ImageApiProvider.Gemini,
            "https://ai.google.dev/gemini-api/docs/image-generation",
            ["gemini-nano-banana-3", "gemini-nano-banana-2.1", "gemini-3.1-flash-image", "gemini-3.1-flash-image-preview",
                "gemini-3-pro-image-preview", "gemini-3-pro-image", "gemini-2.5-flash-image", "gemini-2.5-flash-image-preview"], Kind: ImageServiceKind.Gemini),
        new("OpenRouter", "https://openrouter.ai/api/v1", ImageApiProvider.OpenRouter,
            "https://openrouter.ai/blog/tutorials/image-generation-models/", []),
        new("BetterToken", "https://bettertoken.ai/v1", ImageApiProvider.OpenAiImages,
            "https://docs.bettertoken.ai/en/api-reference/nano-banana",
            ["nano-banana-3", "nano-banana-2.1", "nano-banana-2", "nano-banana-pro"],
            ["nano-banana-3", "nano-banana-2.1", "nano-banana-2", "nano-banana-pro"], ["image_size", "aspect_ratio", "n"], InlineResult: true,
            AlternateFormat: ImageApiProvider.Gemini, CatalogFamily: "openai", NanoBanana3Id: "nano-banana-3",
            GeminiRoot: "https://bettertoken.ai/v1beta", Kind: ImageServiceKind.BetterToken),
        new("Grok", "https://api.grok.com/v1", ImageApiProvider.OpenAiImages,
            "https://docs.grok.com/developers/rest-api-reference/inference/images",
            ["grok-imagine-image-2.0", "grok-imagine-image"], Parameters: ["aspect_ratio", "resolution", "n"],
            ResultHost: "imgen.x.ai", InlineResult: true, Kind: ImageServiceKind.Grok),
        new("BytePlus ModelArk", "https://ark.ap-southeast.bytepluses.com/api/v3", ImageApiProvider.OpenAiImages,
            "https://docs.byteplus.com/en/docs/ModelArk/image-generation-api",
            ["seedream-5-0-260128", "dola-seedream-5-0-pro-260628", "seedream-5-0-lite-260128"],
            Parameters: ["size"], CatalogMayBeAbsent: true, InlineResult: true, Kind: ImageServiceKind.BytePlus),
        new("AI/ML API", "https://api.aimlapi.com/v1", ImageApiProvider.OpenAiImages,
            "https://docs.aimlapi.com/api-references/image-models", ["flux/schnell", "openai/gpt-image-1"], Parameters: [], ResultArray: "images", ResultHost: "cdn.aimlapi.com", Kind: ImageServiceKind.Aiml),
        new("Recraft", "https://external.api.recraft.ai/v1", ImageApiProvider.OpenAiImages,
            "https://www.recraft.ai/docs/api-reference/agents.md", ["recraftv3", "recraftv4", "recraftv4_1", "recraftv4_1_flash_v2",
                "recraftv3_vector", "recraftv4_vector", "recraftv4_1_vector", "recraftv4_1_pro_vector", "recraftv4_pro_vector"],
            Parameters: ["size", "n"], CatalogMayBeAbsent: true, InlineResult: true, Kind: ImageServiceKind.Recraft),
        new("DeepInfra", "https://api.deepinfra.com/v1/openai", ImageApiProvider.OpenAiImages,
            "https://docs.deepinfra.com/apis/image-generation", ["black-forest-labs/FLUX-1-schnell"], Parameters: ["size", "n"], InlineResult: true, Kind: ImageServiceKind.DeepInfra),
        new("SiliconFlow", "https://api.siliconflow.cn/v1", ImageApiProvider.OpenAiImages,
            "https://siliconflow.readme.io/reference/imagegeneration", ["black-forest-labs/FLUX.1-schnell"],
            Parameters: ["image_size", "seed", "guidance_scale", "negative_prompt", "num_inference_steps"], ResultArray: "images", Kind: ImageServiceKind.SiliconFlow),
        new("Selectel AI Router", "https://api.selectel.ru/aig/v1", ImageApiProvider.OpenAiImages,
            "https://docs.selectel.ru/ai-router/manage/data-masking/", [], Parameters: ["size"]),
        new("Polza AI", "https://polza.ai/api/v1", ImageApiProvider.Polza,
            "https://polza.ai/collections/image",
            ["google/gemini-nano-banana-3", "google/gemini-3.1-flash-image", "openai/gpt-image-2"],
            ["google/gemini-nano-banana-3", "google/gemini-3.1-flash-image"]),
        .. ImageServiceAdapter.Presets()
    ];

    internal static ImageApiProtocol[] Protocols(Preset? service, ImageApiProvider provider)
    {
        if (service != null && (service.Adapter != null || ImageServiceAdapter.IsVertex(service.BaseUri))) return [ImageApiProtocol.Automatic];
        if (service?.GeminiRoot != null)
            return [ImageApiProtocol.Automatic, ImageApiProtocol.Images, ImageApiProtocol.ChatCompletions, ImageApiProtocol.GenerateContent];
        if (service?.Provider == ImageApiProvider.Gemini)
            return [ImageApiProtocol.Automatic, ImageApiProtocol.GenerateContent, ImageApiProtocol.Interactions];
        if (service != null || provider is ImageApiProvider.Polza or ImageApiProvider.OpenRouter)
            return [ImageApiProtocol.Automatic];
        return [ImageApiProtocol.Automatic, ImageApiProtocol.Images, ImageApiProtocol.ChatCompletions,
            ImageApiProtocol.GenerateContent, ImageApiProtocol.Interactions];
    }

    // Called only on a manual address edit. A service adapter belongs to its server,
    // whereas a compatible protocol can be used on another custom server.
    internal static (ImageApiProvider Provider, ImageApiProtocol Protocol) ForAddressEdit(
        string? previous, string? address, ImageApiProvider provider, ImageApiProtocol protocol)
    {
        var service = ServiceAt(address, ImageApiProvider.Automatic);
        if (service != null)
        {
            if (!Protocols(service, service.Provider).Contains(protocol)) protocol = ImageApiProtocol.Automatic;
            return (service.InitialFormat, protocol);
        }
        if (ServiceAt(previous, provider) != null || provider is ImageApiProvider.OpenRouter or ImageApiProvider.Polza)
            provider = ForProtocol(address, ImageApiProvider.Automatic, protocol);
        return (provider, protocol);
    }

    internal static ImageApiProvider ForProtocol(string? address, ImageApiProvider provider, ImageApiProtocol protocol)
    {
        if (ServiceAt(address, provider) is { } service) return service.InitialFormat;
        return protocol switch
        {
            ImageApiProtocol.Images or ImageApiProtocol.ChatCompletions => ImageApiProvider.OpenAiImages,
            ImageApiProtocol.GenerateContent or ImageApiProtocol.Interactions => ImageApiProvider.Gemini,
            _ => ImageApiProvider.Automatic
        };
    }

    internal static Preset? Match(Uri endpoint) => Services.FirstOrDefault(preset =>
        endpoint.AbsoluteUri.TrimEnd('/').Equals(preset.Address, StringComparison.Ordinal) ||
        preset.Adapter == null && endpoint.AbsoluteUri.StartsWith(preset.Address + "/", StringComparison.Ordinal));

    internal static Preset? ServiceAt(string? address, ImageApiProvider format)
    {
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri)) return null;
        var canonical = uri.AbsoluteUri.TrimEnd('/');
        return Services.FirstOrDefault(p => p.Address == canonical && p.Accepts(format)) ??
            ImageServiceAdapter.ProjectService(uri, format);
    }

    internal static Dictionary<string, string[]>? Describe(DirectImageApi api, string model)
    {
        var preset = api.Service;
        if (preset == null || !preset.Accepts(api.Provider)) return null;
        if (preset.Provider == ImageApiProvider.Polza && model == "topaz/image-upscale")
            return new()
            {
                [ImageApiCatalog.ImageOutput] = ["true"], [ImageApiCatalog.ImageInput] = ["true"],
                [ImageApiCatalog.Operations] = ["upscale"], ["upscale_factor"] = []
            };
        if (preset.Provider == ImageApiProvider.OpenRouter && model == "recraft/remove-background")
            return new()
            {
                [ImageApiCatalog.ImageOutput] = ["true"], [ImageApiCatalog.ImageInput] = ["true"],
                [ImageApiCatalog.Operations] = ["remove_background"], ["transparent_protocols"] = ["openrouter-images"]
            };
        if (!preset.Generate.Contains(model)) return null;
        var fields = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [ImageApiCatalog.ImageOutput] = ["true"],
            [ImageApiCatalog.ImageInput] = [preset.Kind is ImageServiceKind.Gemini or ImageServiceKind.Grok or ImageServiceKind.BytePlus || preset.Edit?.Contains(model) == true ? "true" : "false"]
        };
        api.LayoutFor(model)?.Describe(fields);
        if (preset.Adapter?.ReferenceLimit is { } limit)
            fields["reference_limit"] = [limit.ToString(System.Globalization.CultureInfo.InvariantCulture)];
        foreach (var parameter in preset.Parameters ?? []) fields[parameter] = [];
        if (preset.Kind == ImageServiceKind.OpenAI && model.StartsWith("gpt-image-2.", StringComparison.Ordinal))
        {
            fields["quality"] = ImageApiOptions.ExtendedQualities;
            fields["background"] = ImageApiOptions.Backgrounds;
            fields["output_format"] = ["png", "jpeg", "webp", "svg"];
        }
        if (preset.Kind == ImageServiceKind.Recraft && model.EndsWith("_vector", StringComparison.Ordinal))
        {
            fields["svg_protocols"] = ["openai-images"];
            fields[ImageApiCatalog.Operations] = ["svg"];
        }
        if (preset.Kind == ImageServiceKind.Grok)
        {
            fields["resolution"] = ["1k", "2k"];
            fields["quality"] = ["auto", "low", "medium"];
        }
        if (preset.Kind == ImageServiceKind.SiliconFlow)
        {
            fields["image_size"] = ["1024x1024", "512x1024", "768x512", "768x1024", "1024x576", "576x1024"];
            fields[ImageApiFields.Schema] = ImageApiFields.Extract(System.Text.Json.JsonSerializer.SerializeToElement(preset.Parameters));
        }
        if (preset.Kind == ImageServiceKind.BytePlus)
            fields["size"] = model == "dola-seedream-5-0-pro-260628" ? ["1K", "1.5K", "2K"] : ["2K", "3K", "4K"];
        if (preset.Kind == ImageServiceKind.BetterToken)
        {
            fields[ImageApiCatalog.EndpointTypes] = ["openai-images", "gemini", "openai-chat"];
            fields["image_size"] = ["1K", "2K", "4K"];
            if (model == preset.NanoBanana3Id)
            {
                fields[ImageApiCatalog.Operations] = ["generate", "edit", "remove_background"];
                fields["background"] = ["auto", "opaque", "transparent"];
                fields["aspect_ratio"] = ["1:1", "1:4", "1:8", "2:3", "3:2", "3:4", "4:1", "4:3", "4:5", "5:4", "8:1", "9:16", "16:9", "21:9"];
                foreach (var capability in new[] { "mask_protocols", "transparent_protocols", "layers_protocols", "svg_protocols" })
                    fields[capability] = ["gemini"];
            }
        }
        if (preset.Provider == ImageApiProvider.Gemini && GeminiImageProfile.IsNanoBanana3Model(model))
        {
            fields[ImageApiCatalog.Operations] = ["generate", "edit", "upscale", "remove_background"];
            fields[ImageApiCatalog.EndpointTypes] = ["interactions", "generateContent"];
        }
        return fields;
    }
}
