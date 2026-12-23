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
    private readonly StackPanel fields = Ui.Column(8);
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
        tabs = new[] { "Brush tip", "Pen input", "Motion", "Grain" }
            .Select((name, i) => Ui.TextButton(name, () => ShowPage(i))).ToArray();
        var controls = Ui.Column(12, Ui.Segments(tabs), new ScrollViewer { Content = fields, Height = 333 });
        var caption = Ui.Label(Locale.T("Draw a stroke to compare settings."), Palette.Secondary, 12);
        pad.PenChanged = sample => caption.Text =
            $"{Locale.T("Pressure")} {sample.Pressure:P0}   ·   {Locale.T("Pen tilt")} {sample.TiltX:0}° / {sample.TiltY:0}°   ·   {Locale.T("Rotation")} {sample.Twist:0}°";
        var right = Ui.Column(10, PaintLayout.Columns("*,Auto", 8,
                Ui.Label(Locale.T("Test stroke"), weight: FontWeight.SemiBold), Ui.TextButton("Example", () => { pad.Demo(); caption.Text = Locale.T("Draw a stroke to compare settings."); })),
            new Border { Child = pad, Background = Brushes.White, ClipToBounds = true, CornerRadius = Palette.FieldRadius },
            caption);
        body.Children.Add(PaintLayout.Columns("354,360", 18, controls, right));
        AddSecondaryAction("Reset", () => { Calibration = initialCalibration; Change(initial); ShowPage(selected); });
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
        var slider = Ui.SliderField(label, value, min, max, apply, width: 332);
        slider.Width = 332;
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
                var angle = Ui.AngleField("Tip angle", b.TipAngle, -180, 180, v => Change(Result with { Angle = v }),
                    332, AngleDialStyle.Line, reset: 0);
                fields.Children.Add(angle);
                Field("Spacing", b.Spacing * 100, 1, 1000, v => Change(Result with { Spacing = v / 100 }));
                Field("Flow", b.Flow * 100, 1, 100, v => Change(Result with { Flow = v / 100 }));
                Field("Opacity", b.Opacity * 100, 1, 100, v => Change(Result with { Opacity = v / 100 }));
                Source(false);
                break;
            case 1:
                Toggle("Pressure size", b.PressureSize, v => Change(Result with { PressureSize = v }));
                Field("Minimum size", b.MinimumSize * 100, 0, 100, v => Change(Result with { MinimumSize = v / 100 }));
                Field("Size response", 100 / b.PressureCurve, 20, 500, v => Change(Result with { PressureCurve = 100 / v }));
                Toggle("Pressure flow", b.PressureFlow, v => Change(Result with { PressureFlow = v }));
                Field("Flow response", 100 / b.FlowCurve, 20, 500, v => Change(Result with { FlowCurve = 100 / v }));
                Field("Pressure smoothing", b.PressureSmoothing * 100, 0, 100, v => Change(Result with { PressureSmoothing = v / 100 }));
                Field("Size from tilt", b.TiltSize * 100, 0, 300, v => Change(Result with { TiltSize = v / 100 }));
                fields.Children.Add(Ui.Separator(false));
                Field("Pen sensitivity", 100 / Calibration, 20, 500, v => { Calibration = 100 / v; Change(Result); });
                fields.Children.Add(PaintLayout.Caption(Locale.T("Sensitivity applies to all brushes.")));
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
                Toggle("Full brush outline", b.FullCursor, v => Change(Result with { FullCursor = v }));
                break;
            case 3:
                Source(true);
                if (b.Grain == null) break;
                Field("Grain depth", b.GrainDepth * 100, 0, 100, v => Change(Result with { GrainDepth = v / 100 }));
                Field("Grain scale", b.GrainScale * 100, 5, 1000, v => Change(Result with { GrainScale = v / 100 }));
                Toggle("Move with tip", b.MovingGrain, v => Change(Result with { MovingGrain = v }));
                break;
        }
    }

    private void Source(bool grain)
    {
        var mask = grain ? Result.Grain : Result.Tip;
        fields.Children.Add(Ui.Row(6, Ui.TextButton("Load image…", () => _ = LoadMask(grain, false)),
            Ui.TextButton(session.Selection != null ? "From selection" : "From canvas", () => _ = LoadMask(grain, true))));
        Toggle("Use alpha on load", alpha, v => alpha = v);
        if (mask == null) return;
        var invert = Ui.Switch("Invert", grain ? Result.InvertGrain : Result.InvertTip,
            v => Change(grain ? Result with { InvertGrain = v } : Result with { InvertTip = v }));
        fields.Children.Add(Ui.Row(10, PaintLayout.Caption($"{mask.Width} × {mask.Height}"), invert,
            Ui.TextButton("Remove", () => SetMask(grain, null))));
    }

    private void SetMask(bool grain, BrushMask? mask)
    {
        Change(grain ? Result with { Grain = mask, InvertGrain = false } :
            Result with { Tip = mask, InvertTip = false, Spacing = mask == null ? Result.Spacing : Math.Max(.08, Result.Spacing) });
        ShowPage(selected);
    }

    private async Task LoadMask(bool grain, bool fromCanvas)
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
            if (IsVisible) SetMask(grain, result);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (IsVisible) await Prompts.Alert(this, "Brush studio", "Unable to read this brush image.");
        }
    }
}
