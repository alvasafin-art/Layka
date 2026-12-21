namespace Layka.App.AI;

internal sealed partial class DirectImageApi
{
    partial void ResolveWireProfile(string? model, ref DirectImageWireProfile? profile)
    {
        if (ImageApiProviders.Match(CatalogEndpoint) is not { } service || service.Provider != Provider) return;
        profile = new(service.InlineResult, model == null ? null : ImageApiProviders.Project(service, model),
            service.ResultArray, service.Parameters);
    }
}
