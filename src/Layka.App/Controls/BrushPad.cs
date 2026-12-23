using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Layka.Painting;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Controls;

/// <summary>One replayable gesture. The same input filter and rasterizer handle the pad and the canvas.</summary>
internal sealed class BrushPad : Control
{
    private const int W = 360, H = 300;
    private readonly List<BrushSample> trace = [];
    private readonly SKBitmap paper = Pixels.NewColor(W, H);
    private readonly SKBitmap swatches = Pixels.NewColor(W, H);
    private BrushSettings settings = BrushSettings.PaintDefaults;
    private double calibration = 1;
    private BrushStroke? live;
    private BrushInput filter;
    private Bitmap? frame;
    private IPointer? pointer;
    private int revision;
    private bool rendering, closed;
    private double time;
    internal int SampleCount => trace.Count;
    internal Action<BrushSample>? PenChanged { get; set; }

    public BrushPad()
    {
        Width = W;
        Height = H;
        ClipToBounds = true;
        paper.Erase(new SKColor(243, 243, 241));
        swatches.Erase(new SKColor(243, 243, 241));
        using var canvas = new SKCanvas(swatches);
        using var paint = new SKPaint { Color = new SKColor(243, 173, 80) };
        canvas.DrawRect(96, 0, 52, H, paint);
        paint.Color = new SKColor(100, 179, 166);
        canvas.DrawRect(210, 0, 52, H, paint);
        Demo();
    }

    public void Demo()
    {
        trace.Clear();
        for (int i = 0; i <= 160; i++)
        {
            var t = i / 160f;
            trace.Add(new(new SKPoint(34 + 292 * t, 150 - 68 * MathF.Sin(2 * MathF.PI * t)),
                .04f + .96f * MathF.Sin(MathF.PI * t), 45 * t, -18, t * 180, i * 5));
        }
        Replay();
    }

    public void Update(BrushSettings brush, double pressure)
    {
        settings = brush with { Size = Math.Min(brush.Size, 120) };
        calibration = pressure;
        Replay();
    }

    private static BrushSample Calibrate(BrushSample sample, double pressure) =>
        sample with { Pressure = (float)Math.Pow(sample.Pressure, pressure) };

    private BrushStroke Start(BrushSettings brush, BrushSample first, out BrushInput input)
    {
        input = new(first);
        var wet = brush.Pickup > 0 || brush.Dilution > 0 || brush.Depletion > 0;
        var stroke = new BrushStroke(wet ? swatches : paper, brush, BrushMode.Paint, wet ? new SKColor(53, 63, 160) : new SKColor(37, 39, 43));
        stroke.AddSample(input.Current);
        return stroke;
    }

    private static void Finish(BrushStroke stroke, BrushInput input)
    {
        if (input.Current.Position != input.Pointer) stroke.AddSample(input.Current with { Position = input.Pointer });
    }

    private async void Replay()
    {
        revision++;
        if (rendering || closed || pointer != null) return;
        rendering = true;
        try
        {
            while (!closed && pointer == null)
            {
                await Task.Delay(28);
                if (closed || pointer != null) return;
                var version = revision;
                var path = trace.ToArray();
                var brush = settings;
                var pressure = calibration;
                using var working = await Task.Run(() =>
                {
                    using var stroke = Start(brush, Calibrate(path[0], pressure), out var input);
                    for (int i = 1; i < path.Length; i++)
                    {
                        if (Volatile.Read(ref revision) != version) return stroke.Working;
                        if (input.Move(Calibrate(path[i], pressure), brush, 1)) stroke.AddSample(input.Current);
                    }
                    Finish(stroke, input);
                    return stroke.Working;
                });
                if (closed || pointer != null) return;
                if (revision != version) continue;
                Present(working);
                return;
            }
        }
        finally
        {
            rendering = false;
            if (closed) DisposeSurfaces();
        }
    }

    private void Present(SKBitmap bitmap)
    {
        frame?.Dispose();
        frame = Ui.ToAvaloniaBitmap(bitmap, W);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        if (live != null)
        {
            frame?.Dispose();
            frame = Ui.ToAvaloniaBitmap(live.Working, W);
        }
        if (frame != null) context.DrawImage(frame, new Rect(Bounds.Size));
    }

    private static BrushSample Read(PointerPoint point, double timestamp) =>
        TabletInput.Read(point, new((float)point.Position.X, (float)point.Position.Y), timestamp, 1);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (pointer != null || closed) return;
        revision++;
        pointer = e.Pointer;
        pointer.Capture(this);
        trace.Clear();
        trace.Add(Read(e.GetCurrentPoint(this), time = e.Timestamp));
        live = Start(settings, Calibrate(trace[0], calibration), out filter);
        PenChanged?.Invoke(trace[0]);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer != pointer || live == null) return;
        var points = e.GetIntermediatePoints(this);
        var dt = Math.Max(0, e.Timestamp - time) / Math.Max(1, points.Count);
        for (int i = 0; i < points.Count && trace.Count < 8192; i++)
        {
            var sample = Read(points[i], e.Timestamp - dt * (points.Count - 1 - i));
            trace.Add(sample);
            if (filter.Move(Calibrate(sample, calibration), settings, 1)) live.AddSample(filter.Current);
        }
        time = e.Timestamp;
        PenChanged?.Invoke(trace[^1]);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (pointer != e.Pointer) return;
        var end = Read(e.GetCurrentPoint(this), e.Timestamp);
        if (live != null && end.Position != trace[^1].Position)
        {
            var sample = trace[^1] with { Position = end.Position, Time = end.Time };
            trace.Add(sample);
            if (filter.Move(Calibrate(sample, calibration), settings, 1)) live.AddSample(filter.Current);
        }
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (pointer != e.Pointer || live == null) return;
        Finish(live, filter);
        Present(live.Working);
        Release();
    }

    private void Release()
    {
        live?.Working.Dispose();
        live?.Dispose();
        live = null;
        pointer = null;
    }

    private void DisposeSurfaces()
    {
        paper.Dispose();
        swatches.Dispose();
    }

    public void Shutdown()
    {
        closed = true;
        revision++;
        Release();
        frame?.Dispose();
        frame = null;
        if (!rendering) DisposeSurfaces();
    }
}
