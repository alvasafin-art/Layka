namespace Layka.App.AI;

// Persisted values are also part of existing credential targets. Do not reorder.
public enum ImageApiProvider { Automatic = 0, OpenAiImages = 1, OpenRouter = 2, Polza = 3, Gemini = 4 }
public enum ImageApiProtocol { Automatic = 0, Images = 1, ChatCompletions = 2, GenerateContent = 3, Interactions = 4 }
// Retained for reading and round-tripping existing profiles.
public enum ImageModelFamily { Automatic, Basic, NanoBanana3 }

internal sealed partial class DirectImageApi
{
    private readonly ImageApiProvider format;
    private readonly Uri baseAddress;
    private readonly string configuredPath;
    internal string Host => baseAddress.IdnHost;
    private const string GenerationPath = "/images/generations";
    private const string EditPath = "/images/edits";
    private const string PngPrefix = "data:image/png;base64,";
    internal const int MaximumResponseBytes = 64 * 1024 * 1024;
    private const int MaximumLargeImageResponseBytes = 256 * 1024 * 1024;
    internal ImageApiProvider Provider => format;
    internal ImageApiProviders.Preset? Service { get; }
    internal ImageServiceAdapter? Adapter => Service?.Adapter;
    internal ImageServiceLayout? LayoutFor(string model) =>
        Service?.Generate.Contains(model) == true ? Adapter?.Layout?.Invoke(model) : null;
    internal bool UsesExamples => Adapter != null || ImageServiceAdapter.IsAzure(baseAddress) || ImageServiceAdapter.IsVertex(baseAddress);
    private readonly string versionQuery;
    internal bool KeyOptional => baseAddress.IsLoopback;
    internal bool HasAccess(string? key) => DirectImageHttp.NormalizeKey(key) != null || KeyOptional;
    internal string RequestKey(string? key) => KeyOptional ? DirectImageHttp.NormalizeKey(key) ?? "" : DirectImageHttp.RequireKey(key);

    internal DirectImageProtocol? RequiredProtocol { get; }
    // A service can expose multiple generation protocols behind one model catalog and key.
    internal ImageApiProviders.Preset? SharedService { get; }
    internal ImageApiProvider CatalogProvider => SharedService?.Provider ?? format;
    internal Uri CredentialEndpoint => Adapter?.Job == ImageJobKind.Fal
        ? new Uri(baseAddress, "/v1" + GenerationPath) // Previous releases added /v1 to a bare origin.
        : SharedService is { } service && baseAddress.AbsoluteUri == service.Address
        ? new(service.Address + GenerationPath) : Endpoint(edit: false);
    internal Uri CatalogEndpoint => SharedService is { } service ? new(service.Address + "/models") :
        CatalogProvider == ImageApiProvider.Gemini ? new(baseAddress.AbsoluteUri.TrimEnd('/') + "/models?pageSize=1000") :
        new(baseAddress.AbsoluteUri.TrimEnd('/') + (format == ImageApiProvider.OpenRouter ? "/images/models" : "/models"));
    internal string Protocol => Adapter != null ? Service!.Name : RequiredProtocol switch
    {
        DirectImageProtocol.ImageChat => "OpenAI Chat Completions",
        DirectImageProtocol.GeminiContent => "Gemini generateContent",
        DirectImageProtocol.GeminiInteractions => "Gemini Interactions",
        DirectImageProtocol.Images => "OpenAI Images",
        _ when SharedService != null => "OpenAI Images / Gemini",
        _ when format == ImageApiProvider.Gemini => "Gemini generateContent / Interactions",
        _ when format == ImageApiProvider.Polza => "Polza Images",
        _ when format == ImageApiProvider.OpenRouter => "OpenRouter Images",
        _ => "OpenAI Images"
    };

    private DirectImageApi(Uri address, ImageApiProvider format, string configuredPath, ImageApiProtocol preference, string versionQuery = "")
    {
        baseAddress = address;
        this.versionQuery = versionQuery;
        this.format = format;
        this.configuredPath = configuredPath;
        SharedService = ImageApiProviders.Services.FirstOrDefault(p => p.AlternateFormat.HasValue && p.Accepts(format) &&
            (p.Address == address.AbsoluteUri || p.GeminiRoot == address.AbsoluteUri));
        Service = SharedService ?? ImageApiProviders.ServiceAt(address.AbsoluteUri, format) ?? ImageApiProviders.Match(CatalogEndpoint);
        RequiredProtocol = preference switch
        {
            ImageApiProtocol.Images => DirectImageProtocol.Images,
            ImageApiProtocol.ChatCompletions => DirectImageProtocol.ImageChat,
            ImageApiProtocol.GenerateContent => DirectImageProtocol.GeminiContent,
            ImageApiProtocol.Interactions => DirectImageProtocol.GeminiInteractions,
            _ when ImageServiceAdapter.IsVertex(address) => DirectImageProtocol.GeminiContent,
            _ when SharedService != null && format == ImageApiProvider.Gemini => DirectImageProtocol.GeminiContent,
            _ when configuredPath.EndsWith(":generateContent", StringComparison.Ordinal) => DirectImageProtocol.GeminiContent,
            _ when configuredPath.EndsWith("/interactions", StringComparison.Ordinal) => DirectImageProtocol.GeminiInteractions,
            _ when configuredPath.EndsWith("/chat/completions", StringComparison.Ordinal) => DirectImageProtocol.ImageChat,
            _ => null
        };
    }

    internal static DirectImageApi Parse(string value, ImageApiProvider provider = ImageApiProvider.Automatic,
        ImageApiProtocol preference = ImageApiProtocol.Automatic)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.Scheme == "http" && !uri.IsLoopback || uri.UserInfo.Length > 0 || uri.Query.Length > 0 && !ImageServiceAdapter.ValidAzureVersion(uri) || uri.Fragment.Length > 0)
            throw new FormatException("Enter an HTTPS image API address, or an HTTP loopback address, without credentials or query parameters.");
        var path = uri.AbsolutePath.TrimEnd('/');
        var configuredPath = path;
        var modelIndex = path.LastIndexOf("/models/", StringComparison.Ordinal);
        var isGenerateContent = modelIndex >= 0 && path.EndsWith(":generateContent", StringComparison.Ordinal);
        if (isGenerateContent) path = path[..modelIndex];
        if (path.EndsWith("/models", StringComparison.Ordinal) && !path.EndsWith("/images/models", StringComparison.Ordinal))
            path = path[..^"/models".Length];
        // A path identifies a method, never the owner of a gateway. Preserve tenant prefixes.
        var interactions = path.EndsWith("/interactions", StringComparison.Ordinal);
        if (provider == ImageApiProvider.Automatic && preference != ImageApiProtocol.Automatic)
            provider = ImageApiProviders.ForProtocol(value, provider, preference);
        var format = provider != ImageApiProvider.Automatic ? provider :
            GeminiImageProfile.IsNativeAddress(uri) || ImageServiceAdapter.IsVertex(uri) || isGenerateContent || interactions ? ImageApiProvider.Gemini :
            uri.IdnHost switch
            {
                "polza.ai" => ImageApiProvider.Polza,
                "openrouter.ai" => ImageApiProvider.OpenRouter,
                _ => ImageApiProvider.OpenAiImages
            };
        if (interactions) path = path[..^"/interactions".Length];
        if (format == ImageApiProvider.Gemini)
        {
            if (!ImageServiceAdapter.IsVertex(uri) && !HasApiVersion(path) && !interactions && !isGenerateContent) path += "/v1beta";
            return new(new Uri(uri.GetLeftPart(UriPartial.Authority) + path), format, configuredPath, preference);
        }
        if (format == ImageApiProvider.Polza && path.EndsWith("/media", StringComparison.OrdinalIgnoreCase))
            path = path[..^"/media".Length];
        else
            foreach (var suffix in new[] { GenerationPath, EditPath, "/images/models", "/images", "/chat/completions" })
            {
                if (!path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                path = path[..^suffix.Length];
                break;
            }
        if (format is ImageApiProvider.Polza or ImageApiProvider.OpenRouter && path is "" or "/api") path = "/api/v1";
        if (ImageApiProviders.Services.FirstOrDefault(p => p.GeminiRoot == uri.GetLeftPart(UriPartial.Authority) + path &&
            p.Provider == format) is { } service) path = service.BaseUri.AbsolutePath;
        if (format == ImageApiProvider.Polza && path.EndsWith("/v2", StringComparison.OrdinalIgnoreCase)) path = path[..^1] + "1";
        if (uri.IdnHost.Equals("api.selectel.ru", StringComparison.OrdinalIgnoreCase) && path is "" or "/aig") path = "/aig/v1";
        var authority = uri.GetLeftPart(UriPartial.Authority);
        if (path.Length == 0 && ImageApiProviders.ServiceAt(authority, format)?.Adapter == null) path = "/v1";
        return new(new Uri(authority + path), format, configuredPath, preference, uri.Query);
    }

    private static bool HasApiVersion(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(path, @"/v[0-9]+(?:beta[0-9]*|alpha[0-9]*)?$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal DirectImageProtocol PreferredProtocol(string model)
    {
        if (RequiredProtocol is { } required) return required;
        if (Adapter != null) return DirectImageProtocol.Service;
        return format switch
        {
            ImageApiProvider.Gemini when GeminiImageProfile.IsNanoBanana3Model(model) => DirectImageProtocol.GeminiInteractions,
            ImageApiProvider.Gemini => DirectImageProtocol.GeminiContent,
            ImageApiProvider.OpenRouter => DirectImageProtocol.OpenRouterImages,
            ImageApiProvider.Polza => DirectImageProtocol.Polza,
            _ => DirectImageProtocol.Images
        };
    }

    private string GeminiBase
    {
        get
        {
            if (SharedService?.GeminiRoot is { } root) return root;
            if (format == ImageApiProvider.Gemini || configuredPath.EndsWith(":generateContent", StringComparison.Ordinal))
                return baseAddress.AbsoluteUri.TrimEnd('/');
            // An OpenAI catalog can advertise Gemini as an alternate generation route.
            var path = baseAddress.AbsolutePath.TrimEnd('/');
            if (HasApiVersion(path)) path = path[..path.LastIndexOf('/')];
            return baseAddress.GetLeftPart(UriPartial.Authority) + path + "/v1beta";
        }
    }

    internal Uri GeminiContentEndpoint(string model) =>
        new(GeminiBase + "/models/" + Uri.EscapeDataString(model) + ":generateContent");

    internal Uri GeminiInteractionsEndpoint() => new(GeminiBase + "/interactions");

    internal Uri GeminiModelEndpoint(string model) =>
        new(baseAddress.AbsoluteUri.TrimEnd('/') + "/models/" + Uri.EscapeDataString(model));

    internal Uri OpenRouterImageEndpoints(string model) =>
        new(baseAddress.AbsoluteUri.TrimEnd('/') + "/images/models/" +
            string.Join("/", model.Split('/').Select(Uri.EscapeDataString)) + "/endpoints");

    // Keep the stable service endpoint for keychain lookups, even with a per-model override.
    internal Uri Endpoint(bool edit) => RequestEndpoint(format switch
    {
        ImageApiProvider.Gemini => DirectImageProtocol.GeminiInteractions,
        ImageApiProvider.OpenRouter => DirectImageProtocol.OpenRouterImages,
        ImageApiProvider.Polza => DirectImageProtocol.Polza,
        _ => DirectImageProtocol.Images
    }, edit);

    private Uri RequestEndpoint(DirectImageProtocol protocol, bool edit)
    {
        var prefix = baseAddress.AbsoluteUri.TrimEnd('/');
        return protocol switch
        {
            DirectImageProtocol.ImageChat => new(prefix + "/chat/completions"),
            DirectImageProtocol.Images => new(prefix + (edit && Service?.Kind != ImageServiceKind.BytePlus ? EditPath : GenerationPath) + versionQuery),
            DirectImageProtocol.GeminiInteractions => new(prefix + "/interactions"),
            DirectImageProtocol.OpenRouterImages => new(prefix + "/images"),
            DirectImageProtocol.Polza when edit => new(prefix + "/media"),
            DirectImageProtocol.Polza => new((prefix.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? prefix[..^1] + "2" : prefix) + GenerationPath),
            _ => throw new ArgumentOutOfRangeException(nameof(protocol))
        };
    }
}
