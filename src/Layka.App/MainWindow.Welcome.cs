using Layka.App.Dialogs;
using ToolPlacement = Layka.App.Dialogs.EditorWelcomeWindow.ToolPlacement;

namespace Layka.App;

public sealed partial class MainWindow
{
    // Earlier Layka profiles recorded completion without a setup revision.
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

    private async Task<string?> ChooseRoute()
    {
        var configured = false;
        while (true)
        {
            var route = await new Onboarding.RouteWindow(configured).ShowDialog<string?>(this);
            if (route != "ai") return configured && route == "course" ? "configured" : route;
            var back = false;
            await ShowAiSettings(firstRun: true, firstRunBack: () => back = true,
                firstRunAccepted: () => configured = true);
            if (!back && !configured) return null;
        }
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
            var route = await ChooseRoute();
            if (route == "back") continue;
            ApplyTools(choice.Tools);
            if (route is "course" or "configured")
            {
                settings.EditorWelcomeSeen = true;
                settings.EditorWelcomeRevision = CurrentEditorWelcomeRevision;
                settings.Save();
                await ShowTutorial(offerSetup: route == "course");
                return;
            }
            break;
        }
        settings.EditorWelcomeSeen = true;
        settings.EditorWelcomeRevision = CurrentEditorWelcomeRevision;
        settings.Save();
    }
}
