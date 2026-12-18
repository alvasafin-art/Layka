using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.Editing;
using SkiaSharp;

namespace Layka.App.Tests;

/// <summary>Commands that take the whole picture: copying it, and the tab menu that offers it.</summary>
public class WholeImageTests
{
    private static MainWindow Open()
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        return window;
    }

    private static void Pump()
    {
        for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    }

    private static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump();
    }

    private static void Menu(MainWindow window, string header) =>
        Click(window.GetLogicalDescendants().OfType<Menu>().First().GetLogicalDescendants().OfType<MenuItem>().Single(m => m.Header as string == header));

    private static string Status(MainWindow window) => string.Join(" | ", window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    private static List<MenuItem> TabMenu(MainWindow window, EditorSession session)
    {
        var tab = window.GetVisualDescendants().OfType<Border>()
            .Where(b => b.ContextMenu?.Items.OfType<MenuItem>().Any(i => i.Header as string == "Copy Image") == true)
            .ElementAt(window.Sessions.ToList().IndexOf(session));
        return tab.ContextMenu!.Items.OfType<MenuItem>().ToList();
    }

    [AvaloniaFact]
    public void A_copy_says_what_went_to_the_clipboard()
    {
        var window = Open();
        var session = EditorSession.NewCanvas(320, 200, SKColors.White);
        window.AddSession(session);

        Menu(window, "Copy Merged");
        Assert.Contains("Copied 320 × 200 px", Status(window));
        session.SelectRect(new SKRect(10, 10, 110, 60));
        Menu(window, "Copy Merged");
        Assert.Contains("Copied 100 × 50 px", Status(window));
        session.Deselect();
        Menu(window, "Copy");
        Assert.Contains("Copied 1 layer", Status(window));
        // The next command puts the tool hint back.
        Menu(window, "All");
        Assert.DoesNotContain("Copied", Status(window));
    }

    [AvaloniaFact]
    public void The_tab_menu_copies_the_whole_picture_whatever_is_selected()
    {
        var window = Open();
        var first = EditorSession.NewCanvas(320, 200, SKColors.White);
        var second = EditorSession.NewCanvas(64, 48, SKColors.White);
        window.AddSession(first);
        window.AddSession(second);
        first.SelectRect(new SKRect(10, 10, 110, 60));

        // The menu acts on its own tab, not on the current one.
        Click(TabMenu(window, first).Single(i => i.Header as string == "Copy Image"));
        Assert.Equal((320, 200), (EditorSession.Clipboard!.Pixels.Width, EditorSession.Clipboard.Pixels.Height));
        Assert.Null(EditorSession.CopiedLayers);
        Assert.Same(second, window.Sessions[^1]);
        Assert.Contains("Copied 320 × 200 px", Status(window));
        Assert.NotNull(first.Selection);
    }

    [AvaloniaFact]
    public void The_tab_menu_closes_the_other_documents_and_opens_only_a_saved_file_s_folder()
    {
        var window = Open();
        var first = EditorSession.NewCanvas(320, 200, SKColors.White);
        var second = EditorSession.NewCanvas(64, 48, SKColors.White);
        window.AddSession(first);
        window.AddSession(second);

        var menu = TabMenu(window, first);
        Assert.False(menu.Single(i => i.Header as string == "Open Containing Folder").IsEnabled);
        Click(menu.Single(i => i.Header as string == "Close Others"));
        Assert.Equal([first], window.Sessions);
        Assert.False(TabMenu(window, first).Single(i => i.Header as string == "Close Others").IsEnabled);
    }

    [AvaloniaFact]
    public void Duplicate_opens_a_copy_in_a_new_tab_from_the_menu_and_from_the_tab()
    {
        var window = Open();
        var original = EditorSession.NewCanvas(320, 200, SKColors.White);
        original.SuggestedName = "Poster";
        window.AddSession(original);

        Menu(window, "Duplicate");
        Assert.Equal(["Poster", "Poster copy"], window.Sessions.Select(s => s.Title));
        Assert.Same(window.Sessions[1], window.Session);
        Click(TabMenu(window, original).Single(i => i.Header as string == "Duplicate"));
        Assert.Equal(["Poster", "Poster copy", "Poster copy"], window.Sessions.Select(s => s.Title));
        Assert.Equal((320, 200), (window.Session!.Document.Width, window.Session.Document.Height));
    }
}
