using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.App.Controls;
using Layka.Editing;
using Layka.Painting;
using SkiaSharp;

namespace Layka.App.Tests;

public class BrushPresetUiTests
{
    [Fact]
    public void Portable_presets_keep_size_policy_across_documents_renames_and_import()
    {
        var index = new BrushLibraryIndex();
        var a = EditorSession.NewCanvas(16, 16);
        var b = EditorSession.NewCanvas(16, 16);
        a.Tool = b.Tool = Tool.Brush;
        var nib = new BrushPreset("Nib", BrushSettings.PaintDefaults with { Size = 125, Spacing = .7, StampMode = false });
        index.UsePresetSize[BrushLibraryIndex.Key(nib.Name, true)] = false;
        a.Brush = index.Select(a, nib, true);
        b.Brush = index.Select(b, BrushPresets.All[2], false);
        index.Remove("Nib", "Custom");
        var current = index.ExportCurrent(a, "Single", a.Brush with { Size = 96 });
        Assert.False(current.RestoreSize);
        Assert.True(index.ExportCurrent(b, "Other", b.Brush).RestoreSize);
        using var file = new MemoryStream();
        Layka.IO.BrushFile.Write(file, [current, index.ExportSaved("Custom", nib.Settings)]);
        file.Position = 0;
        var imported = new BrushLibraryIndex();
        foreach (var item in Layka.IO.BrushFile.Read(file))
        {
            var renamed = item with { Name = item.Name + " (2)" };
            imported.Import(renamed);
            Assert.False(imported.RestoresSize(new BrushPreset(renamed.Name, renamed.Settings), true));
            Assert.Equal(83, imported.Resolve(renamed, true, b.Brush with { Size = 83 }).Size);
            Assert.False(renamed.Settings.SeparateStamps);
        }
    }

    [Fact]
    public void Updating_preserves_legacy_and_same_named_user_presets()
    {
        var settings = Settings.FromJson("""
            {
              "BrushPresets": { "Soft": { "Hardness": 0.45 }, "Soft round": { "Flow": 0.25 } },
              "EraserPresets": { "Hard": { "Size": 17 }, "Мягкая": { "Opacity": 0.3 } }
            }
            """);
        Assert.Equal(new BrushSettings { Hardness = .45 }, settings.BrushPresets["Soft"]);
        Assert.Equal(new BrushSettings { Flow = .25 }, settings.BrushPresets["Soft round"]);
        Assert.Equal(new BrushSettings { Size = 17 }, settings.EraserPresets["Hard"]);
        Assert.Equal(new BrushSettings { Opacity = .3 }, settings.EraserPresets["Мягкая"]);
        Assert.Equal(1, settings.BrushPresets["Soft"].TipRoundness);
        Assert.Equal(0, settings.EraserPresets["Hard"].TipAngle);
    }

    [Fact]
    public void Renaming_or_deleting_personal_brushes_preserves_the_builtin_namesake()
    {
        var index = new BrushLibraryIndex();
        var builtin = BrushLibraryIndex.Key("Soft", false);
        var personal = BrushLibraryIndex.Key("Soft", true);
        index.Use(builtin);
        index.Use(personal);
        index.Use(personal);
        index.Favorites.UnionWith([personal, builtin]);
        index.Collections[personal] = "Ink";
        index.UsePresetSize[personal] = false;
        index.UsePresetSize[builtin] = true;
        index.Remove("Soft", "Wash");
        var renamed = BrushLibraryIndex.Key("Wash", true);
        Assert.Equal(new[] { renamed, builtin }, index.Recent);
        Assert.Contains(renamed, index.Favorites);
        Assert.Equal("Ink", index.Collections[renamed]);
        Assert.False(index.UsePresetSize[renamed]);
        Assert.True(index.UsePresetSize[builtin]);
        index.Remove("Wash");
        Assert.Equal(builtin, Assert.Single(index.Favorites));
        Assert.Equal(builtin, Assert.Single(index.Recent));
        Assert.Empty(index.Collections);
        Assert.Equal(builtin, Assert.Single(index.UsePresetSize.Keys));
    }

    [Fact]
    public void Updating_the_factory_spacing_preserves_presets_and_explicit_spacing_choices()
    {
        var settings = Settings.FromJson("""
            {
              "Brush": { "Spacing": 0.08, "Size": 600 },
              "EraserBrush": { "Spacing": 0.20 },
              "ToolBrushes": {
                "Brush": { "Spacing": 0.08, "Size": 600 },
                "Eraser": { "Spacing": 0.20 },
                "CloneStamp": { "Spacing": 0.08 }
              },
              "BrushPresets": { "Coarse": { "Spacing": 0.08 } }
            }
            """);
        Assert.Equal(.01, settings.Brush.Spacing);
        Assert.Equal(600, settings.ToolBrushes["Brush"].Size);
        Assert.Equal(.01, settings.ToolBrushes["Brush"].Spacing);
        Assert.Equal(.20, settings.EraserBrush!.Spacing);
        Assert.Equal(.20, settings.ToolBrushes["Eraser"].Spacing);
        Assert.Equal(.08, settings.ToolBrushes["CloneStamp"].Spacing);
        Assert.Equal(.08, settings.BrushPresets["Coarse"].Spacing);

        settings.Brush = settings.Brush with { Spacing = .08 };
        Assert.Equal(.08, settings.CopyPreferences().Brush.Spacing);
    }

    [AvaloniaTheory]
    [InlineData(Tool.Brush)]
    [InlineData(Tool.Eraser)]
    public async Task Tip_controls_save_and_restore_user_presets_with_built_in_names(Tool tool)
    {
        var previous = Locale.Language;
        Locale.Language = "ru";
        var window = new MainWindow { Width = 1440, Height = 850 };
        var session = EditorSession.NewCanvas(320, 240);
        try
        {
            window.Show();
            window.AddSession(session);
            window.SelectTool(tool);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => b.Name == "BrushTipPicker");
            static StackPanel Open(MainWindow host, out Flyout flyout)
            {
                var button = host.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "BrushPresetPicker");
                flyout = Assert.IsType<Flyout>(button.Flyout);
                flyout.ShowAt(button);
                Dispatcher.UIThread.RunJobs();
                return Assert.IsType<StackPanel>(flyout.Content);
            }
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            static void Press(SliderField field, Key key) =>
                field.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            static SliderField Roundness(StackPanel panel) =>
                panel.GetVisualDescendants().OfType<SliderField>().Single(f => f.Name == "BrushTipRoundness");
            static SliderField Angle(StackPanel panel) =>
                panel.GetVisualDescendants().OfType<SliderField>().Single(f => f.Label == "Tip angle");
            static Button[] Entries(StackPanel panel) => Assert.IsType<StackPanel>(
                panel.Children.OfType<ScrollViewer>().Single().Content).Children.OfType<Button>().ToArray();

            var library = Open(window, out var flyout);
            var factory = Entries(library);
            Assert.Equal(BrushPresets.All.Count, factory.Length);
            var diameter = 137;
            session.Brush = session.Brush with { Size = diameter };
            Click(factory[0]);
            Assert.Equal(diameter, session.Brush.Size);
            Click(factory[1]);
            Assert.Equal(diameter, session.Brush.Size);
            var sizePolicy = Assert.IsType<MenuItem>(factory[1].ContextMenu!.Items[1]);
            Assert.False(sizePolicy.IsChecked);
            sizePolicy.IsChecked = true;
            sizePolicy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Click(factory[1]);
            Dispatcher.UIThread.RunJobs();
            Assert.True(flyout.IsOpen);
            Assert.Equal(BrushPresets.All[1].Settings, session.Brush);

            var favorite = Assert.IsType<MenuItem>(factory[1].ContextMenu!.Items[0]);
            favorite.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var collection = library.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "BrushCollection");
            collection.SelectedIndex = 2;
            Assert.Single(Entries(library));
            collection.SelectedIndex = 3;
            Assert.Equal(2, Entries(library).Length);
            collection.SelectedIndex = 0;
            Assert.Equal(factory.Length, Entries(library).Length);
            Dispatcher.UIThread.RunJobs();
            var roundness = Roundness(library);
            Press(roundness, Key.Home);
            for (var i = 0; i < 15; i++) Press(roundness, Key.Right);
            var angle = Angle(library);
            for (var i = 0; i < 90; i++) Press(angle, Key.Right);
            Assert.Equal(.25, session.Brush.Roundness);
            Assert.Equal(90, session.Brush.Angle);
            var saved = session.Brush with { Size = tool == Tool.Brush ? 1000 : 75, Flow = .4, Opacity = .7 };
            session.Brush = saved;
            var save = library.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SaveBrushPreset");
            var actions = Assert.IsType<Grid>(save.Parent).Children.OfType<Button>().ToArray();
            Assert.Equal(3, actions.Length);
            Assert.All(actions, a => Assert.Equal(save.Bounds.Height, a.Bounds.Height));
            Assert.All(actions, a => Assert.Equal(save.Bounds.Y, a.Bounds.Y));
            Assert.Equal(actions[0].Bounds.Width, actions[1].Bounds.Width);
            Assert.Equal(roundness.Bounds.Width, angle.Bounds.Width);
            Assert.Equal(roundness.TranslatePoint(default, library)!.Value.X, angle.TranslatePoint(default, library)!.Value.X);
            Click(save);
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(window.OwnedWindows);
            dialog.GetVisualDescendants().OfType<TextBox>().Single().Text = "Мягкая";
            Click(dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsDefault));
            var presets = tool == Tool.Eraser ? window.Settings.EraserPresets : window.Settings.BrushPresets;
            for (var i = 0; i < 50 && presets.Count == 0; i++)
            {
                await Task.Delay(10, TestContext.Current.CancellationToken);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(saved, presets["Мягкая"]);

            library = Open(window, out flyout);
            var entries = Entries(library);
            Assert.Equal(factory.Length + 1, entries.Length);
            Click(entries[0]);
            Assert.Equal(BrushPresets.All[0].Settings with { Size = saved.Size }, session.Brush);
            Click(entries[^1]);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(saved, session.Brush);
            Assert.Equal(25, Roundness(library).Value);
            Assert.Equal(90, Angle(library).Value);
            Assert.True(Screenshots.Save(window, tool == Tool.Eraser ? "eraser-presets-with-tip" : "brush-presets-with-tip"));
            flyout.Hide();

            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            Settings reloaded;
            try
            {
                Assert.True(window.Settings.SaveTo(path));
                reloaded = Settings.LoadFrom(path);
            }
            finally { File.Delete(path); }
            Assert.True((tool == Tool.Eraser ? reloaded.EraserIndex : reloaded.BrushIndex)
                .UsePresetSize[BrushLibraryIndex.Key("Hard", false)]);
            Assert.Contains(BrushLibraryIndex.Key("Hard", false),
                (tool == Tool.Eraser ? reloaded.EraserIndex : reloaded.BrushIndex).Favorites);
            Assert.Equal(saved, (tool == Tool.Eraser ? reloaded.EraserPresets : reloaded.BrushPresets)["Мягкая"]);
            Assert.Empty(tool == Tool.Eraser ? reloaded.BrushPresets : reloaded.EraserPresets);

            var reopened = new MainWindow { Width = 1440, Height = 850 };
            var baseColor = tool == Tool.Eraser ? SKColors.White : SKColors.Transparent;
            var fresh = EditorSession.NewCanvas(320, 240, baseColor);
            try
            {
                reopened.Settings.Brush = reloaded.Brush;
                reopened.Settings.EraserBrush = reloaded.EraserBrush;
                reopened.Settings.BrushPresets = reloaded.BrushPresets;
                reopened.Settings.EraserPresets = reloaded.EraserPresets;
                reopened.Show();
                reopened.AddSession(fresh);
                reopened.SelectTool(tool);
                Assert.Equal(saved, fresh.Brush);
                var afterRestart = Open(reopened, out var restoredFlyout);
                var restored = Entries(afterRestart);
                Click(restored[1]);
                Assert.Equal(BrushPresets.All[1].Settings with { Size = saved.Size }, fresh.Brush);
                Click(restored[^1]);
                Assert.Equal(saved, fresh.Brush);
                restoredFlyout.Hide();

                fresh.Brush = fresh.Brush with { Size = 75 };
                Assert.True(fresh.BeginStroke(new(160.5f, 120.5f), out var reason), reason);
                fresh.EndStroke();
                var pixels = fresh.ActiveLayer!.Pixels!;
                Assert.Equal(baseColor.Alpha, pixels.GetPixel(178, 120).Alpha);
                Assert.NotEqual(baseColor.Alpha, pixels.GetPixel(160, 138).Alpha);
            }
            finally
            {
                fresh.MarkSaved("restored-tip.lk", fresh.History.CurrentId);
                reopened.Close();
            }
        }
        finally
        {
            Locale.Language = previous;
            session.MarkSaved("brush-tip.lk", session.History.CurrentId);
            window.Close();
        }
    }
}
