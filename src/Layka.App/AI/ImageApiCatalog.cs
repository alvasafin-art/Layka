using System.Net;
using System.Text.Json;

namespace Layka.App.AI;

internal static partial class ImageApiCatalog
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
        internal bool Inferred => Parameters?.GetValueOrDefault(Evidence) is ["vsegpt-namespace"];
        internal bool? ProducesImages => Parameters?.GetValueOrDefault(ImageOutput)?.FirstOrDefault() switch
        {
            "true" => true, "false" => false, _ => null
        };
    }

    internal sealed record Discovery(Model[] Models, bool FromCatalog)
    {
        internal static Discovery Examples(DirectImageApi api) => new((api.Service?.Generate ?? []).Select(id =>
        {
            var fields = ImageApiProviders.Describe(api, id);
            return new Model(id, id, fields?.GetValueOrDefault(ImageInput) is ["true"], fields, null);
        }).ToArray(), FromCatalog: false);
    }

    internal static async Task<Model[]> ReadAsync(DirectImageApi api, string? key, CancellationToken token,
        HttpClient? transport = null, bool includeUnknown = false)
    {
        var result = await DiscoverAsync(api, key, token, transport);
        return includeUnknown ? result.Models : result.Models.Where(model => model.ProducesImages == true && !model.Inferred).ToArray();
    }

    internal static async Task<Discovery> DiscoverAsync(DirectImageApi api, string? key, CancellationToken token,
        HttpClient? transport = null)
    {
        token.ThrowIfCancellationRequested();
        if (api.UsesExamples) return Discovery.Examples(api);
        using var timeout = DirectImageHttp.StartDeadline(token, TimeSpan.FromSeconds(25));
        token = timeout.Token;
        var endpoint = api.CatalogEndpoint;
        var client = transport ?? DirectImageHttp.CatalogClient(endpoint);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var models = new Dictionary<string, Dictionary<string, Model>>(StringComparer.Ordinal);
        // A partial response must not cause the settings screens to retire saved models.
        const int maxPages = 20;
        for (var page = 0; page < maxPages; page++)
        {
            using var json = await GetAsync(client, api, endpoint, key, token,
                optional: page == 0 && api.Service?.CatalogMayBeAbsent == true);
            if (json == null) return Discovery.Examples(api);
            var root = json.RootElement;
            var rows = root.ValueKind == JsonValueKind.Array ? root : Property(root, "data", "models", "items");
            if (rows.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The API returned an invalid model catalog.");
            foreach (var row in rows.EnumerateArray())
                if (ReadModel(api, row) is { } model)
                {
                    if (!models.TryGetValue(model.Id, out var methods))
                    {
                        if (models.Count >= 5000) throw Incomplete();
                        models[model.Id] = methods = new(StringComparer.Ordinal);
                    }
                    var method = model.Parameters!.GetValueOrDefault(CatalogKind)?.FirstOrDefault() ?? "";
                    methods[method] = methods.TryGetValue(method, out var existing) ? Combine(existing, model) : model;
                }

            var next = String(root, "nextPageToken", "next_page_token");
            var after = String(root, "last_id");
            if (next == null && Property(root, "has_more").ValueKind == JsonValueKind.True)
                endpoint = WithQuery(api.CatalogEndpoint, "after", after ?? throw Incomplete());
            else if (next != null)
                endpoint = WithQuery(api.CatalogEndpoint, api.CatalogProvider == ImageApiProvider.Gemini ? "pageToken" : "page_token", next);
            else break;
            if (!seen.Add(endpoint.AbsoluteUri) || page + 1 >= maxPages) throw Incomplete();
        }
        return new Discovery(models.Values.Select(methods => methods.Values.Aggregate(Combine)).ToArray(), FromCatalog: true);

        static InvalidDataException Incomplete() => new("The API returned an incomplete model catalog.");
    }

    internal static async Task<Dictionary<string, string[]>?> ReadDetailsAsync(DirectImageApi api, string model, string key,
        CancellationToken token)
    {
        if (api.UsesExamples) return null;
        var list = api.CatalogEndpoint;
        var endpoint = api.CatalogProvider switch
        {
            ImageApiProvider.Gemini => api.GeminiModelEndpoint(model),
            ImageApiProvider.OpenRouter => api.OpenRouterImageEndpoints(model),
            _ => new Uri(list.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/" + Uri.EscapeDataString(model))
        };
        using var json = await GetAsync(DirectImageHttp.CatalogClient(endpoint), api, endpoint, key, token, optional: true);
        if (json == null) return null;
        var data = Property(json.RootElement, "data");
        if (data.ValueKind != JsonValueKind.Object) data = json.RootElement;
        var fields = ReadParameters(data);
        if (fields != null && api.Provider is ImageApiProvider.Polza or ImageApiProvider.OpenRouter)
        {
            bool? input = Boolean(data, Property(data, "capabilities"), ImageInput) ??
                Modality(data, Property(data, "architecture"), "input_modalities", "inputModalities");
            bool? output = null;
            ApplyFormat(api, data, model, fields, ref output, ref input);
            if (input.HasValue) fields[ImageInput] = [input.Value ? "true" : "false"];
        }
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
        if (api.Provider == ImageApiProvider.Polza && fields?.GetValueOrDefault(EndpointTypes) is { } endpoints)
            return new(fields, StringComparer.Ordinal) { [EndpointTypes] = endpoints.Select(NormalizePolza).Distinct().ToArray() };
        if (fields?.GetValueOrDefault(EndpointTypes) is not [var family] ||
            ImageApiProviders.Match(api.CatalogEndpoint)?.CatalogFamily is not { } tag ||
            !tag.Equals(family, StringComparison.OrdinalIgnoreCase) ||
            ImageApiProviders.Describe(api, model)?.GetValueOrDefault(EndpointTypes) is not { } protocols)
            return fields;
        return new(fields, StringComparer.Ordinal) { [EndpointTypes] = protocols };
    }

    internal static Dictionary<string, string[]>? ParametersFor(DirectImageApi api, string model,
        Dictionary<string, string[]>? metadata, bool includeRoles = true)
    {
        var fields = ImageApiProviders.Describe(api, model);
        if (metadata != null)
        {
            fields ??= new(StringComparer.Ordinal);
            foreach (var (name, values) in NormalizeEndpoints(api, model, metadata)!)
            {
                if (!includeRoles && name == ConfiguredRoles) continue;
                if (values.Length == 0 && name is "quality" or "background" or "output_format" or "image_size" &&
                    fields.GetValueOrDefault(name) is { Length: > 0 }) continue;
                fields[name] = values;
            }
        }
        // A manual OpenAI-compatible server with no model metadata can only describe
        // its optional edit fields through the roles the user explicitly enabled.
        if (includeRoles && fields?.GetValueOrDefault(ConfiguredRoles) is { } selected &&
            CanSpecifyEditFields(api, fields))
        {
            if (selected.Contains("upscale")) fields["upscale_factor"] = [];
            if (selected.Contains("remove_background")) fields["background"] = ["transparent"];
        }
        if (fields != null)
            foreach (var denied in fields.GetValueOrDefault(ImageApiOptions.Unsupported) ?? []) fields.Remove(denied);
        return fields;
    }

    internal static bool CanSpecifyEditFields(DirectImageApi api, IReadOnlyDictionary<string, string[]>? fields) =>
        !api.UsesExamples && api.Provider == ImageApiProvider.OpenAiImages && api.RequiredProtocol is null or DirectImageProtocol.Images &&
        ImageApiProviders.Match(api.CatalogEndpoint) == null && (fields == null || fields.Keys.All(key => key == ConfiguredRoles));

    internal static Dictionary<string, string[]>? Merge(Dictionary<string, string[]>? fields,
        Dictionary<string, string[]>? extras)
    {
        if (extras == null) return fields;
        fields = fields == null ? new(StringComparer.Ordinal) : new(fields, StringComparer.Ordinal);
        foreach (var (field, values) in extras)
            fields[field] = (fields.GetValueOrDefault(field) ?? []).Concat(values).Distinct(StringComparer.Ordinal).ToArray();
        return fields;
    }

    private static async Task<JsonDocument?> GetAsync(HttpClient client, DirectImageApi api, Uri endpoint, string? key,
        CancellationToken token, bool optional)
    {
        using var timeout = DirectImageHttp.StartDeadline(token, TimeSpan.FromSeconds(15));
        token = timeout.Token;
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        if (!string.IsNullOrWhiteSpace(key))
            DirectImageHttp.Authorize(request, key, gemini: api.CatalogProvider == ImageApiProvider.Gemini);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidOperationException("The API refused authorization. Check the key.");
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
        {
            if (optional) return null;
            throw new InvalidOperationException("This API has no model catalog. Add a model by ID.");
        }
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException("The API rate-limited the catalog. Try again later.");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Catalog request failed (HTTP {(int)response.StatusCode}).");
        using var body = await DirectImageHttp.ReadBoundedAsync(response.Content, null, 4 * 1024 * 1024, token);
        return await JsonDocument.ParseAsync(body, cancellationToken: token);
    }

    private static Uri WithQuery(Uri endpoint, string field, string value) => new(endpoint.AbsoluteUri +
        (endpoint.Query.Length == 0 ? "?" : "&") + field + "=" + Uri.EscapeDataString(value));

    private static Model? ReadModel(DirectImageApi api, JsonElement row)
    {
        var provider = api.CatalogProvider;
        var id = String(row, "id") ?? (provider == ImageApiProvider.Gemini ? String(row, "name") : null);
        if (id == null || id.Length > 256) return null;
        if (provider == ImageApiProvider.Gemini && id.StartsWith("models/", StringComparison.Ordinal)) id = id[7..];
        var advertised = ReadParameters(row);
        var parameters = ParametersFor(api, id, advertised, includeRoles: false) ?? new(StringComparer.Ordinal);
        var architecture = Property(row, "architecture", "capabilities");
        var output = Boolean(row, architecture, ImageOutput) ?? Modality(row, architecture, "output_modalities", "outputModalities");
        if (output == null && String(row, "type", "model_type", "kind") is { } kind)
            output = kind.ToLowerInvariant() switch
            {
                "image" or "image_generation" => true,
                "text" or "chat" or "embedding" or "video" or "audio" => false,
                _ => null
            };
        var input = Boolean(row, architecture, ImageInput) ?? Modality(row, architecture, "input_modalities", "inputModalities");
        ApplyFormat(api, row, id, parameters, ref output, ref input);
        var types = parameters.GetValueOrDefault(EndpointTypes) ?? [];
        bool imageEndpoint = types.Any(IsImageEndpoint);
        // Google's list contains both predict and generateContent models.
        var methods = ImageApiOptions.Strings(Property(row, "supportedGenerationMethods"));
        if (provider == ImageApiProvider.Gemini && methods.Length > 0 && !parameters.ContainsKey(EndpointTypes))
        {
            var supported = methods.Where(method => method is "generateContent" or "interactions").ToArray();
            if (supported.Length == 0) output = false;
            else parameters[EndpointTypes] = supported;
        }
        if (output == null && (imageEndpoint || provider == ImageApiProvider.OpenRouter ||
            parameters.GetValueOrDefault(Operations)?.Length > 0)) output = true;
        if (output != null) parameters[ImageOutput] = [output.Value ? "true" : "false"];
        if (provider == ImageApiProvider.OpenRouter && DirectImageProtocols.Offered(parameters, "input_references"))
            input ??= true;
        if (input != null) parameters[ImageInput] = [input.Value ? "true" : "false"];
        else if (parameters.GetValueOrDefault(ImageInput) is { } knownInput) input = knownInput.Contains("true");
        foreach (var field in parameters.GetValueOrDefault(ImageApiOptions.Unsupported) ?? []) parameters.Remove(field);
        parameters[Discovered] = ["true"];
        return new(id, String(row, "displayName", "display_name") ?? String(Property(row, "info"), "name") ??
            (provider == ImageApiProvider.Gemini ? null : String(row, "name")) ?? id,
            input, parameters, ImageApiRate.FromCatalog(row));
    }

    private static bool IsImageEndpoint(string endpoint) =>
        DirectImageProtocols.Parse(endpoint) is DirectImageProtocol.Images or DirectImageProtocol.OpenRouterImages;

    internal static Dictionary<string, string[]>? ReadParameters(JsonElement row)
    {
        var parameters = ImageApiOptions.Read(row);
        var caps = Property(row, "capabilities");
        parameters = Merge(parameters, ImageApiOptions.Read(caps));
        foreach (var (field, aliases) in new[] { (ImageInput, new[] { "input_modalities", "inputModalities" }),
            (ImageOutput, new[] { "output_modalities", "outputModalities" }) })
        {
            if ((Boolean(row, caps, field) ?? Modality(row, Property(row, "architecture"), aliases[0], aliases[1])) is { } supported)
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
            // OpenRouter returns provider descriptions here, not a list of wire protocols.
            if (field == EndpointTypes && node.ValueKind == JsonValueKind.Array &&
                node.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.Object)) continue;
            var values = ImageApiOptions.Strings(node);
            if (field == Operations) values = values.Select(value => value.Replace('-', '_').ToLowerInvariant() switch
            {
                "generate_image" or "image_generation" or "text_to_image" => "generate",
                "image_edit" or "edit_image" or "image_to_image" => "edit",
                "image_upscale" => "upscale",
                "selection" or "object_selection" or "cutout" or "background_removal" or "select_subject" => "remove_background",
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
