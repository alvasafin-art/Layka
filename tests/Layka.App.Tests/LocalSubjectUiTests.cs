using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.App.AI;
using Layka.App.Dialogs;
using Layka.Editing;
using Layka.Rendering;
using Layka.Vision;
using SkiaSharp;
using SelectionMode = Layka.Selections.SelectionMode;

namespace Layka.App.Tests;

public class LocalSubjectUiTests
{
    private static void SelectProfile(MainWindow window, ObjectSelectionProfile profile)
    {
        var menu = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "ObjectSelectionModel");
        menu.SelectedItem = menu.Items.OfType<MainWindow.ObjectModelChoice>().Single(c =>
            c.Route == ImageGenerationRoute.BuiltIn && c.Profile == profile);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void Removed_native_model_preferences_migrate_without_losing_server_choices(int previous)
    {
        var settings = Settings.FromJson($$"""{"AiDefaultsRevision":1,"ObjectSelectionModel":{{previous}},"NativeBiRefNetPath":"old/model.onnx","ObjectSelectionComfyModel":"BiRefNet-HR","ComfyServerUrl":"http://192.168.1.10:8188"}""");
        Assert.Equal(ObjectSelectionSource.Local, settings.ObjectSelectionModel);
        Assert.Equal("BiRefNet-HR", settings.ObjectSelectionComfyModel);
        Assert.Equal("http://192.168.1.10:8188", settings.ComfyServerUrl);
    }

    [Fact]
    public void Persisted_server_route_keeps_its_original_numeric_id()
    {
        var settings = Settings.FromJson("""{"AiDefaultsRevision":1,"ObjectSelectionModel":3,"ObjectSelectionComfyModel":"BiRefNet-HR"}""");
        Assert.Equal(ObjectSelectionSource.ComfyUI, settings.ObjectSelectionModel);
    }

    private static async Task Pump(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!task.IsCompleted)
        {
            Assert.True(DateTime.UtcNow < deadline, "Selection did not finish");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        await task;
    }

    [AvaloniaFact]
    public void Model_menu_defaults_to_local_and_follows_tools_and_document_tabs()
    {
        var window = new MainWindow(); window.Settings.CheckForUpdates = false; window.Show();
        var first = EditorSession.NewCanvas(320, 240); window.AddSession(first); window.SelectTool(Tool.ObjectSelectionAi);
        ComboBox Menu() => window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "ObjectSelectionModel");
        Assert.Equal(ObjectSelectionSource.Local, window.Settings.ObjectSelectionModel);
        Assert.Equal("Normal", Menu().SelectedItem?.ToString()); Assert.True(window.Canvas.ObjectSelectionAvailable!());
        Assert.Equal("Built into Layka", Assert.IsType<TextBlock>(Assert.Single(Menu().Items.OfType<ComboBoxItem>()).Content).Text);
        Assert.Equal(new[] { "Normal", "Hair and fur", "Fine details and text" }, Menu().Items.OfType<MainWindow.ObjectModelChoice>().Select(c => c.Label));
        var second = EditorSession.NewCanvas(400, 300); window.AddSession(second);
        Assert.Equal("Normal", Menu().SelectedItem?.ToString()); Assert.Equal(ObjectSelectionSource.Local, window.Settings.ObjectSelectionModel);
        window.SelectTool(Tool.Wand); second.WandMode = WandMode.Object; window.SelectTool(Tool.Wand);
        Assert.Equal("Normal", Menu().SelectedItem?.ToString());
        Assert.All(Menu().Items.OfType<MainWindow.ObjectModelChoice>(), c => Assert.Equal(ImageGenerationRoute.BuiltIn, c.Route));
        window.Settings.ObjectSelectionModel = ObjectSelectionSource.ComfyUI;
        window.SelectTool(Tool.ObjectSelectionAi);
        Assert.Equal(-1, Menu().SelectedIndex);
        Assert.False(window.Canvas.ObjectSelectionAvailable!());
        SelectProfile(window, ObjectSelectionProfile.Normal); Assert.True(window.Canvas.ObjectSelectionAvailable!());
        window.SelectTool(Tool.ObjectSelectionAi);
        Screenshots.Save(window, "local-object-selection-model-menu"); window.Close();
    }

    [AvaloniaFact]
    public async Task Assistant_subject_uses_the_configured_route_inside_its_document_transaction()
    {
        var fake = new AiVariantsTests.Connection();
        var window = new MainWindow(null, _ => fake);
        window.Settings.CheckForUpdates = false;
        window.Show();
        var target = EditorSession.NewCanvas(64, 48, SKColors.White);
        var active = EditorSession.NewCanvas(64, 48, SKColors.Blue);
        try
        {
            window.AddSession(target);
            window.AddSession(active);
            window.Settings.ImageOperationRoutes[Layka.AI.AiTaskKind.ObjectSelection] = AI.ImageGenerationRoute.ComfyWorkflow;
            window.AiTasks.SelectedEngine = window.AiTasks.Engines.Find("layka-selection");
            var tools = new Mcp.LaykaTools(window, target);
            var history = target.History.Count;
            await target.RunTransactionAsync("Assistant edit", async _ =>
            {
                await tools.SelectSubject(document: 1, cancellationToken: TestContext.Current.CancellationToken);
            });
            Assert.Single(fake.Graphs);
            Assert.NotNull(target.Selection);
            Assert.Equal(history + 1, target.History.Count);
            Assert.Null(active.Selection);
            Assert.Same(active, window.Session);
        }
        finally
        {
            target.MarkEmbeddedSaved();
            active.MarkEmbeddedSaved();
            window.Close();
        }
    }

    public static bool HasLocalSelection => LocalSelectionRuntime.CanSelect;

    [AvaloniaTheory(SkipUnless = nameof(HasLocalSelection), Skip = "Requires MobileSAM INT8 and ViTMatte")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Local_box_runs_without_a_ComfyUI_connection_and_can_be_undone(bool precise)
    {
        var window = new MainWindow(); window.Settings.CheckForUpdates = false; window.Show();
        var session = EditorSession.NewCanvas(320, 240);
        var scene = Pixels.NewColor(320, 240); var random = new Random(3);
        for (var y = 0; y < 240; y++) for (var x = 0; x < 320; x++)
        {
            var n = (byte)random.Next(24);
            scene.SetPixel(x, y, (x - 160) * (x - 160) + (y - 100) * (y - 100) < 3600
                ? new SKColor(225, 40, 30) : new SKColor((byte)(35 + n), (byte)(40 + n), (byte)(45 + n)));
        }
        session.AddImageLayer("photo", scene, new SKPoint(160, 120)); window.AddSession(session);
        window.SelectTool(Tool.ObjectSelectionAi);
        SelectProfile(window, precise ? ObjectSelectionProfile.Normal : ObjectSelectionProfile.HairAndFur);
        var history = session.History.Count;
        await Pump(window.RunObjectSelection(new SKRectI(60, 20, 260, 200), SelectionMode.Replace));
        Assert.True(session.Selection!.GetPixel(160, 100).Alpha > 200);
        Assert.Equal(0, session.Selection.GetPixel(10, 10).Alpha);
        Assert.True(window.GetVisualDescendants().OfType<Button>().Single(c => c.Name == "RefineObjectOpenings").IsEnabled);
        Assert.Equal(history + 1, session.History.Count);
        session.Undo(); Assert.Null(session.Selection);
        window.Close();
    }

    [AvaloniaFact(SkipUnless = nameof(HasLocalSelection), Skip = "Requires MobileSAM INT8 and ViTMatte")]
    public async Task A_rough_selection_can_target_one_of_two_objects_without_switching_tools()
    {
        var window = new MainWindow(); window.Settings.CheckForUpdates = false; window.Show();
        var session = EditorSession.NewCanvas(340, 180);
        var scene = Pixels.NewColor(340, 180); scene.Erase(SKColors.White);
        using (var draw = new SKCanvas(scene))
        using (var paint = new SKPaint { Color = SKColors.DarkRed, IsAntialias = true })
        {
            draw.DrawCircle(85, 90, 43, paint);
            draw.DrawCircle(250, 90, 43, paint);
        }
        session.AddImageLayer("Pair", scene, new(170, 90)); window.AddSession(session);
        try
        {
            Button Find() => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "FindObjectInSelection");
            foreach (var tool in new[] { Tool.Marquee, Tool.SelectionBrush, Tool.Lasso })
            {
                window.SelectTool(tool);
                Assert.False(Find().IsEnabled);
            }
            session.SelectRect(new(197, 36, 304, 144));
            var rough = session.Selection;
            Assert.True(Find().IsEnabled);
            Find().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while (session.Selection == rough && timeout.Elapsed < TimeSpan.FromSeconds(60))
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            Assert.NotSame(rough, session.Selection);
            Assert.Equal(255, session.Selection!.GetPixel(250, 90).Alpha);
            Assert.Equal(0, session.Selection.GetPixel(85, 90).Alpha);
            Assert.Equal(0, session.Selection.GetPixel(198, 37).Alpha);
            session.Undo(); Assert.Same(rough, session.Selection);
        }
        finally { session.MarkSaved("objects.lk", session.History.CurrentId); window.Close(); }
    }

    [AvaloniaFact]
    public void Local_profile_and_openings_button_follow_selection_tools_and_document_tabs()
    {
        var window=new MainWindow {Width=1440,Height=900};window.Settings.CheckForUpdates=false;window.Show();
        try
        {
            window.AddSession(EditorSession.NewCanvas(320,240));window.SelectTool(Tool.ObjectSelectionAi);
            ComboBox Menu() => window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "ObjectSelectionModel");
            Assert.Equal("Normal", Menu().SelectedItem?.ToString());
            Button Openings() => window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "RefineObjectOpenings");
            Assert.False(Openings().IsEnabled);
            window.Session!.SelectRect(new(30, 30, 180, 150));
            Assert.True(Openings().IsEnabled);
            SelectProfile(window, ObjectSelectionProfile.HairAndFur);
            window.SelectTool(Tool.Brush); window.AddSession(EditorSession.NewCanvas(400, 300));
            window.Session!.WandMode = WandMode.Object; window.SelectTool(Tool.Wand);
            Assert.Equal("Hair and fur", Menu().SelectedItem?.ToString());
            Assert.False(Openings().IsEnabled);
            Assert.Equal(ObjectSelectionProfile.HairAndFur, Settings.FromJson(System.Text.Json.JsonSerializer.Serialize(window.Settings)).LocalSelectionProfile);
            Assert.True(Screenshots.Save(window, "sam-precise-edges-options"));
        }
        finally {window.Close();}
    }

    [AvaloniaFact]
    public async Task Closing_progress_cancels_without_committing_a_selection()
    {
        var window = new MainWindow(); window.Settings.CheckForUpdates = false; window.Show();
        var session = EditorSession.NewCanvas(320, 240); window.AddSession(session);
        var delay = ProgressWindow.Delay; ProgressWindow.Delay = TimeSpan.Zero;
        try
        {
            var task = ProgressWindow.Run(window, "Selecting object…", async cancellation =>
            {
                await Task.Delay(2000, cancellation);
                session.SelectAll(); return true;
            });
            Dispatcher.UIThread.RunJobs();
            Assert.Single(window.OwnedWindows).Close();
            await Pump(task); Assert.False(await task); Assert.Null(session.Selection); Assert.False(session.CanUndo);
        }
        finally { ProgressWindow.Delay = delay; window.Close(); }
    }

    public static bool HasPrecisePhoto=>Environment.GetEnvironmentVariable("LAYKA_PRECISE_SELECTION_PHOTO") is { } path && File.Exists(path);

    [AvaloniaFact(SkipUnless=nameof(HasPrecisePhoto),Skip="Set LAYKA_PRECISE_SELECTION_PHOTO for a photographic native-model check")]
    public async Task Photograph_compares_fast_and_precise_local_selection_and_saves_the_real_cutouts()
    {
        using var image=Layka.IO.ImageFiles.Load(Environment.GetEnvironmentVariable("LAYKA_PRECISE_SELECTION_PHOTO")!);
        var output=Environment.GetEnvironmentVariable("LAYKA_PRECISE_SELECTION_OUTPUT")!;Directory.CreateDirectory(output);
        var session=EditorSession.NewCanvas(image.Width,image.Height,SKColors.White,Layka.Model.ColorDepth.Sixteen);
        session.AddImageLayer("Photograph",Pixels.Clone(image),new(image.Width/2f,image.Height/2f),fit:false);
        var source=session.ActiveLayer!.Pixels!;var bytes=source.Bytes;var state=session.History.CurrentId;
        var window=new MainWindow {Width=1440,Height=1000};window.Settings.CheckForUpdates=false;window.Show();window.AddSession(session);window.SelectTool(Tool.ObjectSelectionAi);
        try
        {
            foreach(var precise in new[] {false,true})
            {
                SelectProfile(window, precise ? ObjectSelectionProfile.Normal : ObjectSelectionProfile.HairAndFur);
                await Pump(window.RunObjectSelection(null,SelectionMode.Replace,new(image.Width/2,image.Height/2)));
                Assert.NotNull(session.Selection);Assert.True(session.Selection.GetPixel(image.Width/2,image.Height/2).Alpha>200);
                Assert.Equal(0,session.Selection.GetPixel(5,5).Alpha);Assert.Equal(bytes,source.Bytes);
                using var cutout=Layka.Selections.MaskRefinement.Cutout(source,session.Selection,0);
                using var preview=Pixels.DisplayCopy(cutout);
                Layka.IO.ImageFiles.Save(preview,Path.Combine(output,precise?"precise-cutout.png":"fast-cutout.png"),Layka.IO.ExportFormat.Png);
                using var backdrop=Pixels.NewColor(image.Width,image.Height);backdrop.Erase(SKColors.White);
                using(var draw=new SKCanvas(backdrop))draw.DrawImage(Pixels.ImageOf(preview),0,0);
                Pixels.Invalidate(backdrop);Layka.IO.ImageFiles.Save(backdrop,Path.Combine(output,precise?"precise-on-white.png":"fast-on-white.png"),Layka.IO.ExportFormat.Png);
                session.Undo();Assert.Equal(state,session.History.CurrentId);Assert.Null(session.Selection);
            }
        }
        finally {session.MarkSaved("photo.lk",session.History.CurrentId);window.Close();}
    }
}
