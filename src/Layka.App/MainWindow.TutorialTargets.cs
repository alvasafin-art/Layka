using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Layka.App.Controls;
using Layka.App.Onboarding;
using Layka.Editing;
using Layka.Model;
using SkiaSharp;
using static Layka.App.Onboarding.TutorialCatalog;

namespace Layka.App;

public sealed partial class MainWindow
{
    private Control? GuideControl(string name) => this.GetVisualDescendants().OfType<Control>()
        .FirstOrDefault(c => c.Name == name && c.IsEffectivelyVisible);

    private MenuItem? VariantsChoice() =>
        (GuideControl("AiRunVariants") as Button)?.Flyout is MenuFlyout { IsOpen: true } choices
            ? choices.Items.OfType<MenuItem>().FirstOrDefault(m => m.Name == "AiVariants2") : null;

    private void UpdateGuide(TutorialRun run)
    {
        if (run.Complete)
        {
            guideOverlay.ShowAt(null, null, run.Topic.Title, null, complete: true);
            return;
        }
        var editor = run.Editor;
        var step = run.Step;
        var instruction = run.Topic.Steps[step].Text;
        var depth = VisibleDepthEdit;
        var doc = editor.Document;
        var group = run.LayoutGroup;
        var blur = run.Effect(SceneDepthKind.FocusBlur);
        var fog = run.Effect(SceneDepthKind.Fog);
        var print = VisibleMockup?.Draft.Current;
        Control? target = null;
        Rect? area = null;
        bool circle = false;
        void At(Control? control, string? label = null)
        {
            target = control;
            instruction = label ?? instruction;
        }
        void Panel(string title)
        {
            var tab = this.GetVisualDescendants().OfType<Control>().FirstOrDefault(c =>
                c.IsEffectivelyVisible && c.Tag is DockSection section && section.Title == title);
            if (tab != null) At(tab, T($"Откройте «{Locale.T(title)}».", $"Open {Locale.T(title)}."));
            else Menu("_Window", title);
        }
        void ButtonAt(string name, string? label = null)
        {
            var button = GuideControl(name);
            if (button != null) At(button, label);
            else if (!dock.Presents(dock.Section("Properties"))) Panel("Properties");
            else At(null, label);
        }
        void Menu(string top, string command)
        {
            var header = commandMenu.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Header, Locale.T(top)));
            var item = header?.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Header, Locale.T(command)));
            if (header?.IsSubMenuOpen == true && item != null)
                At(item, T($"Выберите «{item.Header}».", $"Choose {item.Header}."));
            else
            {
                var title = Locale.T(top).Replace("_", "");
                At(header, T($"Откройте меню «{title}».", $"Open the {title} menu."));
            }
        }
        void LayerAt(Layer? layer, string? label = null, string? action = null)
        {
            var row = this.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(b => b.IsEffectivelyVisible && b.Tag is Layer source && source.Id == layer?.Id);
            if (row == null)
            {
                if (GuideControl("ExpandLayers") is { } expand) At(expand, T("Разверните слои.", "Expand Layers."));
                else Panel("Layers");
                return;
            }
            var child = action == null ? null : row.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == action && c.IsVisible);
            if (action == "LayerVisibilityAction" && child == null)
                At(row, T("Наведите на строку слоя. Справа появится глаз.", "Hover over the layer to reveal the eye on the right."));
            else At(child ?? row, label);
        }
        void Eye(Layer? layer, string label) => LayerAt(layer, label, "LayerVisibilityAction");
        void CanvasAt(SKRect rect, string? label = null, bool round = false)
        {
            if (canvas.TranslatePoint(default, guideOverlay) is not { } origin) return;
            var offset = origin - default(Point);
            var bounds = new Rect(canvas.ToScreen(new SKPoint(rect.Left, rect.Top)) + offset,
                canvas.ToScreen(new SKPoint(rect.Right, rect.Bottom)) + offset);
            area = bounds.Intersect(new Rect(origin, canvas.Bounds.Size));
            circle = round;
            instruction = label ?? instruction;
            if (area.Value.Width <= 0 || area.Value.Height <= 0)
                instruction = T("Верните изображение в поле зрения, уменьшив масштаб.", "Zoom out to bring the target back into view.");
        }
        void ToolAt(Tool tool, string label)
        {
            var button = RailButton(tool);
            At(button, label);
        }
        void Ai(string name, string? label = null)
        {
            if (!aiToolsOpen) At(aiToggle, T("Откройте инструменты ИИ.", "Open AI tools."));
            else if (GuideControl(name) is { } control) At(control, label);
            else if (GuideControl("AiCloseResults") is { } close) At(close, T("Закройте просмотр вариантов.", "Close the variant preview."));
            else if (GuideControl("CloseAiPrompt") is { } hide) At(hide, T("Закройте поле запроса.", "Close the prompt."));
            else At(aiToggle, label);
        }
        void MoreAi(string command)
        {
            if (lessonFlyout is { IsOpen: true } menu &&
                menu.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Header, Locale.T(command))) is { } item)
                At(item, T($"Выберите «{item.Header}».", $"Choose {item.Header}."));
            else Ai("AiMoreTools", T("Нажмите «…» на панели ИИ.", "Click … on the AI toolbar."));
        }
        void Compare() => ButtonAt("CompareAiVariants", T("Удерживайте «Сравнить», чтобы увидеть исходник.", "Hold Compare to view the original."));
        void ApplyEffect() => ButtonAt("DepthApply", T("Нажмите «Применить».", "Click Apply."));
        void PhotoRegions()
        {
            int index = step - 1;
            var zones = doc.PromptRegions;
            if (canvasRegionEditor != null || dockRegionEditor != null)
            {
                var prompt = LessonEdits.Boxes[index].Prompt;
                At(canvasRegionEditor?.Input ?? dockRegionEditor?.Input,
                    T($"Запрос для этой рамки — «{prompt}». Нажмите Enter.", $"The box prompt is «{prompt}». Press Enter."));
            }
            else if (zones.Count > index && !run.Matches(zones[index].Bounds, LessonEdits.Boxes[index].Bounds))
                CanvasAt(LessonEdits.Boxes[index].Bounds, T("Подгоните рамку к подсвеченной области за угловые маркеры.", "Drag the handles to match the highlighted area."));
            else if (zones.Count > index)
                ButtonAt("RegionPrompt" + step, T($"Укажите «{LessonEdits.Boxes[index].Prompt}».", $"Enter «{LessonEdits.Boxes[index].Prompt}»."));
            else if (editor.Tool != Tool.PromptRegion) Ai("AiPromptBoxes", T("Вернитесь к инструменту «Области».", "Return to Regions."));
            else CanvasAt(LessonEdits.Boxes[index].Bounds);
        }
        void PixelComparison()
        {
            if (!run.Switched)
                ButtonAt("AiVariant1", T("Выберите второй вариант. В этом примере сдвиг цвета и потеря деталей без Pixel Perfect усилены для наглядности.", "Select the second variant. Colour drift and detail loss without Pixel Perfect are exaggerated for this demo."));
            else if (run.Id == "02б" && canvas.Zoom <= run.Zoom)
                CanvasAt(new SKRect(62, 282, 248, 433), T("Зажмите Ctrl и прокрутите колёсико над краем лампы. Рассмотрите фактуру стены.", "Hold Ctrl and scroll over the lamp edge. Inspect the wall texture."));
            else ButtonAt("AiVariant0", T("Верните первый вариант. Pixel Perfect сохраняет исходные детали вне правки.", "Return to the first variant. Pixel Perfect preserves unchanged details."));
        }
        switch (run.Id, step)
        {
            case ("11", _) when depth != null && depth.Draft.Controls.Light == null:
                At(null, T("Закройте текущий фильтр и добавьте свет в сцену.", "Close this filter and add a scene light.")); break;
            case ("11", _) when depth == null:
                Menu("F_ilter", "Add Scene Light…"); break;
            case ("11", 0): At(null, T("Готовим свет…", "Preparing the light…")); break;
            case ("11", 1):
                var point = canvas.DirectionMarkerPosition(depth!.Draft.Controls.Light!.Direction);
                float h = (float)(22 / canvas.UnitsPerPixel);
                CanvasAt(new SKRect(point.X-h,point.Y-h,point.X+h,point.Y+h), round:true); break;
            case ("11", 2): ButtonAt("SceneLightIntensity"); break;
            case ("11", 3):
                if (!run.Compared || depth!.Before)
                    ButtonAt("DepthBefore", depth!.Before ? T("Отпустите кнопку, чтобы вернуть свет.", "Release to restore the light.") :
                        T("Удерживайте кнопку, чтобы увидеть исходное освещение.", "Hold to see the original lighting."));
                else ApplyEffect();
                break;
            case ("04", _) when print == null: Menu("_Layer", "Smart Mockup…"); break;
            case ("04", 0): At(null, T("Строим поверхность ткани…", "Fitting the fabric surface…")); break;
            case ("04", 1): ButtonAt("MockupPhotoSize"); break;
            case ("04", 2): ButtonAt("MockupLighting"); break;
            case ("04", 3):
                if (!run.SawTexture) ButtonAt("MockupSurfaceTexture", T("Измените вклад фактуры ткани.", "Adjust the fabric texture."));
                else ButtonAt("MockupApply", T("Примените смарт-мокап.", "Apply the smart mockup."));
                break;
            case ("03", 0 or 1):
                if (depth == null) Menu("F_ilter", "Focus Blur by Depth…");
                else if (depth.Pointer != SceneDepthPointer.Pick) ButtonAt("DepthPick", T("Включите выбор точки фокуса.", "Enable Pick focus point."));
                else CanvasAt(step == 0 ? new SKRect(500, 170, 685, 284) : new SKRect(365, 390, 506, 542));
                break;
            case ("03", 2):
                if (depth != null) ApplyEffect();
                else if (blur == null) Menu("F_ilter", "Focus Blur by Depth…");
                else if (blur.Visible) Eye(blur, T("Нажмите глаз, чтобы скрыть размытие.", "Click the eye to hide the blur."));
                else Menu("F_ilter", "Distance Fog…");
                break;
            case ("03", 3) when depth == null: Menu("F_ilter", "Distance Fog…"); break;
            case ("03", 3): ButtonAt("DepthDensity"); break;
            case ("03", 4):
                if (depth != null) ApplyEffect();
                else if (fog == null) Menu("F_ilter", "Distance Fog…");
                else Eye(fog, fog.Visible ? T("Скройте туман для сравнения.", "Hide the fog to compare.") : T("Включите туман снова.", "Show the fog again."));
                break;
            case ("02а" or "08", 0):
                if (editor.Tool != Tool.Marquee || editor.MarqueeKind != MarqueeKind.Rectangle)
                    ToolAt(Tool.Marquee, T("Выберите инструмент «Прямоугольное выделение».", "Choose the Rectangular Marquee tool."));
                else CanvasAt(run.Id == "08" ? LessonEdits.Hiker : LessonEdits.Vase);
                break;
            case ("02а", 1): case ("02б" or "09", 0): Ai("AiPrimary"); break;
            case ("02а", 2 or 3):
                if (VariantsChoice() is { } choice) At(choice,T("Выберите «2 варианта».", "Choose 2 variants."));
                else Ai("AiRunVariants", T("Нажмите стрелку у кнопки «Заполнить».", "Click the arrow beside Fill."));
                break;
            case ("02а", 4):
                if (!run.Switched) ButtonAt("AiVariant1", T("Посмотрите второй вариант вазы.", "View the second vase."));
                else Compare();
                break;
            case ("02в", 0): Ai("AiRegions"); break;
            case ("02в", 1 or 2): PhotoRegions(); break;
            case ("02в", 3) when editor.Tool == Tool.PromptRegion:
                Ai("AiPromptBoxes", T("Завершите разметку повторным нажатием.", "Click Regions again to finish drawing.")); break;
            case ("02б", 1): case ("02в", 3) when !run.Aligned:
                Ai("AiPixelAlignment", T("Включите Pixel Perfect, чтобы сохранить окружение.", "Enable Pixel Perfect to preserve the surroundings.")); break;
            case ("02б", 2): case ("09", 2): case ("02в", 3):
                Ai("AiRun", T("Нажмите «Изменить».", "Click Edit.")); break;
            case ("02в", 4): ButtonAt("ToggleAllPromptRegions"); break;
            case ("02в", 5): case ("02б", 3): PixelComparison(); break;
            case ("08", 1):
                if (editor.AiVariantGroup == null) Ai("AiRemove", T(
                    "Нажмите «Удалить».\n\nМожно и без выделения. Сразу выберите «Удалить» на панели ИИ и закрасьте объект кистью.",
                    "Click Remove.\n\nYou can also skip the selection. Choose Remove on the AI toolbar and brush over the object."));
                else Compare();
                break;
            case ("08", 2):
                if (editor.Selection != null) Menu("_Select", "Deselect");
                else if (lessonFlyout is { IsOpen: true } menu && menu.Items.OfType<MenuItem>().LastOrDefault() is { } advanced)
                {
                    if (!advanced.IsSubMenuOpen) At(advanced, T("Откройте дополнительные настройки.", "Open Advanced settings."));
                    else At(advanced.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Header, "16 ∶ 9")), T("Выберите 16∶9.", "Choose 16∶9."));
                }
                else Ai("AiExpand", T("Откройте меню расширения кадра.", "Open the expansion menu."));
                break;
            case ("08", 3): ButtonAt("ApplyCrop", T("Нажмите «Применить», чтобы достроить края кадра.", "Click Apply to generate the extended edges.")); break;
            case ("09", 1): Ai("AiAddReference"); break;
            case ("09", 3): Compare(); break;
            case ("09", 4):
                if (GuideControl("RemoveAiReference") is { } remove) At(remove, T("Уберите образец крестиком.", "Remove the reference."));
                else Ai(GuideControl("AiReturn") != null ? "AiReturn" : "AiContinue", T("Вернитесь к запросу.", "Return to the prompt."));
                break;
            case ("10", 0): case ("07", 0): LayerAt(doc.Layers.Last()); break;
            case ("10", 1): MoreAi("Harmonize"); break;
            case ("10", 2): Eye(run.Shadow, run.Hidden ? T("Включите тень снова.", "Show the shadow again.") : instruction); break;
            case ("07", 1): MoreAi("Remove background"); break;
            case ("06", 0): LayerAt(doc.Layers.Last(), instruction, "LayerMaskThumbnail"); break;
            case ("06", 1 or 3):
                if (editor.Tool != Tool.Brush) ToolAt(Tool.Brush, T("Выберите инструмент «Кисть».", "Choose the Brush tool."));
                else CanvasAt(new SKRect(338,488,492,640));
                break;
            case ("06", 2): ButtonAt("SwapPaintColors"); break;
            case ("05", 0):
                if (editor.Tool != Tool.Move) ToolAt(Tool.Move, T("Выберите инструмент перемещения.", "Choose Move."));
                else if (!canvas.AutoSelect) ButtonAt("MoveAutoSelect", T("Включите «Автовыбор», чтобы выбирать слои на постере.", "Turn on Auto Select to pick layers on the poster."));
                else if (!run.Selected("FRUIT MARKET") && run.Heading is { } heading) CanvasAt(heading.Bounds);
                else if (run.Find("CITY GARDEN") is { } place) CanvasAt(place.Bounds,T("Удерживая Shift, выберите «CITY GARDEN».", "Hold Shift and select «CITY GARDEN»."));
                break;
            case ("05", 1):
                if (GuideControl("ApplyAutoLayout") is { } apply) At(apply, T("Примените предложенную компоновку.", "Apply the suggested layout."));
                else ButtonAt("CreateAutoLayout");
                break;
            case ("05", 2): LayerAt(run.Find("16 AUGUST")); break;
            case ("05", 3):
                if (editor.Tool != Tool.Text) ToolAt(Tool.Text, T("Выберите инструмент «Текст».", "Choose the Text tool."));
                else if (run.Heading is { } title) CanvasAt(title.Bounds, editor.IsEditingText
                    ? T("В конце нажмите Enter, допишите «SUMMER» и завершите ввод Ctrl+Enter.", "Press Enter at the end, add «SUMMER» and finish with Ctrl+Enter.")
                    : T("Щёлкните по «FRUIT MARKET».", "Click «FRUIT MARKET»."));
                break;
            case ("05", 4):
                if (editor.Tool != Tool.Move) ToolAt(Tool.Move, T("Вернитесь к инструменту перемещения.", "Return to Move."));
                else if (editor.ActiveLayer != group) LayerAt(group, T("Выберите всю группу в слоях.", "Select the group in Layers."));
                else ButtonAt("SaveLayoutToLibrary");
                break;
            case ("05", 5): Panel("Resources"); break;
            case ("05", 6 or 7):
                if (!dock.Presents(dock.Section("Resources"))) Panel("Resources");
                else ButtonAt(step == 6 ? "LibraryPosterBlock" : "LibraryResource");
                break;
            case ("05", 8 or 9):
                if (run.Find("Apple") is { } apple)
                {
                    var b = apple.Bounds;
                    if (editor.Tool != Tool.Move) ToolAt(Tool.Move, T("Выберите инструмент перемещения.", "Choose Move."));
                    else if (editor.ActiveLayer != apple) LayerAt(apple, T("Выберите слой яблока.", "Select the apple layer."));
                    else if (step == 8 && !canvas.ShowTransformControls) ButtonAt("MoveTransformControls", T("Включите рамку трансформации.", "Show transform controls."));
                    else if (step == 8 || b.Width > doc.Width * .62)
                        CanvasAt(new SKRect(b.Right-30,b.Bottom-30,b.Right+30,b.Bottom+30),
                            b.Width > doc.Width * .62 ? T("Уменьшите яблоко примерно до половины ширины постера.", "Shrink the apple to about half the poster width.") : null);
                    else CanvasAt(b);
                }
                break;
        }
        guideOverlay.ShowAt(target, area, instruction, run.Feedback, circle);
    }
}
