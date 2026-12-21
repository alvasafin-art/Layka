using Layka.AI;

namespace Layka.App.AI;

internal sealed partial record DirectImageGenerator
{
    internal ImageApiConnection? Connection { get; init; }
    internal bool MissingConnection { get; init; }
    internal string CatalogScope
    {
        get
        {
            var endpoint = DirectImageApi.Parse(ApiAddress, ApiProvider).CredentialEndpoint;
            return Connection?.CatalogScope(endpoint) ?? endpoint.AbsoluteUri;
        }
    }
    internal bool ConnectionDisabled => MissingConnection || Connection?.Enabled == false;
    internal IReadOnlyDictionary<string, Dictionary<string, Dictionary<string, string[]>>> ModelParameters { get; init; } =
        new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>();

    internal IReadOnlyDictionary<string, string[]>? AdvertisedParameters
    {
        get
        {
            try
            {
                var metadata = ImageApiCatalog.NormalizeEndpoints(Api, Model,
                    ModelParameters.GetValueOrDefault(CatalogScope)?.GetValueOrDefault(Model));
                var defaults = ImageApiProviders.Describe(Api, Model);
                if (defaults == null) return metadata;
                if (metadata != null)
                    foreach (var (name, values) in metadata) defaults[name] = values;
                foreach (var denied in defaults.GetValueOrDefault(ImageApiOptions.Unsupported) ?? []) defaults.Remove(denied);
                return defaults;
            }
            catch (FormatException) { return null; }
        }
    }

    internal string OptionsProfileId => Connection is { Legacy: false }
        ? $"direct-api-image:{CatalogScope}:{Model}" : Id == "direct-api-image"
        ? $"{Id}:{ApiProvider}:{ApiAddress.Trim().TrimEnd('/')}:{Model}" : Id;

    internal ImageApiOptions OptionsForTask => ImageApiOptions.ForTask(Api.Provider, Model, AdvertisedParameters, Task);

    partial void ResolveConnectionKey(Uri endpoint, ref string? credential, ref bool scoped)
    {
        scoped = MissingConnection || Connection != null;
        if (!MissingConnection && Connection is { } connection && connection.Api.CredentialEndpoint == endpoint)
            credential = connection.ReadKey(endpoint);
    }

    internal async Task RefreshModelParametersAsync(Settings settings, CancellationToken token)
    {
        if (Route != ImageGenerationRoute.DirectApi || ConnectionDisabled || Model.Length == 0) return;
        try
        {
            var api = Api;
            var scope = CatalogScope;
            var advertised = AdvertisedParameters;
            if (ConnectionKey(api.CredentialEndpoint) is not { Length: > 0 } key) return;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            var details = await ImageApiCatalog.ReadDetailsAsync(api, Model, key, timeout.Token);
            token.ThrowIfCancellationRequested();
            if (details == null) return;
            Dictionary<string, string[]> fields = advertised == null ? new(StringComparer.Ordinal) : new(advertised, StringComparer.Ordinal);
            foreach (var (field, values) in details)
                if (values.Length > 0 || !fields.ContainsKey(field) || field == ImageApiCatalog.EndpointTypes ||
                    field == ImageApiCatalog.Operations || field.EndsWith("_protocols", StringComparison.Ordinal)) fields[field] = values;
            foreach (var field in fields.GetValueOrDefault(ImageApiOptions.Unsupported) ?? []) fields.Remove(field);
            if (!settings.ImageApiParameters.TryGetValue(scope, out var catalog))
                settings.ImageApiParameters[scope] = catalog = new(StringComparer.Ordinal);
            catalog[Model] = fields;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or System.Text.Json.JsonException or
            FormatException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // Keep the protocol defaults when a provider has no compatible catalog.
        }
    }

    internal static DirectImageGenerator From(Settings settings) =>
        new(settings.ImageGenerationRoute, settings.ImageGenerationCodexPath, settings.ImageGenerationApiUrl, settings.ImageGenerationApiModel)
        { CodexDisplayName = settings.ImageCodexDisplayName, CodexLanguageModel = settings.ImageCodexLanguageModel,
            CodexReasoningEffort = settings.ImageCodexReasoningEffort, ComfyServer = settings.ComfyServerUrl,
            RemoteLanguageModel = settings.ImageRemoteCodexModel, RemoteReasoningEffort = settings.ImageRemoteCodexEffort,
            ApiProvider = settings.ImageApiProvider, ModelFamily = settings.ImageModelFamily, ModelParameters = settings.ImageApiParameters };

    internal static DirectImageGenerator For(Settings settings, AiTaskKind task)
    {
        var modelTask = ImageOperationModels.ModelTask(task);
        var route = settings.ImageRouteFor(modelTask);
        var generator = From(settings) with
        {
            Task = task, Route = route,
            ApiModel = settings.ImageOperationApiModels.GetValueOrDefault(modelTask) ?? DefaultApiModel(settings, modelTask),
            UtilityPath = task == AiTaskKind.Upscale ? settings.UpscaleCliPath : settings.SegmentationCliPath,
            UtilityModel = settings.SegmentationCliModel
        };
        if (route != ImageGenerationRoute.DirectApi ||
            ImageOperationModels.IsUtility(modelTask) && settings.ImageOperationApiModels.GetValueOrDefault(modelTask) == "" &&
            !settings.ImageOperationApiConnections.ContainsKey(modelTask))
            return generator;
        return ImageApiConnection.For(settings, modelTask) is { } connection ? generator.OnConnection(connection) :
            generator with { MissingConnection = settings.ImageOperationApiConnections.ContainsKey(modelTask) };
    }

    internal DirectImageGenerator OnConnection(ImageApiConnection connection) => this with
    {
        Connection = connection, MissingConnection = false, ApiAddress = connection.Address,
        ApiProvider = connection.Provider, ModelFamily = connection.ModelFamily
    };

    private static string DefaultApiModel(Settings settings, AiTaskKind task)
    {
        var editingModel = settings.ImageOperationApiModels.GetValueOrDefault(AiTaskKind.ImageEdit) ?? settings.ImageGenerationApiModel;
        if (GeminiImageProfile.IsSpecialOperation(task) && settings.ImageRouteFor(task) == ImageGenerationRoute.DirectApi)
        {
            if (editingModel is NanoBanana.Model3 or GeminiImageProfile.GatewayModel) return editingModel;
            if (task == AiTaskKind.Upscale && From(settings).UsesGeminiProtocol && settings.ImageModelFamily != ImageModelFamily.Basic)
                return NanoBanana.Model3;
        }
        return ImageOperationModels.IsUtility(task) ? "" : settings.ImageGenerationApiModel;
    }
}
