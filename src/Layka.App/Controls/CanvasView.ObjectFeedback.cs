using Avalonia.Input;
using Layka.Editing;
using Layka.Model;
using SkiaSharp;

namespace Layka.App.Controls;

public sealed partial class CanvasView
{
    private bool extendMarquee, directMarquee, measuring;
    private Guid? marqueeBackground;
    private const float MidpointHandleThreshold = 22;
    private GapGuide[] gapGuides = [];

    private IEnumerable<Guid> MarqueeObjects(SKPoint end)
    {
        var box = new SKRect(pressDocument.X, pressDocument.Y, end.X, end.Y).Standardized;
        var editor = session!;
        var scope = MoveGroupScope;
        if (scope != null && editor.PositionLocked(scope)) return [];
        return Collect(scope?.Children ?? editor.Document.Layers);

        IEnumerable<Guid> Collect(List<Layer> layers)
        {
            foreach (var layer in layers)
            {
                if (!layer.Visible || layer.Opacity <= 0 || layer.Locks.HasFlag(LayerLocks.Position)) continue;
                if (layer.Children.Count > 0)
                {
                    var children = Collect(layer.Children);
                    if (directMarquee)
                    {
                        foreach (var id in children) yield return id;
                    }
                    else if (children.Any()) yield return layer.Id;
                }
                else if (layer.Pixels != null && layer.ControlBounds is { IsEmpty: false } bounds &&
                    box.IntersectsWith(bounds) && !bounds.Contains(box))
                    yield return layer.Id;
            }
        }
    }

    // Derive the cursor from the displayed quad, including flips and perspective.
    internal static StandardCursorType FrameCursor(TransformHandle hit, SKPoint[] frame)
    {
        if (hit is TransformHandle.Rotate or TransformHandle.None or TransformHandle.Move) return TransformCursor(hit);
        var direction = hit switch
        {
            TransformHandle.TopLeft => Bisect(0),
            TransformHandle.TopRight => Bisect(1),
            TransformHandle.BottomRight => Bisect(2),
            TransformHandle.BottomLeft => Bisect(3),
            TransformHandle.Top => Normal(frame[1] - frame[0]),
            TransformHandle.Bottom => Normal(frame[2] - frame[3]),
            TransformHandle.Left => Normal(frame[3] - frame[0]),
            _ => Normal(frame[2] - frame[1])
        };
        var sector = (int)Math.Round(Math.Atan2(direction.Y, direction.X) * 4 / Math.PI);
        return (sector & 3) switch
        {
            0 => StandardCursorType.SizeWestEast,
            1 => StandardCursorType.TopLeftCorner,
            2 => StandardCursorType.SizeNorthSouth,
            _ => StandardCursorType.TopRightCorner
        };

        static SKPoint Normal(SKPoint edge) => new(-edge.Y, edge.X);
        SKPoint Bisect(int i)
        {
            var a = frame[(i + 1) % 4] - frame[i];
            var b = frame[(i + 3) % 4] - frame[i];
            return new(a.X * b.Length + b.X * a.Length, a.Y * b.Length + b.Y * a.Length);
        }
    }

    private GapGuide[] HoverDistances()
    {
        if (!measuring || !cursorInside || session?.Tool != Tool.Move || session.FreeTransform != null ||
            moveHover is not { } id || contextLayerId != null || session.Document.Find(id) is not { } target ||
            session.Document.SelectedLayerIds.Contains(id)) return [];
        var selected = session.SelectedRoots().Select(EditorSession.AlignmentBounds).Where(b => !b.IsEmpty).ToArray();
        var b = EditorSession.AlignmentBounds(target);
        if (selected.Length == 0 || b.IsEmpty) return [];
        var a = selected.Aggregate(SKRect.Union);
        var lines = new List<GapGuide>(4);
        Measure(a.Left, a.Right, b.Left, b.Right, a.Top, a.Bottom, b.Top, b.Bottom, true);
        Measure(a.Top, a.Bottom, b.Top, b.Bottom, a.Left, a.Right, b.Left, b.Right, false);
        return lines.ToArray();

        void Measure(float from, float to, float start, float end, float low, float high, float min, float max, bool x)
        {
            var cross = Math.Clamp((Math.Max(low, min) + Math.Min(high, max)) / 2,
                x ? low : min, x ? high : max);
            SKPoint At(float p) => x ? new(p, cross) : new(cross, p);
            void Add(float p, float q) { if (Math.Abs(p - q) > .01f) lines.Add(new(At(p), At(q))); }
            if (to <= start) Add(to, start);
            else if (end <= from) Add(end, from);
            else if (high > min && low < max)
            {
                Add(from, start);
                Add(to, end);
            }
        }
    }

    private string DragReadout(TransformEdit edit)
    {
        var unit = Locale.T("px");
        var frame = edit.Frame;
        if (draggingPivot && session?.FreeTransform is { } free)
            return $"X {free.Pivot.X:0.##}   Y {free.Pivot.Y:0.##} {unit}";
        if (handle == TransformHandle.Move)
        {
            var x = frame.Left - edit.StartFrame.Left;
            var y = frame.Top - edit.StartFrame.Top;
            return horizontalDrag switch
            {
                true => $"↔  ΔX {x:0.##} {unit}",
                false => $"↕  ΔY {y:0.##} {unit}",
                _ => $"ΔX {x:0.##}   ΔY {y:0.##} {unit}"
            };
        }
        if (handle == TransformHandle.Rotate) return $"{edit.Rotation:0.##}°";
        if (distortEdge || distortCorner >= 0)
        {
            var points = edit.Corners();
            return $"{points.Max(p => p.X) - points.Min(p => p.X):0.##} × {points.Max(p => p.Y) - points.Min(p => p.Y):0.##} {unit}";
        }
        var w = Math.Abs(frame.Width);
        var h = Math.Abs(frame.Height);
        var initial = session?.FreeTransform?.OriginalFrame ?? edit.StartFrame;
        var size = $"{w:0.##} × {h:0.##} {unit}";
        if (initial.Width <= 0 || initial.Height <= 0) return size;
        return $"{size}   {100 * w / initial.Width:0.#}% × {100 * h / initial.Height:0.#}%";
    }

    private void CaptureObjectFeedback(List<Action<SKCanvas>> steps, SKMatrix view, float hair)
    {
        if (drag == Drag.ObjectMarquee)
        {
            var rect = view.MapRect(new SKRect(pressDocument.X, pressDocument.Y, currentDocument.X, currentDocument.Y).Standardized);
            steps.Add(canvas =>
            {
                using var fill = new SKPaint { Color = Accent.WithAlpha(32) };
                canvas.DrawRect(rect, fill);
                fill.Style = SKPaintStyle.Stroke;
                fill.StrokeWidth = 1.5f * hair;
                fill.Color = Accent;
                canvas.DrawRect(rect, fill);
            });
            return;
        }
        var moving = drag == Drag.Transform && !libraryCopyOver && Distance(pressScreen, cursorScreen) > 2;
        var gaps = moving ? gapGuides : drag == Drag.None ? HoverDistances() : [];
        var readout = moving && session?.Transform is { } edit ? DragReadout(edit) : null;
        if (gaps.Length == 0 && readout == null) return;
        var cursor = new SKPoint((float)cursorScreen.X, (float)cursorScreen.Y);
        var width = (float)Bounds.Width;
        var height = (float)Bounds.Height;
        steps.Add(canvas =>
        {
            using var font = new SKFont(SKTypeface.Default, 12);
            using var text = new SKPaint { Color = SKColors.White, IsAntialias = true };
            using var paint = new SKPaint { IsAntialias = true, StrokeWidth = 1.5f * hair };
            void Badge(string label, float x, float y, SKColor color, bool pointer)
            {
                var w = font.MeasureText(label) + 14;
                if (!pointer) x -= w / 2;
                else
                {
                    x += x + 18 + w > width ? -w - 16 : 16;
                    y += y + 44 > height ? -38 : 18;
                }
                x = Math.Clamp(x, 3, Math.Max(3, width - w - 3));
                y = Math.Clamp(y, 3, Math.Max(3, height - 25));
                paint.Color = color;
                canvas.DrawRoundRect(SKRect.Create(x, y, w, 22), 5, 5, paint);
                canvas.DrawText(label, x + 7, y + 15, SKTextAlign.Left, font, text);
            }
            foreach (var gap in gaps)
            {
                var a = view.MapPoint(gap.From);
                var b = view.MapPoint(gap.To);
                var horizontal = gap.From.Y == gap.To.Y;
                var tick = horizontal ? new SKPoint(0, 5) : new SKPoint(5, 0);
                paint.Color = new SKColor(255, 61, 200);
                canvas.DrawLine(a, b, paint);
                canvas.DrawLine(a - tick, a + tick, paint);
                canvas.DrawLine(b - tick, b + tick, paint);
                Badge($"{SKPoint.Distance(gap.From, gap.To):0.##}", (a.X + b.X) / 2, (a.Y + b.Y) / 2 - (horizontal ? 28 : 11),
                    new SKColor(177, 23, 127), false);
            }
            if (readout != null) Badge(readout, cursor.X, cursor.Y, new SKColor(31, 34, 40, 241), true);
        });
    }
}
