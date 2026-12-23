namespace Layka.App.AI;

internal sealed record DirectImageWireProfile(bool InlineResult = false,
    string? ResultArray = null, string[]? Parameters = null);

internal sealed partial class DirectImageApi
{
    private DirectImageWireProfile WireProfile()
    {
        DirectImageWireProfile? profile = null;
        ResolveWireProfile(ref profile);
        return profile ?? new();
    }

    partial void ResolveWireProfile(ref DirectImageWireProfile? profile);
}
