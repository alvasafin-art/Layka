using System.Security.Cryptography;
using System.Text;

namespace Layka.App.AI;

public sealed record ImageApiConnection(string Id, string Name, string Address, ImageApiProvider Provider,
    ImageModelFamily ModelFamily = ImageModelFamily.Automatic, bool Enabled = true, bool Legacy = false)
{
    internal const string LegacyId = "legacy";
    internal DirectImageApi Api => DirectImageApi.Parse(Address, Provider);
    internal string CatalogScope(Uri endpoint) => Legacy ? endpoint.AbsoluteUri : $"{Id}\n{(int)Provider}\n{endpoint.AbsoluteUri}";
    internal string KeyTarget(Uri endpoint) => Legacy ? UserApiKeys.Target("ImageApi", endpoint) :
        $"Layka/ImageApi/{Id}/{(int)Provider}/{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri)))}";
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
