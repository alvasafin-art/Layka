using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Layka.App.AI;

internal sealed record ImageApiField(string Name, string Label, string Type, string[] Values, decimal? Minimum,
    decimal? Maximum, decimal? Step, string? Default, string? Container, string[] Operations)
{
    internal bool Applies(bool edit, bool upscale) => Operations.Length == 0 ||
        (upscale ? Operations.Contains("upscale") : edit
            ? Operations.Any(value => value is "edit" or "image_edit")
            : Operations.Any(value => value is "generate" or "generate_image"));

    internal JsonNode? Value(string text)
    {
        if (text.Length == 0 || Values.Length > 0 && !Values.Contains(text)) return null;
        if (Type == "boolean") return bool.TryParse(text, out var flag) ? JsonValue.Create(flag) : null;
        if (Type == "string") return text.Length <= 4096 ? JsonValue.Create(text) : null;
        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ||
            value < Minimum || value > Maximum || Step is > 0 && (value - (Minimum ?? 0)) % Step.Value != 0) return null;
        if (Type == "integer")
            return value == decimal.Truncate(value) && value is >= long.MinValue and <= long.MaxValue ? JsonValue.Create((long)value) : null;
        return JsonValue.Create(value);
    }
}

internal static class ImageApiFields
{
    internal const string Schema = "image_parameter_schema";
    internal const string Setting = "imageApiFields";
    private static readonly Dictionary<string, (string Label, string Type, decimal? Min, decimal? Max)> Allowed = new(StringComparer.Ordinal)
    {
        ["seed"] = ("Seed", "integer", long.MinValue, long.MaxValue),
        ["strength"] = ("Strength", "number", 0, null),
        ["guidance_scale"] = ("Guidance scale", "number", 0, null),
        ["steps"] = ("Steps", "integer", 1, null),
        ["num_inference_steps"] = ("Steps", "integer", 1, null),
        ["negative_prompt"] = ("Negative prompt", "string", null, null),
        ["sampler"] = ("Sampler", "string", null, null),
        ["creativity"] = ("Creativity", "number", 0, null),
        ["upscale_factor"] = ("Upscale factor", "integer", 1, 16),
        ["watermark"] = ("Watermark", "boolean", null, null)
    };

    internal static bool IsKnown(string field) => Allowed.ContainsKey(field);

    internal static string[] Extract(JsonElement definition)
    {
        if (definition.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) return [];
        var fields = new List<ImageApiField>();
        Parse(definition);
        return fields.Select(field => JsonSerializer.Serialize(field)).ToArray();

        void Parse(JsonElement node, string? container = null, int depth = 0)
        {
            if (depth > 3) return;
            if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var field in ImageApiOptions.Strings(node)) Add(field, default, container);
                return;
            }
            if (node.ValueKind != JsonValueKind.Object) return;
            if (node.TryGetProperty("properties", out var properties)) { Parse(properties, container, depth + 1); return; }
            foreach (var (name, spec) in node.EnumerateObject().Select(field => (field.Name, field.Value)))
            {
                if (name is "parameters" or "generation_config" && container == null) Parse(spec, name, depth + 1);
                else Add(name, spec, container);
            }
        }

        void Add(string name, JsonElement spec, string? container)
        {
            if (!Allowed.TryGetValue(name, out var rule) || spec.ValueKind == JsonValueKind.False ||
                fields.Any(field => field.Name == name)) return;
            var specType = Scalar(Property(spec, "type"));
            if (specType != null && specType != rule.Type && !(rule.Type == "number" && specType == "integer")) return;
            if (Property(spec, "supported").ValueKind == JsonValueKind.False) return;
            var values = spec.ValueKind == JsonValueKind.Array ? spec : Property(spec, "enum");
            if (values.ValueKind != JsonValueKind.Array) values = Property(spec, "values");
            var options = values.ValueKind == JsonValueKind.Array
                ? values.EnumerateArray().Select(Scalar).OfType<string>().Where(value => value.Length <= 128).Distinct().Take(48).ToArray() : [];
            var min = Number("minimum") ?? Number("min") ?? rule.Min;
            var max = Number("maximum") ?? Number("max") ?? rule.Max;
            if (min > max) return;
            fields.Add(new(name, rule.Label, specType ?? rule.Type, options, min, max, Number("multipleOf") ?? Number("step"),
                Scalar(Property(spec, "default")), container, ImageApiOptions.Strings(Property(spec, "operations"))));
            decimal? Number(string key) => Property(spec, key) is { ValueKind: JsonValueKind.Number } item &&
                item.TryGetDecimal(out var parsed) ? parsed : null;
        }
    }

    internal static ImageApiField[] Read(IReadOnlyDictionary<string, string[]>? advertised)
    {
        if (advertised == null) return [];
        var fields = new List<ImageApiField>();
        foreach (var json in advertised.GetValueOrDefault(Schema) ?? [])
        {
            try
            {
                if (json.Length <= 8192 && JsonSerializer.Deserialize<ImageApiField>(json) is { } spec &&
                    Allowed.TryGetValue(spec.Name, out var rule) && spec.Container is null or "parameters" or "generation_config" &&
                    (spec.Type == rule.Type || spec.Type == "integer" && rule.Type == "number"))
                    if (!ImageApiOptions.IsDenied(advertised, spec.Name) && fields.All(field => field.Name != spec.Name))
                        fields.Add(spec with { Label = rule.Label });
            }
            catch (JsonException) { }
        }
        foreach (var (name, rule) in Allowed)
            if (!ImageApiOptions.IsDenied(advertised, name) &&
                advertised.TryGetValue(name, out var values) && fields.All(field => field.Name != name))
                fields.Add(new(name, rule.Label, rule.Type, values, rule.Min, rule.Max, null, null, null, []));
        return fields.ToArray();
    }

    internal static void Apply(JsonObject input, IReadOnlyDictionary<string, object?>? settings,
        IReadOnlyDictionary<string, string[]>? advertised, bool edit)
    {
        if (settings?.GetValueOrDefault(Setting) is not IReadOnlyDictionary<string, string> selected) return;
        bool upscale = settings.GetValueOrDefault("upscale_factor") is string;
        foreach (var field in Read(advertised))
        {
            if (!field.Applies(edit, upscale) || !selected.TryGetValue(field.Name, out var text) ||
                field.Value(text) is not { } value) continue;
            var target = input;
            if (field.Container != null)
            {
                if (input[field.Container] == null) input[field.Container] = new JsonObject();
                if (input[field.Container] is not JsonObject nested) continue;
                target = nested;
            }
            target.TryAdd(field.Name, value);
        }
    }

    private static JsonElement Property(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) ? value : default;

    private static string? Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number => value.GetRawText(),
        _ => null
    };
}
