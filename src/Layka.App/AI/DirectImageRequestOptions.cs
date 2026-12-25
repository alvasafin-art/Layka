using System.Text.Json.Nodes;
using Layka.AI;

namespace Layka.App.AI;

internal static class DirectImageRequestOptions
{
    // Both the settings UI and serializer resolve the same whitelisted field
    // against the selected operation and request encoding. Empty means top level.
    internal static string? Target(ImageApiField field, DirectImageProtocol protocol, AiTaskKind task, bool multipart)
    {
        if (field.Operations.Length > 0 && !field.Operations.Any(operation => Matches(operation, task))) return null;
        return protocol switch
        {
            DirectImageProtocol.Images or DirectImageProtocol.OpenRouterImages or DirectImageProtocol.Polza
                when field.Container == null => "",
            DirectImageProtocol.Images or DirectImageProtocol.OpenRouterImages or DirectImageProtocol.Polza
                when !multipart && field.Container == "parameters" => "parameters",
            DirectImageProtocol.GeminiContent when field.Name == "seed" && field.Container == "generation_config" => "generationConfig",
            DirectImageProtocol.GeminiInteractions when field.Container == "generation_config" => "generation_config",
            _ => null
        };
    }

    internal static void Apply(JsonObject payload, DirectImageProtocol protocol, AiTaskKind task, bool multipart,
        IReadOnlyDictionary<string, object?>? settings, IReadOnlyDictionary<string, string[]>? advertised)
    {
        if (settings?.GetValueOrDefault(ImageApiFields.Setting) is not IReadOnlyDictionary<string, string> values || values.Count == 0)
            return;
        var fields = ImageApiFields.Read(advertised).ToDictionary(field => field.Name, StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            if (string.IsNullOrEmpty(value)) continue;
            if (!ImageApiFields.IsKnown(name)) throw new AiOperationUnavailableException("An image API setting is not recognized. Review the model settings.");
            if (DirectImageProtocols.Denied(advertised, name) || !fields.TryGetValue(name, out var spec) ||
                Target(spec, protocol, task, multipart) is not { } container) throw Unsupported(name);
            var target = container.Length == 0 ? payload : Section(payload, container);
            if (name == "upscale_factor" && task == AiTaskKind.Upscale && target.ContainsKey(name))
            {
                if (target[name]?.ToJsonString().Trim('"') != value)
                    throw new AiOperationUnavailableException("The upscale factor differs from the selected scale.");
                continue;
            }
            target[name] = spec.Value(value) ?? throw InvalidValue(spec);
        }
    }

    internal static bool IsExplicit(IReadOnlyDictionary<string, object?>? settings, string key) =>
        settings?.GetValueOrDefault(key) is string { Length: > 0 } value && !value.Equals("auto", StringComparison.OrdinalIgnoreCase);

    internal static string? RequestedTier(IReadOnlyDictionary<string, object?>? settings) =>
        RequestedTier(settings?.GetValueOrDefault(ImageApiOptions.ResolutionSetting) as string,
            settings?.GetValueOrDefault("apiQuality") as string);

    internal static string? RequestedTier(string? resolution, string? quality) =>
        resolution is { Length: > 0 } && !NanoBanana.IsAutoResolution(resolution) ? resolution :
        NanoBanana.IsAutoResolution(quality) ? null : quality;

    internal static void ValidateTier(IReadOnlyDictionary<string, object?>? settings, IReadOnlyList<string> allowed)
    {
        if (RequestedTier(settings) is { } selected && !allowed.Contains(selected, StringComparer.OrdinalIgnoreCase))
            throw new AiOperationUnavailableException($"The selected image resolution is unavailable. Choose {string.Join(" / ", allowed)}.");
    }

    internal static void ValidateLegacy(IReadOnlyDictionary<string, object?>? settings, IReadOnlyDictionary<string, string> emitted,
        IReadOnlyDictionary<string, string[]>? advertised)
    {
        Check(ImageApiOptions.QualitySetting, "quality");
        Check(ImageApiOptions.AspectSetting, "aspect_ratio");
        Check(ImageApiOptions.FormatSetting, "output_format");
        Check(GeminiImageProfile.BackgroundSetting, "background");
        Check(ImageApiOptions.ReasoningSetting, "reasoning_effort", "thinking_level");
        Check(ImageApiOptions.ResolutionSetting, "resolution", "image_resolution", "image_size", "size");

        void Check(string key, params string[] names)
        {
            if (!IsExplicit(settings, key)) return;
            var expected = (string)settings![key]!;
            if (names.Any(name => !DirectImageProtocols.Denied(advertised, name) &&
                emitted.GetValueOrDefault(name)?.Equals(expected, StringComparison.OrdinalIgnoreCase) == true)) return;
            throw Unsupported(names[0]);
        }
    }

    private static JsonObject Section(JsonObject target, string key)
    {
        if (target[key] is JsonObject existing) return existing;
        var result = new JsonObject();
        target[key] = result;
        return result;
    }

    private static bool Matches(string operation, AiTaskKind task)
    {
        var expected = task == AiTaskKind.GenerateSvg ? "generate" : DirectImageProtocols.Operation(task);
        var normalized = operation.ToLowerInvariant().Replace('_', '-');
        return normalized == expected ||
            expected == "edit" && normalized is "image-edit" or "edit-image" ||
            expected == "generate" && normalized is "generate-image" or "image-generation";
    }

    private static AiOperationUnavailableException InvalidValue(ImageApiField spec)
    {
        var values = spec.Values?.Where(value => value.Length is > 0 and <= 24 &&
            value.All(character => char.IsAsciiDigit(character) || character is '.' or '-' ||
                value is "true" or "false")).Take(8).ToArray();
        var hint = values is { Length: > 0 } ? $" Choose {string.Join(" / ", values)}." : "";
        return new AiOperationUnavailableException($"Invalid value for image API parameter {spec.Name}.{hint}");
    }

    private static AiOperationUnavailableException Unsupported(string field) =>
        new($"The selected operation or transport does not support image API parameter {field}. Reset it or choose a compatible model.");
}
