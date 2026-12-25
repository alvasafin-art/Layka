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
        AiTaskKind.GenerateImage or AiTaskKind.GenerateSvg => ImageModelRoles.Generate,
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

    // The same contract decides which operations can be offered, assigned and executed.
    // Ignore the user's current toggles here so that a disabled role can be enabled again.
    internal static bool? Supports(DirectImageApi api, string model, Dictionary<string, string[]>? metadata, ImageModelRoles role)
    {
        var fields = ImageApiCatalog.ParametersFor(api, model, metadata, includeRoles: false);
        bool Can(AiTaskKind task) => DirectImageProtocols.Resolve(api, model, task, fields) != null;
        var possible = role switch
        {
            ImageModelRoles.Generate => Can(AiTaskKind.GenerateImage) || Can(AiTaskKind.GenerateSvg),
            ImageModelRoles.Edit => Can(AiTaskKind.ImageEdit) || Can(AiTaskKind.DecomposeImage),
            ImageModelRoles.Upscale => Can(AiTaskKind.Upscale),
            ImageModelRoles.Cutout => Can(AiTaskKind.ObjectSelection),
            _ => false
        };
        if (!possible) return role is ImageModelRoles.Upscale or ImageModelRoles.Cutout &&
            ImageApiCatalog.CanSpecifyEditFields(api, fields) ? null : false;
        if (fields?.ContainsKey(ImageApiCatalog.Operations) == true) return true;
        return role switch
        {
            ImageModelRoles.Generate when fields?.GetValueOrDefault(ImageApiCatalog.ImageOutput)?.Contains("true") != true => null,
            ImageModelRoles.Edit when fields?.GetValueOrDefault(ImageApiCatalog.ImageInput)?.Contains("true") != true &&
                fields?.ContainsKey("input_references") != true => null,
            _ => true
        };
    }

    // Start with declared operations. A manual ID without metadata may still be
    // used with compatible image endpoints, without claiming verified support.
    internal static ImageModelRoles Defaults(DirectImageApi api, string id, Dictionary<string, string[]>? metadata,
        bool manual = true)
    {
        var confirmed = ImageModelRoles.None;
        var possible = ImageModelRoles.None;
        foreach (var (role, _, _) in RoleFields)
        {
            var support = Supports(api, id, metadata, role);
            if (support == true) confirmed |= role;
            if (support == null && role is ImageModelRoles.Generate or ImageModelRoles.Edit) possible |= role;
        }
        if (confirmed != ImageModelRoles.None) return confirmed;
        return !manual && possible.HasFlag(ImageModelRoles.Generate) ? ImageModelRoles.Generate : possible;
    }

    internal static ImageModelRoles Available(DirectImageApi api, string id, Dictionary<string, string[]>? metadata,
        ImageModelRoles requested)
    {
        foreach (var (role, _, _) in RoleFields)
            if (requested.HasFlag(role) && Supports(api, id, metadata, role) == false) requested &= ~role;
        return requested;
    }

    internal static ImageModelRoles Confirmed(DirectImageApi api, ImageApiCatalog.Model model) =>
        model.Inferred ? ImageModelRoles.None : Suggested(api, model);

    // A service-specific ID namespace is a hint only. Show it on manual selection,
    // but keep it out of automatic recommendations and confirmed counts.
    internal static ImageModelRoles Suggested(DirectImageApi api, ImageApiCatalog.Model model)
    {
        var roles = ImageModelRoles.None;
        foreach (var (role, _, _) in RoleFields)
            if (Supports(api, model.Id, model.Parameters, role) == true) roles |= role;
        return roles;
    }
}
