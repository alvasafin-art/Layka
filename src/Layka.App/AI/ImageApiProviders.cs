namespace Layka.App.AI;

internal static class ImageApiProviders
{
    internal sealed record Preset(string Name, string Address, ImageApiProvider Provider, string Reference,
        string[] Generate, string[]? Edit = null, string[]? Parameters = null, bool CatalogMayBeAbsent = false,
        string? ResultArray = null, string? ResultHost = null, bool InlineResult = false, bool FolderProject = false,
        ImageApiProvider? AlternateFormat = null, string? CatalogFamily = null, string? NanoBanana3Id = null,
        string? GeminiRoot = null)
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
            ["gpt-image-2", "gpt-image-2.6-sunburst", "gpt-image-2.6-flare", "gpt-image-2.5-sunburst", "gpt-image-2.5-flare", "gpt-image-1.5"],
            ["gpt-image-2", "gpt-image-2.6-sunburst", "gpt-image-2.6-flare", "gpt-image-2.5-sunburst", "gpt-image-2.5-flare", "gpt-image-1.5"],
            ["size", "quality", "background", "output_format", "n", "mask"]),
        new("Google Gemini", "https://generativelanguage.googleapis.com/v1beta", ImageApiProvider.Gemini,
            "https://ai.google.dev/gemini-api/docs/image-generation",
            ["gemini-nano-banana-3", "gemini-nano-banana-2.1", "gemini-3.1-flash-image", "gemini-3.1-flash-image-preview",
                "gemini-3-pro-image-preview", "gemini-3-pro-image", "gemini-2.5-flash-image", "gemini-2.5-flash-image-preview"]),
        new("OpenRouter", "https://openrouter.ai/api/v1", ImageApiProvider.OpenRouter,
            "https://openrouter.ai/blog/tutorials/image-generation-models/", []),
        new("BetterToken", "https://bettertoken.ai/v1", ImageApiProvider.OpenAiImages,
            "https://docs.bettertoken.ai/en/api-reference/nano-banana",
            ["nano-banana-3", "nano-banana-2.1", "nano-banana-2", "nano-banana-pro"],
            ["nano-banana-3", "nano-banana-2.1", "nano-banana-2", "nano-banana-pro"], ["image_size", "aspect_ratio", "n"], InlineResult: true,
            AlternateFormat: ImageApiProvider.Gemini, CatalogFamily: "openai", NanoBanana3Id: "nano-banana-3",
            GeminiRoot: "https://bettertoken.ai/v1beta"),
        new("Grok", "https://api.grok.com/v1", ImageApiProvider.OpenAiImages,
            "https://docs.grok.com/developers/rest-api-reference/inference/images",
            ["grok-imagine-image-2.0", "grok-imagine-image"], Parameters: ["aspect_ratio", "resolution", "n"], InlineResult: true),
        new("BytePlus ModelArk", "https://ark.ap-southeast.bytepluses.com/api/v3", ImageApiProvider.OpenAiImages,
            "https://docs.byteplus.com/en/docs/ModelArk/image-generation-api",
            ["seedream-5-0-260128", "dola-seedream-5-0-pro-260628", "dola-seedream-5-0-lite-260128"],
            Parameters: ["size"], CatalogMayBeAbsent: true, InlineResult: true),
        new("AI/ML API", "https://api.aimlapi.com/v1", ImageApiProvider.OpenAiImages,
            "https://docs.aimlapi.com/api-references/image-models", ["flux/schnell", "openai/gpt-image-1"], Parameters: [], ResultArray: "images", ResultHost: "cdn.aimlapi.com"),
        new("Recraft", "https://external.api.recraft.ai/v1", ImageApiProvider.OpenAiImages,
            "https://www.recraft.ai/docs/api-reference/agents.md", ["recraftv3", "recraftv4", "recraftv4_1", "recraftv4_1_flash_v2"],
            Parameters: ["size", "n"], CatalogMayBeAbsent: true, InlineResult: true),
        new("DeepInfra", "https://api.deepinfra.com/v1/openai", ImageApiProvider.OpenAiImages,
            "https://docs.deepinfra.com/apis/image-generation", ["black-forest-labs/FLUX-1-schnell"], Parameters: ["size", "n"]),
        new("SiliconFlow", "https://api.siliconflow.cn/v1", ImageApiProvider.OpenAiImages,
            "https://siliconflow.readme.io/reference/imagegeneration", ["black-forest-labs/FLUX.1-schnell"],
            Parameters: ["image_size", "seed", "guidance_scale", "negative_prompt", "num_inference_steps"], ResultArray: "images"),
        new("Selectel AI Router", "https://api.selectel.ru/aig/v1", ImageApiProvider.OpenAiImages,
            "https://docs.selectel.ru/ai-router/manage/data-masking/", [], Parameters: ["size"]),
        new("Polza AI", "https://polza.ai/api/v1", ImageApiProvider.Polza,
            "https://polza.ai/collections/image",
            ["google/gemini-nano-banana-3", "google/gemini-3.1-flash-image", "openai/gpt-image-2"],
            ["google/gemini-nano-banana-3", "google/gemini-3.1-flash-image"]),
        new("ProxyAPI", "https://api.proxyapi.ru/v1", ImageApiProvider.OpenAiImages,
            "https://proxyapi.ru/docs/api-overview", ["qwen/qwen-image-3"], Parameters: []),
        new("VseGPT", "https://api.vsegpt.ru/v1", ImageApiProvider.OpenAiImages,
            "https://vsegpt.ru/Docs/API/Code", ["dall-e-3"], Parameters: ["size", "n"]),
        new("Yandex AI Studio", "https://ai.api.cloud.yandex.net/v1", ImageApiProvider.OpenAiImages,
            "https://aistudio.yandex.ru/en/docs/ai-studio/operations/generation/images-generation", [],
            Parameters: ["size"], CatalogMayBeAbsent: true, FolderProject: true)
    ];

    internal static Preset? Match(Uri endpoint) => Services.FirstOrDefault(preset =>
        endpoint.AbsoluteUri.StartsWith(preset.Address + "/", StringComparison.Ordinal));

    internal static Preset? ServiceAt(string? address, ImageApiProvider format) =>
        Services.FirstOrDefault(p => p.Address == address?.Trim().TrimEnd('/') && p.Accepts(format));

    internal static string? Project(Preset? preset, string model)
    {
        if (preset?.FolderProject != true) return null;
        if (!model.StartsWith("art://", StringComparison.Ordinal) || model.IndexOf('/', 6) is not > 6)
            throw new FormatException("Enter the AI Studio model as art://folder/model.");
        var project = model[6..model.IndexOf('/', 6)];
        if (!project.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new FormatException("Enter the AI Studio model as art://folder/model.");
        return project;
    }

    internal static Dictionary<string, string[]>? Describe(DirectImageApi api, string model)
    {
        var preset = Match(api.CatalogEndpoint);
        if (preset == null || !preset.Accepts(api.Provider)) return null;
        if (preset.Provider == ImageApiProvider.Polza && model == "topaz/image-upscale")
            return new()
            {
                [ImageApiCatalog.ImageOutput] = ["true"], [ImageApiCatalog.ImageInput] = ["true"],
                [ImageApiCatalog.Operations] = ["upscale"], ["upscale_factor"] = []
            };
        if (!preset.Generate.Contains(model) && !(preset.FolderProject && model.StartsWith("art://", StringComparison.Ordinal))) return null;
        var fields = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [ImageApiCatalog.ImageOutput] = ["true"],
            [ImageApiCatalog.ImageInput] = [preset.Provider == ImageApiProvider.Gemini || preset.Edit?.Contains(model) == true ? "true" : "false"]
        };
        foreach (var parameter in preset.Parameters ?? []) fields[parameter] = [];
        if (preset.Name == "BytePlus ModelArk") fields["size"] = ["2K", "3K", "4K"];
        if (preset.Name == "BetterToken")
        {
            fields[ImageApiCatalog.EndpointTypes] = ["openai-images", "gemini"];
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
            fields[ImageApiCatalog.EndpointTypes] = ["interactions"];
        }
        return fields;
    }
}
