using Avalonia.Controls;

namespace Layka.App;

public sealed partial class MainWindow
{
    // A host preserves each child's own visibility (update notices and context bars can change independently).
    private Control Chrome(Control child)
    {
        var host = new Border { Child = child, IsVisible = false };
        canvasChrome.Add(host); return host;
    }

    private void RefreshEditorChrome()
    {
        // The start screen has its own layout. Do not change the user's Canvas Only preference.
        var editing = session != null && !settings.CanvasOnly;
        foreach (var host in canvasChrome)
            host.IsVisible = editing || (!settings.CanvasOnly && host == updateNotice.Parent);
        aiFloatingLayer.IsVisible = editing;
    }

    internal void SetCanvasOnly(bool enabled, bool persist = true)
    {
        if (settings.CanvasOnly == enabled) return;
        settings.CanvasOnly = enabled;
        UpdateFitInset();
        if (persist) settings.Save();
        RefreshEditorChrome();
        RefreshAiUi();
        if (canvasOnlyItem != null) canvasOnlyItem.IsChecked = enabled;
        canvas.Focus();
        canvas.InvalidateCanvas();
    }
}
