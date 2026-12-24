using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.App.Controls;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public class OptionsBarContentActionsTests
{
    private sealed record Opened(MainWindow Window, EditorSession Parent, EditorSession Contents, Layer SmartObject,
        string OriginalLanguage, EditorTheme OriginalTheme);

    private static void Pump() => Dispatcher.UIThread.RunJobs();

    private static Button FindButton(MainWindow window, string name) =>
        window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

    private static void Click(MainWindow window, Button button)
    {
        Assert.True(button.IsEffectivelyVisible, button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }

    private static Opened OpenContents(int width, string language, EditorTheme theme)
    {
        var app = Assert.IsType<App>(Application.Current);
        var original = (Locale.Language, app.CurrentTheme);
        Locale.Language = language;
        var window = new MainWindow { Width = width, Height = 850 };
        // The window constructor applies the saved default; the requested theme is applied before showing it.
        app.ApplyTheme(theme);
        window.Show();
        var parent = EditorSession.NewCanvas(400, 260, SKColors.CornflowerBlue);
        window.AddSession(parent);
        parent.ConvertToSmartObject();
        parent.DuplicateSelectedLayers();
        var layer = parent.ActiveLayer!;
        var contents = window.OpenSmartObject(layer);
        Pump();
        return new(window, parent, contents, layer, original.Language, original.CurrentTheme);
    }

    private static void CloseContents(Opened opened)
    {
        opened.Parent.MarkEmbeddedSaved();
        opened.Contents.MarkEmbeddedSaved();
        opened.Window.Close();
        Locale.Language = opened.OriginalLanguage;
        ((App)Application.Current!).ApplyTheme(opened.OriginalTheme);
    }

    private static void AssertContentActions(MainWindow window, string saveLabel)
    {
        var actions = window.ToolActions;
        Assert.True(actions.IsVisible);
        var back = FindButton(window, "BackToParent");
        var save = FindButton(window, "SaveSmartObjectContents");
        var properties = window.ShowPropertiesAction;
        Assert.Same(actions, back.Parent);
        Assert.Same(actions, save.Parent);
        Assert.NotNull(properties);
        Assert.Equal(new Control[] { back, save, properties }, actions.Children.Cast<Control>());
        Assert.True(back.IsVisible);
        Assert.True(save.IsVisible);
        Assert.True(back.IsEffectivelyVisible);
        Assert.True(save.IsEffectivelyVisible);
        Assert.Equal(Locale.T("Back to parent"), back.Content as string);
        Assert.Equal(Locale.T(saveLabel), save.Content as string);
        Assert.Equal("BackToParent", back.Name);
        Assert.Equal("SaveSmartObjectContents", save.Name);
        // Back is a quiet flat action like Cancel; Save is the single white accent action like Apply.
        Assert.Contains("text-action", back.Classes);
        Assert.Contains("flat", back.Classes);
        Assert.DoesNotContain("accent", back.Classes);
        Assert.Contains("text-action", save.Classes);
        Assert.Contains("accent", save.Classes);
        Assert.DoesNotContain("flat", save.Classes);
        Assert.InRange(back.Bounds.Height, 26, 30);
        Assert.InRange(save.Bounds.Height, 26, 30);
        // Both live in the right-hand group, outside the left tool options panel that owns the overflow sheet.
        Assert.Null(back.FindAncestorOfType<ToolOptionsPanel>());
        Assert.Null(save.FindAncestorOfType<ToolOptionsPanel>());
        var left = Assert.Single(window.GetVisualDescendants().OfType<ToolOptionsPanel>());
        Assert.DoesNotContain(left.GetVisualDescendants().OfType<Button>(),
            button => button.Name is "BackToParent" or "SaveSmartObjectContents");
        Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Name == "BackToParent");
        Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => button.Name == "SaveSmartObjectContents");
        var backAt = back.TranslatePoint(default, window)!.Value;
        var saveAt = save.TranslatePoint(default, window)!.Value;
        Assert.True(backAt.X < saveAt.X, "Back to parent leads the pair.");
        Assert.True(saveAt.X > window.ClientSize.Width / 2, "The pair sits on the right half of the options bar.");
        Assert.InRange(saveAt.X + save.Bounds.Width, window.ClientSize.Width - 24, window.ClientSize.Width + .5);
    }

    [AvaloniaTheory]
    [InlineData(1280, "en", EditorTheme.Classic)]
    [InlineData(900, "ru", EditorTheme.LightNeutral)]
    [InlineData(560, "ru", EditorTheme.Classic)]
    public void Smart_object_contents_put_flat_back_and_accent_save_on_the_right(int width, string language, EditorTheme theme)
    {
        var opened = OpenContents(width, language, theme);
        try
        {
            AssertContentActions(opened.Window, "Save contents ↗");
            Assert.True(Screenshots.Save(opened.Window, $"options-bar-smart-object-{language}-{theme}-{width}"));
        }
        finally { CloseContents(opened); }
    }

    [AvaloniaFact]
    public async Task Linked_contents_use_the_save_source_action_on_the_right()
    {
        var path = Path.Combine(Path.GetTempPath(), "layka-options-linked-" + Guid.NewGuid().ToString("N") + ".png");
        var app = Assert.IsType<App>(Application.Current);
        var original = (Locale.Language, app.CurrentTheme);
        Locale.Language = "en";
        var window = new MainWindow { Width = 1280, Height = 850 };
        app.ApplyTheme(EditorTheme.Classic);
        EditorSession? parent = null, contents = null;
        try
        {
            using var image = Pixels.NewColor(80, 60);
            image.Erase(SKColors.Blue);
            ImageFiles.Save(image, path, ExportFormat.Png);
            parent = EditorSession.NewCanvas(240, 180);
            window.Show();
            window.AddSession(parent);
            var layer = (await window.PlaceSmartObjectPath(path))!;
            contents = window.OpenSmartObject(layer);
            Pump();
            AssertContentActions(window, "Save source ↗");
            Assert.True(Screenshots.Save(window, "options-bar-linked-smart-object-source"));
        }
        finally
        {
            parent?.MarkEmbeddedSaved();
            contents?.MarkEmbeddedSaved();
            window.Close();
            File.Delete(path);
            Locale.Language = original.Language;
            app.ApplyTheme(original.CurrentTheme);
        }
    }

    [AvaloniaFact]
    public void Leaving_reopening_and_switching_tabs_rebuild_one_fresh_pair_of_content_actions()
    {
        var opened = OpenContents(1280, "en", EditorTheme.Classic);
        var window = opened.Window;
        EditorSession? other = null;
        try
        {
            var firstBack = FindButton(window, "BackToParent");
            var firstSave = FindButton(window, "SaveSmartObjectContents");
            Click(window, firstBack);
            Assert.Same(opened.Parent, window.Session);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => button.Name is "BackToParent" or "SaveSmartObjectContents");
            Assert.DoesNotContain(window.ToolActions.Children,
                child => child.Name is "BackToParent" or "SaveSmartObjectContents");
            // Opening the same contents again builds new controls; the detached first pair is not reused.
            Assert.Same(opened.Contents, window.OpenSmartObject(opened.Parent.Document.Find(opened.SmartObject.Id)!));
            Pump();
            var reopenedBack = FindButton(window, "BackToParent");
            var reopenedSave = FindButton(window, "SaveSmartObjectContents");
            Assert.NotSame(firstBack, reopenedBack);
            Assert.NotSame(firstSave, reopenedSave);
            Assert.NotSame(firstBack, firstSave);
            AssertContentActions(window, "Save contents ↗");
            // A plain document tab has no content actions; returning to the contents restores exactly one pair.
            other = EditorSession.NewCanvas(120, 90);
            window.AddSession(other);
            Pump();
            Assert.Same(other, window.Session);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => button.Name is "BackToParent" or "SaveSmartObjectContents");
            Assert.DoesNotContain(window.ToolActions.Children,
                child => child.Name is "BackToParent" or "SaveSmartObjectContents");
            Assert.True(Screenshots.Save(window, "options-bar-plain-tab"));
            window.AddSession(opened.Contents);
            Pump();
            Assert.Same(opened.Contents, window.Session);
            AssertContentActions(window, "Save contents ↗");
            Assert.NotSame(reopenedBack, FindButton(window, "BackToParent"));
            Assert.NotSame(reopenedSave, FindButton(window, "SaveSmartObjectContents"));
        }
        finally
        {
            other?.MarkEmbeddedSaved();
            CloseContents(opened);
        }
    }

    [AvaloniaTheory]
    [InlineData(1280, "en", EditorTheme.Classic)]
    [InlineData(900, "ru", EditorTheme.LightNeutral)]
    public void Modal_transform_actions_keep_the_right_group_and_content_actions_return_afterwards(int width, string language, EditorTheme theme)
    {
        var opened = OpenContents(width, language, theme);
        var window = opened.Window;
        try
        {
            var firstBack = FindButton(window, "BackToParent");
            var firstSave = FindButton(window, "SaveSmartObjectContents");
            // Ctrl+T begins Free Transform on the active contents layer, replacing the content pair with Cancel/Apply.
            window.Canvas.Focus();
            window.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
            Pump();
            Assert.NotNull(opened.Contents.FreeTransform);
            var cancel = FindButton(window, "CancelFreeTransform");
            var apply = FindButton(window, "ApplyFreeTransform");
            var properties = window.ShowPropertiesAction;
            Assert.NotNull(properties);
            Assert.Equal(new Control[] { cancel, apply, properties }, window.ToolActions.Children.Cast<Control>());
            Assert.True(window.ToolActions.IsVisible);
            Assert.True(cancel.IsEffectivelyVisible);
            Assert.True(apply.IsEffectivelyVisible);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => button.Name is "BackToParent" or "SaveSmartObjectContents");
            Assert.DoesNotContain(firstBack, window.ToolActions.Children);
            Assert.DoesNotContain(firstSave, window.ToolActions.Children);
            Assert.Single(window.ToolActions.Children.OfType<Button>(), button => button.IsVisible && button.Classes.Contains("accent"));
            Assert.True(Screenshots.Save(window, $"options-bar-smart-object-transform-{language}-{theme}-{width}"));
            // Escape leaves Free Transform. The options bar rebuilds from state: the modal pair disappears and one
            // fresh content pair returns, rather than leaving stale buttons or duplicates.
            window.Canvas.Focus();
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Pump();
            Assert.Null(opened.Contents.FreeTransform);
            AssertContentActions(window, "Save contents ↗");
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => button.Name is "CancelFreeTransform" or "ApplyFreeTransform");
            var restoredBack = FindButton(window, "BackToParent");
            var restoredSave = FindButton(window, "SaveSmartObjectContents");
            Assert.NotSame(firstBack, restoredBack);
            Assert.NotSame(firstSave, restoredSave);
            Assert.True(Screenshots.Save(window, $"options-bar-smart-object-restored-{language}-{theme}-{width}"));
        }
        finally { CloseContents(opened); }
    }

    [AvaloniaFact]
    public void Scene_workspace_modal_actions_outrank_content_actions_and_restore_them_on_cancel()
    {
        var opened = OpenContents(1280, "en", EditorTheme.Classic);
        var window = opened.Window;
        try
        {
            _ = window.StartSceneDepth(SceneDepthKind.Fog, analyze: false);
            Pump();
            var depthProperties = FindButton(window, "DepthShowProperties");
            var depthCancel = FindButton(window, "DepthCancel");
            var depthApply = FindButton(window, "DepthApply");
            Assert.Equal(new Control[] { depthProperties, depthCancel, depthApply }, window.ToolActions.Children.Cast<Control>());
            Assert.True(window.ToolActions.IsVisible);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => button.Name is "BackToParent" or "SaveSmartObjectContents");
            Assert.Single(window.ToolActions.Children.OfType<Button>(), button => button.IsVisible && button.Classes.Contains("accent"));
            Assert.True(Screenshots.Save(window, "options-bar-smart-object-scene-depth"));
            Click(window, depthCancel);
            AssertContentActions(window, "Save contents ↗");
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => button.Name is "DepthShowProperties" or "DepthCancel" or "DepthApply");
            Assert.True(Screenshots.Save(window, "options-bar-smart-object-after-scene-depth"));
        }
        finally { CloseContents(opened); }
    }
}
