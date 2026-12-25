using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Layka.AI;
using Layka.Editing;
using Layka.Model;
using Layka.App.AI;
using Layka.App.Dialogs;

namespace Layka.App.Tests;

public class AiPolishTests
{
    [AvaloniaFact]
    public async Task Preview_actions_and_model_defaults()
    {
        var previous = Locale.Language;
        var w = new MainWindow { Width = 1180, Height = 860 };
        w.Settings.CheckForUpdates = false;
        try
        {
            Locale.Language = "ru";
            w.Show();
            w.AddSession(Layka.Editing.EditorSession.NewCanvas(320, 240));
            w.SelectTool(Tool.Crop);
            w.AiTasks.SetConnectedForTests();
            Dispatcher.UIThread.RunJobs();
            Assert.True(Screenshots.Save(w, "crop-ru"));
            var catalog = new EngineCatalog(Path.Combine(AppContext.BaseDirectory, "ai", "engines"));
            foreach (var id in new[] { IdeogramWorkflow.EngineId, QwenImageWorkflow.EngineId })
            {
                var engine = catalog.Profiles.Single(e => e.Id == id);
                var pending = AiDialogs.Advanced(w, new Settings(), task: AiTaskKind.ImageEdit, directEngine: engine);
                Dispatcher.UIThread.RunJobs();
                var dialog = Assert.Single(w.OwnedWindows);
                Assert.True(Screenshots.Save(dialog, "settings-" + id));
                dialog.Close(false);
                await pending;
            }
            foreach (var style in new[] { IconStyle.Outline, IconStyle.Filled })
            {
                var panel = new StackPanel { Margin = new Thickness(18), Spacing = 18 };
                panel.Resources[Icons.StyleResource] = style;
                foreach (var size in new[] { 19, 40 })
                    panel.Children.Add(Ui.Row(20, new[] { Icons.AiEdit, Icons.AiFill, Icons.AiRemove, Icons.AiSvg, Icons.ExpandImage, Icons.AiSpark }
                        .Select(icon => Icons.CreateRailIcon(icon, Icons.AiGlyphSize(icon, size))).ToArray()));
                var view = new Window { Content = panel, Background = Palette.Panel, SizeToContent = SizeToContent.WidthAndHeight };
                view.Show();
                Assert.True(Screenshots.Save(view, "icons-" + style));
                view.Close();
            }
        }
        finally { w.Close(); Locale.Language = previous; }
    }
}
