using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Layka.AI;

namespace Layka.App.AI;

internal static class DirectImageRequestOptions
{
    internal const string Schema = "image_parameter_schema";
    internal const string SettingsKey = "imageApiFields";

    // The catalog owns descriptors and labels. This list limits what an untrusted
    // catalog can cause the client to serialize on an authenticated request.
    private static readonly HashSet<string> OptionFields = new(StringComparer.Ordinal)
    {
        "seed", "strength", "guidance_scale", "steps", "num_inference_steps",
        "negative_prompt", "sampler", "creativity", "upscale_factor", "watermark"
    };
    private sealed record Parameter(string Name, string Type, string[] Values, decimal? Minimum,
        decimal? Maximum, decimal? Step, string? Container, string[] Operations);

    internal static void Apply(JsonObject payload, DirectImageProtocol protocol, AiTaskKind task, bool multipart,
        IReadOnlyDictionary<string, object?>? settings, IReadOnlyDictionary<string, string[]>? advertised)
    {
        if (settings?.GetValueOrDefault(SettingsKey) is not IReadOnlyDictionary<string, string> values || values.Count == 0)
            return;
        var fields = new Dictionary<string, Parameter>(StringComparer.Ordinal);
        foreach (var json in advertised?.GetValueOrDefault(Schema) ?? [])
        {
            if (json.Length > 8192) continue;
            try
            {
                if (JsonSerializer.Deserialize<Parameter>(json) is { Name: { } name } field && OptionFields.Contains(name))
                    fields.TryAdd(name, field);
            }
            catch (JsonException) { }
        }
        foreach (var (name, value) in values)
        {
            if (string.IsNullOrEmpty(value)) continue;
            if (!OptionFields.Contains(name)) throw new AiOperationUnavailableException("An image API setting is not recognized. Review the model settings.");
            if (DirectImageProtocols.Denied(advertised, name) || !fields.TryGetValue(name, out var spec) ||
                spec.Operations is { Length: > 0 } && !spec.Operations.Any(operation => Matches(operation, task)))
                throw Unsupported(name);

            var target = protocol switch
            {
                DirectImageProtocol.Images or DirectImageProtocol.OpenRouterImages or DirectImageProtocol.Polza
                    when spec.Container == null => payload,
                DirectImageProtocol.Images or DirectImageProtocol.OpenRouterImages or DirectImageProtocol.Polza
                    when !multipart && spec.Container == "parameters" => Section(payload, "parameters"),
                DirectImageProtocol.GeminiContent when name == "seed" && spec.Container == "generation_config" =>
                    Section(payload, "generationConfig"),
                DirectImageProtocol.GeminiInteractions when spec.Container == "generation_config" =>
                    Section(payload, "generation_config"),
                _ => throw Unsupported(name)
            };
            if (name == "upscale_factor" && task == AiTaskKind.Upscale && target.ContainsKey(name))
            {
                if (target[name]?.ToJsonString().Trim('"') != value)
                    throw new AiOperationUnavailableException("The upscale factor differs from the selected scale.");
                continue;
            }
            target[name] = Parse(spec, value) ?? throw InvalidValue(spec);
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
        var expected = DirectImageProtocols.Operation(task);
        var normalized = operation.ToLowerInvariant().Replace('_', '-');
        return normalized == expected ||
            expected == "edit" && normalized is "image-edit" or "edit-image" ||
            expected == "generate" && normalized is "generate-image" or "image-generation";
    }

    private static JsonNode? Parse(Parameter spec, string value)
    {
        if (value.Length > 4096 || spec.Values is { Length: > 0 } && !spec.Values.Contains(value)) return null;
        if (spec.Type == "boolean") return bool.TryParse(value, out var flag) ? JsonValue.Create(flag) : null;
        if (spec.Type == "string") return JsonValue.Create(value);
        if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var number) ||
            number < spec.Minimum || number > spec.Maximum ||
            spec.Step is > 0 && (number - (spec.Minimum ?? 0)) % spec.Step.Value != 0) return null;
        return spec.Type switch
        {
            "integer" when number == decimal.Truncate(number) && number is >= long.MinValue and <= long.MaxValue => JsonValue.Create((long)number),
            "number" => JsonValue.Create(number),
            _ => null
        };
    }

    private static AiOperationUnavailableException InvalidValue(Parameter spec)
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
