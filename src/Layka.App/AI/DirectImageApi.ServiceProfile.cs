namespace Layka.App.AI;

internal sealed partial class DirectImageApi
{
    partial void ResolveWireProfile(ref DirectImageWireProfile? profile)
    {
        if (Service is not { } service || service.Provider != Provider) return;
        profile = new(service.InlineResult, service.ResultArray, service.Parameters);
    }
}
