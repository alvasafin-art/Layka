using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using static Layka.App.Onboarding.TutorialCatalog;

namespace Layka.App.Onboarding;

// Only the card handles input. The pulse, pointer and transparent space pass through to the editor.
internal sealed class TutorialGuide : Canvas
{
    private readonly Border halo = new() { Name = "TutorialHalo", IsHitTestVisible = false, BorderThickness = new(1.6) };
    private readonly Border card = new()
    {
        Name = "TutorialGuide", Cursor = Avalonia.Input.Cursor.Default, Background = Palette.PanelRaised, CornerRadius = new(12),
        BorderThickness = new(1), Padding = new(13, 8, 11, 12), BoxShadow = Palette.PopupShadow
    };
    private readonly Border tip = new()
    {
        Background = Palette.PanelRaised, IsHitTestVisible = false,
        Width = 12, Height = 12, RenderTransform = new RotateTransform(45)
    };
    private readonly TextBlock message = Ui.Label("", size: 13);
    private readonly TextBlock counter = Ui.Label("", size: 12, weight: FontWeight.SemiBold);
    private readonly TextBlock error = Ui.Label("", Palette.Secondary, 12);
    private readonly Border popupHalo = new() { IsHitTestVisible = false, CornerRadius = new(6), BorderThickness = new(1.5) };
    private readonly Border buttons = new(), bottom = new();
    private Control? popupTarget;
    private Control? lastAnchor;
    private Color accent;
    internal Control? Target { get; private set; }
    internal string Instruction => message.Text ?? "";

    internal TutorialGuide()
    {
        IsVisible = false;
        message.TextWrapping = error.TextWrapping = TextWrapping.Wrap;
        message.LineHeight = 18;
        counter.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(counter);
        card.Child = Ui.Column(5, row, message, error, bottom);
        Children.Add(halo);
        Children.Add(card);
        Children.Add(tip);
    }

    internal static Color Highlight(Settings settings) =>
        Palette.AccentColor(settings.Theme, settings.InterfaceAccent is "blue" or "mint" or "lilac"
            ? settings.InterfaceAccent : "terracotta");

    internal void Start(Settings settings, TutorialRun run, Control actions, Control? footer) =>
        Configure(settings, run.Complete ? T("Урок пройден", "Lesson complete") : $"{run.Step + 1}/{run.Topic.Steps.Length}",
            actions, footer, run.Complete);

    internal void Configure(Settings settings, string title, Control actions, Control? footer, bool complete = false)
    {
        accent = Highlight(settings);
        var ink = new SolidColorBrush(accent);
        counter.Foreground = ink;
        counter.Text = title;
        counter.TextWrapping = TextWrapping.Wrap;
        card.BorderBrush = tip.BorderBrush = new SolidColorBrush(accent, .6);
        foreach (var outline in new[] { halo, popupHalo })
        {
            outline.BorderBrush = ink;
            outline.Background = new SolidColorBrush(accent, .20);
            outline.BoxShadow = new BoxShadows(new BoxShadow { Blur = 12, Spread = 1, Color = Color.FromArgb(150, accent.R, accent.G, accent.B) });
        }
        card.Padding = complete ? new Thickness(17, 13, 17, 17) : new Thickness(13, 8, 11, 12);
        message.Margin = new Thickness(0, complete ? 5 : 0, 0, 0);
        buttons.Child = actions;
        bottom.Margin = new Thickness(0, 10, 0, 2);
        bottom.Child = footer;
        bottom.IsVisible = footer != null;
        lastAnchor = null;
        Hide();
    }

    private void AttachPopup(Control? target)
    {
        if (popupTarget == target) return;
        if (popupTarget != null) AdornerLayer.SetAdorner(popupTarget, null);
        popupTarget = target;
        if (target == null) return;
        AdornerLayer.SetIsClipEnabled(popupHalo, false);
        AdornerLayer.SetAdorner(target, popupHalo);
    }

    internal void Release()
    {
        Hide();
        lastAnchor = null;
        buttons.Child = bottom.Child = null;
    }

    internal void Hide()
    {
        AttachPopup(null);
        Target = null;
        IsVisible = false;
    }

    private static CornerRadius OutlineRadius(Control? target, double padding)
    {
        var radius = target switch
        {
            TemplatedControl control => control.CornerRadius,
            Border border => border.CornerRadius,
            _ => default
        };
        if (radius == default) return new(5 + padding);
        double Outer(double inner) => inner > 0 ? inner + padding : 0;
        return new(Outer(radius.TopLeft), Outer(radius.TopRight), Outer(radius.BottomRight), Outer(radius.BottomLeft));
    }

    internal static double PulseOpacity => .75 + .25 * Math.Sin(Environment.TickCount64 * (Math.PI * 2 / 1650));
    internal void Pulse() => halo.Opacity = popupHalo.Opacity = PulseOpacity;

    internal void ShowAt(Control? target, Rect? area, string text, string? feedback, bool circle = false, bool complete = false)
    {
        IsVisible = true;
        Target = target;
        if (Bounds.Width < 100 || Bounds.Height < 50)
        {
            message.Text = text;
            return;
        }
        if (message.Text != text) message.Text = text;
        error.Text = feedback ?? "";
        error.IsVisible = !string.IsNullOrEmpty(feedback);
        var viewport = new Rect(Bounds.Size).Deflate(9);
        Rect? avoid = null;
        bool popup = false;
        if (target is { IsEffectivelyVisible: true } && TopLevel.GetTopLevel(target) is { } owner)
        {
            if (lastAnchor != target)
            {
                lastAnchor = target;
                if (Name != "ContextHelp") target.BringIntoView();
            }
            var start = target.TranslatePoint(default, this);
            popup = start == null || target is MenuItem;
            if (popup)
            {
                start ??= this.PointToClient(target.PointToScreen(default));
                if (!target.Classes.Contains("command-heading") && target.FindAncestorOfType<ItemsPresenter>() is { } list)
                    avoid = new Rect(this.PointToClient(list.PointToScreen(default)), list.Bounds.Size);
            }
            area = new Rect(start!.Value, target.Bounds.Size);
            if (!popup && Name == "ContextHelp" && target.GetVisualAncestors().OfType<Control>().FirstOrDefault(c => c.Name == "AiComposer") is { } panel &&
                panel.TranslatePoint(default, this) is { } origin)
                avoid = new Rect(origin, panel.Bounds.Size);
            if (target.Classes.Contains("command-heading")) area = new Rect(start.Value.X, 0, target.Bounds.Width, 1);
        }
        if (popup) popupHalo.CornerRadius = OutlineRadius(target, 0);
        AttachPopup(popup ? target : null);
        var box = area?.Intersect(new Rect(Bounds.Size)) ?? default;
        bool anchored = box.Width > 0 && box.Height > 0 && !complete;
        halo.IsVisible = anchored && !popup;
        if (halo.Background is SolidColorBrush fill) fill.Opacity = target is TextBox ? 0 : .20;
        if (halo.IsVisible)
        {
            var r = box.Inflate(2);
            halo.Width = r.Width;
            halo.Height = r.Height;
            halo.CornerRadius = circle ? Palette.Capsule : OutlineRadius(target, 2);
            SetLeft(halo, r.X);
            SetTop(halo, r.Y);
        }
        card.Width = Math.Min(complete || Name == "ContextHelp" ? 310 : 258, viewport.Width);
        card.Measure(Size.Infinity);
        double w = card.Width, h = card.DesiredSize.Height;
        const int gap = 15;
        var center = box.Center;
        double X(double x) => Math.Clamp(x, viewport.X, Math.Max(viewport.X, viewport.Right - w));
        double Y(double y) => Math.Clamp(y, viewport.Y, Math.Max(viewport.Y, viewport.Bottom - h));
        Rect At(double x, double y) => new(X(x), Y(y), w, h);
        var outer = avoid ?? box;
        Rect[] placements =
        [
            At(outer.Right + gap, center.Y - h / 2), At(outer.X - gap - w, center.Y - h / 2),
            At(center.X - w / 2, outer.Y - gap - h), At(center.X - w / 2, outer.Bottom + gap)
        ];
        double Score(int index)
        {
            var overlap = placements[index].Intersect(outer.Inflate(11));
            var penalty = overlap.Width * overlap.Height;
            var preferVertical = Name == "ContextHelp" && avoid != null || circle || box.Y < 50 || box.Bottom > viewport.Bottom - 80;
            return penalty + (preferVertical == (index >= 2) ? 0 : 2);
        }
        int side = Enumerable.Range(0, 4).MinBy(Score);
        var chosen = anchored ? placements[side] : At(viewport.Right - w - 10, viewport.Y + 44);
        SetLeft(card, chosen.X);
        SetTop(card, chosen.Y);
        tip.IsVisible = anchored && !chosen.Intersects(box);
        tip.BorderThickness = side switch
        {
            0 => new Thickness(1, 0, 0, 1), 1 => new Thickness(0, 1, 1, 0),
            2 => new Thickness(0, 0, 1, 1), _ => new Thickness(1, 1, 0, 0)
        };
        SetLeft(tip, (side switch { 0 => chosen.Left, 1 => chosen.Right, _ => Math.Clamp(center.X, chosen.Left + 16, chosen.Right - 16) }) - 6);
        SetTop(tip, (side switch { 2 => chosen.Bottom, 3 => chosen.Top, _ => Math.Clamp(center.Y, chosen.Top + 16, chosen.Bottom - 16) }) - 6);
    }
}
