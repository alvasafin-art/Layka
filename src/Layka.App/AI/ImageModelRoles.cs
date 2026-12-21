using Layka.AI;

namespace Layka.App.AI;

[Flags]
internal enum ImageModelRoles { None = 0, Generate = 1, Edit = 2, Upscale = 4, Cutout = 8 }

internal static class ImageModelCapabilities
{
    internal static readonly (ImageModelRoles Role, string Field, string Label)[] RoleFields =
    [
        (ImageModelRoles.Generate, "generate", "Generate Image"),
        (ImageModelRoles.Edit, "edit", "Image Edit"),
        (ImageModelRoles.Upscale, "upscale", "Upscale"),
        (ImageModelRoles.Cutout, "remove_background", "Remove background")
    ];

    internal static ImageModelRoles ForTask(AiTaskKind task) => task switch
    {
        AiTaskKind.GenerateImage => ImageModelRoles.Generate,
        AiTaskKind.Upscale => ImageModelRoles.Upscale,
        AiTaskKind.SelectSubject or AiTaskKind.ObjectSelection => ImageModelRoles.Cutout,
        _ => ImageModelRoles.Edit
    };

    internal static ImageModelRoles ReadRoles(string[] flags)
    {
        var roles = ImageModelRoles.None;
        foreach (var (role, field, _) in RoleFields)
            if (flags.Contains(field)) roles |= role;
        return roles;
    }

    internal static ImageModelRoles SavedRoles(string[]? configured, bool generationOnly, bool upscale, bool cutout)
    {
        if (configured != null) return ReadRoles(configured);
        if (upscale || cutout)
            return (upscale ? ImageModelRoles.Upscale : ImageModelRoles.None) |
                (cutout ? ImageModelRoles.Cutout : ImageModelRoles.None);
        return ImageModelRoles.Generate | (generationOnly ? ImageModelRoles.None : ImageModelRoles.Edit);
    }

    internal static ImageModelRoles AssignedRoles(Settings settings, string connection, string id)
    {
        var roles = ImageModelRoles.None;
        foreach (var (task, model) in settings.ImageOperationApiModels)
            if (id == model && (settings.ImageOperationApiConnections.GetValueOrDefault(task) == connection ||
                connection == ImageApiConnection.LegacyId && !settings.ImageOperationApiConnections.ContainsKey(task)) &&
                settings.ImageRouteFor(task) == ImageGenerationRoute.DirectApi)
                roles |= ForTask(task);
        return roles;
    }

    internal static string[] WriteRoles(ImageModelRoles roles) =>
        RoleFields.Where(option => roles.HasFlag(option.Role)).Select(option => option.Field).ToArray();

    internal static bool? Supports(IReadOnlyDictionary<string, string[]>? fields, ImageApiProvider provider, ImageModelRoles role)
    {
        if (fields?.GetValueOrDefault(ImageApiCatalog.MissingFromCatalog)?.Contains("true") == true ||
            fields?.GetValueOrDefault(ImageApiCatalog.ImageOutput)?.Contains("false") == true) return false;
        if (role != ImageModelRoles.Generate &&
            fields?.GetValueOrDefault(ImageApiCatalog.ImageInput)?.Contains("false") == true) return false;
        if (fields?.GetValueOrDefault(ImageApiCatalog.EndpointTypes) is { Length: 0 }) return false;
        if (role == ImageModelRoles.Upscale && ImageApiOptions.IsDenied(fields, "upscale_factor")) return false;
        var separateMask = MaskOutput(fields);
        if (role == ImageModelRoles.Cutout && separateMask == null && ImageApiOptions.IsDenied(fields, "background") &&
            fields?.GetValueOrDefault("transparent_protocols") is null or { Length: 0 }) return false;
        var declared = fields?.GetValueOrDefault(ImageApiCatalog.Operations);
        var known = declared == null ? (ImageModelRoles?)null : ReadRoles(declared);
        if (known.HasValue && !known.Value.HasFlag(role)) return false;
        return role switch
        {
            ImageModelRoles.Generate => known != null || fields?.GetValueOrDefault(ImageApiCatalog.ImageOutput)?.Contains("true") == true ? true : null,
            ImageModelRoles.Edit => known != null || fields?.GetValueOrDefault(ImageApiCatalog.ImageInput)?.Contains("true") == true ||
                fields?.ContainsKey("input_references") == true ? true : null,
            ImageModelRoles.Upscale => provider is ImageApiProvider.OpenAiImages or ImageApiProvider.Polza &&
                (fields?.ContainsKey("upscale_factor") == true || provider == ImageApiProvider.Polza && known != null) ||
                fields?.GetValueOrDefault(ImageApiCatalog.EndpointTypes)?.Contains("interactions") == true && known != null
                ? true : known != null ? false : null,
            ImageModelRoles.Cutout => separateMask != null || fields?.GetValueOrDefault("background")?.Contains("transparent") == true ||
                fields?.GetValueOrDefault("transparent_protocols")?.Length > 0 || known != null ? true : null,
            _ => false
        };
    }

    internal static string? MaskOutput(IReadOnlyDictionary<string, string[]>? fields) =>
        fields?.GetValueOrDefault("mask_output_protocols") is { Length: 0 } ? null :
        fields?.GetValueOrDefault(ImageApiCatalog.MaskOutput)?.FirstOrDefault(value => value is "white_foreground" or "black_foreground");

    internal static ImageModelRoles Confirmed(IReadOnlyDictionary<string, string[]>? fields, ImageApiProvider provider)
    {
        var roles = ImageModelRoles.None;
        foreach (var (role, _, _) in RoleFields)
            if (Supports(fields, provider, role) == true) roles |= role;
        return roles;
    }

    internal static bool IsAvailable(DirectImageGenerator generator, AiTaskKind task)
    {
        var required = ForTask(task);
        var fields = generator.AdvertisedParameters;
        var configured = fields?.GetValueOrDefault(ImageApiCatalog.ConfiguredRoles);
        return (configured == null || ReadRoles(configured).HasFlag(required)) &&
            Supports(fields, generator.Api.Provider, required) != false;
    }
}
