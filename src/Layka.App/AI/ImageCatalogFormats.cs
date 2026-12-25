using System.Text.Json;

namespace Layka.App.AI;

// Only parse declarations here. Never use a catalog URL as a request destination.
internal static partial class ImageApiCatalog
{
    private const string Evidence = "catalog_evidence";
    private const string CatalogKind = "catalog_row_kind";

    private static bool? Modality(JsonElement row, JsonElement architecture, string name, string alias, string wanted = "image")
    {
        foreach (var container in new[] { row, architecture, Property(row, "capabilities") })
        {
            var values = Property(container, name, alias);
            if (values.ValueKind != JsonValueKind.Array) continue;
            var complete = true;
            foreach (var value in values.EnumerateArray())
            {
                var kind = value.ValueKind == JsonValueKind.String ? value.GetString() : String(value, "type", "modality");
                if (string.Equals(kind, wanted, StringComparison.OrdinalIgnoreCase)) return true;
                if (string.IsNullOrWhiteSpace(kind)) complete = false;
            }
            // Unknown object shapes are not a declaration that an input is forbidden.
            if (complete) return false;
        }
        return null;
    }

    private static void ApplyFormat(DirectImageApi api, JsonElement row, string id, Dictionary<string, string[]> fields,
        ref bool? output, ref bool? input)
    {
        var type = String(row, "type", "model_type", "kind");
        var service = api.Service?.Kind;
        if (service == ImageServiceKind.Aiml)
        {
            // The same id may have separate chat, generation and edit records.
            if (type is "openai/image-generations" or "openai/image-editing")
            {
                var edit = type == "openai/image-editing";
                fields[CatalogKind] = [type];
                fields.TryAdd(EndpointTypes, [edit ? "images/edits" : "images/generations"]);
                fields.TryAdd(Operations, [edit ? "edit" : "generate"]);
                output ??= true;
                input ??= edit;
                fields[Evidence] = ["type"];
            }
            else if (type != null) fields[CatalogKind] = ["other"];
        }
        if (service == ImageServiceKind.DeepInfra &&
            ImageApiOptions.Strings(Property(Property(row, "metadata"), "tags")).Contains("image-gen"))
        {
            fields[Evidence] = ["metadata.tags"];
            output ??= true;
        }
        if (service == ImageServiceKind.VseGpt && output == null)
        {
            // Namespaces in VseGPT's catalog identify the operation. They are not
            // substrings to look for in arbitrary ids on other gateways.
            var edit = id.StartsWith("img2img-", StringComparison.Ordinal);
            if ((edit || id.StartsWith("img-", StringComparison.Ordinal)) &&
                !id.EndsWith('/') && id.Length > (edit ? "img2img-" : "img-").Length)
            {
                fields[Evidence] = ["vsegpt-namespace"];
                fields.TryAdd(Operations, [edit ? "edit" : "generate"]);
                output = true;
                input ??= edit;
            }
        }
        if (api.Provider == ImageApiProvider.Polza)
        {
            var images = Property(Property(row, "parameters"), "images");
            if (images.ValueKind == JsonValueKind.Object)
            {
                // This catalog uses [] for missing architecture metadata even for models with
                // explicit image counts. A real flag or non-empty modality list takes priority.
                if (Boolean(row, Property(row, "capabilities"), ImageInput) == null &&
                    Property(Property(row, "architecture"), "input_modalities") is { ValueKind: JsonValueKind.Array } modalities &&
                    modalities.GetArrayLength() == 0 && Property(row, "input_modalities").ValueKind == JsonValueKind.Undefined)
                    input = null;
                input ??= !DirectImageCatalogMetadata.IsDenied(images);
                ReadReferenceRange(images, fields, ref input);
            }
            if (fields.TryGetValue(EndpointTypes, out var list))
                fields[EndpointTypes] = list.Select(NormalizePolza).Distinct(StringComparer.Ordinal).ToArray();
        }
        if (api.Provider == ImageApiProvider.OpenRouter)
        {
            var range = Property(Property(row, "supported_parameters"), "input_references");
            ReadReferenceRange(range, fields, ref input);
            if (Modality(row, Property(row, "architecture"), "input_modalities", "inputModalities", "text") == false && input == true)
                fields.TryAdd(Operations, ["edit"]);
            foreach (var item in Objects(Property(row, "output_modalities")))
                if (String(item, "type") == "image" && ImageApiOptions.Read(item) is { } nested)
                    foreach (var (key, values) in nested) fields.TryAdd(key, values);
        }

        static IEnumerable<JsonElement> Objects(JsonElement array) => array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.Object) : [];
    }

    private static void ReadReferenceRange(JsonElement range, Dictionary<string, string[]> fields, ref bool? input)
    {
        if (Property(range, "max") is { ValueKind: JsonValueKind.Number } max && max.TryGetInt32(out var limit) && limit >= 0)
        {
            fields["reference_limit"] = [limit.ToString(System.Globalization.CultureInfo.InvariantCulture)];
            if (limit == 0) input = false;
        }
        if (Property(range, "min") is { ValueKind: JsonValueKind.Number } min && min.TryGetInt32(out var required) && required > 0)
        {
            fields["reference_min"] = [required.ToString(System.Globalization.CultureInfo.InvariantCulture)];
            fields.TryAdd(Operations, ["edit"]);
        }
    }

    private static string NormalizePolza(string endpoint) => endpoint.TrimEnd('/') switch
    {
        "/api/v1/media" => "polza-media",
        "/api/v1/images/generations" or "/api/v2/images/generations" => "polza-images",
        _ => endpoint
    };

    private static Model Combine(Model left, Model right)
    {
        var a = left.Parameters!;
        var b = right.Parameters!;
        var aImage = a.GetValueOrDefault(CatalogKind) is ["openai/image-editing" or "openai/image-generations"];
        var bImage = b.GetValueOrDefault(CatalogKind) is ["openai/image-editing" or "openai/image-generations"];
        if (aImage != bImage) return aImage ? left : right;
        var fields = Merge(a, b)!;
        // Separate image methods can add capabilities. Within the same method
        // retain explicit denials, even if the other row is more permissive.
        var separate = aImage && bImage && a.GetValueOrDefault(Operations) is { } first &&
            b.GetValueOrDefault(Operations) is { } second && !first.Intersect(second).Any();
        foreach (var key in new[] { ImageInput, ImageOutput, EndpointTypes, Operations })
        {
            if (a.GetValueOrDefault(key) is [] || b.GetValueOrDefault(key) is []) fields[key] = [];
            else if (key is ImageInput or ImageOutput && fields.TryGetValue(key, out var flags))
                fields[key] = [separate && key == ImageInput && flags.Contains("true") ? "true" :
                    flags.Contains("false") ? "false" : "true"];
        }
        var input = fields.GetValueOrDefault(ImageInput) switch
        {
            ["true"] => true, ["false"] => false, _ => (bool?)null
        };
        return new(left.Id, left.Name == left.Id ? right.Name : left.Name, input, fields, left.Rate ?? right.Rate);
    }
}
