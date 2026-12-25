using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Layka.App.Controls;
using Layka.Editing;

namespace Layka.App;

public sealed partial class MainWindow
{
    private void StartFreeTransform()
    {
        if (session == null || IsDragging) return;
        canvas.ShowTransformControls = true;
        SelectTool(Tool.Move);
        BeginManualEditing();
        canvas.TargetTransformSelection();
        canvas.FreeMode = TransformMode.Scale;
        session.BeginFreeTransform();
        RebuildOptions();
        canvas.Focus();
        UpdateStatus();
    }

    private static IEnumerable<TransformMode> TransformModes(EditorSession s) =>
        Enum.GetValues<TransformMode>().Where(m => m != TransformMode.Warp || s.CanWarp);

    private void ChooseTransformMode(TransformMode mode)
    {
        if (session is not { FreeTransform: not null } s || IsDragging || mode == canvas.FreeMode) return;
        if (mode == TransformMode.Warp)
        {
            if (!s.CanWarp) return;
            try { canvas.StartWarp(); }
            catch (InvalidOperationException error) { ShowProblem(error.Message); RebuildOptions(); return; }
        }
        else if (s.WarpEdit != null) s.LeaveTransformWarp();
        canvas.FreeMode = mode;
        canvas.Focus();
        canvas.InvalidateCanvas();
        RebuildOptions();
        UpdateStatus();
    }

    private bool RunFreeTransformCommand(string id)
    {
        if (session is not { FreeTransform: not null } s) return false;
        if (s.WarpEdit != null && id is "Rotate Layer 90° Clockwise" or "Rotate Layer 90° Counterclockwise"
            or "Rotate Layer 180°" or "Flip Layer Horizontal" or "Flip Layer Vertical")
            ChooseTransformMode(TransformMode.Scale);
        switch (id)
        {
            case "Transform Layer": canvas.Focus(); return true;
            case "Undo": canvas.FinishFreeTransform(false); return true;
            case "Warp": ChooseTransformMode(TransformMode.Warp); return true;
            case "Rotate Layer 90° Clockwise": s.RotateFreeTransform(90); break;
            case "Rotate Layer 90° Counterclockwise": s.RotateFreeTransform(-90); break;
            case "Rotate Layer 180°": s.RotateFreeTransform(180); break;
            case "Flip Layer Horizontal": s.FlipFreeTransform(true); break;
            case "Flip Layer Vertical": s.FlipFreeTransform(false); break;
            default: return false;
        }
        refreshOptions?.Invoke();
        canvas.Focus();
        return true;
    }

    private void BuildFreeTransformBar(StackPanel row, EditorSession s)
    {
        var modes = Ui.Combo(TransformModes(s), canvas.FreeMode, mode => mode.ToString(), ChooseTransformMode, 156);
        modes.Name = "TransformMode";
        Locale.Tip(modes, "Choose transform mode");
        row.Children.Add(modes);
        if (s.WarpEdit is { } warp)
        {
            var grids = new[] { (3, 3), (4, 4), (5, 5), (warp.Mesh.Columns, warp.Mesh.Rows) }.Distinct();
            var grid = Ui.Combo(grids, (warp.Mesh.Columns, warp.Mesh.Rows), v => $"{v.Item1} × {v.Item2}", v => canvas.ChangeWarpGrid(v.Item1, v.Item2), 94);
            grid.IsEnabled = warp.Mesh.IsIdentity;
            grid.Name = "WarpGrid";
            row.Children.AddRange([grid, Flat("Undo point", () => canvas.UndoWarpPoint()), Flat("Reset", canvas.ResetWarp)]);
        }
        else
        {
            var left = Flat("−90°", () => RunFreeTransformCommand("Rotate Layer 90° Counterclockwise"));
            var right = Flat("+90°", () => RunFreeTransformCommand("Rotate Layer 90° Clockwise"));
            left.Name = "RotateLeft90";
            right.Name = "RotateRight90";
            Locale.Tip(left, "Rotate Layer 90° Counterclockwise");
            Locale.Tip(right, "Rotate Layer 90° Clockwise");
            var reset = Flat("Reset", () =>
            {
                if (session != s || IsDragging) return;
                s.ResetFreeTransform();
                canvas.FreeMode = TransformMode.Scale;
                canvas.TargetTransformSelection();
                RebuildOptions();
                canvas.Focus();
            });
            reset.Name = "ResetFreeTransform";
            row.Children.AddRange([left, right, reset]);
        }
        var cancel = Flat("Cancel", () => canvas.FinishFreeTransform(false));
        var apply = Ui.TextButton("Apply", () => canvas.FinishFreeTransform(true), accent: true);
        cancel.Name = "CancelFreeTransform";
        apply.Name = "ApplyFreeTransform";
        toolActions.Children.AddRange([cancel, apply]);
    }

    private void BuildFreeTransformProperties(StackPanel body, EditorSession s, FreeTransformSession free)
    {
        SetPropertiesHeading("Free Transform");
        if (s.WarpEdit != null)
        {
            var instructions = Ui.Label(Locale.T("Drag nodes · Shift locks direction · Enter applies · Esc cancels"), Palette.Secondary);
            instructions.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(instructions);
            return;
        }
        body.Spacing = 12;
        bool updating = false;
        bool Active() => !updating && !IsDragging && session == s && s.FreeTransform == free && s.Transform != null;
        void Edit(Action action)
        {
            if (!Active()) return;
            action();
            refreshOptions?.Invoke();
            canvas.InvalidateCanvas();
        }

        var anchorPad = new Grid { ColumnDefinitions = new("Auto,Auto,Auto"), RowDefinitions = new("Auto,Auto,Auto") };
        string[] names = ["Top left", "Top center", "Top right", "Left", "Center", "Right", "Bottom left", "Bottom center", "Bottom right"];
        var dots = new List<Border>();
        for (int i = 0; i < 9; i++)
        {
            var index = i;
            var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4) };
            dots.Add(dot);
            var button = new Button
            {
                Name = "Pivot" + i, Width = 22, Height = 22, MinWidth = 0, MinHeight = 0, Padding = default,
                Classes = { "flat" }, Content = dot, HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            Locale.Tip(button, names[i]);
            AutomationProperties.SetName(button, Locale.T(names[i]));
            button.Click += (_, _) => { Edit(() => free.SetAnchor(s.Transform!, index)); canvas.Focus(); };
            Grid.SetColumn(button, i % 3);
            Grid.SetRow(button, i / 3);
            anchorPad.Children.Add(button);
        }
        var pad = new Border { Child = anchorPad, Background = Palette.Field, CornerRadius = Palette.FieldRadius, Padding = new Thickness(2) };
        var hint = Ui.Label(Locale.T("Drag the pivot on the canvas or choose a point on the frame."), Palette.Secondary, 12);
        hint.TextWrapping = TextWrapping.Wrap;

        NumericUpDown Number(string name, double min, double max, Action<double> set)
        {
            var field = Ui.Number(0, min, max, value => Edit(() => set(value)), format: "0.##");
            field.Name = name;
            return field;
        }
        var x = Number("PivotX", -100000, 100000, value => free.SetPivot(new((float)value, free.Pivot.Y)));
        var y = Number("PivotY", -100000, 100000, value => free.SetPivot(new(free.Pivot.X, (float)value)));
        var dx = OffsetLabel("X");
        var dy = OffsetLabel("Y");
        Border Cell(string label, NumericUpDown field, TextBlock? delta = null) => GeometryCell(Ui.Label(Locale.T(label)), field, delta);
        body.Children.Add(Ui.Column(8, InspectorHeading("Pivot"),
            PaintLayout.Columns("Auto,*", 12, pad, hint),
            PaintLayout.Columns("*,*", 6, Cell("X", x, dx), Cell("Y", y, dy))));
        body.Children.Add(InspectorRule());

        double WidthPercent() => 100d * Math.Abs(s.Transform!.Frame.Width) / free.OriginalFrame.Width;
        double HeightPercent() => 100d * Math.Abs(s.Transform!.Frame.Height) / free.OriginalFrame.Height;
        var width = Number("FreeWidth", .01, 100000, v => s.SetTransformSize(v,
            constrainObjectSize ? HeightPercent() * v / WidthPercent() : HeightPercent()));
        var height = Number("FreeHeight", .01, 100000, v => s.SetTransformSize(
            constrainObjectSize ? WidthPercent() * v / HeightPercent() : WidthPercent(), v));
        var link = Ui.ProportionsLink("LinkObjectSize", constrainObjectSize);
        link.Click += (_, _) => constrainObjectSize = link.IsChecked == true;
        var scaleFields = PaintLayout.Columns("*,*,Auto", 6, Cell("W", width), Cell("H", height), link);
        var sizeLabel = Ui.Label(Locale.T("Size"), Palette.Secondary);
        var size = Ui.Label("");
        size.Name = "FreeTransformSize";
        size.HorizontalAlignment = HorizontalAlignment.Right;
        sizeLabel.VerticalAlignment = size.VerticalAlignment = VerticalAlignment.Center;
        var sizeRow = PaintLayout.Columns("Auto,*", 8, sizeLabel, size);
        sizeRow.MinHeight = 20;
        var styles = Ui.Switch("Scale styles", free.ScaleStyles, v => free.ScaleStyles = v);
        styles.IsEnabled = s.Transform!.Layers.Any(layer => layer.Shape != null || layer.Text != null);
        styles.Name = "ScaleStyles";
        Locale.Tip(styles, "Scale strokes, corners and effects of live shapes and text when applying.");
        body.Children.Add(Ui.Column(8, InspectorHeading("Scale"),
            Ui.Column(5, scaleFields, sizeRow), styles));
        body.Children.Add(InspectorRule());

        var angle = Number("FreeRotation", -360, 360, v => s.RotateFreeTransform(v - s.Transform!.Rotation));
        AutomationProperties.SetName(angle, Locale.T("Angle"));
        body.Children.Add(PaintLayout.Columns("*,*", 6, Ui.Label(Locale.T("Angle"), Palette.Secondary), GeometryCell(Icons.Create(Icons.Angle, 16), angle)));

        void Refresh()
        {
            if (session != s || s.FreeTransform != free || s.Transform == null) return;
            updating = true;
            try
            {
                for (int i = 0; i < dots.Count; i++)
                {
                    var chosen = free.Anchor == i;
                    dots[i].Background = chosen ? Palette.Foreground : Palette.Weak;
                    dots[i].Width = dots[i].Height = chosen ? 10 : 5;
                }
                var pivot = free.PreviewPivot(s.Transform);
                x.Value = (decimal)Math.Clamp(pivot.X, -100000, 100000);
                y.Value = (decimal)Math.Clamp(pivot.Y, -100000, 100000);
                RefreshOffsets(dx, dy);
                var frame = s.Transform.DisplaySize;
                size.Text = $"{frame.Width:0.##} × {frame.Height:0.##}{Locale.Unit(" px")}";
                width.Value = (decimal)WidthPercent();
                height.Value = (decimal)HeightPercent();
                angle.Value = (decimal)s.Transform.Rotation;
            }
            finally { updating = false; }
        }
        refreshTransformFields = Refresh;
        refreshOptions += Refresh;
        Refresh();
    }
}
