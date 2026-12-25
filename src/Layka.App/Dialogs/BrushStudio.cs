using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Layka.App.Controls;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Painting;

namespace Layka.App.Dialogs;

internal sealed class BrushStudio : DialogWindow
{
    private readonly EditorSession session;
    private readonly BrushPad pad = new();
    private readonly StackPanel fields = new() { Spacing = 16, Margin = new Thickness(0, 0, 12, 0) };
    private enum Slot { Primary, Grain, Secondary }
    private bool flowCurve;
    private readonly BrushSettings initial;
    private readonly double initialCalibration;
    private readonly Button[] tabs;
    private int selected;
    private bool alpha;
    internal BrushSettings Result { get; private set; }
    internal double Calibration { get; private set; }

    internal BrushStudio(EditorSession target, double calibration) : this(target, calibration, new StackPanel()) { }

    private BrushStudio(EditorSession target, double calibration, StackPanel body) : base("Brush studio", body, "Apply")
    {
        session = target;
        Result = initial = target.Brush;
        Calibration = initialCalibration = calibration;
        tabs = new[] { "Brush tip", "Pen input", "Motion", "Grain", "Dual tip", "Mixing" }
            .Select((name, i) => Ui.TextButton(name, () => ShowPage(i))).ToArray();
        body.Margin = new Thickness(6, 8, 6, 6);
        var pages = Ui.Column(10, Ui.Segments(tabs[..3]), Ui.Segments(tabs[3..]));
        pages.Margin = new Thickness(0, 0, 12, 0);
        Buttons.Margin = new Thickness(6, 16, 6, 6);
        foreach (var tab in tabs) tab.MinHeight = 32;
        var controls = Ui.Column(20, pages, new ScrollViewer { Content = fields, Height = 382 });
        var caption = Ui.Label(Locale.T("Draw a stroke to compare settings."), Palette.Secondary, 12);
        pad.PenChanged = sample => caption.Text =
            $"{Locale.T("Pressure")} {sample.Pressure:P0}   ·   {Locale.T("Pen tilt")} {sample.TiltX:0}° / {sample.TiltY:0}°   ·   {Locale.T("Rotation")} {sample.Twist:0}°";
        var sensitivity = Ui.SliderField("Pen sensitivity", 100 / Calibration, 20, 500,
            v => { Calibration = 100 / v; Change(Result); }, width: double.NaN, reset: 100);
        sensitivity.Unit = " %";
        var right = Ui.Column(16, PaintLayout.Columns("*,Auto", 8,
                Ui.Label(Locale.T("Test stroke"), weight: FontWeight.SemiBold), Ui.TextButton("Example", () => { pad.Demo(); caption.Text = Locale.T("Draw a stroke to compare settings."); })),
            new Border { Child = pad, Background = Brushes.White, ClipToBounds = true, CornerRadius = Palette.FieldRadius },
            caption, Ui.Separator(false), Ui.Column(10, sensitivity, PaintLayout.Caption(Locale.T("Sensitivity applies to all brushes."))));
        body.Children.Add(PaintLayout.Columns("364,360", 16, controls, right));
        AddSecondaryAction("Reset", () => { Calibration = initialCalibration; sensitivity.Value = 100 / Calibration; Change(initial); ShowPage(selected); });
        Closed += (_, _) => pad.Shutdown();
        ShowPage(0);
        Change(initial);
    }

    private void Change(BrushSettings brush)
    {
        Result = brush;
        pad.Update(Result, Calibration);
    }

    private void Field(string label, double value, double min, double max, Action<double> apply, string unit = " %")
    {
        var slider = Ui.SliderField(label, value, min, max, apply, width: double.NaN);
        slider.Unit = unit;
        fields.Children.Add(slider);
    }

    private void Toggle(string label, bool value, Action<bool> apply) => fields.Children.Add(Ui.Switch(label, value, apply));

    private void Choice<T>(string label, T current, Func<T, string> name, Action<T> apply) where T : struct, Enum
    {
        var choices = Ui.Combo(Enum.GetValues<T>(), current, name, apply, 172);
        PaintLayout.FormatInput(choices);
        fields.Children.Add(PaintLayout.Columns("*,172", 8, PaintLayout.Caption(Locale.T(label)), choices));
    }

    private void ShowPage(int index)
    {
        selected = index;
        for (int i = 0; i < tabs.Length; i++) Ui.SelectSegment(tabs[i], i == index);
        fields.Children.Clear();
        if (fields.Parent is ScrollViewer scroller) scroller.Offset = default;
        var b = Result;
        switch (index)
        {
            case 0:
                Field("Size", b.Size, 1, BrushSettings.MaxEditorDiameter, v => Change(Result with { Size = v }), " px");
                if (b.Tip == null) Field("Hardness", b.Hardness * 100, 0, 100, v => Change(Result with { Hardness = v / 100 }));
                Field("Roundness", b.TipRoundness * 100, 10, 100, v => Change(Result with { Roundness = v / 100 }));
                var dial = new AngleDial(b.TipAngle, -180, 180, AngleDialStyle.Line)
                {
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Margin = new Thickness(96, 0, 0, 0)
                };
                var degrees = Ui.SliderField("Tip angle", b.TipAngle, -180, 180, v =>
                {
                    dial.Value = v;
                    Change(Result with { Angle = v });
                }, width: double.NaN, reset: 0);
                degrees.Unit = "°";
                dial.Changed += v => { degrees.Value = v; Change(Result with { Angle = v }); };
                fields.Children.Add(new Grid { Children = { degrees, dial } });
                var spacing = Ui.SliderField("Spacing", b.Spacing * 100, 1, 1000,
                    v => Change(Result with { Spacing = v / 100 }), width: double.NaN, reset: BrushSettings.DefaultPaintSpacing * 100);
                spacing.Unit = " %";
                spacing.IsEnabled = b.SeparateStamps;
                if (b.SupportsSweep)
                    Toggle("Separate stamps", b.SeparateStamps, v =>
                    {
                        Change(Result with { StampMode = v });
                        spacing.IsEnabled = Result.SeparateStamps;
                    });
                fields.Children.Add(spacing);
                Field("Flow", b.Flow * 100, 1, 100, v => Change(Result with { Flow = v / 100 }));
                Field("Opacity", b.Opacity * 100, 1, 100, v => Change(Result with { Opacity = v / 100 }));
                Source(Slot.Primary);
                break;
            case 1:
                var size = Ui.TextButton("Size response", () => { flowCurve = false; ShowPage(1); });
                var flow = Ui.TextButton("Flow response", () => { flowCurve = true; ShowPage(1); });
                fields.Children.Add(Ui.Segments(size, flow));
                size.MinHeight = flow.MinHeight = 32;
                Ui.SelectSegment(size, !flowCurve);
                Ui.SelectSegment(flow, flowCurve);
                var useFlow = flowCurve;
                var graph = new BrushCurve(useFlow ? "Flow response" : "Size response", useFlow
                    ? b.FlowResponse ?? BrushResponse.FromExponent(b.FlowCurve)
                    : b.SizeResponse ?? BrushResponse.FromExponent(b.PressureCurve),
                    v => Change(useFlow ? Result with { FlowResponse = v } : Result with { SizeResponse = v }));
                graph.IsEnabled = useFlow ? b.PressureFlow : b.PressureSize;
                Toggle(useFlow ? "Pressure flow" : "Pressure size", graph.IsEnabled, v =>
                {
                    graph.IsEnabled = v;
                    Change(useFlow ? Result with { PressureFlow = v } : Result with { PressureSize = v });
                });
                fields.Children.Add(graph);
                if (!useFlow) Field("Minimum size", b.MinimumSize * 100, 0, 100, v => Change(Result with { MinimumSize = v / 100 }));
                Field("Pressure smoothing", b.PressureSmoothing * 100, 0, 100, v => Change(Result with { PressureSmoothing = v / 100 }));
                Field("Size from tilt", b.TiltSize * 100, 0, 300, v => Change(Result with { TiltSize = v / 100 }));
                break;
            case 2:
                Choice("Stabilizer", b.Stabilizer, v => v == BrushStabilizer.String ? "Pulled string" : "Adaptive",
                    v => Change(Result with { Stabilizer = v }));
                Field("Smoothing", b.Smoothing, 0, 100, v => Change(Result with { Smoothing = v }), "");
                Choice("Orientation", b.Orientation, v => v switch
                {
                    BrushOrientation.Direction => "Stroke direction", BrushOrientation.Tilt => "Pen tilt",
                    BrushOrientation.Twist => "Barrel rotation", _ => "Fixed"
                }, v => Change(Result with { Orientation = v }));
                Field("Scatter", b.Scatter * 100, 0, 1000, v => Change(Result with { Scatter = v / 100 }));
                Field("Size jitter", b.SizeJitter * 100, 0, 100, v => Change(Result with { SizeJitter = v / 100 }));
                Field("Angle jitter", b.RotationJitter, 0, 180, v => Change(Result with { RotationJitter = v }), "°");
                Field("Thin at speed", b.SpeedSize * 100, 0, 100, v => Change(Result with { SpeedSize = v / 100 }));
                Field("Reduce flow at speed", b.SpeedFlow * 100, 0, 100, v => Change(Result with { SpeedFlow = v / 100 }));
                Toggle("Full brush outline", b.FullCursor, v => Change(Result with { FullCursor = v }));
                break;
            case 3:
                Source(Slot.Grain);
                if (b.Grain == null) break;
                Field("Grain depth", b.GrainDepth * 100, 0, 100, v => Change(Result with { GrainDepth = v / 100 }));
                Field("Grain scale", b.GrainScale * 100, 5, 1000, v => Change(Result with { GrainScale = v / 100 }));
                Toggle("Move with tip", b.MovingGrain, v => Change(Result with { MovingGrain = v }));
                break;
            case 4:
                Source(Slot.Secondary);
                if (b.Secondary == null) break;
                Choice("Combine", b.Combine, v => v switch
                {
                    BrushCombine.Cutout => "Cut out", BrushCombine.Darken => "Minimum", _ => "Multiply"
                }, v => Change(Result with { Combine = v }));
                Field("Secondary size", b.SecondaryScale * 100, 5, 400, v => Change(Result with { SecondaryScale = v / 100 }));
                Field("Secondary angle", b.SecondaryAngle, -180, 180, v => Change(Result with { SecondaryAngle = v }), "°");
                Field("Strength", b.SecondaryDepth * 100, 0, 100, v => Change(Result with { SecondaryDepth = v / 100 }));
                break;
            case 5:
                fields.Children.Add(PaintLayout.Caption(Locale.T("Mixes paint on the active RGB layer.")));
                Field("Color pickup", b.Pickup * 100, 0, 100, v => Change(Result with { Pickup = v / 100 }));
                Field("Dilution", b.Dilution * 100, 0, 100, v => Change(Result with { Dilution = v / 100 }));
                Field("Paint depletion", b.Depletion * 100, 0, 100, v => Change(Result with { Depletion = v / 100 }));
                break;
        }
    }

    private void Source(Slot slot)
    {
        var mask = slot switch { Slot.Grain => Result.Grain, Slot.Secondary => Result.Secondary, _ => Result.Tip };
        var image = Ui.TextButton("Load image…", () => _ = LoadMask(slot, false));
        var canvas = Ui.TextButton(session.Selection != null ? "From selection" : "From canvas", () => _ = LoadMask(slot, true));
        image.HorizontalAlignment = canvas.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        fields.Children.Add(PaintLayout.Columns("*,*", 8, image, canvas));
        Toggle("Use alpha on load", alpha, v => alpha = v);
        if (mask == null) return;
        var invert = Ui.Switch("Invert", slot switch
        {
            Slot.Grain => Result.InvertGrain, Slot.Secondary => Result.InvertSecondary, _ => Result.InvertTip
        }, v => Change(slot switch
        {
            Slot.Grain => Result with { InvertGrain = v }, Slot.Secondary => Result with { InvertSecondary = v },
            _ => Result with { InvertTip = v }
        }));
        fields.Children.Add(PaintLayout.Columns("*,Auto,Auto", 10, PaintLayout.Caption($"{mask.Width} × {mask.Height}"), invert,
            Ui.TextButton("Remove", () => SetMask(slot, null))));
    }

    private void SetMask(Slot slot, BrushMask? mask)
    {
        Change(slot switch
        {
            Slot.Grain => Result with { Grain = mask, InvertGrain = false },
            Slot.Secondary => Result with { Secondary = mask, InvertSecondary = false },
            _ => Result with { Tip = mask, InvertTip = false, Spacing = mask == null ? Result.Spacing : Math.Max(.08, Result.Spacing) }
        });
        ShowPage(selected);
    }

    private async Task LoadMask(Slot slot, bool fromCanvas)
    {
        try
        {
            var useAlpha = alpha;
            BrushMask result;
            if (fromCanvas)
            {
                // Modal studio owns no document pixels. Finish sampling borrowed planes before returning control.
                result = BrushMask.FromPixels(session.Composite(), session.Selection, useAlpha);
            }
            else
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = Locale.T("Load image…"), AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType(Locale.T("Image")) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"] }]
                });
                if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
                result = await Task.Run(() =>
                {
                    if (new FileInfo(path).Length > DocumentLimits.MaxBrushFileBytes) throw new InvalidDataException();
                    using var file = File.OpenRead(path);
                    using var image = ImageFiles.Load(file, Path.GetFileName(path), ColorDepth.Eight);
                    return BrushMask.FromPixels(image, alpha: useAlpha);
                });
            }
            if (IsVisible) SetMask(slot, result);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (IsVisible) await Prompts.Alert(this, "Brush studio", "Unable to read this brush image.");
        }
    }
}
