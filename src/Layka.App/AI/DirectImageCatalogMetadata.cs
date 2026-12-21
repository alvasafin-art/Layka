using System.Text.Json;

namespace Layka.App.AI;

/// <summary>Reads execution declarations from a raw catalog. Stored catalogs already use these keys.</summary>
internal static class DirectImageCatalogMetadata
{
    private static readonly string[] Declarations =
        ["supported_endpoint_types", "operations", "image_input", "image_output", "mask_protocols",
            "transparent_protocols", "layers_protocols", "svg_protocols", "mask_output", "mask_output_protocols"];

    internal static bool IsDenied(JsonElement value) =>
        value.ValueKind == JsonValueKind.False ||
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0 ||
        value.ValueKind == JsonValueKind.Object &&
        (value.TryGetProperty("supported", out var supported) && supported.ValueKind == JsonValueKind.False ||
            Values(value) is { ValueKind: JsonValueKind.Array } values && values.GetArrayLength() == 0);

    internal static JsonElement Values(JsonElement spec) =>
        spec.TryGetProperty("values", out var values) || spec.TryGetProperty("enum", out values) ? values : default;

    internal static void AddDeclarations(JsonElement model, Dictionary<string, string[]> fields)
    {
        if (model.ValueKind != JsonValueKind.Object) return;
        var denied = new HashSet<string>(fields.GetValueOrDefault(DirectImageProtocols.Unsupported) ?? [], StringComparer.Ordinal);
        foreach (var key in Declarations)
        {
            var source = model;
            if (!source.TryGetProperty(key, out var value) && model.TryGetProperty("capabilities", out var capabilities) &&
                capabilities.ValueKind == JsonValueKind.Object)
                capabilities.TryGetProperty(key, out value);
            if (value.ValueKind == JsonValueKind.Array)
                fields[key] = value.EnumerateArray().Where(node => node.ValueKind == JsonValueKind.String)
                    .Select(node => node.GetString()!).Where(text => text.Length is > 0 and <= 128).Distinct().Take(32).ToArray();
            else if (key is "image_input" or "image_output" && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                fields[key] = [value.GetRawText()];
            else if (key == DirectImageProtocols.MaskOutput && value.ValueKind == JsonValueKind.String)
                fields[key] = [value.GetString()!];
            else if (value.ValueKind == JsonValueKind.False) denied.Add(key);
        }
        foreach (var name in new[] { "supported_parameters", "parameter_schema", "input_schema" })
            if (model.TryGetProperty(name, out var supported)) ReadDenials(supported, 0);
        if (denied.Count > 0)
        {
            foreach (var key in denied) fields.Remove(key);
            fields[DirectImageProtocols.Unsupported] = denied.ToArray();
        }

        void ReadDenials(JsonElement node, int depth)
        {
            if (depth > 3 || node.ValueKind != JsonValueKind.Object) return;
            foreach (var field in node.EnumerateObject())
            {
                if (field.Name is "properties" or "parameters" or "generation_config")
                    ReadDenials(field.Value, depth + 1);
                else if (field.Name.Length <= 64 && IsDenied(field.Value))
                    denied.Add(field.Name);
            }
        }
    }
}
