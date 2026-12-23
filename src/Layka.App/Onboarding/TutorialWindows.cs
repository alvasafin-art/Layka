using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Layka.App.Dialogs;
using static Layka.App.Onboarding.TutorialCatalog;
using static Layka.App.Dialogs.StudioSettingsLayout;

namespace Layka.App.Onboarding;

internal abstract class TutorialWindow : StudioWindow
{
    private readonly Dictionary<string, Bitmap> covers = new();

    protected TutorialWindow()
    {
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Title = T("Обучение", "Tutorials");
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closed += (_, _) => { foreach (var image in covers.Values) image.Dispose(); };
    }

    protected Control Cover(string name, int height)
    {
        var frame = new Border { Height = height, ClipToBounds = true, Background = Palette.Field,
            CornerRadius = new CornerRadius(9) };
        try
        {
            if (!covers.TryGetValue(name, out var source))
            {
                using var stream = File.OpenRead(PathOf(name));
                covers[name] = source = Bitmap.DecodeToWidth(stream, 420);
            }
            frame.Background = new ImageBrush(source)
            {
                Stretch = Stretch.UniformToFill,
                AlignmentY = name is "02в-1.jpg" or "02-studio.png" or "08-van.png" ? AlignmentY.Bottom : AlignmentY.Center
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return frame;
    }

    protected Button ActionButton(string name, string label, Action run, bool primary = false)
    {
        var button = Ui.TextButton(label, run, accent: primary, translate: false);
        button.Name = name;
        button.MinHeight = 32;
        return button;
    }

    protected static TextBlock Copy(string text, double size = 13, bool title = false)
    {
        var label = Ui.Label(text, title ? Palette.Foreground : Palette.Secondary, size, title ? FontWeight.SemiBold : FontWeight.Normal);
        label.TextWrapping = TextWrapping.Wrap;
        return label;
    }
}

internal sealed class RouteWindow : TutorialWindow
{
    internal RouteWindow(bool configured)
    {
        Title = "Layka";
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        var art = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 8 };
        foreach (var name in new[] { "11-directional.jpg", "04-twist.jpg", "02в-1.jpg" })
        {
            var cover = Cover(name, 172);
            Grid.SetColumn(cover, art.Children.Count);
            art.Children.Add(cover);
        }
        var launch = ActionButton("RouteCourse", Locale.T("Start tutorial"), () => Close("course"), true);
        var actions = Ui.Row(8, launch);
        if (!configured) actions.Children.Add(ActionButton("RouteAI", T("Настроить ИИ", "Set up AI"), () => Close("ai")));
        actions.Children.Add(ActionButton("RouteEditor", T("Открыть редактор", "Open editor"), () => Close("editor")));
        var status = Copy("");
        void Refresh()
        {
            status.IsVisible = SettingsTransfer.IsBusy;
            status.Text = SettingsTransfer.Status;
            launch.Content = configured && SettingsTransfer.IsBusy ? T("Учиться, пока идёт загрузка", "Learn during download") : Locale.T("Start tutorial");
        }
        Refresh();
        SettingsTransfer.Changed += Refresh;
        Closed += (_, _) => SettingsTransfer.Changed -= Refresh;
        var body = Ui.Column(16, art,
            Copy(configured ? T("Попробуйте инструменты Layka", "Try Layka’s tools") : T("С чего начнём?", "Where would you like to start?"), 23, true),
            Copy(T("Направьте свет, нанесите рисунок на ткань и измените два предмета одним запросом. Модели и оплата не нужны. К урокам можно вернуться через меню «Справка».",
                "Move a light, print on fabric and edit two objects in one request. No models or credits required. Reopen tutorials from Help anytime.")), status, actions);
        if (!configured) body.Children.Add(ActionButton("RouteBack", Locale.T("Back"), () => Close("back")));
        body.Width = 526;
        body.Margin = new Thickness(22, 10, 22, 20);
        Content = body;
    }
}

internal sealed record TutorialStart(Tutorial Lesson, bool Course, bool Resume);

internal sealed class CatalogWindow : TutorialWindow
{
    internal CatalogWindow(Window owner, Settings settings)
    {
        Width = Math.Clamp(owner.Bounds.Width - 80, 620, 938);
        Height = Math.Clamp(owner.Bounds.Height - 80, 460, 798);
        MinWidth = 560;
        MinHeight = 400;
        var root = new DockPanel { Margin = new Thickness(20, 8, 20, 16), LastChildFill = true };
        var next = All.FirstOrDefault(t => t.Ready && t.Progress(settings) < t.Steps.Length) ?? All.FirstOrDefault(t => t.Ready);
        var continuing = All.Any(t => t.Progress(settings) > 0) && All.Any(t => t.Progress(settings) < t.Steps.Length);
        var start = ActionButton("StartCourse", continuing ? T("Продолжить курс", "Continue course") : T("Пройти всё", "Take the course"), () =>
        {
            if (next != null) Close(new TutorialStart(next, true, true));
        }, true);
        start.IsEnabled = next != null;
        var count = All.Count(t => t.Progress(settings) == t.Steps.Length);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        DockPanel.SetDock(start, Dock.Right);
        header.Children.Add(start);
        header.Children.Add(Ui.Column(5, Copy(T("Уроки Layka", "Layka tutorials"), 23, true),
            Copy(T($"Пройдено {count} из {All.Length}  ·  Без загрузки моделей и списаний", $"{count} of {All.Length} complete  ·  No downloads or credits"))));
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var grid = new Grid { RowSpacing = 12, ColumnSpacing = 12 };
        foreach (var topic in All)
        {
            int step = topic.Progress(settings);
            bool resume = step > 0 && step < topic.Steps.Length;
            var button = ActionButton("Lesson" + topic.Id, !topic.Ready ? T("Посмотреть шаги", "View steps")
                : resume ? T("Продолжить", "Resume") : step == 0 ? T("Начать", "Start") : T("Повторить", "Repeat"), () =>
            {
                if (topic.Ready) Close(new TutorialStart(topic, false, resume));
                else _ = ShowSteps(topic);
            });
            var actions = Ui.Row(6, button);
            if (resume && topic.Ready)
                actions.Children.Add(ActionButton("Restart" + topic.Id, T("Заново", "Restart"), () => Close(new TutorialStart(topic, false, false))));
            string badge = !topic.Ready ? T("План урока", "Outline") : step == topic.Steps.Length ? T("Пройдено", "Complete")
                : resume ? $"{step + 1}/{topic.Steps.Length}" : T($"{topic.Steps.Length} {(topic.Steps.Length is 2 or 3 or 4 ? "шага" : "шагов")}", $"{topic.Steps.Length} steps");
            var title = Copy(topic.Title, 15, true);
            title.MinHeight = 42;
            grid.Children.Add(Card(Ui.Column(8, Cover(topic.Cover, 124),
                Copy($"{topic.Number:00}   ·   {topic.Seconds / 60}:{topic.Seconds % 60:00}   ·   {badge}", 12), title, actions), 12));
        }
        void LayoutGrid(double width)
        {
            var cols = width >= 822 ? 3 : width >= 515 ? 2 : 1;
            if (grid.ColumnDefinitions.Count == cols) return;
            grid.ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", cols)));
            grid.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", (All.Length + cols - 1) / cols)));
            for (int i = 0; i < grid.Children.Count; ++i)
            {
                Grid.SetRow(grid.Children[i], i / cols);
                Grid.SetColumn(grid.Children[i], i % cols);
            }
        }
        LayoutGrid(Width - 60);
        grid.SizeChanged += (_, args) => LayoutGrid(args.NewSize.Width);
        root.Children.Add(new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 12, 0) });
        Content = root;
    }

    private async Task ShowSteps(Tutorial topic)
    {
        var body = Ui.Column(12, Copy(T("Практика пока недоступна. Здесь можно посмотреть последовательность действий.",
            "Practice is not available yet. You can review the steps here.")));
        body.Width = 430;
        foreach (var (step, index) in topic.Steps.Select((s, i) => (s, i)))
            body.Children.Add(Copy($"{index + 1}.  {step.Text}", 14, true));
        await new DialogWindow(topic.Title, body, cancellable: false).Ask(this);
    }
}
