namespace Layka.App.AI;

public enum ImageApiProvider { Automatic, OpenAiImages, OpenRouter, Polza, Gemini }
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
    internal bool UsesNativeMask => format == ImageApiProvider.OpenAiImages;

    internal static bool SupportsNativeImageRequest(string address, ImageApiProvider provider = ImageApiProvider.Automatic)
    {
        try { return Parse(address, provider).UsesNativeMask; }
        catch (FormatException) { return false; }
    }
    internal DirectImageProtocol? RequiredProtocol => SharedService?.AlternateFormat == format && format == ImageApiProvider.Gemini
        ? DirectImageProtocol.GeminiContent : null;
    // A service can expose multiple generation protocols behind one model catalog and key.
    internal ImageApiProviders.Preset? SharedService { get; }
    internal ImageApiProvider CatalogProvider => SharedService?.Provider ?? format;
    internal Uri CredentialEndpoint => SharedService is { } service && baseAddress.AbsoluteUri == service.Address
        ? new(service.Address + GenerationPath) : Endpoint(edit: false);
    internal Uri CatalogEndpoint => SharedService is { } service ? new(service.Address + "/models") :
        CatalogProvider == ImageApiProvider.Gemini ? new(baseAddress.AbsoluteUri + "/models?pageSize=1000") :
        new(baseAddress.AbsoluteUri.TrimEnd('/') + (format == ImageApiProvider.OpenRouter ? "/images/models" : "/models"));
    internal string Protocol => SharedService?.GeminiRoot != null ?
        RequiredProtocol != null ? "Gemini · generateContent" : "Images / Gemini" : format switch
    {
        ImageApiProvider.Polza => "Polza Images",
        ImageApiProvider.OpenRouter => "OpenRouter Images",
        ImageApiProvider.Gemini => "Google Gemini",
        _ => "OpenAI Images"
    };

    private DirectImageApi(Uri address, ImageApiProvider format, string configuredPath)
    {
        baseAddress = address;
        this.format = format;
        this.configuredPath = configuredPath;
        SharedService = ImageApiProviders.Services.FirstOrDefault(p => p.AlternateFormat.HasValue && p.Accepts(format) &&
            (p.Address == address.AbsoluteUri || p.GeminiRoot == address.AbsoluteUri));
    }

    internal static DirectImageApi Parse(string value, ImageApiProvider provider = ImageApiProvider.Automatic)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")
            || uri.Scheme == "http" && !uri.IsLoopback || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new FormatException("Enter an HTTPS image API address, or an HTTP loopback address, without credentials or query parameters.");
        var path = uri.AbsolutePath.TrimEnd('/');
        var configuredPath = path;
        var modelIndex = path.LastIndexOf("/models/", StringComparison.Ordinal);
        var isGenerateContent = modelIndex >= 0 && path.EndsWith(":generateContent", StringComparison.Ordinal);
        if (isGenerateContent) path = path[..modelIndex];
        if (path.EndsWith("/models", StringComparison.Ordinal) && !path.EndsWith("/images/models", StringComparison.Ordinal))
            path = path[..^"/models".Length];
        var format = provider != ImageApiProvider.Automatic ? provider : GeminiImageProfile.IsNativeAddress(uri) || isGenerateContent
            ? ImageApiProvider.Gemini : uri.IdnHost.Equals("polza.ai", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/media", StringComparison.OrdinalIgnoreCase)
                ? ImageApiProvider.Polza : uri.IdnHost.Equals("openrouter.ai", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/images", StringComparison.OrdinalIgnoreCase)
                    ? ImageApiProvider.OpenRouter : ImageApiProvider.OpenAiImages;
        if (format == ImageApiProvider.Gemini)
        {
            foreach (var suffix in new[] { "/interactions", "/models" })
                if (path.EndsWith(suffix, StringComparison.Ordinal)) path = path[..^suffix.Length];
            if (!HasApiVersion(path)) path += "/v1beta";
            return new(new Uri(uri.GetLeftPart(UriPartial.Authority) + path), format, configuredPath);
        }
        foreach (var suffix in new[] { GenerationPath, EditPath, "/images/models", "/images", "/media", "/chat/completions" })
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
        return new(new Uri(uri.GetLeftPart(UriPartial.Authority) + (path.Length == 0 ? "/v1" : path)), format, configuredPath);
    }

    private static bool HasApiVersion(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(path, @"/v[0-9]+(?:beta[0-9]*|alpha[0-9]*)?$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal DirectImageProtocol PreferredProtocol(string model)
    {
        if (RequiredProtocol is { } required) return required;
        if (configuredPath.EndsWith(":generateContent", StringComparison.Ordinal)) return DirectImageProtocol.GeminiContent;
        if (configuredPath.EndsWith("/chat/completions", StringComparison.Ordinal)) return DirectImageProtocol.ImageChat;
        return format switch
        {
            ImageApiProvider.Gemini when configuredPath.EndsWith("/interactions", StringComparison.Ordinal) ||
                GeminiImageProfile.IsNanoBanana3Model(model) => DirectImageProtocol.GeminiInteractions,
            ImageApiProvider.Gemini => DirectImageProtocol.GeminiContent,
            ImageApiProvider.OpenRouter => DirectImageProtocol.OpenRouterImages,
            ImageApiProvider.Polza => DirectImageProtocol.Polza,
            _ => DirectImageProtocol.Images
        };
    }

    internal Uri GeminiContentEndpoint(string model)
    {
        if (SharedService?.GeminiRoot is { } root)
            return new(root + "/models/" + Uri.EscapeDataString(model) + ":generateContent");
        var path = baseAddress.AbsolutePath.TrimEnd('/');
        if (!HasApiVersion(path) ||
            format != ImageApiProvider.Gemini &&
            !configuredPath.EndsWith(":generateContent", StringComparison.Ordinal))
        {
            if (HasApiVersion(path)) path = path[..path.LastIndexOf('/')];
            path += "/v1beta";
        }
        return new(baseAddress.GetLeftPart(UriPartial.Authority) + path + "/models/" + Uri.EscapeDataString(model) + ":generateContent");
    }

    internal Uri GeminiInteractionsEndpoint()
    {
        var example = GeminiContentEndpoint("model");
        var path = example.AbsoluteUri;
        return new(path[..path.LastIndexOf("/models/", StringComparison.Ordinal)] + "/interactions");
    }

    internal Uri GeminiModelEndpoint(string model) =>
        new(baseAddress.AbsoluteUri + "/models/" + Uri.EscapeDataString(model));

    internal Uri OpenRouterImageEndpoints(string model) =>
        new(baseAddress.AbsoluteUri.TrimEnd('/') + "/images/models/" +
            string.Join("/", model.Split('/').Select(Uri.EscapeDataString)) + "/endpoints");

    internal Uri Endpoint(bool edit)
    {
        var prefix = baseAddress.AbsoluteUri.TrimEnd('/');
        return format switch
        {
            ImageApiProvider.Gemini => new(prefix + "/interactions"),
            ImageApiProvider.OpenRouter => new(prefix + "/images"),
            ImageApiProvider.Polza when edit => new(prefix + "/media"),
            ImageApiProvider.Polza => new((prefix.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? prefix[..^1] + "2" : prefix) + GenerationPath),
            _ => new(prefix + (edit ? EditPath : GenerationPath))
        };
    }
}
