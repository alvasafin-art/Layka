using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Onboarding;
using Layka.Editing;
using Layka.Model;
using Layka.IO;
using Layka.App.Dialogs;
using SkiaSharp;

namespace Layka.App.Tests;

public class AdviceTests
{
    private static void UseDefaultWorkspace(MainWindow w)
    {
        w.ApplyWorkspace(MainWindow.BuiltinLayout(MainWindow.DefaultPreset));
        var layout = w.CaptureWorkspace();
        Assert.True(layout.Panels["Layers"].Left);
        Assert.False(layout.Panels["Properties"].Left);
        Assert.Equal("Bottom", layout.ToolsPosition);
    }

    private static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData("ru", EditorTheme.Classic, 1280)]
    [InlineData("en", EditorTheme.LightNeutral, 940)]
    public void Workspace_tour_survives_an_unrelated_click_and_leads_to_AI(string language, EditorTheme theme, int width)
    {
        var app = Assert.IsType<App>(Application.Current);
        var old = (Locale.Language, app.CurrentTheme);
        Locale.Language = language;
        app.ApplyTheme(theme);
        var w = new MainWindow { Width = width, Height = 840 };
        UseDefaultWorkspace(w);
        w.Settings.Theme = theme;
        app.ApplyTheme(theme);
        w.Show();
        try
        {
            w.AddSession(EditorSession.NewCanvas(500, 350, SKColors.White));
            Pump();
            w.SuggestHelp();
            Pump();
            var card = w.GetVisualDescendants().OfType<TutorialGuide>().Single(c => c.Name == "ContextHelp");
            Assert.True(card.IsVisible);
            var message = card.Instruction;
            w.MouseDown(new Point(12, 12), MouseButton.Left);
            w.MouseUp(new Point(12, 12), MouseButton.Left);
            Pump();
            Assert.True(card.IsVisible);
            Assert.Equal(message, card.Instruction);
            Assert.True(Screenshots.Save(w, "workspace-guide-" + language));
            for (int index = 0; index < 6 && card.Target?.Name != "AiToolsToggle"; index++)
            {
                var next = card.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "HelpAction");
                next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
            }
            Assert.Equal("AiToolsToggle", card.Target?.Name);
            var toggle = Assert.IsAssignableFrom<Button>(card.Target);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            w.SuggestHelp();
            Pump();
            Assert.Equal("AiMoreTools", card.Target?.Name);
            Assert.True(Screenshots.Save(w, "workspace-more-" + language));
        }
        finally { w.Close(); Locale.Language = old.Language; app.ApplyTheme(old.CurrentTheme); }
    }

    [AvaloniaFact]
    public async Task Opening_a_document_does_not_interrupt_painting_with_the_workspace_guide()
    {
        var window = new MainWindow { Width = 1280, Height = 840 };
        var editor = EditorSession.NewCanvas(500, 350, SKColors.White);
        try
        {
            UseDefaultWorkspace(window);
            window.Show();
            window.AddSession(editor);
            window.SelectTool(Tool.Brush);
            Assert.True(editor.BeginStroke(new SKPoint(200, 150), out _));
            await Task.Delay(900, TestContext.Current.CancellationToken);
            Pump();
            var guide = window.GetVisualDescendants().OfType<TutorialGuide>().Single(c => c.Name == "ContextHelp");
            Assert.False(guide.IsVisible);
            window.SuggestHelp();
            Assert.False(guide.IsVisible);
            editor.CancelStroke();
            Pump();
            window.SuggestHelp();
            Pump();
            Assert.True(guide.IsVisible);
        }
        finally { editor.CancelStroke(); window.Close(); }
    }

    [AvaloniaFact]
    public void Advice_respects_lessons_different_topics_and_active_time()
    {
        var s = new Settings();
        var first = new AdviceSession(s);
        var pp = Advice.Get("pixel");
        Assert.True(first.CanOffer(pp));
        s.TutorialProgress["02в"] = 4;
        Assert.False(first.CanOffer(pp));
        first.Input(1);
        first.Shown(Advice.Get("light"));
        first.Input(1000000);
        Assert.False(first.CanSuggest);
        for (int i=1; i<=3; i++) first.Input(1000000+i*30000);
        Assert.True(first.CanSuggest);
        Assert.False(first.CanOffer(Advice.Get("lights")));
        Assert.True(first.CanOffer(Advice.Get("fog")));
        first.Shown(Advice.Get("fog"));
        Assert.False(first.CanSuggest);
        for (int i=4; i<=7; i++) first.Input(1000000+i*30000);
        Assert.True(first.CanOffer(Advice.Get("layout")));
        first.Shown(Advice.Get("layout"));
        for (int i=8; i<=11; i++) first.Input(1000000+i*30000);
        Assert.True(first.CanOffer(Advice.Get("fill")));
        first.Shown(Advice.Get("fill"));
        for (int i=12; i<=15; i++) first.Input(1000000+i*30000);
        Assert.True(first.CanOffer(Advice.Get("sample")));
        first.Shown(Advice.Get("sample"));
        for (int i=16; i<=19; i++) first.Input(1000000+i*30000);
        Assert.False(first.CanSuggest);
        var later = new AdviceSession(s);
        Assert.True(later.Learned(Advice.Get("light")));
        Assert.True(later.CanOffer(Advice.Get("lights")));
        s.ShowToolTipsOnFirstUse = false;
        Assert.False(new AdviceSession(s).CanSuggest);
    }

    [AvaloniaFact]
    public async Task Depth_link_opens_the_local_model_without_downloading_it()
    {
        var old = Locale.Language;
        Locale.Language = "ru";
        var w = new MainWindow();
        w.Show();
        try
        {
            var id = Layka.Vision.RelativeSceneDepth.Model.Id;
            var open = w.ShowAiSettings(1, "builtin:" + id);
            var dialog = Assert.Single(w.OwnedWindows);
            dialog.Width = 940;
            dialog.Height = 730;
            Pump();
            var target = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DownloadModel-"+id);
            Assert.Contains(target.GetVisualAncestors(),c => c is Control { IsEffectivelyVisible:true });
            Assert.False(SettingsTransfer.IsBusy);
            Assert.True(Screenshots.Save(dialog,"advice-models"));
            dialog.Close();
            await open;
        }
        finally { w.Close(); Locale.Language = old; }
    }

    [AvaloniaFact]
    public async Task Reset_tips_is_applied_with_settings_and_preserves_course_progress()
    {
        var old = Locale.Language;
        Locale.Language = "ru";
        var w = new MainWindow();
        w.Settings.LearnedTips.Add("pixel");
        w.Settings.TutorialProgress["11"] = 2;
        w.Settings.ShowToolTipsOnFirstUse = false;
        w.Show();
        try
        {
            var open = w.ShowAiSettings(3);
            var dialog = Assert.Single(w.OwnedWindows);
            Pump();
            var buttons = dialog.GetVisualDescendants().OfType<Button>();
            buttons.Single(b=>b.Name=="ResetFirstUseTips").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Assert.Contains("pixel",w.Settings.LearnedTips);
            Assert.True(Screenshots.Save(dialog,"advice-settings"));
            buttons.Single(b=>Equals(b.Content, Locale.T("Save settings"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await open.WaitAsync(TimeSpan.FromSeconds(6));
            Assert.True(w.Settings.ShowToolTipsOnFirstUse);
            Assert.Empty(w.Settings.LearnedTips);
            Assert.Equal(2,w.Settings.TutorialProgress["11"]);
        }
        finally { w.Close(); Locale.Language = old; }
    }

    private sealed class ProgressLog : IProgress<TransferProgress>
    {
        public TransferProgress Value;
        public void Report(TransferProgress value) => Value = value;
    }

    [AvaloniaFact]
    public void Download_progress_sums_files_without_inventing_runtime_bytes()
    {
        var log = new ProgressLog();
        var plan = new InstallProgress(log, 300, 3);
        var archive = plan.Next(100);
        archive.Report(new("download",100,100));
        archive.Report(new("unpack"));
        Assert.Equal(100,log.Value.Bytes);
        var file = plan.Next(200);
        file.Report(new("download",75,200));
        Assert.Equal(175,log.Value.Bytes);
        Assert.Equal(300,log.Value.Total);
        plan.Next(null).Report(new("runtime"));
        Assert.Null(log.Value.Total);
        Assert.Contains("3/3",log.Value.Stage);
        Assert.NotEqual(InstallProgress.Summary(300,true),InstallProgress.Summary(300,false));
    }

    [AvaloniaFact]
    public void Locked_pixel_action_preserves_other_locks_and_undo()
    {
        var w = new MainWindow { Width=1120,Height=800 };
        w.Show();
        var doc=EditorSession.NewCanvas(200,200,SKColors.White);
        try
        {
            w.AddSession(doc);
            doc.SetLayerLocks(doc.ActiveLayer!,LayerLocks.All);
            Pump();
            Assert.False(w.ExplainPaintProblem("The layer is hidden."));
            Assert.True(w.ExplainPaintProblem("Unlock the layer's pixels before painting."));
            Pump();
            Assert.True(Screenshots.Save(w,"advice-locked"));
            var button = w.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="HelpAction");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(LayerLocks.Position | LayerLocks.Transparency,doc.ActiveLayer!.Locks);
            doc.Undo();
            Assert.Equal(LayerLocks.All,doc.ActiveLayer!.Locks);
        }
        finally { doc.MarkEmbeddedSaved(); w.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("role",5)]
    [InlineData("denied",6)]
    [InlineData("disabled",5)]
    [InlineData("unknown",5)]
    public void Recovery_distinguishes_roles_from_provider_restrictions(string mode,int expected)
    {
        var w = new MainWindow();
        var s = w.Settings;
        var connection = new ImageApiConnection("example","Example","https://example.invalid/v1",ImageApiProvider.OpenAiImages,Enabled: mode!="disabled");
        var task = AiTaskKind.GenerativeFill;
        s.ImageApiConnections.Add(connection);
        s.ImageOperationRoutes[task] = ImageGenerationRoute.DirectApi;
        s.ImageOperationApiConnections[task]=connection.Id;
        s.ImageOperationApiModels[task]="model";
        var scope = connection.CatalogScope(connection.Api.CredentialEndpoint);
        s.ImageApiParameters[scope]=new() { ["model"]=new()
        {
            [ImageApiCatalog.ConfiguredRoles]=["generate"]
        } };
        if(mode!="unknown") s.ImageApiParameters[scope]["model"][ImageApiCatalog.ImageInput]=[mode=="denied"?"false":"true"];
        var fix=w.ExplainOperation(task,null);
        Assert.Equal(expected,fix.Page);
        if(expected==5) Assert.Equal("image:example",fix.Field);
        Assert.DoesNotContain("example.invalid",fix.Text);
        Assert.Null(w.AiTasks.Operation);
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData("ru",EditorTheme.Classic,"neutral",1280,true)]
    [InlineData("en",EditorTheme.LightNeutral,"blue",920,true)]
    [InlineData("ru",EditorTheme.Classic,"mint",1040,false)]
    public async Task Edit_suggests_alignment_before_click_and_keeps_recovery_independent(string language, EditorTheme theme, string accent, int width, bool available)
    {
        var app = Assert.IsType<App>(Application.Current);
        var old = (Locale.Language,app.CurrentTheme,app.CurrentAccent);
        Locale.Language = language;
        app.ApplyTheme(theme);
        var w = new MainWindow { Width = width, Height = 800 };
        app.ApplyTheme(theme,accent);
        UseDefaultWorkspace(w);
        w.Settings.Theme = theme;
        w.Settings.InterfaceAccent = accent;
        w.Settings.ShowToolTipsOnFirstUse = available;
        w.Settings.ExternalModelsEnabled = available;
        w.Show();
        try
        {
            w.AddSession(EditorSession.NewCanvas(500,350,SKColors.White));
            if (available)
            {
                w.AiTasks.ApiKey = () => "test-only";
                w.AiTasks.SetConnectedForTests(PartnerImageTests.Capabilities());
            }
            GenerationDockTests.OpenEditPrompt(w);
            Pump();
            await Task.Delay(900,TestContext.Current.CancellationToken);
            Pump();
            var card = w.GetVisualDescendants().OfType<TutorialGuide>().Single(c=>c.Name=="ContextHelp");
            Assert.True(card.IsVisible);
            Assert.True(Screenshots.Save(w,"advice-"+accent));
            Assert.Equal(Palette.AccentColor(theme,accent=="neutral" ? "terracotta" : accent), TutorialGuide.Highlight(w.Settings));
            var buttons = card.GetVisualDescendants().OfType<Button>();
            var message = card.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == card.Instruction);
            var action = buttons.Single(b => b.Name == "HelpAction");
            Assert.True(action.TranslatePoint(default, card)!.Value.Y -
                message.TranslatePoint(new Point(0, message.Bounds.Height), card)!.Value.Y >= 14);
            if (!available)
            {
                Assert.Contains("отключены",card.Instruction);
                var halo = card.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "TutorialHalo");
                Assert.True(halo.CornerRadius.TopLeft >= halo.Bounds.Height / 2);
                Assert.DoesNotContain(buttons,b=>b.Name=="DisableTips");
                Assert.Contains(buttons,b=>b.Name=="HelpAction");
                return;
            }
            Assert.Equal("AiPixelAlignment",card.Target?.Name);
            Assert.Contains("Pixel Perfect",card.Instruction);
            Assert.Contains("pixel",w.Settings.LearnedTips);
            var button = buttons.Single(b=>b.Name==(language=="ru"?"DisableTips":"CloseHelp"));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(card.IsVisible);
            Assert.Equal(language!="ru",w.Settings.ShowToolTipsOnFirstUse);
            Assert.Empty(w.Settings.TutorialProgress);
            Assert.Null(w.AiTasks.Operation);
        }
        finally { w.Close(); Locale.Language=old.Language; app.ApplyTheme(old.CurrentTheme,old.CurrentAccent); }
    }
}
