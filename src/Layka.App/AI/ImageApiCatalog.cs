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

    internal sealed record Model(string Id, string Name, bool? AcceptsImages, Dictionary<string, string[]>? Parameters,
        ImageApiRate? Rate);

    internal static async Task<Model[]> ReadAsync(DirectImageApi api, string? key, CancellationToken token,
        HttpClient? transport = null)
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
                if (ReadModel(api, row) is { } model && models.Count < 500)
                    models.TryAdd(model.Id, model);

            var next = String(root, "nextPageToken", "next_page_token");
            var after = String(root, "last_id");
            if (next == null && Property(root, "has_more").ValueKind == JsonValueKind.True && after != null)
                endpoint = WithQuery(api.CatalogEndpoint, "after", after);
            else if (next != null)
                endpoint = WithQuery(api.CatalogEndpoint, api.Provider == ImageApiProvider.Gemini ? "pageToken" : "page_token", next);
            else return models.Values.ToArray();
            if (!seen.Add(endpoint.AbsoluteUri) || models.Count == 500) break;
        }
        return models.Values.ToArray();
    }

    internal static async Task<Dictionary<string, string[]>?> ReadDetailsAsync(DirectImageApi api, string model, string key,
        CancellationToken token)
    {
        var list = api.CatalogEndpoint;
        var endpoint = api.Provider switch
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
        return fields;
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
            if (api.Provider == ImageApiProvider.Gemini) request.Headers.Add("x-goog-api-key", key);
            else request.Headers.Authorization = new("Bearer", key);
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
        var provider = api.Provider;
        var id = String(row, "id") ?? (provider == ImageApiProvider.Gemini ? String(row, "name") : null);
        if (id == null || id.Length > 256) return null;
        if (provider == ImageApiProvider.Gemini && id.StartsWith("models/", StringComparison.Ordinal)) id = id[7..];
        var parameters = ReadParameters(row);
        var knownGatewayImage = ReadServiceProfile(api, id, ref parameters);
        var architecture = Property(row, "architecture", "capabilities");
        var output = Modality(row, architecture, "output_modalities", "outputModalities");
        if (output == null && String(row, "type", "model_type") is { } kind)
            output = kind.ToLowerInvariant() switch { "image" or "image_generation" => true, "text" or "embedding" => false, _ => null };
        var input = Modality(row, architecture, "input_modalities", "inputModalities");
        var types = parameters?.GetValueOrDefault(EndpointTypes) ?? [];
        bool imageEndpoint = types.Any(IsImageEndpoint);
        var leaf = id.Split('/').Last();
        var geminiImage = provider == ImageApiProvider.Gemini && IsDocumentedGeminiImage(id);
        // Google lists language and image models with the same generateContent method.
        // Gemini text-to-image models served only by predict use a different request contract.
        var methods = ImageApiOptions.Strings(Property(row, "supportedGenerationMethods"));
        if (provider == ImageApiProvider.Gemini && methods.Length > 0 && !methods.Contains("generateContent")) return null;
        if (output == false || output != true && !imageEndpoint && !geminiImage && !knownGatewayImage &&
            provider != ImageApiProvider.OpenRouter &&
            !leaf.StartsWith("gpt-image-", StringComparison.Ordinal) &&
            leaf is not ("dall-e-2" or "dall-e-3") &&
            parameters?.GetValueOrDefault(Operations)?.Length is not > 0) return null;
        if (provider == ImageApiProvider.OpenRouter && parameters != null && input != false)
            input = parameters.ContainsKey("input_references");
        if (geminiImage || knownGatewayImage ||
            api.CatalogEndpoint.IdnHost == "api.openai.com" && leaf.StartsWith("gpt-image-", StringComparison.Ordinal)) input ??= true;
        if (output == true && provider == ImageApiProvider.Gemini)
            (parameters ??= new(StringComparer.Ordinal))[ImageOutput] = ["true"];
        if (input != null)
        {
            parameters ??= new(StringComparer.Ordinal);
            parameters[ImageInput] = [input.Value ? "true" : "false"];
        }
        return new(id, String(row, "displayName", "display_name") ??
            (provider == ImageApiProvider.Gemini ? null : String(row, "name")) ?? id,
            input, parameters, ImageApiRate.FromCatalog(row));
    }

    internal static bool IsDocumentedGeminiImage(string id) => id is
        "gemini-nano-banana-3" or "gemini-nano-banana-2.1" or "gemini-3.1-flash-image" or
        "gemini-3.1-flash-image-preview" or "gemini-3-pro-image-preview" or "gemini-3-pro-image" or
        "gemini-2.5-flash-image" or "gemini-2.5-flash-image-preview";

    private static bool IsImageEndpoint(string endpoint) => endpoint.Trim().ToLowerInvariant().Replace('_', '-') is
        "image" or "images" or "openai-image" or "openai-images" or "image-generation" or "openrouter-images" or
        "images/generations" or "images/edits" or "/v1/images/generations" or "/v1/images/edits";

    private static bool ReadServiceProfile(DirectImageApi api, string model, ref Dictionary<string, string[]>? metadata)
    {
        if (api.CatalogEndpoint.IdnHost != "bettertoken.ai" ||
            model is not ("nano-banana-3" or "nano-banana-2.1" or "nano-banana-2" or "nano-banana-pro")) return false;
        metadata ??= new(StringComparer.Ordinal);
        // The gateway documents native Gemini and Images contracts for these literal aliases.
        metadata.TryAdd(EndpointTypes, ["openai-images", "gemini"]);
        metadata.TryAdd("image_size", ["1K", "2K", "4K"]);
        if (model == "nano-banana-3")
        {
            metadata.TryAdd("background", ["auto", "opaque", "transparent"]);
            metadata.TryAdd("aspect_ratio", ["1:1", "1:4", "1:8", "2:3", "3:2", "3:4", "4:1", "4:3", "4:5", "5:4", "8:1", "9:16", "16:9", "21:9"]);
            metadata.TryAdd("mask_protocols", ["gemini"]);
            metadata.TryAdd("transparent_protocols", ["gemini"]);
            metadata.TryAdd("layers_protocols", ["gemini"]);
            metadata.TryAdd("svg_protocols", ["gemini"]);
            metadata.TryAdd(Operations, ["generate", "edit", "remove_background"]);
        }
        return true;
    }

    private static Dictionary<string, string[]>? ReadParameters(JsonElement row)
    {
        var parameters = ImageApiOptions.Read(row);
        var caps = Property(row, "capabilities");
        parameters = Merge(parameters, ImageApiOptions.Read(caps));
        foreach (var (field, alt) in new[] { (EndpointTypes, "supportedEndpointTypes"), (Operations, "supported_operations"),
            ("mask_protocols", "maskProtocols"), ("transparent_protocols", "transparentProtocols"),
            ("layers_protocols", "layersProtocols"), ("svg_protocols", "svgProtocols") })
        {
            var values = ImageApiOptions.Strings(Property(row, field, alt));
            if (values.Length == 0) values = ImageApiOptions.Strings(Property(caps, field, alt));
            if (values.Length == 0) continue;
            (parameters ??= new(StringComparer.Ordinal))[field] = values;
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
