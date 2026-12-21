namespace Layka.App.AI;

internal sealed partial record DirectImageGenerator
{
    internal string? ConnectionKey(Uri endpoint)
    {
        string? credential = null;
        var scoped = false;
        ResolveConnectionKey(endpoint, ref credential, ref scoped);
        return scoped ? credential : ReadKey(endpoint);
    }

    partial void ResolveConnectionKey(Uri endpoint, ref string? credential, ref bool scoped);
}
