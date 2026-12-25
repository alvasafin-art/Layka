using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Controls;
using Layka.Editing;
using Layka.Filters;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App;

public sealed partial class MainWindow
{
    // The tool strip belongs to the window. Each document keeps its own prompt and results.
    private bool aiToolsOpen;

    private sealed class ToolbarDraft
    {
        internal bool Prompt, HasSelection, HideResults, ContextPaused, AutoCollapsed;
        internal AiTaskKind? Task;
        internal Tool ReturnTool = Tool.Move;
        internal int First;
        internal Guid? Group;
        internal ToolbarRun? LastRun;
    }

    private readonly Dictionary<EditorSession, ToolbarDraft> aiToolbarStates = [];
    private ToolbarDraft ToolbarState
    {
        get
        {
            if (!aiToolbarStates.TryGetValue(session!, out var state))
                aiToolbarStates[session!] = state = new();
            return state;
        }
    }

    private bool ToolbarAiMode => ActiveTutorial is { IsEdit: true } or { Id: "07" } || settings.AiToolbar && generationSection?.State.Visible != true;
    private bool ToolbarBusy => aiTasks.OperationFor(session)?.Status is AiOperationStatus.Queued or AiOperationStatus.Running;
    private readonly Dictionary<Control, Border> toolbarSlots = [];
    private readonly StackPanel aiTools = Ui.Row(0);
    private readonly StackPanel aiQuick = Ui.Row(2);
    private const double BridgeSpan = 18;
    private readonly Control toolBridge = new() { Name = "ToolGroupBridge", IsHitTestVisible = false };
    private (Size Size, double Center, bool Horizontal)? bridgeLayout;
    private readonly StackPanel aiWideActions = Ui.Row(2);
    private readonly StackPanel aiToolbarOverlay = new()
    {
        Name = "AiToolbarOverlay", HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom, Spacing = 7, IsVisible = false
    };
    private readonly StackPanel aiPropertiesHost = new() { IsVisible = false };
    private readonly Border aiComposer = AiSurface("AiComposer", 9);
    private readonly Border aiActionBar = AiSurface("AiActions", 5);
    private readonly Border aiResultBar = AiSurface("AiResults", 6);
    private readonly Border aiRegionHost = new();
    private readonly Border aiPropertyRegions = new();
    private readonly Border aiPropertyResults = new();
    private readonly Button aiOperationChoice = new() { Classes = { "flat" }, Name = "AiOperationChoice" };
    private Button aiToggle = null!;
    private (AiTaskKind Mode, bool Compact, bool Small, Tool Tool, bool Busy, AiTaskKind? Resume)? aiActionLayout;
    private bool arrangingAi, toolbarPriceReserved;
    private (bool Expanded, bool Text, bool Bottom)? toolbarToggleLayout;
    private bool? showResultLabels;
    private (AiTaskKind Task, string Language)? toolbarTitle;

    private static Border AiSurface(string name, int padding) => new()
    {
        Name = name, Background = Palette.Panel, CornerRadius = new CornerRadius(13),
        HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(padding),
        BoxShadow = BoxShadows.Parse("0 3 12 0 #33000000"), IsVisible = false
    };

    private static Button AiToolButton(string name, Icons.Icon icon, string tip, Action click, string? caption = null)
    {
        var button = Ui.IconButton(icon, tip, click, 16);
        button.Name = name;
        button.Classes.Add("ai-panel-control");
        button.MinWidth = 0;
        button.Height = 30;
        button.Padding = new Thickness(6, 0);
        if (caption == null) button.Width = 30;
        else button.Content = Ui.Row(5, Icons.Create(icon, 16), Ui.Label(Locale.T(caption), size: 12));
        return button;
    }

    private Control BuildAiTools()
    {
        aiToggle = AiToolButton("AiToolsToggle", Icons.AiMark, "AI tools", () =>
        {
            if (session == null) return;
            var state = ToolbarState;
            if (helpOptional) DismissHelp();
            CancelContextPreview();
            aiToolsOpen = !aiToolsOpen;
            if (aiToolsOpen) advice.Learn("ai-toggle");
            ScheduleHelp();
            state.HideResults = false;
            if (aiToolsOpen && automaticDockTask == AiTaskKind.GenerateImage && !state.Prompt)
                OpenToolbarPrompt(AiTaskKind.GenerateImage);
            else
            {
                if (!aiToolsOpen && session.Tool == Tool.PromptRegion) FinishAiRegions();
                RefreshAiUi();
            }
        });
        aiTools.Children.AddRange([toolBridge, aiQuick, aiToggle]);
        toolSurface.LayoutUpdated += (_, _) => UpdateToolBridge();
        aiTools.IsVisible = false;
        return aiTools;
    }

    // Slots move the live controls between presentations. References, model choices,
    // accessibility, drag/drop and run cancellation all keep their existing handlers.
    private void BuildAiComposer()
    {
        Border Slot(Control control)
        {
            var holder = new Border();
            holder.Bind(IsVisibleProperty, control.GetObservable(IsVisibleProperty));
            toolbarSlots.Add(control, holder);
            return holder;
        }
        aiOperationChoice.Click += (_, _) => ShowToolbarMenu(aiOperationChoice, all: true);
        aiOperationChoice.MinWidth = 0;
        aiOperationChoice.Height = 30;
        aiOperationChoice.Padding = new Thickness(4, 0);
        var close = AiToolButton("CloseAiPrompt", Icons.Close, "Close", () => HideToolbarPrompt(false));
        var collapse = AiToolButton("CollapseAiPrompt", Icons.MinimizePrompt, "Collapse", () => HideToolbarPrompt(true));
        var buttons = Ui.Row(1, Slot(aiHeaderReference!), Slot(aiEnhance),
            Slot(aiPixelAlignment), Slot(aiAdvanced), collapse, close);
        var header = new AiPromptToolbar(aiOperationChoice, buttons);
        var footer = new AiPromptToolbar(Slot(aiEngineCombo!), Ui.Row(5, Slot(aiPriceBadge), Slot(aiFloatingActions!)));
        aiComposer.Child = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = Ui.Column(6, header, Slot(aiReferenceHost), aiRegionHost, Slot(aiFloatingPrompt), footer,
                Slot(aiConnectModels))
        };
        Slot(promptRegionList);
        Slot(aiFloatingVariants);
        EnableAiReferenceDrop(aiComposer);
        aiPropertiesHost.Children.AddRange([aiPropertyResults, aiPropertyRegions]);
        aiActionBar.Child = aiWideActions;
        aiToolbarOverlay.Children.AddRange([aiParameters, aiComposer, aiResultBar, aiActionBar]);
        aiToolbarOverlay.SizeChanged += (_, _) => UpdateFitInset();
    }

    private void HideToolbarPrompt(bool collapse)
    {
        if (session == null) return;
        ToolbarState.Prompt = false;
        CancelContextPreview();
        ToolbarState.AutoCollapsed = false;
        if (!collapse) ToolbarState.Task = null;
        if (session.Tool == Tool.PromptRegion) FinishAiRegions();
        RefreshAiUi();
        canvas.Focus();
    }

    private static bool IsManualTool(Tool tool) => tool is Tool.Crop or Tool.Artboard or
        Tool.Brush or Tool.Eraser or Tool.SpotHealing or Tool.CloneStamp or Tool.HealingBrush or
        Tool.Patch or Tool.Smear or Tool.Gradient or Tool.Bucket or Tool.Pen or Tool.Shape or
        Tool.Text or Tool.VerticalText or Tool.TextOnPath;

    // Called only on entry, before the next gesture maps its first canvas point.
    // Never collapse on refresh, lost focus, or an internal return from Regions.
    private void BeginManualEditing()
    {
        if (!editorInToolbar || session == null || ActiveTutorial != null) return;
        CancelContextPreview();
        if (aiParameters.IsVisible) { CloseParameters(); ArrangeAiTools(); }
        var state = ToolbarState;
        state.ContextPaused = true;
        if (settings.AiCollapseOnEdit && aiComposer.IsVisible)
        {
            state.AutoCollapsed = true;
            state.Prompt = false;
            RefreshAiUi();
            canvas.Focus();
        }
        else RefreshAiContextBounds();
    }

    private void OpenToolbarPrompt(AiTaskKind task, bool focus = true)
    {
        CloseParameters();
        if (session == null) return;
        var state = ToolbarState;
        if (helpOptional) DismissHelp();
        aiToolsOpen = state.Prompt = true;
        CancelContextPreview();
        state.ContextPaused = state.AutoCollapsed = false;
        state.HideResults = false;
        state.HasSelection = session.Selection != null;
        state.Task = task;
        RefreshAiUi();
        if (focus && aiFloatingPrompt.IsEnabled) aiFloatingPrompt.Focus();
        ScheduleHelp();
    }

    private void SelectAiRegions()
    {
        if (session == null || ToolbarBusy) return;
        if (session.Tool != Tool.PromptRegion) ToolbarState.ReturnTool = session.Tool;
        OpenToolbarPrompt(ToolbarState.Prompt && RegionPrompt.Supports(EditorTask) ? EditorTask : automaticDockTask, false);
        canvas.ShowPromptRegions = true;
        SelectTool(Tool.PromptRegion);
        canvas.Focus();
        RefreshAiUi();
    }

    private void FinishAiRegions()
    {
        finishDockRegionEdit?.Invoke(true);
        finishRegionCard?.Invoke(true);
        if (session?.Tool == Tool.PromptRegion) SelectToolCore(ToolbarState.ReturnTool, returningFromRegions: true);
        canvas.Focus();
    }

    private bool ToolbarAiKey(KeyEventArgs e)
    {
        if (!editorInToolbar || session == null || settings.CanvasOnly || !aiToolsOpen) return false;
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control && (aiFloatingPrompt.IsKeyboardFocusWithin ||
            canvasRegionEditor?.Input.IsFocused == true || dockRegionEditor?.Input.IsFocused == true))
        {
            if (aiFloatingGenerate?.IsEnabled == true && aiInlineRun?.Holding == false) _ = LaunchToolbarAi(1);
        }
        else if (e.Key == Key.Escape && !IsDragging && !InspectorPopupOpen && aiParameters.IsVisible)
        {
            CloseParameters();
            ArrangeAiTools();
            canvas.Focus();
        }
        else if (e.Key == Key.Escape && !IsDragging && !InspectorPopupOpen && finishRegionCard == null &&
            finishDockRegionEdit == null && (aiComposer.IsKeyboardFocusWithin || session.Tool == Tool.PromptRegion))
        {
            if (session.Tool == Tool.PromptRegion) FinishAiRegions();
            else HideToolbarPrompt(true);
        }
        else return false;
        e.Handled = true;
        return true;
    }

    private void ChooseToolbarOperation(AiTaskKind task)
    {
        if (session == null || ToolbarBusy || ActiveTutorial == null && !AiGenerationControls.IsOperationEnabled(task)) return;
        if (task != AiTaskKind.Upscale) CloseParameters();
        if (ActiveTutorial is { } lesson && (!lesson.IsEdit || task != Onboarding.LessonEdits.TaskFor(lesson.Operation)))
        {
            lesson.Feedback = Locale.T(Onboarding.LessonSession.Unavailable);
            return;
        }
        if (task == AiTaskKind.GenerativeFill && session.Selection == null) { GuideFailure(task, "Make a selection first."); return; }
        if (session.Tool == Tool.PromptRegion && !RegionPrompt.Supports(task)) FinishAiRegions();
        if (task == AiTaskKind.Upscale) { _ = ChooseDocumentUpscale(); return; }
        if (task is AiTaskKind.GenerateImage or AiTaskKind.ImageEdit or AiTaskKind.GenerativeFill or
            AiTaskKind.ChangeBackground or AiTaskKind.GenerateSvg or AiTaskKind.DecomposeImage)
        {
            if (aiComposer.IsVisible && EditorTask == task) HideToolbarPrompt(true);
            else OpenToolbarPrompt(task);
            return;
        }
        if (!CanRunAi(task) && !GeminiImageProfile.IsSpecialOperation(task))
        { GuideFailure(task, AiAvailability(task).Reason); return; }
        if (task == AiTaskKind.RemoveObject && session.Selection == null)
        {
            HideToolbarPrompt(true);
            SelectTool(Tool.RemoveObject);
            return;
        }
        // Scene parameters and the segmentation mask come from the existing task profile.
        _ = RunAi(task, "", useInlinePrompt: true);
    }

    private static MenuFlyout AiCommandMenu(PlacementMode placement)
    {
        var menu = new MenuFlyout { Placement = placement, VerticalOffset = -15 };
        menu.FlyoutPresenterClasses.Add("ai-commands");
        return menu;
    }

    private void ShowToolbarMenu(Control anchor, bool all)
    {
        if (session == null) return;
        var flyout = AiCommandMenu(all ? PlacementMode.TopEdgeAlignedLeft : PlacementMode.TopEdgeAlignedRight);
        if (ActiveTutorial?.Id is "02в" or "07" or "10")
        {
            lessonFlyout = flyout;
            flyout.Closed += (_, _) => { if (lessonFlyout == flyout) lessonFlyout = null; };
        }
        void Add(string title, Icons.Icon icon, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = Locale.T(title), Icon = Icons.Create(icon, 16), IsEnabled = enabled };
            item.Click += (_, _) => action();
            flyout.Items.Add(item);
        }
        void Divide() => flyout.Items.Add(new Separator());
        void Operation(AiTaskKind task, Icons.Icon icon, string title) => Add(title, icon, () => ChooseToolbarOperation(task));
        bool image = automaticDockTask != AiTaskKind.GenerateImage;
        if (all)
        {
            Add("Regions", Icons.PromptRegion, SelectAiRegions);
            if (image)
            {
                Operation(AiTaskKind.ImageEdit, Icons.AiEdit, "AI edit");
                if (session.Selection != null) Operation(AiTaskKind.GenerativeFill, Icons.Bucket, "AI fill");
                Operation(AiTaskKind.RemoveObject, Icons.Eraser, "Remove Object");
                Add("AI expand", Icons.ExpandImage, () => ExpansionMenu(anchor));
            }
            Divide();
        }
        else if (automaticDockTask == AiTaskKind.GenerativeFill)
            Operation(AiTaskKind.ImageEdit, Icons.AiEdit, "AI edit");

        if (all || image) Operation(AiTaskKind.GenerateImage, Icons.CreateImage, "AI create");
        if (image)
        {
            Divide();
            Add("Remove background", Icons.RemoveBackground, () => _ = RunRemoveBackground(), CanRemoveBackground());
            Operation(AiTaskKind.ChangeBackground, Icons.Layers, "Change Background");
            if (all) Operation(AiTaskKind.Upscale, Icons.Upscale, "Upscale…");
            Divide();
            Operation(AiTaskKind.Harmonize, Icons.Harmonize, "Harmonize");
            Operation(AiTaskKind.DecomposeImage, Icons.Layers, "Decompose into layers");
        }
        Operation(AiTaskKind.GenerateSvg, Icons.Pen, "Create SVG");
        flyout.ShowAt(anchor);
    }

    private readonly Border aiParameters = AiSurface("AiParameters", 12);
    private bool PreparingExpansion => aiParameters.IsVisible && Equals(aiParameters.Tag, "AI expand");
    private EditorSession? parameterOwner;
    private TaskCompletionSource<bool>? parameterChoice;

    private void CloseParameters(bool apply = false)
    {
        if (parameterChoice == null) return;
        var pending = parameterChoice;
        parameterChoice = null;
        parameterOwner = null;
        aiParameters.Child = null;
        aiParameters.IsVisible = false;
        RefreshAiContextBounds();
        pending.TrySetResult(apply);
    }

    private Task<bool> ParameterPanel(string title, Control body, string? action = null)
    {
        bool toggle = parameterChoice != null && Equals(aiParameters.Tag, title);
        CloseParameters();
        if (toggle || session == null) { ArrangeAiTools(); return Task.FromResult(false); }
        aiToolsOpen = true;
        HideToolbarPrompt(true);
        var completion = parameterChoice = new(TaskCreationOptions.RunContinuationsAsynchronously);
        parameterOwner = session;
        var close = AiToolButton("CloseAiParameters", Icons.Close, "Close", () => { CloseParameters(); ArrangeAiTools(); });
        var header = new Grid { ColumnDefinitions = new("*,Auto"), Children = { Ui.Label(Locale.T(title)), close } };
        Grid.SetColumn(close, 1);
        var stack = Ui.Column(10, header, body);
        if (action != null)
        {
            var run = Ui.TextButton(action, () => { CloseParameters(true); ArrangeAiTools(); }, true);
            run.Name = "ApplyAiParameters";
            run.HorizontalAlignment = HorizontalAlignment.Right;
            stack.Children.Add(run);
        }
        aiParameters.Tag = title;
        aiParameters.Child = stack;
        aiParameters.IsVisible = true;
        ArrangeAiTools();
        return completion.Task;
    }

    private void ExpansionMenu(Control anchor)
    {
        if (session is not { } owner) return;
        var w = owner.Document.Width;
        var h = owner.Document.Height;
        Button Preset(string title, int width, int height)
        {
            var item = Ui.TextButton(title, () =>
            {
                CloseParameters();
                ArrangeAiTools();
                if (session != owner || owner.Document.Width != w || owner.Document.Height != h) return;
                SelectTool(Tool.Crop);
                if (width == 0) { canvas.PreviewExpansion(SKRectI.Empty); return; }
                var left = (w - width) / 2;
                var top = (h - height) / 2;
                canvas.PreviewExpansion(new SKRectI(left, top, left + width, top + height));
            });
            item.HorizontalAlignment = HorizontalAlignment.Stretch;
            return item;
        }
        var ratios = new Avalonia.Controls.Primitives.UniformGrid { Columns = 3 };
        foreach (var (x, y) in new[] { (1, 1), (5, 4), (4, 3), (16, 9), (2, 1), (4, 5), (3, 4), (9, 16), (1, 2) })
        {
            int unit = Math.Max((w + x - 1) / x, (h + y - 1) / y);
            var item = Preset($"{x} ∶ {y}", unit * x, unit * y);
            item.Name = $"ExpandRatio{x}x{y}";
            item.Margin = new Thickness(2);
            item.IsEnabled = unit * x != w || unit * y != h;
            ratios.Children.Add(item);
        }
        var panel = Ui.Column(6, ratios, Ui.Row(6,
            Preset("+20 %", w + 2 * Math.Max(1, w / 5), h + 2 * Math.Max(1, h / 5)),
            Preset(owner.ActiveArtboard == null ? "To canvas edges" : "To artboard edges", w, h),
            Preset("Set bounds manually", 0, 0)));
        if (!canvas.ExpansionMode && (owner.Selection != null || CropExpands))
            panel.Children.Add(Ui.TextButton("Generative expand", () =>
            {
                CloseParameters();
                ChooseToolbarOperation(AiTaskKind.GenerativeExpand);
            }, true));
        _ = ParameterPanel("AI expand", panel);
        RefreshAiContextBounds();
    }

    private void RefreshToolbarAi()
    {
        if (aiToggle == null) return;
        aiTools.IsVisible = ToolbarAiMode;
        aiToggle.IsEnabled = editorInToolbar && session != null && !settings.CanvasOnly;
        if (!aiToggle.IsEnabled || session == null)
        {
            aiComposer.IsVisible = aiToolbarOverlay.IsVisible = aiPropertiesHost.IsVisible = false;
            aiActionBar.IsVisible = aiResultBar.IsVisible = aiQuick.IsVisible = false;
            ArrangeAiTools();
            return;
        }

        var state = ToolbarState;
        aiToggle.Background = ToolbarBusy ? Palette.Selected : Brushes.Transparent;
        aiComposer.IsVisible = aiToolsOpen && state.Prompt && !aiParameters.IsVisible;
        if (toolbarTitle != (EditorTask, Locale.Language))
        {
            toolbarTitle = (EditorTask, Locale.Language);
            var caption = Ui.Label(Locale.T(ShortTask(EditorTask)), size: 12);
            caption.MaxWidth = 170;
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            aiOperationChoice.Content = Ui.Row(5, Icons.Create(OperationIcon(EditorTask), 15), caption, Ui.DropArrow());
            AutomationProperties.SetName(aiOperationChoice, caption.Text);
        }
        var inspector = dock.Presents(dock.Section("Properties"));
        var regions = toolbarSlots[promptRegionList];
        var destination = inspector ? aiPropertyRegions : aiRegionHost;
        if ((destination.Child as ScrollViewer)?.Content != regions)
        {
            aiPropertyRegions.Child = aiRegionHost.Child = null;
            if (regions.Parent is ScrollViewer old) old.Content = null;
            destination.Child = new ScrollViewer { Content = regions, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        }
        var showRegions = session.Tool == Tool.PromptRegion && RegionPrompt.Supports(EditorTask)
            && session.Document.PromptRegions.Count > 0;
        aiPropertyRegions.IsVisible = inspector && aiComposer.IsVisible && showRegions;
        aiPropertyRegions.Padding = new Thickness(8);
        UpdateRegionListHeight();
        aiRegionHost.IsVisible = !inspector && showRegions;
        RefreshToolbarResults(inspector && !settings.AiResultsBelow);
        aiPropertiesHost.IsVisible = aiPropertyRegions.IsVisible || aiPropertyResults.IsVisible;
        ArrangeAiTools();
    }

    private static string RunTask(AiTaskKind task) => task switch
    {
        AiTaskKind.GenerateSvg => "AI create",
        AiTaskKind.ChangeBackground => "Replace",
        AiTaskKind.RemoveObject => "AI remove",
        AiTaskKind.GenerativeExpand => "AI expand",
        AiTaskKind.DecomposeImage or AiTaskKind.Harmonize => "Apply",
        _ => ShortTask(task)
    };

    private static string ShortTask(AiTaskKind task) => task switch
    {
        AiTaskKind.ImageEdit => "AI edit",
        AiTaskKind.GenerateImage => "AI create",
        AiTaskKind.GenerativeFill => "AI fill",
        _ => task.DisplayName()
    };

    private static Icons.Icon OperationIcon(AiTaskKind task) => task switch
    {
        AiTaskKind.GenerateImage => Icons.CreateImage, AiTaskKind.GenerativeFill => Icons.Bucket,
        AiTaskKind.ChangeBackground => Icons.Layers, AiTaskKind.GenerateSvg => Icons.Pen,
        AiTaskKind.Harmonize => Icons.Harmonize, AiTaskKind.GenerativeExpand => Icons.ExpandImage,
        AiTaskKind.RemoveObject => Icons.Eraser, AiTaskKind.DecomposeImage => Icons.Layers,
        _ => Icons.AiEdit
    };

    private void ArrangeAiTools()
    {
        if (arrangingAi || aiToggle == null || toolChrome == null || toolSurface.Child is not ScrollViewer { Content: StackPanel rail }) return;
        arrangingAi = true;
        try
        {
            bool bottom = settings.ToolsPosition == "Bottom";
            bool open = editorInToolbar && session != null && aiToolsOpen && !settings.CanvasOnly;
            bool compact = bottom && !settings.AiToolbarLabels && canvas.Bounds.Width >= 380;
            aiQuick.IsVisible = open && compact;
            toolBridge.IsVisible = !bottom || canvas.Bounds.Width >= 180;
            if (!open || session != parameterOwner) CloseParameters();
            aiParameters.MaxWidth = Math.Max(1, canvas.Bounds.Width - 12);
            aiActionBar.IsVisible = open && !compact && !aiComposer.IsVisible && !aiResultBar.IsVisible;
            aiToolbarOverlay.IsVisible = open && (aiParameters.IsVisible || aiActionBar.IsVisible || aiComposer.IsVisible || aiResultBar.IsVisible);
            aiToolbarOverlay.Margin = new Thickness(6, 6, 6, ToolInset + 8);
            aiToolbarOverlay.MaxWidth = Math.Max(1, canvas.Bounds.Width - 12);
            aiComposer.Width = Math.Clamp(canvas.Bounds.Width - 16, 1, 552);
            aiComposer.MaxHeight = Math.Max(90, canvas.Bounds.Height - ToolInset - 24);
            if (editorInToolbar && aiEngineCombo != null)
            {
                aiEngineCombo.Width = double.NaN;
                aiEngineCombo.MaxWidth = Math.Clamp(aiComposer.Width - 224, 96, 294);
            }
            bool labels = canvas.Bounds.Width >= 720;
            if (showResultLabels != labels)
            {
                showResultLabels = labels;
                if (open && aiResultBar.IsVisible) RefreshToolbarResults(false);
            }
            bool small = canvas.Bounds.Width < 480 || !settings.AiToolbarLabels;
            var resume = open && ToolbarState.AutoCollapsed && ToolbarState.Task != automaticDockTask ? ToolbarState.Task : null;
            if (open && aiActionLayout != (automaticDockTask, compact, small, session!.Tool, ToolbarBusy, resume))
            {
                aiActionLayout = (automaticDockTask, compact, small, session.Tool, ToolbarBusy, resume);
                aiQuick.Children.Clear();
                aiWideActions.Children.Clear();
                var strip = compact ? aiQuick : aiWideActions;
                void Add(string name, Icons.Icon icon, string title, Action<Button> click, bool selected = false)
                {
                    Button button = null!;
                    button = AiToolButton(name, icon, title, () => click(button), small ? null : title);
                    var glyph = Icons.CreateRailIcon(icon, 19);
                    button.Content = small ? glyph : Ui.Row(5, glyph, Ui.Label(Locale.T(title), size: 12));
                    button.Width = small ? 32 : double.NaN;
                    button.Height = 32;
                    button.Padding = new Thickness(small ? 4 : 7, 0);
                    button.IsEnabled = !ToolbarBusy;
                    if (selected) button.Background = Palette.Selected;
                    strip.Children.Add(button);
                }
                Add("AiPrimary", OperationIcon(automaticDockTask), ShortTask(automaticDockTask),
                    _ => ChooseToolbarOperation(automaticDockTask));
                if (resume is { } draft)
                    Add("AiResumeDraft", Icons.Undo, "To prompt", _ => OpenToolbarPrompt(draft));
                Add("AiRegions", Icons.PromptRegion, "Regions", _ => SelectAiRegions(), session.Tool == Tool.PromptRegion);
                if (automaticDockTask != AiTaskKind.GenerateImage)
                {
                    Add("AiRemove", Icons.Eraser, "AI remove", _ => ChooseToolbarOperation(AiTaskKind.RemoveObject), session.Tool == Tool.RemoveObject);
                    Add("AiExpand", Icons.ExpandImage, "AI expand", ExpansionMenu);
                    Add("AiUpscale", Icons.Upscale, "Upscale", _ => ChooseToolbarOperation(AiTaskKind.Upscale));
                }
                Add("AiMoreTools", Icons.MoreActions, "More", b => ShowToolbarMenu(b, false));
            }
            bool showText = !open && bottom && canvas.Bounds.Width >= 550;
            if (toolbarToggleLayout != (open, showText, bottom))
            {
                toolbarToggleLayout = (open, showText, bottom);
                aiTools.Orientation = bottom ? Orientation.Horizontal : Orientation.Vertical;
                toolBridge.Width = bottom ? BridgeSpan : 32;
                toolBridge.Height = bottom ? 32 : BridgeSpan;
                aiToggle.Width = showText ? 54 : 32;
                aiToggle.Height = 32;
                aiToggle.Padding = new Thickness(4, 0);
                var tip = open ? "Collapse AI tools" : "AI tools";
                Locale.Tip(aiToggle, tip);
                AutomationProperties.SetName(aiToggle, Locale.T(tip));
                aiToggle.Content = open ? Icons.Create(bottom ? Icons.ChevronLeft : Icons.ChevronUp, 17)
                    : showText ? Ui.Row(5, Icons.Create(Icons.AiMark, 19), Ui.Label(Locale.T("AI"), weight: FontWeight.SemiBold))
                    : Icons.Create(Icons.AiMark, 19);
            }
            aiTools.Width = aiToggle.Width + (bottom && toolBridge.IsVisible ? BridgeSpan : 0) + (aiQuick.IsVisible ? 34 * aiQuick.Children.Count : 0);
            if (aiActionBar.IsVisible && small)
            {
                var available = canvas.Bounds.Width - aiActionBar.Padding.Left - aiActionBar.Padding.Right - 12;
                foreach (var child in aiWideActions.Children)
                    child.Width = Math.Clamp(Math.Floor(available / aiWideActions.Children.Count) - aiWideActions.Spacing, 22, 32);
            }
            if (bottom) FitBottomTools(rail);
            else
            {
                toolButtons[Tool.RemoveObject].IsVisible = toolButtons[Tool.PromptRegion].IsVisible = !ToolbarAiMode;
            }
            UpdateFitInset();
        }
        finally { arrangingAi = false; }
    }

    // Clip the rail as one continuous surface so the joint stays transparent over any canvas.
    private void UpdateToolBridge()
    {
        var size = toolSurface.Bounds.Size;
        bool horizontal = settings.ToolsPosition == "Bottom";
        if (!toolBridge.IsEffectivelyVisible || toolBridge.TranslatePoint(new Point(toolBridge.Bounds.Width / 2, toolBridge.Bounds.Height / 2), toolSurface) is not { } point)
        {
            if (bridgeLayout != null) toolSurface.Clip = null;
            bridgeLayout = null;
            return;
        }
        var center = horizontal ? point.X : point.Y;
        if (bridgeLayout == (size, center, horizontal)) return;
        bridgeLayout = (size, center, horizontal);
        double length = horizontal ? size.Width : size.Height, breadth = horizontal ? size.Height : size.Width;
        Point P(double x, double y) => horizontal ? new(x, y) : new(y, x);
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            void Edge(double end, double y, double direction)
            {
                var inset = y + 5 * direction;
                path.LineTo(P(center - 11 * direction, y));
                path.CubicBezierTo(P(center - 5 * direction, y), P(center - 6 * direction, inset), P(center - 3 * direction, inset));
                path.LineTo(P(center + 3 * direction, inset));
                path.CubicBezierTo(P(center + 6 * direction, inset), P(center + 5 * direction, y), P(center + 11 * direction, y));
                path.LineTo(P(end, y));
            }
            path.BeginFigure(P(0, 0), true);
            Edge(length, 0, 1);
            path.LineTo(P(length, breadth));
            Edge(0, breadth, -1);
            path.EndFigure(true);
        }
        toolSurface.Clip = geometry;
    }

    private void RefreshToolbarResults(bool inspector)
    {
        aiResultBar.IsVisible = aiPropertyResults.IsVisible = false;
        aiResultBar.Child = aiPropertyResults.Child = null;
        if (session?.AiVariantGroup is not { } group) return;
        var variants = group.AiVariants();
        var state = ToolbarState;
        if (!inspector && (!aiToolsOpen || state.Prompt || state.HideResults && state.Group == group.Id)) return;
        var selected = Math.Max(0, variants.FindIndex(layer => layer.Visible));
        var count = variants.Count;
        if (state.Group != group.Id) { state.Group = group.Id; state.First = 0; }
        state.First = Math.Clamp(state.First, 0, Math.Max(0, count - 3));
        if (selected < state.First || selected >= state.First + 3) state.First = Math.Clamp(selected - 1, 0, Math.Max(0, count - 3));
        var row = Ui.Row(2);
        var nav = inspector ? Ui.Row(1) : row;
        var tiles = new UniformGrid { Columns = 3, Rows = 1 };
        void Select(int index)
        {
            if (session?.AiVariantGroup != group || ToolbarBusy) return;
            state.ContextPaused = true;
            RefreshAiContextBounds();
            session.SelectAiVariant(group, variants[index].Id);
        }
        if (count > 3)
        {
            var prev = AiToolButton("PreviousAiVariant", Icons.ChevronLeft, "Previous variant", () => Select(selected - 1));
            prev.IsEnabled = selected > 0;
            prev.Width = 20;
            prev.Padding = default;
            nav.Children.Add(prev);
        }
        if (!Equals(variantDisplay, DisplayProfile)) { variantPreviews.Clear(); variantDisplay = DisplayProfile; }
        for (int i = state.First; i < Math.Min(count, state.First + 3); i++)
        {
            var index = i;
            var button = Ui.TextButton((index + 1).ToString(), () => Select(index));
            button.Name = "AiVariant" + index;
            if (variants[i].Pixels is { } pixels)
                button.Content = new Border
                {
                    ClipToBounds = true, CornerRadius = new CornerRadius(5),
                    Child = new Image { Source = variantPreviews.GetValue(pixels, p => Ui.ToAvaloniaBitmap(p, 176, DisplayProfile)),
                        Stretch = Stretch.UniformToFill }
                };
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.VerticalContentAlignment = VerticalAlignment.Stretch;
            button.MinWidth = 0;
            button.Height = inspector ? 62 : 36;
            if (inspector) { button.HorizontalAlignment = HorizontalAlignment.Stretch; button.Margin = new Thickness(2, 0); }
            else button.Width = 44;
            button.Background = Brushes.Transparent;
            button.Padding = new Thickness(2);
            button.CornerRadius = new CornerRadius(8);
            button.BorderThickness = new Thickness(1);
            button.BorderBrush = i == selected ? Palette.Foreground : Brushes.Transparent;
            var tooltip = Locale.Message($"Variant {index + 1}");
            if (variants[i].Generation is { } info)
            {
                if (info.Model.Length > 0) tooltip += "\n" + info.Model;
                if (info.Seed is { } seed) tooltip += $"\n{Locale.T("Seed")} · {seed}";
            }
            ToolTip.SetTip(button, tooltip);
            AutomationProperties.SetName(button, Locale.Message($"Variant {index + 1}"));
            if (inspector) tiles.Children.Add(button);
            else row.Children.Add(button);
        }
        if (count > 3)
        {
            var next = AiToolButton("NextAiVariant", Icons.ChevronRight, "Next variant", () => Select(selected + 1));
            next.IsEnabled = selected + 1 < count;
            next.Width = 20;
            next.Padding = default;
            nav.Children.Add(next);
        }
        Button ActionButton(Button button, Icons.Icon icon, string title)
        {
            button.Height = 30;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Width = double.NaN;
            button.MinWidth = 0;
            button.Padding = new Thickness(inspector ? 2 : 6, 0);
            var label = Ui.Label(Locale.T(title), size: 12);
            var glyph = Icons.Create(icon, 15);
            void Fit()
            {
                glyph.IsVisible = !inspector || inspectorHost.Bounds.Width >= 240;
                label.IsVisible = inspector || canvas.Bounds.Width >= 720;
            }
            Fit();
            if (inspector) button.SizeChanged += (_, _) => Fit();
            button.Content = Ui.Row(5, glyph, label);
            return button;
        }
        var compare = ActionButton(CompareVariants(session, group.Id), Icons.LayoutColumns, "Compare");
        Button? repeat = null, back = null;
        if (state.LastRun is { } run && run.Group == group.Id)
        {
            var again = Icons.Packed("rotate-right");
            repeat = ActionButton(AiToolButton("AiRepeat", again, "Create similar", () =>
            {
                if (state.LastRun is { } latest && latest.Group == group.Id) _ = LaunchToolbarAi(latest.Count, latest);
            }), again, "Create similar");
            ToolTip.SetTip(repeat, Locale.T("Generate more variants from the same source and prompt"));
            repeat.Background = Palette.Field;
            if (!aiComposer.IsVisible)
            {
                back = AiToolButton("AiReturn", Icons.Undo, "Back to prompt", () => OpenToolbarPrompt(run.Task));
                if (!inspector) back = ActionButton(back, Icons.Undo, "To prompt");
            }
        }
        var edit = ActionButton(AiToolButton("AiContinue", Icons.AiEdit, "Edit Image", () =>
            OpenToolbarPrompt(AiTaskKind.ImageEdit)), Icons.AiEdit, "Edit");
        var more = AiToolButton("AiResultActions", Icons.MoreActions, "Variant actions", () => { });
        more.Flyout = VariantActions(session, group, variants[selected], inspector);
        Control result;
        if (inspector)
        {
            var title = Ui.Label(Locale.T("Variants"), weight: FontWeight.SemiBold);
            var head = new Grid { ColumnDefinitions = new("*,Auto") };
            head.Children.Add(title);
            AddAt(head, Ui.Row(5, Ui.Label($"{selected + 1} / {count}", Palette.Secondary, 12), nav), 1);
            var actions = new Grid { ColumnDefinitions = new("0.86*,1.14*,Auto") };
            actions.Children.Add(compare);
            AddAt(actions, edit, 1);
            if (repeat == null)
            {
                AddAt(actions, more, 2);
                result = Ui.Column(5, head, tiles, actions);
            }
            else
            {
                var create = new Grid { ColumnDefinitions = new("Auto,*,Auto") };
                if (back != null) create.Children.Add(back);
                AddAt(create, repeat, 1);
                AddAt(create, more, 2);
                result = Ui.Column(5, head, tiles, actions, create);
            }
        }
        else
        {
            var actions = Ui.Row(2, new Border { Width = 1, Height = 20, Background = Palette.Rule, Margin = new Thickness(3,0) }, compare);
            if (repeat != null) actions.Children.Add(repeat);
            if (back != null) actions.Children.Add(back);
            actions.Children.Add(edit);
            actions.Children.Add(more);
            actions.Children.Add(AiToolButton("AiCloseResults", Icons.Close, "Close", () =>
            {
                state.HideResults = true;
                RefreshAiUi();
            }));
            result = new AiPromptToolbar(row, actions);
        }
        result.IsEnabled = !ToolbarBusy;
        var holder = inspector ? aiPropertyResults : aiResultBar;
        holder.Padding = new Thickness(inspector ? 10 : 6);
        holder.Child = result;
        holder.IsVisible = true;
    }

    private MenuFlyout VariantActions(EditorSession owner, Layer group, Layer chosen, bool inspector)
    {
        var menu = AiCommandMenu(inspector ? PlacementMode.BottomEdgeAlignedRight : PlacementMode.TopEdgeAlignedRight);
        menu.VerticalOffset = inspector ? 4 : -4;
        void Add(string name, string title, Icons.Icon icon, bool enabled, Action action)
        {
            var item = new MenuItem { Name = name, Header = Locale.T(title), Icon = Icons.Create(icon, 16),
                IsEnabled = enabled && owner.CanManageVariant(group, chosen) };
            item.Click += (_, _) =>
            {
                if (session == owner && !ToolbarBusy && owner.CanManageVariant(group, chosen)) action();
            };
            menu.Items.Add(item);
        }
        Add("AiExtract", "Extract variant", Icons.Layers, !owner.PositionLocked(chosen), () => owner.ExtractAiVariant(group, chosen));
        Add("AiKeep", "Keep only selected", Icons.Trash, group.AiVariants().Count > 1 && !group.AiVariants().Any(owner.IsLocked),
            () => owner.KeepAiVariant(group, chosen));
        return menu;
    }

    // Retain identifiers, not pixel buffers. Never silently repeat a paid request
    // against a different model, set of references, mask or document.
    private sealed record ToolbarRun(Guid Group, AiTaskKind Task, int Count, string Text, string? Model,
        Guid[] References, PromptRegion[] Regions, WeakReference<SKBitmap>? Selection, long HistoryState, Guid? Artboard, Guid? Source, string Profile);

    private async Task LaunchToolbarAi(int count, ToolbarRun? repeat = null)
    {
        if (session is not { } owner || ToolbarBusy) return;
        var state = ToolbarState;
        var task = repeat?.Task ?? EditorTask;
        if (repeat == null && RegionPrompt.Supports(task))
        {
            // Commit a focused draft before capturing the request, including keyboard launches.
            if (owner.Tool == Tool.PromptRegion) FinishAiRegions();
            else CommitRegionPromptOutside(null);
        }
        var prompt = repeat?.Text ?? (aiFloatingPrompt.IsVisible ? aiFloatingPrompt.Text ?? "" : "");
        if (task == AiTaskKind.RemoveObject && owner.Selection == null)
        {
            ChooseToolbarOperation(task);
            return;
        }
        var profile = System.Text.Json.JsonSerializer.Serialize(new
        {
            Options = AiOptions(task), settings.AiAlignMaskedEdits, settings.AiSelectionContextPercent,
            settings.AiReferenceMegapixels, settings.AiVariantMode
        });
        var model = PanelChoice(task)?.SelectionKey;
        var references = aiReferences.Select(item => item.Key).ToArray();
        var regions = owner.Document.PromptRegions.ToArray();
        if (repeat != null && (owner.AiVariantGroup?.Id != repeat.Group || repeat.Model != model ||
            !repeat.References.SequenceEqual(references) || !repeat.Regions.SequenceEqual(regions) ||
            (repeat.Selection == null ? owner.Selection != null : !repeat.Selection.TryGetTarget(out var saved) || owner.Selection != saved) ||
            owner.IsInteracting || repeat.Artboard != owner.ActiveArtboard?.Id ||
            !owner.History.MatchesAiInputs(repeat.HistoryState, repeat.Group) || repeat.Profile != profile))
        {
            ShowNote("Inputs changed. Review the prompt before running again.");
            OpenToolbarPrompt(task);
            return;
        }
        var revision = owner.Revision;
        var oldGroup = owner.AiVariantGroup?.Id;
        var source = repeat == null ? owner.Document.ActiveLayerId : repeat.Source;
        var mask = owner.Selection == null ? null : new WeakReference<SKBitmap>(owner.Selection);
        await RunAi(task, prompt, useInlinePrompt: true, runCount: count, collectVariants: RegionPrompt.Supports(task),
            appendTo: repeat?.Group, sourceLayer: source);
        if (!sessions.Contains(owner) || owner.Revision == revision || aiTasks.OperationFor(owner)?.Status != AiOperationStatus.Completed) return;
        if (owner.AiVariantGroup is { } group && (group.Id != oldGroup || repeat != null))
        {
            state.HideResults = false;
            state.LastRun = new(group.Id, task, count, prompt, model, references, regions, mask, owner.History.CurrentId, owner.ActiveArtboard?.Id, source, profile);
            if (aiToolsOpen && (settings.AiResultsBelow || !settings.AiKeepPrompt || !dock.Presents(dock.Section("Properties"))))
                state.Prompt = false;
        }
        if (session == owner)
        {
            RefreshAiUi();
            if (ActiveTutorial == null)
            {
                advice.Learn(task switch
                {
                    AiTaskKind.ImageEdit => "edit", AiTaskKind.GenerativeFill => "fill",
                    AiTaskKind.GenerativeExpand => "expand", AiTaskKind.Harmonize => "harmonize",
                    AiTaskKind.RemoveObject => "remove", _ => "ai"
                });
                if (regions.Length > 0) advice.Learn("regions");
                if (references.Length > 0) advice.Learn("sample");
                ScheduleHelp();
            }
        }
    }
}
