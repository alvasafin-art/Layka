using System.Text.Json;
using Layka.AI;

namespace Layka.App.AI;

/// <summary>Provider-advertised image fields, scoped to the connection and exact model identifier.</summary>
internal sealed class ImageApiOptions(IReadOnlyDictionary<string, string[]> fields)
{
    internal const string ResolutionSetting = "imageApiResolution";
    internal const string TargetWidth = "imageApiTargetWidth";
    internal const string TargetHeight = "imageApiTargetHeight";
    internal const string QualitySetting = "imageApiQuality";
    internal const string ReasoningSetting = "imageApiReasoning";
    internal const string AspectSetting = "imageApiAspect";
    internal const string FormatSetting = "imageApiFormat";
    internal const string Unsupported = "unsupported_image_parameters";
    internal static readonly string[] Backgrounds = ["auto", "opaque", "transparent"];
    private static readonly string[] Qualities = ["auto", "low", "medium", "high"];
    internal static readonly string[] ExtendedQualities = [.. Qualities, "xhigh", "max"];
    private static readonly string[] FieldNames =
        ["resolution", "image_resolution", "image_size", "size", "quality", "background", "thinking_level", "reasoning_effort", "aspect_ratio",
            "input_references", "n", "output_format", "mask", "image", "image[]"];

    internal static Dictionary<string, string[]>? Read(JsonElement model)
    {
        if (model.ValueKind != JsonValueKind.Object) return null;
        _ = model.TryGetProperty("supported_parameters", out var parameters) ||
            model.TryGetProperty("supportedParameters", out parameters);
        if (parameters.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ||
            parameters.ValueKind == JsonValueKind.Array && parameters.GetArrayLength() == 0 ||
            parameters.ValueKind == JsonValueKind.Object && !parameters.EnumerateObject().Any())
            if (model.TryGetProperty("parameters", out var schemaParameters)) parameters = schemaParameters;
        _ = model.TryGetProperty("parameter_schema", out var definition) || model.TryGetProperty("input_schema", out definition);
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var denied = new HashSet<string>(StringComparer.Ordinal);
        ReadDenials(parameters);
        ReadDenials(definition);
        if (denied.Count > 0) result[Unsupported] = denied.ToArray();
        if (parameters.ValueKind == JsonValueKind.Array)
        {
            foreach (var name in Strings(parameters).Where(FieldNames.Contains)) result[name] = [];
        }
        else if (parameters.ValueKind == JsonValueKind.Object)
        {
            foreach (var field in parameters.EnumerateObject().Where(field => FieldNames.Contains(field.Name)))
            {
                var values = field.Value;
                if (DirectImageCatalogMetadata.IsDenied(values)) continue;
                if (values.ValueKind == JsonValueKind.Object)
                {
                    if (values.TryGetProperty("supported", out var supported) && supported.ValueKind == JsonValueKind.False) continue;
                    values = values.TryGetProperty("values", out var choices) || values.TryGetProperty("enum", out choices) ||
                        values.TryGetProperty("options", out choices) ? choices : default;
                }
                if (values.ValueKind == JsonValueKind.False) continue;
                result[field.Name] = Strings(values);
            }
        }
        // Catalogs may publish JSON Schema instead of supported_parameters.
        // Unwrap only the actual input object. Nested fields need their own serializer.
        foreach (var source in new[] { definition, parameters })
        {
            if (source.ValueKind != JsonValueKind.Object) continue;
            var properties = source.TryGetProperty("properties", out var props) ? props : source;
            if (properties.ValueKind != JsonValueKind.Object) continue;
            foreach (var name in new[] { "size", "image_size", "resolution", "image_resolution", "aspect_ratio", "quality", "background", "output_format" })
            {
                if (denied.Contains(name) || result.GetValueOrDefault(name) is { Length: > 0 } ||
                    !properties.TryGetProperty(name, out var spec) || spec.ValueKind != JsonValueKind.Object ||
                    DirectImageCatalogMetadata.IsDenied(spec)) continue;
                var choices = Strings(DirectImageCatalogMetadata.Values(spec));
                if (choices.Length > 0) result[name] = choices;
            }
            if (!denied.Overlaps(["width", "height"]) && ImageFramePolicy.FromSchema(properties) is { } grid)
                result[ImageFramePolicy.CatalogKey] = grid;
        }
        var schema = ImageApiFields.Extract(definition).Concat(ImageApiFields.Extract(parameters)).Distinct().ToArray();
        if (schema.Length > 0)
        {
            result[ImageApiFields.Schema] = schema;
            var scale = ImageApiFields.Read(result).FirstOrDefault(field => field.Name == "upscale_factor" && field.Container == null);
            if (scale != null) result["upscale_factor"] = scale.Values;
        }
        DirectImageCatalogMetadata.AddDeclarations(model, result);
        return result.Count > 0 || parameters.ValueKind is JsonValueKind.Array or JsonValueKind.Object ||
            definition.ValueKind == JsonValueKind.Object ? result : null;

        void ReadDenials(JsonElement node, int depth = 0)
        {
            if (depth > 3 || node.ValueKind != JsonValueKind.Object) return;
            foreach (var field in node.EnumerateObject())
            {
                if (field.Name is "properties" or "parameters" or "generation_config") ReadDenials(field.Value, depth + 1);
                if ((FieldNames.Contains(field.Name) || ImageApiFields.IsKnown(field.Name) || field.Name is "width" or "height") &&
                    (field.Value.ValueKind == JsonValueKind.False || field.Value.ValueKind == JsonValueKind.Object &&
                      field.Value.TryGetProperty("supported", out var flag) && flag.ValueKind == JsonValueKind.False))
                    denied.Add(field.Name);
            }
        }
    }

    internal static bool IsDenied(IReadOnlyDictionary<string, string[]>? advertised, string name) =>
        advertised?.GetValueOrDefault(Unsupported)?.Contains(name) == true;

    internal static string[] Strings(JsonElement values) => values.ValueKind == JsonValueKind.Array
        ? values.EnumerateArray().Select(value => value.ValueKind == JsonValueKind.String ? value.GetString() : null)
            .OfType<string>().Where(value => value.Length is > 0 and <= 64).Distinct(StringComparer.Ordinal).Take(64).ToArray()
        : [];

    internal static bool HasOptions(IReadOnlyDictionary<string, string[]>? advertised) =>
        advertised != null && (advertised.Count == 0 || advertised.ContainsKey(ImageApiFields.Schema) || advertised.ContainsKey(ImageFramePolicy.CatalogKey) ||
            advertised.Keys.Any(field => FieldNames.Contains(field) || ImageApiFields.IsKnown(field)));

    internal static ImageApiOptions For(ImageApiProvider provider, string model, IReadOnlyDictionary<string, string[]>? advertised)
    {
        ImageApiOptions Filter(IReadOnlyDictionary<string, string[]> options) => new(
            advertised?.ContainsKey(Unsupported) == true
                ? options.Where(pair => !IsDenied(advertised, pair.Key)).ToDictionary(StringComparer.Ordinal)
                : options);
        if (advertised != null && HasOptions(advertised)) return Filter(advertised);
        if (provider == ImageApiProvider.OpenAiImages && model.StartsWith("gpt-image-", StringComparison.Ordinal))
        {
            var quality = model.StartsWith("gpt-image-2.5-", StringComparison.Ordinal) ||
                model.StartsWith("gpt-image-2.6-", StringComparison.Ordinal) ? ExtendedQualities : Qualities;
            return Filter(new Dictionary<string, string[]> { ["size"] = [], ["quality"] = quality, ["background"] = Backgrounds });
        }
        if (GeminiImageProfile.GatewayEngineId(provider) != null && GeminiImageProfile.IsNanoBanana3Model(model))
            return Filter(new Dictionary<string, string[]>
            {
                [provider == ImageApiProvider.Polza ? "image_resolution" : "resolution"] = NanoBanana.Resolutions(NanoBanana.Model3).ToArray(),
                ["background"] = Backgrounds, ["aspect_ratio"] = []
            });
        return new(new Dictionary<string, string[]>());
    }

    internal static ImageApiOptions ForChat(DirectImageApi api, string model, IReadOnlyDictionary<string, string[]>? advertised)
    {
        var options = new Dictionary<string, string[]>();
        if (DirectImageProtocols.IsBetterTokenNano(api, model) || api.Provider == ImageApiProvider.OpenRouter)
        {
            if (!DirectImageProtocols.Denied(advertised, "image_size"))
                options["image_size"] = advertised?.GetValueOrDefault("image_size") is { Length: > 0 } sizes
                    ? sizes : ["1K", "2K", "4K"];
            if (!DirectImageProtocols.Denied(advertised, "aspect_ratio"))
                options["aspect_ratio"] = advertised?.GetValueOrDefault("aspect_ratio") ?? [];
        }
        return new(options);
    }

    internal static ImageApiOptions ForTask(ImageApiProvider provider, string model,
        IReadOnlyDictionary<string, string[]>? advertised, AiTaskKind task)
    {
        var options = For(provider, model, advertised);
        var endpoints = advertised?.GetValueOrDefault(ImageApiCatalog.EndpointTypes);
        if (endpoints is { Length: > 0 } && endpoints.All(endpoint => DirectImageProtocols.Parse(endpoint) == DirectImageProtocol.ImageChat))
            return new(new Dictionary<string, string[]>());
        if (task is not (AiTaskKind.GenerativeFill or AiTaskKind.RemoveObject or AiTaskKind.GenerativeExpand) ||
            advertised?.GetValueOrDefault("mask_protocols")?.Contains("gemini") != true ||
            options.ResolutionField is not { } resolution) return options;
        return options.WithMaskResolution(resolution);
    }

    private ImageApiOptions WithMaskResolution(string field)
    {
        var sizes = Choices(field).Where(GeminiImageProfile.MaskSizes.Contains).ToArray();
        var scoped = new Dictionary<string, string[]>(fields, StringComparer.Ordinal)
            { [field] = sizes.Length > 0 ? sizes : GeminiImageProfile.MaskSizes };
        return new(scoped);
    }

    internal ImageFramePolicy? Frame => ResolutionField == null && !fields.ContainsKey("aspect_ratio") &&
        !IsDenied(fields, "width") && !IsDenied(fields, "height") ? ImageFramePolicy.FromCatalog(fields) : null;
    internal ImageApiField[] ProviderFields => ImageApiFields.Read(fields);
    internal string? ResolutionField => new[] { "image_size", "resolution", "image_resolution", "size" }.FirstOrDefault(fields.ContainsKey);
    internal string? ReasoningField => new[] { "thinking_level", "reasoning_effort" }.FirstOrDefault(fields.ContainsKey);
    internal string[] ResolutionChoices => ResolutionField is { } parameter
        ? Choices(parameter).Where(value => value != "auto").ToArray() : [];
    internal string[] Choices(string field) => fields.GetValueOrDefault(field) is { } options && options.Length > 0 ? options : field switch
    {
        "quality" when fields.ContainsKey(field) => Qualities,
        "background" when fields.ContainsKey(field) => Backgrounds,
        "output_format" when fields.ContainsKey(field) => ["png", "jpeg", "webp"],
        _ => []
    };

    internal (int Width, int Height)? Aspect(int width, int height, string? selected = null)
    {
        if (!fields.ContainsKey("aspect_ratio") || width <= 0 || height <= 0) return null;
        var allowed = Choices("aspect_ratio");
        if (selected != null && allowed.Contains(selected) && Dimensions(selected, ':') is { } selectedRatio)
            return selectedRatio;
        if (allowed.Length == 0) return NanoBanana.Ratio(width, height);
        return allowed.Select(value => Dimensions(value, ':')).Where(ratio => ratio.HasValue)
            .OrderBy(ratio => Math.Abs(Math.Log((double)ratio!.Value.Width / ratio.Value.Height * height / width)))
            .FirstOrDefault();
    }

    internal (int Width, int Height)? FixedSize(string? selected, int width, int height, bool preferAspect = false) =>
        ResolutionField is { } field && field is "size" or "image_size" && ResolutionChoices.Length > 0 &&
        ResolveResolution(field, selected, "", width, height, preferAspect) is { } size ? Dimensions(size, 'x') : null;

    private static (int Width, int Height)? Dimensions(string value, char separator)
    {
        var parts = value.Split(separator);
        return parts.Length == 2 && int.TryParse(parts[0], out var width) && int.TryParse(parts[1], out var height) &&
            Layka.Model.DocumentLimits.FitsSurface(width, height) ? (width, height) : null;
    }

    internal IReadOnlyDictionary<string, string> Request(string model, int width, int height, IReadOnlyDictionary<string, object?>? settings)
    {
        var args = new Dictionary<string, string>();
        if (ResolutionField is { } field)
        {
            var selected = settings?.GetValueOrDefault(ResolutionSetting) as string;
            if (GeminiImageProfile.IsNanoBanana3Model(model) && field != "size")
                selected = settings?.GetValueOrDefault("apiQuality") as string ?? selected;
            if (ResolveResolution(field, selected, model, width, height) is { } resolution) args[field] = resolution;
        }
        if (!args.ContainsKey("size"))
        {
            if (settings?.GetValueOrDefault(AspectSetting) is string chosen && Choices("aspect_ratio").Contains(chosen))
                args["aspect_ratio"] = chosen;
            else if (Aspect(width, height) is { } aspect) args["aspect_ratio"] = $"{aspect.Width}:{aspect.Height}";
        }
        Add("quality", QualitySetting);
        Add("background", GeminiImageProfile.BackgroundSetting);
        Add("output_format", FormatSetting);
        if (ReasoningField is { } reasoning) Add(reasoning,
            reasoning == "thinking_level" && GeminiImageProfile.IsNanoBanana3Model(model) ? NanoBanana.ThinkingSetting : ReasoningSetting);
        return args;

        void Add(string field, string key)
        {
            var allowed = Choices(field);
            var selected = settings?.GetValueOrDefault(key) as string;
            if (selected != null && allowed.Contains(selected)) args[field] = selected;
            else if (allowed.Contains("auto")) args[field] = "auto";
        }
    }

    private string? ResolveResolution(string field, string? selected, string model, int width, int height, bool preferAspect = false)
    {
        var choices = ResolutionChoices;
        if (selected != null && choices.Contains(selected)) return selected;
        if (width <= 0 || height <= 0) return null;
        if (field == "size" || field == "image_size" && choices.Any(value => Dimensions(value, 'x') != null))
        {
            if (choices.Length == 0) return $"{width}x{height}";
            var sizes = choices.Select(value => (Value: value, Size: Dimensions(value, 'x')))
                .Where(size => size.Size.HasValue)
                .Select(size => (size.Value, W: size.Size!.Value.Width, H: size.Size.Value.Height)).ToArray();
            if (sizes.Length == 0)
            {
                var tiersForSize = NanoBanana.OrderResolutionTiers(choices);
                if (tiersForSize.Length > 0)
                    return NanoBanana.Resolution(NanoBanana.AutoResolution, NanoBanana.Model3, width, height, tiersForSize);
                return Choices(field).Contains("auto") ? "auto" : null;
            }
            return sizes.OrderBy(size => !preferAspect && (size.W < width || size.H < height))
                .ThenBy(size => Math.Abs(Math.Log((double)size.W / size.H * height / width)))
                .ThenBy(size => size.W < width || size.H < height)
                .ThenBy(size => size.W >= width && size.H >= height ? (long)size.W * size.H : -(long)size.W * size.H)
                .First().Value;
        }
        var tiers = NanoBanana.OrderResolutionTiers(choices);
        if (tiers.Length == 0) return null;
        return NanoBanana.Resolution(NanoBanana.AutoResolution,
            GeminiImageProfile.IsNanoBanana3Model(model) ? NanoBanana.Model3 : model, width, height, tiers, Aspect(width, height));
    }
}
