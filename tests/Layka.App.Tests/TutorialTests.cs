using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Layka.App.Controls;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Layka.AI;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.App.Onboarding;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using SkiaSharp;

namespace Layka.App.Tests;

public class TutorialTests
{
    private static Button ButtonNamed(Window window, string name) =>
        window.GetVisualDescendants().OfType<Button>().First(b => b.Name == name);

    private static void Click(Window window, string name)
    {
        var button = ButtonNamed(window, name);
        Assert.True(button.IsEnabled, name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Routes_catalog_and_lesson_return_to_the_untouched_document()
    {
        var old = Locale.Language;
        Locale.Language = "ru";
        var window = new MainWindow { Width = 1280, Height = 840 };
        window.Show();
        try
        {
            var source = EditorSession.NewCanvas(500, 300, SKColors.Tomato);
            window.AddSession(source);
            source.SelectRect(new(30, 30, 65, 120));
            window.SelectTool(Tool.Lasso);
            var selection = source.Selection;
            var route = new RouteWindow(false);
            var task = route.ShowDialog<string?>(window);
            Dispatcher.UIThread.RunJobs();
            Assert.True(Screenshots.Save(route, "tutorial-route"));
            Click(route, "RouteCourse");
            Assert.Equal("course", await task);
            var opened = window.ShowTutorial();
            Dispatcher.UIThread.RunJobs();
            var catalogue = Assert.Single(window.OwnedWindows.OfType<CatalogWindow>());
            Assert.True(Screenshots.Save(catalogue, "tutorial-catalog"));
            Click(catalogue, "StartCourse");
            await opened;
            Dispatcher.UIThread.RunJobs();
            Assert.True(LessonSession.Find(window.Session, out _));
            Assert.True(Screenshots.Save(window, "guide-course-start"));
            Assert.Equal("11", window.ActiveTutorial!.Id);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => b.Name is "TutorialNext" or "TutorialAssist");
            Click(window, "TutorialExit");
            Assert.Same(source, window.Session);
            Assert.Same(selection, source.Selection);
            Assert.Equal(Tool.Lasso, source.Tool);
        }
        finally { Close(window); Locale.Language = old; }
    }


    private static void Pump(MainWindow w)
    {
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        w.CheckTutorial();
        w.UpdateLayout();
    }

    private static async Task WaitFor(MainWindow w, Func<bool> satisfied)
    {
        for (int i = 0; i < 100; i++)
        {
            Pump(w);
            if (satisfied()) return;
            await Task.Delay(60, TestContext.Current.CancellationToken);
        }
        Assert.Fail($"{w.ActiveTutorial?.Id}/{w.ActiveTutorial?.Step}: {w.Guide.Instruction} {w.ActiveTutorial?.Feedback}, {w.Guide.Target?.Name}");
    }

    private static void Command(MainWindow w, string title, string item)
    {
        Pump(w);
        var header = Assert.IsType<MenuItem>(w.Guide.Target);
        Assert.Equal(Locale.T(title), header.Header);
        header.IsSubMenuOpen = true;
        Pump(w);
        var entry = Assert.IsType<MenuItem>(w.Guide.Target);
        Assert.Equal(Locale.T(item), entry.Header);
        Assert.True(entry.IsEnabled);
        if (item == "Add Scene Light…") Assert.True(Screenshots.Save(w, "guide-menu-" + Locale.Language));
        entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        header.IsSubMenuOpen = false;
        w.GetVisualDescendants().OfType<Menu>().First(m => m.Name == "EditorMenu").Close();
        Pump(w);
    }

    private static void Compare(MainWindow w)
    {
        Pump(w);
        var compare = Assert.IsType<Button>(w.Guide.Target);
        Assert.Equal("CompareAiVariants", compare.Name);
        var p = compare.TranslatePoint(new Point(compare.Bounds.Width/2,compare.Bounds.Height/2), w)!.Value;
        w.MouseDown(p, MouseButton.Left);
        w.MouseUp(p, MouseButton.Left);
        Pump(w);
    }

    private static void Drag(MainWindow w, SKPoint a, SKPoint b)
    {
        Point Screen(SKPoint p) => w.Canvas.TranslatePoint(w.Canvas.ToScreen(p), w)!.Value;
        var end = Screen(b);
        w.MouseDown(Screen(a), MouseButton.Left);
        w.MouseMove(end, RawInputModifiers.LeftMouseButton);
        w.MouseUp(end, MouseButton.Left);
        Pump(w);
    }

    private static void Start(MainWindow w, string id)
    {
        var topic = TutorialCatalog.All.Single(t => t.Id == id);
        Assert.True(topic.Ready);
        w.BeginTutorial(new(topic, false, false));
        Pump(w);
        Assert.Equal(id, w.ActiveTutorial?.Id);
        Assert.True(LessonSession.Find(w.Session, out _));
        Assert.True(w.Guide.IsVisible);
        if (id == "05") Assert.Contains(w.Guide.GetVisualDescendants().OfType<Border>(), b=>b.Name=="TutorialHalo" && b.IsVisible);
        else Assert.NotNull(w.Guide.Target);
        Assert.True(Screenshots.Save(w,"guide-start-"+id+"-"+Locale.Language));
    }

    [AvaloniaTheory]
    [InlineData("ru", EditorTheme.Classic, 1280)]
    [InlineData("en", EditorTheme.LightNeutral, 980)]
    public async Task Light_uses_the_directional_tool_and_actual_menu(string language, EditorTheme theme, int width)
    {
        var app = Assert.IsType<App>(Application.Current);
        var old = (Locale.Language, app.CurrentTheme);
        Locale.Language = language;
        app.ApplyTheme(theme);
        var w = new MainWindow { Width = width, Height = 810 };
        w.Settings.Theme = theme;
        w.Show();
        try
        {
            Start(w, "11");
            Assert.Single(w.Session!.Document.Layers);
            Command(w, "F_ilter", "Add Scene Light…");
            await WaitFor(w, () => w.ActiveTutorial!.Step == 1);
            Assert.True(Screenshots.Save(w, "guide-light-" + language));
            var draft = w.StartSceneDepth(SceneDepthKind.SceneLight)!;
            Assert.True(draft.DirectionalLight && draft.CanApply);
            var point = w.Canvas.DirectionMarkerPosition(draft.Controls.Light!.Direction);
            Drag(w, point, point + new SKPoint(-250,120));
            await WaitFor(w, () => w.ActiveTutorial!.Step == 2);
            Assert.Equal("SceneLightIntensity", w.Guide.Target?.Name);
            Assert.IsType<SliderField>(w.Guide.Target).Nudge(-10);
            Pump(w);
            var before = Assert.IsType<ToggleButton>(w.Guide.Target);
            var pos = before.TranslatePoint(new Point(12,12),w)!.Value;
            w.MouseDown(pos,MouseButton.Left);
            Assert.True(before.IsChecked);
            w.MouseUp(pos + new Vector(-50,0),MouseButton.Left);
            Assert.False(before.IsChecked);
            before.Focus();
            w.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Assert.True(before.IsChecked);
            w.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            Assert.False(before.IsChecked);
            Pump(w);
            Assert.Equal("DepthApply", w.Guide.Target?.Name);
            await WaitFor(w, () => ButtonNamed(w, "DepthApply").IsEnabled);
            Click(w, "DepthApply");
            await WaitFor(w, () => w.ActiveTutorial!.Complete);
            Assert.True(w.Session.Document.Layers.Last().SceneDepth!.Controls.Light!.Directional);
            Click(w, "TutorialExit");
        }
        finally { Close(w); Locale.Language = old.Language; app.ApplyTheme(old.CurrentTheme); }
    }

    [AvaloniaTheory]
    [InlineData("02а")]
    [InlineData("02б")]
    [InlineData("02в")]
    [InlineData("09")]
    [InlineData("08")]
    [InlineData("07")]
    [InlineData("10")]
    [InlineData("03")]
    [InlineData("04")]
    [InlineData("06")]
    public async Task Follow_real_controls_offline(string id)
    {
        var old = Locale.Language;
        Locale.Language = "ru";
        var w = new MainWindow { Width = 1280, Height = 850 };
        w.Show();
        using var mock = new HttpClient(new ImageRuntimeHandler((_, _) => throw new Exception("Network call")));
        w.AiTasks.NanoBananaTransport = mock;
        try
        {
            Start(w, id);
            var run = w.ActiveTutorial!;
            var editor = run.Editor;
            var doc = editor.Document;
            void Step(int step)
            {
                Pump(w);
                Assert.True(run.Step == step, $"Expected {step}, got {run.Step}: {w.Guide.Instruction} {run.Feedback}");
            }
            void Press(string name)
            {
                Pump(w);
                Assert.True(w.Guide.Target?.Name == name, $"Expected {name}, got {w.Guide.Target?.Name}: {w.Guide.Instruction}");
                Click(w, name);
                Pump(w);
            }
            void More(string command)
            {
                Press("AiMoreTools");
                var item = Assert.IsType<MenuItem>(w.Guide.Target);
                Assert.Equal(Locale.T(command),item.Header);
                Assert.True(item.IsEnabled);
                Assert.True(Screenshots.Save(w,"guide-more-"+id));
                var position = item.TranslatePoint(new Point(20, item.Bounds.Height / 2), w);
                if (position.HasValue)
                {
                    w.MouseDown(position.Value, MouseButton.Left);
                    w.MouseUp(position.Value, MouseButton.Left);
                }
                else item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump(w);
            }
            void Confirm()
            {
                var dialog = Assert.Single(w.OwnedWindows.OfType<Dialogs.DialogWindow>());
                dialog.FooterButtons.Children.OfType<Button>().Single(b => b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            if (id is "02а" or "08")
            {
                w.SelectTool(Tool.Marquee);
                Pump(w);
                Assert.True(Screenshots.Save(w, "guide-selection-"+id));
                var b = id == "08" ? LessonEdits.Hiker : LessonEdits.Vase;
                Drag(w, new(b.Left,b.Top),new(b.Right,b.Bottom));
                Step(1);
            }
            if (id is "07" or "10")
            {
                editor.SelectLayer(doc.Layers.Last().Id);
                Step(1);
                if (id == "07")
                {
                    More("Remove background");
                    await WaitFor(w,()=>run.Complete);
                    editor.Undo();
                    Assert.False(LessonSession.Find(editor,out var lesson) && lesson.CutoutApplied(editor));
                }
                else
                {
                    More("Harmonize");
                    await WaitFor(w,()=>run.Step==2);
                    Assert.True(Screenshots.Save(w, "guide-result-10"));
                    editor.SetVisible(run.Shadow!, false);
                    Pump(w);
                    Assert.False(run.Complete);
                    editor.SetVisible(run.Shadow!, true);
                    Pump(w);
                    Assert.True(run.Complete);
                    editor.Undo(); editor.Undo(); editor.Undo();
                    Assert.Equal(2,editor.Document.Layers.Count);
                }
            }
            if (id == "03")
            {
                Assert.Single(doc.Layers);
                Command(w,"F_ilter","Focus Blur by Depth…");
                var blur = w.StartSceneDepth(SceneDepthKind.FocusBlur)!;
                await WaitFor(w,()=>blur.CanApply);
                Press("DepthPick");
                Drag(w,new(560,220),new(560,220)); Step(1);
                Drag(w,new(420,476),new(420,476)); Step(2);
                Press("DepthApply");
                var layer = run.Effect(SceneDepthKind.FocusBlur)!;
                Assert.NotNull(layer);
                // Applying the filter can replace the row during the next layout pass.
                await WaitFor(w, () =>
                {
                    if (w.Guide.Target is { Name: "LayerVisibilityAction" }) return true;
                    if (w.Guide.Target is Border { Tag: Layer hovered } row && hovered.Id == layer.Id &&
                        row.TranslatePoint(new Point(40, row.Bounds.Height / 2),w) is { } position)
                        w.MouseMove(position);
                    return false;
                });
                editor.SetVisible(layer,false);
                Command(w,"F_ilter","Distance Fog…");
                var fog = w.StartSceneDepth(SceneDepthKind.Fog)!;
                await WaitFor(w,()=>fog.CanApply);
                Step(3);
                Assert.IsType<SliderField>(w.Guide.Target).Nudge(10);
                Pump(w);
                Press("DepthApply");
                editor.SetVisible(run.Effect(SceneDepthKind.Fog)!,false);
                Pump(w);
                editor.SetVisible(run.Effect(SceneDepthKind.Fog)!,true);
            }
            if (id == "04")
            {
                Assert.Null(editor.ActiveLayer!.SmartMockup);
                Command(w,"_Layer","Smart Mockup…");
                await WaitFor(w,()=>run.Step==1);
                var draft=w.StartSmartMockup()!;
                Assert.NotNull(draft.Current.Geometry);
                Assert.Equal("MockupPhotoSize",w.Guide.Target?.Name);
                var size = Assert.IsType<SliderField>(w.Guide.Target);
                size.Nudge(330 - (int)size.Value);
                Step(2);
                var light = Assert.IsType<SliderField>(w.Guide.Target);
                light.Nudge(67 - (int)light.Value);
                Step(3);
                var texture = Assert.IsType<SliderField>(w.Guide.Target);
                texture.Nudge(78 - (int)texture.Value);
                Pump(w);
                Assert.True(Screenshots.Save(w,"guide-print"));
                Press("MockupApply");
            }
            if (id == "06")
            {
                Assert.Equal("LayerMaskThumbnail",w.Guide.Target?.Name);
                editor.EditingMask=true; Step(1);
                w.SelectTool(Tool.Brush);
                Drag(w,new(390,560),new(460,560)); Step(2);
                Press("SwapPaintColors");
                Drag(w,new(390,560),new(447,560));
            }
            if (id == "08")
            {
                Assert.Contains("без выделения",w.Guide.Instruction);
                Assert.True(Screenshots.Save(w,"guide-remove"));
                Press("AiRemove");
                await WaitFor(w,()=>editor.AiVariantGroup!=null);
                Compare(w); Step(2);
                if(editor.Selection!=null) Command(w,"_Select","Deselect");
                Press("AiExpand");
                var more=Assert.IsType<MenuItem>(w.Guide.Target);
                more.IsSubMenuOpen=true; Pump(w);
                var ratio=Assert.IsType<MenuItem>(w.Guide.Target);
                Assert.Equal("16 ∶ 9",ratio.Header);
                ratio.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                more.IsSubMenuOpen=false;
                Step(3);
                Assert.True(w.Canvas.ExpansionMode);
                Assert.True(w.Canvas.ToScreen(new SKPoint(-370,0)).X > 0);
                Assert.True(w.Canvas.ToScreen(new SKPoint(974,756)).X < w.Canvas.Bounds.Width);
                Assert.False(ButtonNamed(w,"AiExpandConfirm").IsEffectivelyVisible);
                Assert.True(Screenshots.Save(w,"guide-expand"));
                Press("ApplyCrop");
                await WaitFor(w,()=>doc.Width==1344);
                Assert.Equal(756,doc.Height);
                Assert.True(Screenshots.Save(w, "guide-van"));
                editor.Undo(); Assert.Equal(604,editor.Document.Width);
            }
            if (id is "02а" or "02б" or "02в" or "09")
            {
                if(id=="02в")
                {
                    Press("AiRegions");
                    foreach (var box in LessonEdits.Boxes)
                    {
                        Drag(w,new(box.Bounds.Left,box.Bounds.Top),new(box.Bounds.Right,box.Bounds.Bottom));
                        Assert.Equal("RegionPromptInput",w.Guide.Target?.Name);
                        Assert.Empty(Assert.IsType<TextBox>(w.Guide.Target).SelectedText ?? "");
                        Assert.True(Screenshots.Save(w,"guide-region-"+box.Number));
                        w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        w.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                        Step(box.Number+1);
                    }
                    Press("AiPromptBoxes");
                }
                else Press("AiPrimary");
                if (id=="09")
                {
                    Press("AiAddReference");
                    var dialog = Assert.Single(w.OwnedWindows.OfType<Dialogs.DialogWindow>());
                    Assert.Contains(dialog.GetVisualDescendants(), c => c is Border { Name: "TutorialConfirmHint" });
                    Assert.True(Screenshots.Save(dialog, "guide-fabric-open"));
                    Confirm();
                    await WaitFor(w,()=>run.Step==2);
                }
                if (id=="02а")
                {
                    var more=ButtonNamed(w,"AiRunVariants");
                    var menu=Assert.IsType<MenuFlyout>(more.Flyout);
                    menu.ShowAt(more); Pump(w);
                    var choice=Assert.IsType<MenuItem>(w.Guide.Target);
                    Assert.Equal("AiVariants2",choice.Name);
                    choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    menu.Hide();
                }
                else
                {
                    if (id is "02б" or "02в")
                    {
                        Assert.False(run.Aligned);
                        Assert.IsType<ToggleButton>(w.Guide.Target).IsChecked=true;
                        Press("AiPixelAlignment");
                    }
                    Press("AiRun");
                }
                await WaitFor(w,()=>editor.AiVariantGroup!=null);
                await WaitFor(w,()=>run.Step >= (id is "02а" or "02в" ? 4 : 3));
                Assert.Equal(id=="09"?1:2,editor.AiVariantGroup!.Children.Count);
                Assert.True(Screenshots.Save(w,"guide-result-"+id));
                if(id=="02в") Press("ToggleAllPromptRegions");
                if(id!="09") Press("AiVariant1");
                if(id is "02б" or "02в")
                {
                    w.Canvas.ZoomTo(w.Canvas.Zoom*1.5);
                    Press("AiVariant0");
                }
                else Compare(w);
                if (id=="09")
                {
                    if(w.Guide.Target?.Name!="RemoveAiReference") Press(w.Guide.Target!.Name!);
                    Press("RemoveAiReference");
                }
            }
            await WaitFor(w,()=>run.Complete);
            if (id == "04")
            {
                Assert.True(ButtonNamed(w,"TutorialContinue").IsEffectivelyVisible);
                Assert.True(Screenshots.Save(w, "guide-complete"));
            }
            if (id == "04")
            {
                Click(w,"TutorialContinue");
                await WaitFor(w, () => w.ActiveTutorial?.Id == "02в");
            }
            Click(w,"TutorialExit");
            Assert.Empty(w.Sessions);
        }
        finally { Close(w); Locale.Language=old; }
    }

    [AvaloniaFact]
    public async Task Save_and_reuse_a_real_adaptive_block_in_the_lesson_library()
    {
        var w = new MainWindow { Width=1280, Height=850 };
        w.Show();
        try
        {
            Start(w, "05");
            var run=w.ActiveTutorial!;
            var editor=run.Editor;
            Assert.Equal("Season", run.Find("Season")?.Text?.Text);
            var title=run.Find("FRUIT MARKET")!;
            var place=run.Find("CITY GARDEN")!;
            void Pick(Layer layer, RawInputModifiers keys)
            {
                var b = layer.Bounds;
                var p = w.Canvas.TranslatePoint(w.Canvas.ToScreen(new SKPoint(b.MidX,b.MidY)),w)!.Value;
                w.MouseDown(p,MouseButton.Left,keys);
                w.MouseUp(p,MouseButton.Left,keys);
                Pump(w);
            }
            Pick(title, RawInputModifiers.None);
            Pick(place, RawInputModifiers.Shift);
            Pump(w);
            Assert.Equal("CreateAutoLayout",w.Guide.Target?.Name);
            Click(w,"CreateAutoLayout");
            await WaitFor(w,()=>run.LayoutGroup!=null || w.Guide.Target?.Name=="ApplyAutoLayout");
            if(run.LayoutGroup==null) Click(w,"ApplyAutoLayout");
            Pump(w);
            Assert.Equal(2,run.Step);
            title = run.Find("FRUIT MARKET")!;
            place = run.Find("CITY GARDEN")!;
            editor.MoveLayers([run.Find("16 AUGUST")!],title,LayerDrop.Below);
            Pump(w);
            Assert.Equal(3,run.Step);
            var y=place.Bounds.Top;
            w.SelectTool(Tool.Text);
            var text=editor.EditText(title)!;
            text.SelectAll();
            text.Insert("FRUIT MARKET\nSUMMER");
            editor.FinishText();
            Pump(w);
            Assert.True(place.Bounds.Top>y);
            Assert.Equal(4,run.Step);
            w.SelectTool(Tool.Move);
            editor.SelectLayer(run.LayoutGroup!.Id);
            Pump(w);
            Assert.Equal("SaveLayoutToLibrary",w.Guide.Target?.Name);
            Click(w,"SaveLayoutToLibrary");
            await WaitFor(w,()=>w.OwnedWindows.OfType<Dialogs.DialogWindow>().Any());
            var dialog=Assert.Single(w.OwnedWindows.OfType<Dialogs.DialogWindow>());
            Assert.Contains(dialog.GetVisualDescendants(), c => c is Border { Name: "TutorialConfirmHint" });
            Assert.True(Screenshots.Save(dialog, "guide-save-block"));
            dialog.FooterButtons.Children.OfType<Button>().Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(w,()=>run.Resource!=null);
            Pump(w);
            if (run.Step==5)
            {
                var tab=Assert.IsAssignableFrom<Control>(w.Guide.Target);
                var p=tab.TranslatePoint(new Point(24,12),w)!.Value;
                w.MouseDown(p,MouseButton.Left); w.MouseUp(p,MouseButton.Left);
                Pump(w);
            }
            foreach (var name in new[]{"LibraryPosterBlock","LibraryResource"})
            {
                Assert.Equal(name,w.Guide.Target?.Name);
                var tile = ButtonNamed(w,name);
                var insert = Assert.Single(tile.ContextMenu!.Items.OfType<MenuItem>());
                insert.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump(w);
            }
            Assert.NotNull(run.LayoutGroup);
            Assert.Equal("fresh", run.Find("fresh")?.Text?.Text);
            Assert.Equal("crunch", run.Find("crunch")?.Text?.Text);
            Assert.Equal("FRUIT MARKET\nSUMMER", run.Heading?.Text?.Text);
            var apple=run.Find("Apple")!;
            Assert.Equal(676, apple.Pixels!.Width);
            var t=apple.Transform;
            double width=655,height=width*t.Height/t.Width;
            editor.SetTransform(apple,t with {Width=width,Height=height,X=(1200-width)/2,Y=(1500-height)/2});
            Pump(w);Pump(w);
            Assert.True(run.Complete);
            Assert.True(Screenshots.Save(w,"guide-poster"));
            Click(w,"TutorialExit");
        }
        finally { Close(w); }
    }

    [AvaloniaFact]
    public void Cancelled_expansion_reverts_to_a_local_crop()
    {
        var w = new MainWindow { Width = 1100, Height = 780 };
        w.Show();
        try
        {
            var editor = EditorSession.NewCanvas(400, 300, SKColors.Coral);
            w.AddSession(editor);
            w.SelectTool(Tool.Crop);
            Pump(w);
            var view = w.Canvas;
            Assert.False(view.ExpansionMode);
            view.PreviewExpansion(new(-50, -50, 450, 350));
            Pump(w);
            Assert.True(view.ExpansionMode);
            Assert.False(ButtonNamed(w,"AiExpandConfirm").IsEffectivelyVisible);
            Click(w,"CancelCrop");
            Assert.False(view.ExpansionMode);
            Drag(w,new(50, 50),new(350,250));
            Click(w,"ApplyCrop");
            Assert.InRange(editor.Document.Width, 295, 305);
            Assert.InRange(editor.Document.Height, 195, 205);
        }
        finally { Close(w); }
    }

    [Fact]
    public void Older_lessons_keep_completion_without_reusing_incompatible_checkpoints()
    {
        var settings = Settings.FromJson("""{"TutorialProgress":{"02в":4,"05":5,"08":2,"11":4}}""");
        Assert.Equal(6,settings.TutorialProgress["02в"]);
        Assert.Equal(10,settings.TutorialProgress["05"]);
        Assert.Equal(0,settings.TutorialProgress["08"]);
        Assert.Equal(4,settings.TutorialProgress["11"]);
        settings.TutorialProgress["05"] = 6;
        Assert.Equal(6, settings.CopyPreferences().TutorialProgress["05"]);
    }

    [AvaloniaFact]
    public void Resume_restores_a_private_copy_and_clears_it_after_completion()
    {
        var folder = Directory.CreateTempSubdirectory("layka-tutorial-");
        try
        {
            var settings = new Settings();
            var topic = TutorialCatalog.All.Single(t => t.Id == "02а");
            var run = new TutorialRun(new(topic, true, false), true, null, folder.FullName);
            run.Open(settings);
            run.UseSelection(LessonEdits.Vase);
            run.Reached = run.Step = 1;
            run.Save(settings);
            var restored = new TutorialRun(new(topic, true, true), false, null, folder.FullName);
            restored.Open(settings);
            Assert.Equal(1, restored.Step);
            Assert.NotSame(run.Editor.Document, restored.Editor.Document);
            Assert.True(restored.MaskMatches(LessonEdits.Vase));
            Assert.True(LessonSession.Find(restored.Editor, out _));
            restored.Step = topic.Steps.Length;
            restored.Save(settings);
            Assert.False(File.Exists(Path.Combine(folder.FullName, topic.Id + "-v2.lk")));
        }
        finally { folder.Delete(true); }
    }

    [AvaloniaFact]
    public void Poster_lesson_resumes_legacy_labels_without_losing_the_current_step()
    {
        var folder = Directory.CreateTempSubdirectory("layka-poster-");
        try
        {
            var settings = new Settings();
            var topic = TutorialCatalog.All.Single(t => t.Id == "05");
            var run = new TutorialRun(new(topic, true, false), false, null, folder.FullName);
            run.Open(settings);
            var title = run.Find("FRUIT MARKET")!;
            title.Name = "Фруктовый рынок";
            title.Text = title.Text! with { Text = "ФРУКТОВЫЙ РЫНОК" };
            var heading = run.Find("Season")!;
            heading.Text = heading.Text! with { Text = "Сезон" };
            run.Reached = run.Step = 1;
            run.Save(settings);
            var restored = new TutorialRun(new(topic, true, true), false, null, folder.FullName);
            restored.Open(settings);
            Assert.Equal(1, restored.Step);
            Assert.Equal("FRUIT MARKET", restored.Heading?.Text?.Text);
            Assert.Equal("Season", restored.Find("Season")?.Text?.Text);
        }
        finally { folder.Delete(true); }
    }

    private static void Close(MainWindow window)
    {
        foreach (var session in window.Sessions) session.MarkEmbeddedSaved();
        window.Close();
    }
}
