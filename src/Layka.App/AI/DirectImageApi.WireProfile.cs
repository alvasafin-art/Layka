namespace Layka.App.AI;

internal sealed record DirectImageWireProfile(bool InlineResult = false, string? Project = null,
    string? ResultArray = null, string[]? Parameters = null);

internal sealed partial class DirectImageApi
{
    private DirectImageWireProfile WireProfile(string? model = null)
    {
        DirectImageWireProfile? profile = null;
        ResolveWireProfile(model, ref profile);
        return profile ?? new();
    }

    partial void ResolveWireProfile(string? model, ref DirectImageWireProfile? profile);
}
