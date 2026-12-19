using Layka.App.Dialogs;
using ToolPlacement = Layka.App.Dialogs.EditorWelcomeWindow.ToolPlacement;

namespace Layka.App;

public sealed partial class MainWindow
{
    // Earlier Layka profiles could have inherited the completed flag from Composa.
    internal const int CurrentEditorWelcomeRevision = 1;
    private bool showingEditorWelcome;

    internal async Task ShowEditorWelcome(bool reopen = false)
    {
        if (showingEditorWelcome || !reopen && settings.EditorWelcomeSeen &&
            settings.EditorWelcomeRevision >= CurrentEditorWelcomeRevision) return;

        showingEditorWelcome = true;
        try { await RunEditorWelcome(); }
        finally { showingEditorWelcome = false; }
    }

    private async Task RunEditorWelcome()
    {
        var originalTheme = settings.Theme;
        var originalLanguage = Locale.Language;
        var originalAccent = settings.InterfaceAccent;
        bool firstArrangement = settings.Dock.Count == 0;
        var originalTools = firstArrangement || settings.ToolsPosition == "Bottom"
            ? ToolPlacement.Bottom : ToolPlacement.Side;
        var choice = new EditorWelcomeWindow.Choice(originalTheme, originalLanguage, originalTools, originalAccent);

        void ApplyTools(ToolPlacement placement)
        {
            if (firstArrangement)
            {
                settings.AiToolbar = true;
                ApplyWorkspace(BuiltinLayout(DefaultPreset, sideAi: false) with
                {
                    ToolsPosition = placement == ToolPlacement.Bottom ? "Bottom" : "Left",
                    CanvasOnly = settings.CanvasOnly, TabbedPanels = settings.TabbedPanels
                });
            }
            // A returning user may have a custom inner or right-hand rail and an open AI draft.
            else if (placement != originalTools)
                PlaceTools(placement == ToolPlacement.Bottom ? "Bottom" : "Left");
        }

        while (true)
        {
            var chosen = await new EditorWelcomeWindow(this, choice).ShowDialog<EditorWelcomeWindow.Choice?>(this);
            if (chosen == null)
            {
                settings.Language = originalLanguage;
                settings.InterfaceAccent = originalAccent;
                settings.Theme = originalTheme;
                Locale.Apply(originalLanguage, this, null);
                (Avalonia.Application.Current as App)?.ApplyTheme(originalTheme, originalAccent);
                ApplyTools(originalTools);
                break;
            }
            choice = chosen;
            settings.Language = choice.Language;
            settings.InterfaceAccent = choice.Accent;
            settings.Theme = choice.Theme;
            var back = false;
            await ShowAiSettings(firstRun: true, firstRunBack: () => back = true);
            if (back) continue;
            ApplyTools(choice.Tools);
            break;
        }
        settings.EditorWelcomeSeen = true;
        settings.EditorWelcomeRevision = CurrentEditorWelcomeRevision;
        settings.Save();
    }
}
