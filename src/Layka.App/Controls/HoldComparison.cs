using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Layka.App.Controls;

// Comparison is momentary. Capture prevents a release outside the control from leaving the preview stuck.
internal static class HoldComparison
{
    internal static void Attach(Button button, Action<bool> preview)
    {
        IPointer? pointer = null;
        Key? key = null;
        Window? window = null;
        Locale.Tip(button, "Hold to compare with the original");

        void Start()
        {
            window = TopLevel.GetTopLevel(button) as Window;
            if (window != null) window.Deactivated += End;
            preview(true);
        }

        void End(object? sender, EventArgs args)
        {
            if (pointer == null && key == null) return;
            if (window != null) window.Deactivated -= End;
            window = null;
            var captured = pointer;
            pointer = null;
            key = null;
            if (captured?.Captured == button) captured.Capture(null);
            preview(false);
        }

        button.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            if (pointer != null || key != null) return;
            button.Focus();
            e.Pointer.Capture(button);
            if (e.Pointer.Captured != button) return;
            pointer = e.Pointer;
            Start();
        }, RoutingStrategies.Tunnel);
        button.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (pointer != e.Pointer || e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            End(button, e);
        }, RoutingStrategies.Tunnel);
        button.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Space or Key.Enter)) return;
            e.Handled = true;
            if (pointer != null || key != null) return;
            key = e.Key;
            Start();
        }, RoutingStrategies.Tunnel);
        button.AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (key != e.Key) return;
            e.Handled = true;
            End(button, e);
        }, RoutingStrategies.Tunnel);
        button.PointerCaptureLost += End;
        button.LostFocus += End;
        button.DetachedFromVisualTree += End;
    }
}
