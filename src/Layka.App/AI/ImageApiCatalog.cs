using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Layka.App.AI;

internal static class ImageApiCatalog
{
    internal const string EndpointTypes = "supported_endpoint_types";
    internal const string ImageInput = "image_input";
    internal const string ImageOutput = "image_output";
    internal const string Operations = "operations";
    internal const string ConfiguredRoles = "configured_roles";
    internal const string MissingFromCatalog = "catalog_missing";
    internal const string Discovered = "catalog_discovered";
    internal const string MaskOutput = "mask_output";

    internal sealed record Model(string Id, string Name, bool? AcceptsImages, Dictionary<string, string[]>? Parameters,
        ImageApiRate? Rate)
    {
        internal bool? ProducesImages => Parameters?.GetValueOrDefault(ImageOutput)?.FirstOrDefault() switch
        {
            "true" => true, "false" => false, _ => null
        };
    }

    internal static async Task<Model[]> ReadAsync(DirectImageApi api, string? key, CancellationToken token,
        HttpClient? transport = null, bool includeUnknown = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        token = timeout.Token;
        using var client = transport == null ? CreateClient(api.CatalogEndpoint) : null;
        var endpoint = api.CatalogEndpoint;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var models = new Dictionary<string, Model>(StringComparer.Ordinal);
        for (var page = 0; page < 20; page++)
        {
            using var json = await GetAsync(transport ?? client!, api, endpoint, key, token);
            var root = json.RootElement;
            var rows = root.ValueKind == JsonValueKind.Array ? root : Property(root, "data", "models", "items");
            if (rows.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The API returned an invalid model catalog.");
            foreach (var row in rows.EnumerateArray())
                if (ReadModel(api, row) is { } model && (includeUnknown || model.ProducesImages == true) && models.Count < 5000)
                    models.TryAdd(model.Id, model);

            var next = String(root, "nextPageToken", "next_page_token");
            var after = String(root, "last_id");
            if (next == null && Property(root, "has_more").ValueKind == JsonValueKind.True && after != null)
                endpoint = WithQuery(api.CatalogEndpoint, "after", after);
            else if (next != null)
                endpoint = WithQuery(api.CatalogEndpoint, api.CatalogProvider == ImageApiProvider.Gemini ? "pageToken" : "page_token", next);
            else return models.Values.ToArray();
            if (!seen.Add(endpoint.AbsoluteUri) || models.Count == 5000) break;
        }
        return models.Values.ToArray();
    }

    internal static async Task<Dictionary<string, string[]>?> ReadDetailsAsync(DirectImageApi api, string model, string key,
        CancellationToken token)
    {
        var list = api.CatalogEndpoint;
        var endpoint = api.CatalogProvider switch
        {
            ImageApiProvider.Gemini => api.GeminiModelEndpoint(model),
            ImageApiProvider.OpenRouter => api.OpenRouterImageEndpoints(model),
            _ => new Uri(list.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/" + Uri.EscapeDataString(model))
        };
        using var client = CreateClient(endpoint);
        using var json = await GetAsync(client, api, endpoint, key, token);
        var data = Property(json.RootElement, "data");
        if (data.ValueKind != JsonValueKind.Object) data = json.RootElement;
        var fields = ReadParameters(data);
        if (Property(data, "endpoints") is { ValueKind: JsonValueKind.Array } providers)
        {
            foreach (var provider in providers.EnumerateArray())
                fields = Merge(fields, ReadParameters(provider));
        }
        return NormalizeEndpoints(api, model, fields);
    }

    // A gateway's family tag describes the catalog namespace. It is not an exhaustive
    // list of wire protocols. Only expand it for documented models of that service.
    internal static Dictionary<string, string[]>? NormalizeEndpoints(DirectImageApi api, string model,
        Dictionary<string, string[]>? fields)
    {
        if (fields?.GetValueOrDefault(EndpointTypes) is not [var family] ||
            ImageApiProviders.Match(api.CatalogEndpoint)?.CatalogFamily is not { } tag ||
            !tag.Equals(family, StringComparison.OrdinalIgnoreCase) ||
            ImageApiProviders.Describe(api, model)?.GetValueOrDefault(EndpointTypes) is not { } protocols)
            return fields;
        return new(fields, StringComparer.Ordinal) { [EndpointTypes] = protocols };
    }

    internal static Dictionary<string, string[]>? Merge(Dictionary<string, string[]>? fields,
        Dictionary<string, string[]>? extras)
    {
        if (extras == null) return fields;
        fields = fields == null ? new(StringComparer.Ordinal) : new(fields, StringComparer.Ordinal);
        foreach (var (field, values) in extras)
            fields[field] = (fields.GetValueOrDefault(field) ?? []).Concat(values).Distinct(StringComparer.Ordinal).ToArray();
        return fields;
    }

    private static HttpClient CreateClient(Uri endpoint) => new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseProxy = ComfyServerAddress.UseProxy(endpoint)
    }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 4 * 1024 * 1024 };

    private static async Task<JsonDocument> GetAsync(HttpClient client, DirectImageApi api, Uri endpoint, string? key,
        CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        if (!string.IsNullOrWhiteSpace(key))
        {
            if (key.Any(character => character <= ' ' || character >= 127))
                throw new FormatException("The API key contains invalid characters. Paste the key again.");
            if (api.CatalogProvider == ImageApiProvider.Gemini) request.Headers.Add("x-goog-api-key", key);
            else request.Headers.Authorization = new(ImageApiProviders.Match(endpoint)?.FolderProject == true ? "Api-Key" : "Bearer", key);
        }
        using var response = await client.SendAsync(request, token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidOperationException("The API refused authorization. Check the key.");
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
            throw new InvalidOperationException("This API has no model catalog. Add a model by ID.");
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException("The API rate-limited the catalog. Try again later.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Catalog request failed (HTTP {(int)response.StatusCode}).");
        return await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: token)
            ?? throw new InvalidDataException("The API returned an invalid model catalog.");
    }

    private static Uri WithQuery(Uri endpoint, string field, string value) => new(endpoint.AbsoluteUri +
        (endpoint.Query.Length == 0 ? "?" : "&") + field + "=" + Uri.EscapeDataString(value));

    private static Model? ReadModel(DirectImageApi api, JsonElement row)
    {
        var provider = api.CatalogProvider;
        var id = String(row, "id") ?? (provider == ImageApiProvider.Gemini ? String(row, "name") : null);
        if (id == null || id.Length > 256) return null;
        if (provider == ImageApiProvider.Gemini && id.StartsWith("models/", StringComparison.Ordinal)) id = id[7..];
        var advertised = NormalizeEndpoints(api, id, ReadParameters(row));
        var parameters = ImageApiProviders.Describe(api, id) ?? new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (advertised != null)
            foreach (var (field, values) in advertised) parameters[field] = values;
        var architecture = Property(row, "architecture", "capabilities");
        var output = Modality(row, architecture, "output_modalities", "outputModalities");
        if (output == null && String(row, "type", "model_type", "kind") is { } kind)
            output = kind.ToLowerInvariant() switch
            {
                "image" or "image_generation" => true,
                "text" or "chat" or "embedding" or "video" or "audio" => false,
                _ => null
            };
        output ??= Boolean(row, architecture, ImageOutput);
        var input = Modality(row, architecture, "input_modalities", "inputModalities") ?? Boolean(row, architecture, ImageInput);
        var types = parameters.GetValueOrDefault(EndpointTypes) ?? [];
        bool imageEndpoint = types.Any(IsImageEndpoint);
        // Google's list contains both predict and generateContent models.
        var methods = ImageApiOptions.Strings(Property(row, "supportedGenerationMethods"));
        if (provider == ImageApiProvider.Gemini && methods.Length > 0 && !methods.Contains("generateContent"))
            output = false;
        if (output == null && (imageEndpoint || provider == ImageApiProvider.OpenRouter ||
            parameters.GetValueOrDefault(Operations)?.Length > 0)) output = true;
        if (output != null) parameters[ImageOutput] = [output.Value ? "true" : "false"];
        if (provider == ImageApiProvider.OpenRouter && advertised != null && input != false)
            input ??= advertised.ContainsKey("input_references");
        if (input != null) parameters[ImageInput] = [input.Value ? "true" : "false"];
        else if (parameters.GetValueOrDefault(ImageInput) is { } knownInput) input = knownInput.Contains("true");
        foreach (var field in parameters.GetValueOrDefault(ImageApiOptions.Unsupported) ?? []) parameters.Remove(field);
        parameters[Discovered] = ["true"];
        return new(id, String(row, "displayName", "display_name") ??
            (provider == ImageApiProvider.Gemini ? null : String(row, "name")) ?? id,
            input, parameters, ImageApiRate.FromCatalog(row));
    }

    internal static bool IsDocumentedGeminiImage(string id) =>
        ImageApiProviders.Services.Any(service => service.Provider == ImageApiProvider.Gemini && service.Generate.Contains(id));

    private static bool IsImageEndpoint(string endpoint) => endpoint.Trim().ToLowerInvariant().Replace('_', '-') is
        "image" or "images" or "openai-image" or "openai-images" or "image-generation" or "openrouter-images" or
        "images/generations" or "images/edits" or "/v1/images/generations" or "/v1/images/edits";

    internal static Dictionary<string, string[]>? ReadParameters(JsonElement row)
    {
        var parameters = ImageApiOptions.Read(row);
        var caps = Property(row, "capabilities");
        parameters = Merge(parameters, ImageApiOptions.Read(caps));
        foreach (var (field, aliases) in new[] { (ImageInput, new[] { "input_modalities", "inputModalities" }),
            (ImageOutput, new[] { "output_modalities", "outputModalities" }) })
        {
            if ((Modality(row, caps, aliases[0], aliases[1]) ?? Boolean(row, caps, field)) is { } supported)
                (parameters ??= new(StringComparer.Ordinal))[field] = [supported ? "true" : "false"];
        }
        foreach (var (field, alt) in new[] { (EndpointTypes, "supportedEndpointTypes"), (Operations, "supported_operations"),
            ("mask_protocols", "maskProtocols"), ("transparent_protocols", "transparentProtocols"),
            ("layers_protocols", "layersProtocols"), ("svg_protocols", "svgProtocols"),
            ("mask_output_protocols", "maskOutputProtocols") })
        {
            var node = Property(row, field, alt);
            if (node.ValueKind == JsonValueKind.Undefined) node = Property(caps, field, alt);
            if (field == EndpointTypes && node.ValueKind == JsonValueKind.Undefined) node = Property(row, "endpoints");
            if (node.ValueKind is not (JsonValueKind.Array or JsonValueKind.False)) continue;
            var values = ImageApiOptions.Strings(node);
            if (field == Operations) values = values.Select(value => value.Replace('-', '_').ToLowerInvariant() switch
            {
                "generate_image" or "image_generation" => "generate",
                "image_edit" or "edit_image" => "edit",
                "selection" or "object_selection" or "cutout" => "remove_background",
                _ => value.Replace('-', '_').ToLowerInvariant()
            }).ToArray();
            (parameters ??= new(StringComparer.Ordinal))[field] = values;
        }
        var maskOutput = Property(row, MaskOutput);
        if (maskOutput.ValueKind == JsonValueKind.Undefined) maskOutput = Property(caps, MaskOutput);
        if (maskOutput.ValueKind != JsonValueKind.Undefined)
        {
            string[] declaredMask = maskOutput.ValueKind == JsonValueKind.String ? [maskOutput.GetString()!] : ImageApiOptions.Strings(maskOutput);
            (parameters ??= new(StringComparer.Ordinal))[MaskOutput] =
                declaredMask.Where(value => value is "white_foreground" or "black_foreground").Take(1).ToArray();
        }
        return parameters;
    }

    private static bool? Modality(JsonElement row, JsonElement architecture, string name, string alias)
    {
        var values = Property(row, name, alias);
        if (values.ValueKind != JsonValueKind.Array) values = Property(architecture, name, alias);
        return values.ValueKind == JsonValueKind.Array
            ? ImageApiOptions.Strings(values).Contains("image", StringComparer.OrdinalIgnoreCase) : null;
    }

    private static bool? Boolean(JsonElement row, JsonElement caps, string key)
    {
        var field = Property(row, key);
        if (field.ValueKind == JsonValueKind.Undefined) field = Property(caps, key);
        return field.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
    }

    private static string? String(JsonElement node, params string[] names) =>
        Property(node, names) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } result ? result : null;

    private static JsonElement Property(JsonElement node, params string[] names)
    {
        if (node.ValueKind == JsonValueKind.Object)
            foreach (var name in names)
                if (node.TryGetProperty(name, out var value)) return value;
        return default;
    }
}
