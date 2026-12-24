using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Layka.App.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.Dialogs;
using Layka.App.Onboarding;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;
using static Layka.App.Onboarding.TutorialCatalog;

namespace Layka.App;

public sealed partial class MainWindow
{
    private TutorialRun? tutorial;
    internal TutorialRun? ActiveTutorial => tutorial != null && tutorial.Editor == session ? tutorial : null;
    private readonly TutorialGuide guideOverlay = new();
    internal TutorialGuide Guide => guideOverlay;
    private readonly DispatcherTimer tutorialTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private bool catalogOpen;
    private int guideTick;
    private MenuFlyout? lessonFlyout;

    private Control TutorialWorkspace(Control center)
    {
        tutorialTimer.Tick += (_, _) =>
        {
            guideOverlay.Pulse();
            if (IsDragging || ToolbarBusy) guideOverlay.Hide();
            else if (++guideTick % 3 == 0) CheckTutorial();
        };
        Closed += (_, _) =>
        {
            tutorialTimer.Stop();
            guideOverlay.Hide();
            tutorial?.Save(settings);
        };
        return center;
    }

    internal async Task ShowTutorial(bool offerSetup = false)
    {
        if (catalogOpen) return;
        catalogOpen = true;
        try
        {
            if (tutorial != null)
            {
                SetSession(tutorial.Editor);
                if (!await ExitTutorial()) return;
            }
            if (await new CatalogWindow(this, settings).ShowDialog<TutorialStart?>(this) is { } choice)
                BeginTutorial(choice, offerSetup);
        }
        finally { catalogOpen = false; }
    }

    internal void BeginTutorial(TutorialStart choice, bool offerSetup = false)
    {
        if (tutorial != null || IsDragging || session?.IsInTransaction == true) return;
        try
        {
            DismissHelp();
            var run = new TutorialRun(choice, offerSetup, session);
            run.Open(settings);
            tutorial = run;
            AddSession(run.Editor);
            if (run.Step > 0)
            {
                if (run.Id == "06") run.Editor.EditingMask = true;
                if (run.IsEdit && run.Id is not ("10" or "08" or "09") && run.Editor.AiVariantGroup == null) OpenLessonPrompt(run);
                if (run.Id == "09")
                {
                    OpenLessonPrompt(run);
                    if (run.Step >= 2) AddLessonFabric(run);
                }
                if (run.Id == "08" && run.Step == 3)
                {
                    SelectTool(Tool.Crop);
                    canvas.PreviewExpansion(LessonEdits.Expansion);
                }
            }
            RenderTutorial(run);
            UpdateLayout();
            canvas.Fit();
            if (run.Id == "06") canvas.ZoomTo(canvas.Zoom * 1.65);
            run.Zoom = canvas.Zoom;
        }
        catch (Exception e)
        {
            if (tutorial != null && !sessions.Contains(tutorial.Editor)) tutorial = null;
            ShowProblem(e.Message);
        }
    }

    private void SwitchTutorial(EditorSession? next)
    {
        if (tutorial is not { } run || next == session) return;
        if (session == run.Editor)
        {
            guideOverlay.Hide();
            lessonFlyout = null;
            tutorialTimer.Stop();
            libraryPanel.ShowSamples(null);
            aiToolsOpen = run.ToolsOpen;
            if (run.Layout != null) dock.RestoreLayout(run.Layout, persist: false);
        }
        if (next == run.Editor)
        {
            run.Layout = dock.CaptureLayout();
            run.ToolsOpen = aiToolsOpen;
            aiToolsOpen = run.IsEdit || run.Id is "07" or "10";
            if (run.Id == "05") libraryPanel.ShowSamples(run);
            foreach (var section in new[] { "Layers", "Properties" })
            {
                var panel = dock.Section(section);
                dock.SetVisible(panel, true);
                dock.Activate(panel);
            }
            if (run.Id == "05") dock.SetVisible(dock.Section("Resources"), true);
            tutorialTimer.Start();
        }
    }

    private EditorSession? ReleaseTutorial(EditorSession item)
    {
        if (tutorial is not { } run || run.Editor != item) return null;
        SwitchTutorial(null);
        run.Save(settings);
        tutorial = null;
        return run.Previous;
    }

    private async Task<bool> ExitTutorial()
    {
        if (tutorial is not { } run) return true;
        if (DepthFor(run.Editor) is { } depth && !FinishSceneDepth(depth, false)) return false;
        if (MockupFor(run.Editor) is { } mockup && !FinishSmartMockup(mockup, false)) return false;
        return await CloseSession(run.Editor);
    }

    private async Task NextLesson(TutorialRun run, bool restart = false)
    {
        int index = Array.IndexOf(All, run.Topic);
        if (!await ExitTutorial()) return;
        if (restart) BeginTutorial(new(run.Topic, run.Course, false), run.OfferSetup);
        else if (All.Skip(index + 1).FirstOrDefault(t => t.Ready) is { } next)
            BeginTutorial(new(next, true, false), run.OfferSetup);
        else await ShowTutorial();
    }

    private async Task SetupFromLesson(TutorialRun run)
    {
        run.OfferSetup = false;
        bool back = false;
        await ShowAiSettings(firstRun: true, firstRunBack: () => back = true);
        if (back && ActiveTutorial == run) { run.OfferSetup = true; RenderTutorial(run); }
        else if (ActiveTutorial == run) await ExitTutorial();
    }

    // Modal dialogs have a separate visual root. Use the actual default action as the anchor.
    private void GuideConfirmation(DialogWindow dialog, string text)
    {
        var button = dialog.FooterButtons.Children.OfType<Button>().Single(b => b.IsDefault);
        var accent = TutorialGuide.Highlight(settings);
        var hint = Ui.Label(text, size: 13);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.MaxWidth = 245;
        var body = (StackPanel)dialog.Content!;
        body.Children.Insert(body.Children.IndexOf(dialog.FooterButtons), new Border
        {
            Name = "TutorialConfirmHint", Margin = new Thickness(0, 14, 0, 0),
            Padding = new Thickness(10, 8), Background = new SolidColorBrush(accent, .12),
            CornerRadius = new CornerRadius(7), Child = hint
        });
        var glow = new Border
        {
            Name = "TutorialConfirmGlow", IsHitTestVisible = false, CornerRadius = Palette.Capsule,
            BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(accent),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 11, Color = accent })
        };
        var pulse = new DispatcherTimer { Interval = tutorialTimer.Interval };
        pulse.Tick += (_, _) => glow.Opacity = TutorialGuide.PulseOpacity;
        dialog.Opened += (_, _) =>
        {
            Avalonia.Controls.Primitives.AdornerLayer.SetIsClipEnabled(glow, false);
            Avalonia.Controls.Primitives.AdornerLayer.SetAdorner(button, glow);
            pulse.Start();
        };
        dialog.Closed += (_, _) =>
        {
            pulse.Stop();
            Avalonia.Controls.Primitives.AdornerLayer.SetAdorner(button, null);
        };
    }

    private void RenderTutorial(TutorialRun run)
    {
        if (ActiveTutorial != run) return;
        run.History = run.Editor.History.CurrentId;
        run.Painted = run.Id == "06" ? run.PaintAmount() : 0;
        run.Depth = VisibleDepthEdit?.Draft.Controls;
        run.Print = VisibleMockup?.Draft.Current;
        run.SawTexture = false;
        run.Feedback = null;
        var actions = Ui.Row(2);
        var footer = Ui.Column(9);
        footer.Margin = new Thickness(0, 10, 0, 0);
        void Add(string name, string label, Action action, bool accent = false)
        {
            var button = Ui.TextButton(label, action, accent, translate: false);
            button.Name = "Tutorial" + name;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.MinHeight = 34;
            if (!accent) button.Background = Palette.Hover;
            footer.Children.Add(button);
        }
        if (run.Complete)
        {
            if (All.Skip(run.Topic.Number).Any(t => t.Ready))
                Add("Continue", T("Следующий урок", "Next lesson"), () => _ = NextLesson(run), true);
            if (run.OfferSetup) Add("AI", T("Настроить ИИ", "Set up AI"), () => _ = SetupFromLesson(run));
            Add("Catalog", T("Все уроки", "All lessons"), () => _ = ShowTutorial(run.OfferSetup));
        }
        Button Icon(string name, Icons.Icon icon, string tip, Action onClick)
        {
            var button = Ui.IconButton(icon, tip, onClick, 13);
            button.Name = "Tutorial" + name;
            button.MinWidth = button.MinHeight = 0;
            button.Width = button.Height = 23;
            button.Padding = default;
            actions.Children.Add(button);
            return button;
        }
        var menu = new MenuFlyout();
        void Option(string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (!run.Complete) Option(T("Все уроки", "All lessons"), () => _ = ShowTutorial(run.OfferSetup));
        Option(T("Начать заново", "Restart lesson"), () => _ = NextLesson(run, true));
        if (!run.Complete && run.Topic != All[^1]) Option(T("Пропустить урок", "Skip lesson"), () => _ = NextLesson(run));
        Icon("Menu", Icons.MoreActions, Locale.T("More"), () => { }).Flyout = menu;
        Icon("Exit", Icons.Close, T("Выйти из урока", "Exit lesson"), () => _ = ExitTutorial());
        guideOverlay.Start(settings, run, actions, run.Complete ? footer : null);
        UpdateGuide(run);
    }

    private void AdvanceTutorial(TutorialRun run)
    {
        if (ActiveTutorial != run || run.Complete) return;
        run.Step++;
        run.Reached = Math.Max(run.Reached, run.Step);
        if (run.Topic.Progress(settings) < run.Topic.Steps.Length) settings.TutorialProgress[run.Id] = run.Reached;
        if (run.Complete) settings.SaveInBackground();
        RenderTutorial(run);
    }

    internal void CheckTutorial()
    {
        if (ActiveTutorial is not { } run) return;
        if (IsDragging || ToolbarBusy || !IsEnabled)
        {
            guideOverlay.Hide();
            return;
        }
        if (!run.Complete && StepSatisfied(run)) AdvanceTutorial(run);
        else UpdateGuide(run);
    }

    private async Task ReplayTutorial(TutorialRun run, AiTaskKind task, string prompt, int count, bool repeat)
    {
        var editor = run.Editor;
        var operation = run.Operation;
        var boxes = editor.Document.PromptRegions;
        var references = ReferencesFor(editor);
        bool Valid() => operation switch
        {
            "02а" => run.MaskMatches(LessonEdits.Vase),
            "02б" => run.Aligned && editor.Selection == null,
            "02в" => run.Aligned && boxes.Count == 2 && boxes.Select((r, i) => r.Enabled && r.Prompt == LessonEdits.Boxes[i].Prompt
                && run.Matches(r.Bounds, LessonEdits.Boxes[i].Bounds)).All(match => match) && editor.Selection == null,
            "08" => run.MaskMatches(LessonEdits.Hiker),
            "expand" => editor.Document.Layers.Any(l => l.Visible && l.Tags.Contains("ai-variants")) && canvas.CropRect == (SKRect)LessonEdits.Expansion && editor.Selection == null,
            "09" => references?.SingleOrDefault()?.Key == run.Reference && editor.Selection == null,
            "10" => run.Selected("Кружка") && editor.Selection == null && editor.Document.Layers.Count == 2,
            _ => false
        };
        if (repeat || run.Complete || task != LessonEdits.TaskFor(operation) || count != (operation == "02а" ? 2 : 1)
            || (references?.Count ?? 0) != (operation == "09" ? 1 : 0) || (operation != "02в" && boxes.Count != 0)
            || operation != "expand" && prompt.Trim() != LessonEdits.Prompt(operation) ||
            operation is not ("expand" or "10") && editor.Document.Layers.Count != 1 || !Valid())
        {
            run.Feedback = count != (operation == "02а" ? 2 : 1)
                ? T("Выберите число вариантов по заданию.", "Choose the variant count shown in the lesson.")
                : T("Проверьте запрос и область правки. Для этого примера сохранены только учебные параметры.",
                    "Check the prompt and region. Only the lesson inputs have a recorded result.");
            return;
        }
        try
        {
            if (operation == "02а") run.UseSelection(LessonEdits.Vase);
            if (operation == "08") run.UseSelection(LessonEdits.Hiker);
            if (operation == "02в")
                for (int i = 0; i < boxes.Count; i++)
                    editor.ChangePromptRegion(LessonEdits.Boxes[i] with { Number = boxes[i].Number });
            run.Feedback = null;
            await aiTasks.RunLessonEdit(editor, operation, references?.FirstOrDefault()?.Pixels, () => ActiveTutorial == run);
            if (ActiveTutorial != run) return;
            if (operation == "expand") { canvas.ResetCropToCanvas(); SelectTool(Tool.Move); canvas.Fit(); }
            if (operation is "02б" or "02в") run.Zoom = canvas.Zoom;
            RefreshAiUi();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { run.Feedback = Locale.Message(e.Message); }
    }

    private void AddLessonFabric(TutorialRun run)
    {
        var references = ReferencesFor(run.Editor);
        if (references == null || references.Count != 0 || !AddAiReference(references, ImageFiles.Load(PathOf("09-weave.png")), "Ткань.png")) return;
        run.Reference = references[0].Key;
        RefreshAiReferenceUi();
    }

    private void OpenLessonPrompt(TutorialRun run)
    {
        var task = LessonEdits.TaskFor(run.Operation);
        if (ToolbarAiMode) OpenToolbarPrompt(task);
        else
        {
            dock.SetVisible(generationSection, true);
            dock.Activate(generationSection);
            manualDockTask = task;
            RefreshAiUi();
        }
        aiFloatingPrompt.Text = LessonEdits.Prompt(run.Operation);
    }

    private bool StepSatisfied(TutorialRun run)
    {
        var editor = run.Editor;
        var doc = editor.Document;
        var group = run.LayoutGroup;
        var depth = VisibleDepthEdit;
        var print = VisibleMockup?.Draft.Current;
        var regions = doc.PromptRegions;
        bool applied = editor.AiVariantGroup != null;
        bool prompt = (ToolbarAiMode ? ToolbarState.Prompt : DockEditorVisible) && EditorTask == LessonEdits.TaskFor(run.Operation);
        if (editor.AiVariantGroup is { Children.Count: > 1 } variants && variants.Children.Skip(1).Any(l => l.Visible)) run.Switched = true;
        if (run.Id == "10" && run.Step == 2 && run.Shadow?.Visible == false) run.Hidden = true;
        if (run.Id == "03" && run.Step == 4 && depth == null && run.Effect(SceneDepthKind.Fog)?.Visible == false) run.Hidden = true;
        if (run.Id == "04" && run.Step == 3 && print != null && print.SurfaceTexture != run.Print?.SurfaceTexture) run.SawTexture = true;
        if (run.Id == "11" && depth?.Before == true) run.Compared = true;
        bool Box(int index)
        {
            if (regions.Count <= index) return false;
            var region = regions[index];
            var draft = canvasRegionEditor?.Value ?? dockRegionEditor?.Value;
            var promptText = draft?.Number == region.Number ? draft.Prompt : region.Prompt;
            return run.Matches(region.Bounds, LessonEdits.Boxes[index].Bounds) && promptText == LessonEdits.Boxes[index].Prompt;
        }
        bool Apple(bool center)
        {
            if (run.Find("Apple") is not { } apple) return false;
            var rect = EditorSession.AlignmentBounds(apple);
            return rect.Width >= doc.Width * .50 && rect.Width <= doc.Width * .62 &&
                (!center || Math.Abs(rect.MidX - doc.Width * .5) < doc.Width * .09 &&
                    Math.Abs(rect.MidY - doc.Height * .5) < doc.Height * .045);
        }
        return (run.Id, run.Step) switch
        {
            ("02а", 0) => run.MaskMatches(LessonEdits.Vase),
            ("02а", 1) => prompt || applied,
            ("02а", 2) => VariantsChoice() != null || applied,
            ("02а", 3) => editor.AiVariantGroup?.Children.Count == 2,
            ("02а", 4) => run.Switched && run.Compared,
            ("02б", 0) => prompt && editor.Selection == null || applied,
            ("02б", 1) => run.Aligned,
            ("02б", 2) or ("02в", 3) or ("09", 2) => applied,
            ("02в", 4) => run.Switched,
            ("02в", 5) => run.Switched && editor.AiVariantGroup?.Children[0].Visible == true,
            ("02б", 3) => canvas.Zoom > run.Zoom && run.Switched && editor.AiVariantGroup?.Children[0].Visible == true,
            ("02в", 0) => editor.Tool == Tool.PromptRegion || regions.Count > 0,
            ("02в", 1) => Box(0),
            ("02в", 2) => Box(0) && Box(1),
            ("03", 0) => depth?.Draft.Kind == SceneDepthKind.FocusBlur && depth.Pin?.Y < doc.Height * .35,
            ("03", 1) => depth?.Pin is { } p && p.Y > doc.Height * .35 && p.Y < doc.Height * .56 &&
                p.X > doc.Width * .34 && p.X < doc.Width * .71,
            ("03", 2) => depth?.Draft.Kind == SceneDepthKind.Fog && run.Effect(SceneDepthKind.FocusBlur)?.Visible == false,
            ("03", 3) => depth != null && depth.Draft.Controls.Density != run.Depth?.Density,
            ("03", 4) => depth == null && run.Hidden && run.Effect(SceneDepthKind.Fog)?.Visible == true,
            ("04", 0) => print?.Geometry != null,
            ("04", 1) => print?.Shape?.Photo?.ManualScale >= 2.45f,
            ("04", 2) => print != null && print.Light != run.Print?.Light,
            ("04", 3) => print == null && editor.History.CurrentId != run.History && editor.ActiveLayer?.SmartMockup is { } mockup &&
                (run.SawTexture || mockup.SurfaceTexture != run.Print?.SurfaceTexture),
            ("05", 0) => (run.Selected("FRUIT MARKET") && run.Selected("CITY GARDEN") && doc.SelectedLayerIds.Count == 2) || group != null,
            ("05", 1) => group?.AutoLayout?.Direction == LayoutDirection.Column,
            ("05", 2) => group?.Children.Count == 3 && group.Children[1].Name == "16 AUGUST",
            ("05", 3) => !editor.IsEditingText && run.Heading?.Text?.Text.Trim().Contains('\n') == true,
            ("05", 4) => run.Resource != null,
            ("05", 5) => dock.Presents(dock.Section("Resources")) || group != null,
            ("05", 6) => group != null,
            ("05", 7) => run.Find("Apple") != null,
            ("05", 8) => Apple(false),
            ("05", 9) => Apple(true),
            ("06", 0) => editor.IsEditingMask,
            ("06", 1) => run.PaintAmount() > 0,
            ("06", 2) => editor.IsEditingMask && editor.Foreground.Red > 230,
            ("06", 3) => run.PaintAmount() < run.Painted,
            ("07", 0) => run.Selected("Барашек"),
            ("07", 1) => LessonSession.Find(editor, out var lesson) && lesson.CutoutApplied(editor),
            ("08", 0) => run.MaskMatches(LessonEdits.Hiker),
            ("08", 1) => applied && run.Compared,
            ("08", 2) => editor.Selection == null && doc.Layers.Any(l => l.Visible && l.Tags.Contains("ai-variants")) &&
                canvas.CropRect == (SKRect)LessonEdits.Expansion,
            ("08", 3) => doc.Width == LessonEdits.Expansion.Width && doc.Height == LessonEdits.Expansion.Height,
            ("09", 0) => prompt || applied,
            ("09", 1) => aiReferences.Count == 1 && aiReferences[0].Key == run.Reference,
            ("09", 3) => run.Compared,
            ("09", 4) => aiReferences.Count == 0 && applied,
            ("10", 0) => run.Selected("Кружка"),
            ("10", 1) => doc.Layers.Any(l => l.Tags.Contains("ai-generated")),
            ("10", 2) => run.Hidden && run.Shadow?.Visible == true,
            ("11", 0) => depth?.Draft.DirectionalLight == true && depth.CanApply,
            ("11", 1) => depth?.Draft.Controls.Light is { } light && run.Depth?.Light is { } start &&
                (light.Position != start.Position || light.Direction != start.Direction),
            ("11", 2) => depth != null && depth.Draft.Controls.Light?.Intensity != run.Depth?.Light?.Intensity,
            ("11", 3) => depth == null && run.Effect(SceneDepthKind.SceneLight) != null,
            _ => false
        };
    }
}
