using System.Security.Cryptography;
using System.Text;

namespace Layka.App.AI;

public sealed record ImageApiConnection(string Id, string Name, string Address, ImageApiProvider Provider,
    ImageModelFamily ModelFamily = ImageModelFamily.Automatic, bool Enabled = true, bool Legacy = false)
{
    internal const string LegacyId = "legacy";
    public ImageApiProtocol Protocol { get; init; }
    internal DirectImageApi Api => DirectImageApi.Parse(Address, Provider, Protocol);
    // Preserve existing keychain targets (including profiles originally created with Gemini).
    public ImageApiProvider? OriginalFormat { get; init; }
    private ImageApiProvider ScopeFormat => OriginalFormat ?? Provider;
    internal bool CanReuse(string address, ImageApiProvider format)
    {
        if (Address == address && format == Provider) return true;
        try
        {
            var next = DirectImageApi.Parse(address, format);
            var previous = Api;
            return previous.CatalogProvider == next.CatalogProvider &&
                previous.CredentialEndpoint.AbsoluteUri == next.CredentialEndpoint.AbsoluteUri &&
                previous.CatalogEndpoint.AbsoluteUri == next.CatalogEndpoint.AbsoluteUri;
        }
        catch (FormatException) { return false; }
    }

    // Before protocol selection was separate, Auto also represented explicit gateway
    // adapters on custom hosts. Preserve only previously saved aliases, never new URLs.
    internal static ImageApiProvider LegacyProvider(string address, ImageApiProvider provider)
    {
        if (provider != ImageApiProvider.Automatic || !Uri.TryCreate(address, UriKind.Absolute, out var url) ||
            GeminiImageProfile.IsNativeAddress(url) || url.IdnHost is "openrouter.ai" or "polza.ai") return provider;
        var path = url.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/media", StringComparison.OrdinalIgnoreCase)) return ImageApiProvider.Polza;
        if (path.EndsWith("/images", StringComparison.OrdinalIgnoreCase)) return ImageApiProvider.OpenRouter;
        return provider;
    }
    internal ImageApiConnection WithEndpoint(string address, ImageApiProvider format)
    {
        var reuse = CanReuse(address, format);
        return this with { Address = address, Provider = format, Legacy = Legacy && reuse, Protocol = reuse ? Protocol : ImageApiProtocol.Automatic,
            OriginalFormat = reuse && ScopeFormat != format ? ScopeFormat : null };
    }
    internal string CatalogScope(Uri endpoint) => Legacy ? endpoint.AbsoluteUri : $"{Id}\n{(int)ScopeFormat}\n{endpoint.AbsoluteUri}";
    internal string KeyTarget(Uri endpoint) => Legacy ? UserApiKeys.Target("ImageApi", endpoint) :
        $"Layka/ImageApi/{Id}/{(int)ScopeFormat}/{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri)))}";
    internal string? ReadKey(Uri endpoint) => Enabled ? UserApiKeys.ReadSession(KeyTarget(endpoint)) ??
        (Legacy ? DirectImageGenerator.ReadKey(endpoint) : Settings.Persist ? UserApiKeys.Read(KeyTarget(endpoint)) : null) : null;

    internal static string? EnhancerKey(Settings settings, Uri endpoint)
    {
        if (settings.EnhancerImageConnectionId == null)
        {
            var target = UserApiKeys.Target("Direct", endpoint);
            return UserApiKeys.ReadSession(target) ?? (Settings.Persist ? UserApiKeys.Read(target) : null)
                ?? Environment.GetEnvironmentVariable("AVS_COMPATIBLE_API_KEY");
        }
        var connection = All(settings).FirstOrDefault(item => item.Id == settings.EnhancerImageConnectionId && item.Enabled);
        if (connection == null || settings.EnhancerSharedEndpoint != endpoint.AbsoluteUri) return null;
        var credential = connection.Api.CredentialEndpoint;
        return credential.GetLeftPart(UriPartial.Authority) == endpoint.GetLeftPart(UriPartial.Authority) &&
            settings.EnhancerImageCredentialScope == connection.CatalogScope(credential)
            ? connection.ReadKey(credential) : null;
    }

    internal static IReadOnlyList<ImageApiConnection> All(Settings settings)
    {
        if (settings.ImageApiConnections.Count > 0 || settings.ImageApiConnectionsConfigured ||
            string.IsNullOrWhiteSpace(settings.ImageGenerationApiUrl)) return settings.ImageApiConnections;
        return [new(LegacyId, settings.ImageApiDisplayName, settings.ImageGenerationApiUrl,
            settings.ImageApiProvider, settings.ImageModelFamily, Legacy: true)];
    }

    internal static ImageApiConnection? For(Settings settings, Layka.AI.AiTaskKind task)
    {
        var connections = All(settings);
        var id = settings.ImageOperationApiConnections.GetValueOrDefault(ImageOperationModels.ModelTask(task));
        return id != null ? connections.FirstOrDefault(item => item.Id == id) : connections.FirstOrDefault(item => item.Legacy);
    }
}
