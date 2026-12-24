using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Onboarding;
using Layka.Editing;
using Layka.Model;
using Layka.Rendering;
using static Layka.App.Onboarding.TutorialCatalog;

namespace Layka.App;

public sealed partial class MainWindow
{
    private readonly TutorialGuide help = new() { Name = "ContextHelp" };
    private AdviceSession advice = null!;
    private readonly DispatcherTimer helpPulse = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private IDisposable? pendingHelp;
    private long helpUntil;
    private bool pointing;
    private bool helpOptional;
    private string? lastProblem;
    private Func<bool>? helpValid;
    private bool CanAdvise => session != null && ActiveTutorial == null && !LessonSession.Find(session, out _)
        && IsActive && IsEnabled && !IsDragging && !pointing && !settings.CanvasOnly && !session.IsEditingText &&
        (FocusManager?.GetFocusedElement() is not TextBox || aiFloatingPrompt.IsFocused && string.IsNullOrEmpty(aiFloatingPrompt.Text));

    private Control? SelectedRow() => layers.GetVisualDescendants().OfType<Border>()
        .FirstOrDefault(b => b.Tag is Layer l && l.Id == session?.ActiveLayer?.Id && OnScreen(b));

    private bool DocumentHelp(string text, string action, Action run, Func<bool>? applicable = null)
    {
        if (session is not { ActiveLayer: { } layer } owner || ActiveTutorial != null ||
            LessonSession.Find(owner, out _) || !IsActive || !IsEnabled) return false;
        var revision = owner.Revision;
        var selection = owner.Selection;
        bool Current() => session == owner && owner.ActiveLayer == layer && owner.Revision == revision &&
            owner.Selection == selection && (applicable?.Invoke() ?? true);
        PresentHelp(SelectedRow() ?? documentBar, T("Активный слой","Active layer"), text, action, () =>
        {
            if (Current() && !IsDragging && !owner.IsInteracting) run();
        }, false, Current);
        return true;
    }

    private bool ExplainEmptyCopy() => DocumentHelp(
        T("В выделенной области слоя нет изображения. Можно скопировать видимое содержимое всех слоёв.",
            "This layer is empty here. You can copy the visible contents of all layers."),
        Locale.T("Copy Merged"), () => _ = Copy(true));

    internal bool ExplainPaintProblem(string message)
    {
        if (session is not { ActiveLayer: { } layer } editor) return false;
        if (message == "Unlock the layer's pixels before painting." && editor.PixelsLocked(layer))
        {
            var locked = layer;
            while (editor.Document.ParentOf(locked.Id) is { } parent && editor.PixelsLocked(parent)) locked = parent;
            return DocumentHelp(locked == layer
                ? T("Пиксели этого слоя защищены от изменений.","The pixels on this layer are locked.")
                : T($"Рисование заблокировано в группе «{locked.Name}».",$"Painting is locked in the group “{locked.Name}”."),
                T("Разблокировать пиксели","Unlock pixels"),
                () => editor.SetLayerLocks(locked, locked.Locks & ~LayerLocks.Pixels), () => editor.PixelsLocked(layer));
        }
        if (message.StartsWith("This is live text.", StringComparison.Ordinal) || message.StartsWith("Open the smart object's contents", StringComparison.Ordinal))
            return DocumentHelp(T("Для кисти нужен растровый слой. Исходный объект останется редактируемым.",
                "Paint on a new pixel layer to keep the original editable."),Locale.T("Create layer above"), () => editor.AddBlankLayer());
        if (message == "Healing brushes work on pixels, not masks." && editor.IsEditingMask && layer.Pixels != null)
            return DocumentHelp(T("Сейчас выбрана маска. Для восстановления выберите изображение.","The mask is active. Select the image to use the healing brush."),
                T("Выбрать изображение","Select image"), () => editor.EditingMask = false, () => editor.IsEditingMask);
        if (message == "The active selection limits painting." && editor.Selection != null)
            return DocumentHelp(T("Кисть работает только внутри выделения.","The brush only affects the selection."),Locale.T("Deselect"), () => editor.Deselect());
        return false;
    }

    internal void ResetAdviceSession() => advice = new(settings);

    private void InstallHelp(Grid root)
    {
        advice = new(settings);
        Grid.SetRowSpan(help, 4);
        root.Children.Add(help);
        bool Inside(object? source) => source is Visual v && (v == help || help.IsVisualAncestorOf(v));
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (Inside(e.Source)) return;
            if (ActiveTutorial == null && session != null && e.Source is Visual source && settings.ShowToolTipsOnFirstUse)
            {
                var name = source.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.Name)
                    .FirstOrDefault(n => n is "SceneLightIntensity" or "DepthPick" or "DepthDensity" or "MockupPhotoSize" or
                        "MockupSurfaceTexture" or "CreateAutoLayout" or "AiRegions" or "AiPromptBoxes" or
                        "CompareAiVariants" or "AiAddReference" or "ToggleAllPromptRegions" or "AiMoreTools");
                var learned = name switch
                {
                    "SceneLightIntensity" => "light", "DepthPick" => "focus", "DepthDensity" => "fog",
                    "MockupPhotoSize" => "mockup", "MockupSurfaceTexture" => "texture",
                    "CreateAutoLayout" => "layout", "AiRegions" or "AiPromptBoxes" => "regions",
                    "CompareAiVariants" => "compare", "AiAddReference" => "sample",
                    "ToggleAllPromptRegions" => "boxes", "AiMoreTools" => "ai", _ => null
                };
                if (learned != null) advice.Learn(learned);
            }
            pointing = true;
            if (!helpOptional) DismissHelp();
        }, RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            pointing = false;
            advice.Input(Environment.TickCount64);
            // A pause between clicks on the artwork is not a request for a
            // tour. Leave any open card alone, but keep the next click clear.
            if (!aiToolsOpen && e.Source is Visual source && (source == canvas || canvas.IsVisualAncestorOf(source)))
            {
                pendingHelp?.Dispose();
                pendingHelp = null;
            }
            else if (!Inside(e.Source)) ScheduleHelp();
        }, RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            advice.Input(Environment.TickCount64);
            if (Inside(e.Source) && e.Key != Key.Escape) return;
            if (help.IsVisible && e.Key == Key.Escape) e.Handled = true;
            if (!helpOptional || e.Key == Key.Escape) DismissHelp();
        }, RoutingStrategies.Tunnel, true);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key != Key.Escape && !Inside(e.Source) && FocusManager?.GetFocusedElement() is not TextBox) ScheduleHelp();
        }, RoutingStrategies.Tunnel, true);
        Deactivated += (_, _) => { pointing = false; DismissHelp(); };
        Closed += (_, _) => DismissHelp();
        helpPulse.Tick += (_, _) =>
        {
            var anchor = help.Target;
            if (!IsActive || !IsEnabled || ActiveTutorial != null || IsDragging && !helpOptional || helpOptional && !settings.ShowToolTipsOnFirstUse || !OnScreen(anchor) || helpValid?.Invoke() == false)
            {
                DismissHelp();
                return;
            }
            if (help.IsPointerOver || help.IsKeyboardFocusWithin) helpUntil = Environment.TickCount64 + 4500;
            if (!helpOptional && Environment.TickCount64 >= helpUntil) { DismissHelp(); return; }
            if (settings.AnimateToolTips) help.Pulse();
            help.ShowAt(anchor, null, help.Instruction, null);
        };
    }

    private bool OnScreen(Control? anchor) => anchor is { IsEffectivelyVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 }
        && anchor.TranslatePoint(new Point(anchor.Bounds.Width / 2, anchor.Bounds.Height / 2), this) is { } p && new Rect(Bounds.Size).Contains(p);

    private void DismissHelp()
    {
        pendingHelp?.Dispose();
        pendingHelp = null;
        helpPulse.Stop();
        helpValid = null;
        helpOptional = false;
        help.Release();
    }

    private void ScheduleHelp()
    {
        if (session == null || ActiveTutorial != null || help.IsVisible ||
            !settings.ShowToolTipsOnFirstUse && !aiToolsOpen && VisibleDepthEdit == null && VisibleMockup == null && VisibleCamera == null && VisibleSceneModel == null) return;
        // The user can start editing during the delay, including with a pen
        // or a keyboard shortcut. Do not open a stale guide over the stroke.
        var owner = session;
        var tool = owner.Tool;
        var revision = owner.Revision;
        pendingHelp?.Dispose();
        pendingHelp = DispatcherTimer.RunOnce(() =>
        {
            pendingHelp = null;
            if (session == owner && owner.Tool == tool && owner.Revision == revision &&
                CanAdvise && !ToolbarBusy) SuggestHelp();
        }, TimeSpan.FromMilliseconds(750));
    }

    private void PresentHelp(Control anchor, string title, string text, string? label, Action? action, bool optional, Func<bool>? valid = null)
    {
        DismissHelp();
        var close = Ui.IconButton(Icons.Close, T("Закрыть","Close"), DismissHelp, 13);
        close.Name = "CloseHelp";
        close.MinHeight = close.MinWidth = 0;
        close.Height = close.Width = 24;
        close.Padding = default;
        var footer = Ui.Row(6);
        if (action != null && label != null)
        {
            var go = Ui.TextButton(label, () => { DismissHelp(); action(); }, !optional, translate:false);
            go.Name = "HelpAction";
            if (optional) go.Background = Palette.Hover;
            footer.Children.Add(go);
        }
        if (optional)
        {
            var off = Ui.TextButton(T("Отключить советы","Turn off tips"), () =>
            {
                settings.ShowToolTipsOnFirstUse = false;
                settings.Save();
                DismissHelp();
            }, translate:false);
            off.Name = "DisableTips";
            off.Classes.Add("flat");
            footer.Children.Add(off);
        }
        helpOptional = optional;
        help.Configure(settings, title, close, footer.Children.Count == 0 ? null : footer);
        help.ShowAt(anchor, null, text, null);
        Dispatcher.UIThread.Post(() =>
        {
            if (help.IsVisible && help.Target == anchor && OnScreen(anchor))
                help.ShowAt(anchor, null, text, null);
        }, DispatcherPriority.Loaded);
        helpValid = valid;
        helpUntil = Environment.TickCount64 + 12000;
        helpPulse.Start();
    }

    private IEnumerable<(string Id, Control? Anchor)> Opportunities(EditorSession editor)
    {
        if (VisibleDepthEdit is { } depth)
        {
            switch (depth.Draft.Kind)
            {
                case SceneDepthKind.SceneLight:
                    yield return ("light", GuideControl("SceneLightIntensity"));
                    yield return ("lights", GuideControl("SceneLightAdd")); break;
                case SceneDepthKind.FocusBlur: yield return ("focus", GuideControl("DepthPick")); break;
                case SceneDepthKind.Fog: yield return ("fog", GuideControl("DepthDensity")); break;
            }
            yield break;
        }
        if (VisibleMockup != null)
        {
            yield return ("mockup", GuideControl("MockupPhotoSize"));
            yield return ("texture", GuideControl("MockupSurfaceTexture"));
            yield break;
        }
        if (canvas.ExpansionMode) { yield return ("expand", GuideControl("ApplyCrop")); yield break; }
        if (editor.AiVariantGroup is { } group)
        {
            if (group.Children.Count > 1) yield return ("variants", GuideControl("AiVariant1"));
            yield return ("compare", GuideControl("CompareAiVariants"));
        }
        if (editor.Tool == Tool.PromptRegion || editor.Document.PromptRegions.Count > 0)
        {
            yield return ("boxes", GuideControl("ToggleAllPromptRegions"));
            yield return ("regions", aiBoxButton);
        }
        if (aiToolsOpen && aiComposer.IsVisible)
        {
            if (EditorTask == AiTaskKind.ImageEdit)
            {
                yield return ("pixel", aiPixelAlignment);
            }
            if (EditorTask is AiTaskKind.GenerateImage or AiTaskKind.ImageEdit)
            {
                yield return (EditorTask == AiTaskKind.GenerateImage ? "create-panel" : "edit-panel", aiOperationChoice);
                yield return ("advanced-panel", aiAdvanced);
                if (EditorTask == AiTaskKind.ImageEdit)
                {
                    if (editor.Selection == null) yield return ("edit", aiOperationChoice);
                    yield return ("regions", aiBoxButton);
                }
            }
            if (EditorTask == AiTaskKind.GenerativeFill)
            {
                yield return ("fill", aiOperationChoice);
                if (settings.AiShowContextBounds && editor.Selection != null) yield return ("context", aiAdvanced);
            }
            if (aiReferences.Count == 0) yield return ("sample", aiHeaderReference);
            yield break;
        }
        if (editor.ActiveLayer is { } layer)
        {
            if (editor.IsEditingMask || layer.IsSmartObject)
            {
                var row = layers.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Tag is Layer l && l.Id == layer.Id);
                if (editor.IsEditingMask) yield return ("mask", row?.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "LayerMaskThumbnail"));
                if (layer.IsSmartObject) yield return ("smart", row);
            }
            if (editor.Document.SelectedLayerIds.Count > 1) yield return ("layout", GuideControl("CreateAutoLayout"));
            if (layer.AutoLayout != null) yield return ("gap", GuideControl("AutoLayoutDirection"));
        }
        if (!aiToolsOpen)
        {
            yield return ("tools", settings.ToolsPosition == "Bottom" ? toolSurface : RailButton(Tool.Move));
            yield return ("options", optionsHost);
            yield return ("layers", layers);
            yield return ("properties", propertiesView);
            yield return ("history", history);
            yield return ("ai-toggle", aiToggle);
        }
        else
        {
            yield return ("ai", GuideControl("AiMoreTools"));
            if (editor.Document.Layers.Count > 1 && editor.ActiveLayer != editor.Document.Layers.FirstOrDefault())
                yield return ("harmonize", GuideControl("AiMoreTools"));
            if (editor.Tool == Tool.RemoveObject) yield return ("remove", GuideControl("AiRemove"));
            yield return ("regions", GuideControl("AiRegions"));
        }
        if (GuideControl("SearchLibrary") is { } search)
        {
            yield return ("library", search);
            yield return ("reuse", GuideControl("LibraryResource"));
        }
        if (sessions.Count > 1) yield return ("tabs", tabs.Children.LastOrDefault());
    }

    internal void SuggestHelp()
    {
        if (session == null || session.IsStroking || ActiveTutorial != null || LessonSession.Find(session, out _) || help.IsVisible) return;
        if (VisibleDepthEdit != null || VisibleMockup != null || VisibleCamera != null || VisibleSceneModel != null)
        {
            var install = GuideControl(VisibleDepthEdit != null ? "DepthModelSettings" : VisibleMockup != null ? "MockupDepthModelSettings" :
                VisibleCamera != null ? "CameraDepthModelSettings" : "SceneModelDepthSettings");
            if (install != null && OnScreen(install))
            {
                if (lastProblem != install.Name)
                {
                    lastProblem = install.Name;
                    var busy = Dialogs.SettingsTransfer.IsBusy;
                    PresentHelp(install, T("Локальная модель","Local model"), busy
                        ? T("Установка уже идёт. Ход загрузки виден в строке состояния.","An installation is in progress. Follow it in the status bar.")
                        : T("Для анализа снимка нужны файлы модели. Нажмите подсвеченную кнопку, чтобы проверить размер и установить их.",
                            "Analysis needs local model files. Use the highlighted button to review the size and install them."),
                        null,null,false, () => busy == Dialogs.SettingsTransfer.IsBusy);
                }
                return;
            }
        }
        if (aiToolsOpen && aiComposer.IsVisible && TryGuideOperation()) return;
        lastProblem = null;
        if (!settings.ShowToolTipsOnFirstUse) return;
        foreach (var (id, anchor) in Opportunities(session))
        {
            if (anchor == null || !anchor.IsEffectivelyEnabled || !OnScreen(anchor)) continue;
            var tip = Advice.Get(id);
            if (!advice.CanOffer(tip)) continue;
            var lesson = All.FirstOrDefault(t => t.Id == tip.Lesson && t.Ready);
            var text = id == "pixel" && settings.AiAlignMaskedEdits
                ? T("Pixel Perfect уже включён. Опишите, что заменить. Layka сохранит исходные детали вокруг правки даже без выделения.",
                    "Pixel Perfect is on. Describe what to replace. Layka preserves surrounding details even without a selection.")
                : tip.Text;
            if (id is "tools" or "options" or "layers" or "properties" or "history" or "create-panel" or "edit-panel")
            {
                PresentHelp(anchor, tip.Title, text, T("Далее","Next"), SuggestHelp, true);
                advice.Shown(tip);
                return;
            }
            if (id == "pixel" && !advice.Learned(Advice.Get("edit-panel")))
                text += T(" Внизу выберите модель и запустите правку. Параметры модели открываются вверху панели.",
                    " Pick a model and run the edit below. Open model settings at the top of this panel.");
            PresentHelp(anchor, tip.Title, text, T("Пройти урок","Start lesson"),
                lesson == null || tutorial != null || session.IsInTransaction ? null : () => BeginTutorial(new(lesson, false, true)), true);
            advice.Shown(tip);
            return;
        }
    }
}
