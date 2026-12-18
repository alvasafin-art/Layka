using System.Reflection;
using Layka.Editing;
using Layka.Model;
using Layka.Rendering;

namespace Layka.App.Tests;

internal static class FilterPreviewAssertions
{
    private static readonly MethodInfo DisplayOptions = typeof(EditorSession).GetMethod(
        "DisplayOptions", BindingFlags.Instance | BindingFlags.NonPublic)!;

    internal static Layer? DisplayedLayer(EditorSession session) =>
        ((RenderOptions?)DisplayOptions.Invoke(session, null))?.Overrides?.GetValueOrDefault(session.ActiveLayer!.Id);
}
