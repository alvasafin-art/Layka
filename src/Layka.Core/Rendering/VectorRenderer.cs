using Layka.Model;
using Layka.Text;
using SkiaSharp;

namespace Layka.Rendering;

/// <summary>Draws local geometry directly into the destination, at its current transform.</summary>
internal static class VectorRenderer
{
    internal static void Draw(SKCanvas canvas, VectorSource source)
    {
        if (source.Shape is { } shape) DrawShape(canvas, shape, source.Size, source.Profile, straightEdges: true);
        else new TextLayout(source.Text!).Draw(canvas, source.Profile.Space);
    }

    internal static SKBitmap Thumbnail(VectorSource source)
    {
        var scale = 68f / Math.Max(source.Size.Width, source.Size.Height);
        var w = Math.Max(1, (int)Math.Round(source.Size.Width * scale));
        var h = Math.Max(1, (int)Math.Round(source.Size.Height * scale));
        var result = Pixels.NewWorkingColor(w, h, ColorDepth.Eight, source.Profile);
        using var canvas = new SKCanvas(result);
        canvas.Clear();
        canvas.Scale((float)w / source.Size.Width, (float)h / source.Size.Height);
        Draw(canvas, source);
        return result;
    }

    internal static SKBitmap RenderShape(ShapeStyle style, int width, int height, ColorDepth depth = ColorDepth.Eight, Layka.ColorManagement.RgbProfile? profile = null, int? rasterWidth = null, int? rasterHeight = null)
    {
        style = style.Clamped();
        var pixels = Pixels.NewWorkingColor(rasterWidth ?? width, rasterHeight ?? height, depth, profile ?? Layka.ColorManagement.RgbProfile.Srgb);
        using var canvas = new SKCanvas(pixels);
        if (pixels.Width != width || pixels.Height != height) canvas.Scale((float)pixels.Width / width, (float)pixels.Height / height);
        DrawShape(canvas, style, new SKSizeI(width, height), profile ?? Layka.ColorManagement.RgbProfile.Srgb);
        return pixels;
    }

    private static void DrawShape(SKCanvas canvas, ShapeStyle style, SKSizeI pixels, Layka.ColorManagement.RgbProfile profile, bool straightEdges = false)
    {
        int width = pixels.Width, height = pixels.Height;
        using var paint = new SKPaint { IsAntialias = true };
        // Draw aligned strokes from exactly the same curve the node editor presents.
        if (style.StrokeOptions != null && style.Kind is not (ShapeKind.Line or ShapeKind.Path))
            style = style with { Kind = ShapeKind.Path, Path = ShapeOutline(style, pixels), Corners = null };
        using var gradientPath = style.FillGradient?.Angular == true || style.StrokeGradient?.Angular == true
            ? style.Path?.Build(width, height) : null;
        var gradientBounds = gradientPath?.TightBounds;
        using var fillShader = style.FillGradient?.Shader(SKRect.Create(width, height), profile.Space, gradientBounds, profile);
        using var strokeShader = style.StrokeEnabled && style.Stroke != null ? style.StrokeGradient?.Shader(SKRect.Create(width, height), profile.Space, gradientBounds, profile) : null;
        var strokeWidth = style.Kind == ShapeKind.Line ? (float)style.LineWidth
            : style.StrokeEnabled && style.Stroke != null ? (float)Math.Min(style.StrokeWidth, Math.Min(width, height)) : 0;
        using var dash = style.StrokeEnabled && strokeWidth > 0 ? style.Dash?.CreateEffect(strokeWidth) : null;
        paint.SetColor((SKColorF)new SKColor(style.Fill), profile.Space);
        paint.Shader = fillShader;
        if (style.Kind == ShapeKind.Line)
        {
            var thickness = (float)style.LineWidth;
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = thickness;
            paint.StrokeCap = SKStrokeCap.Round;
            paint.PathEffect = dash;
            var inset = new SKPoint(Math.Min(thickness, width) / 2, Math.Min(thickness, height) / 2);
            var from = style.StartX is { } sx && style.StartY is { } sy ? new SKPoint((float)(sx * width), (float)(sy * height)) : inset;
            var to = style.EndX is { } ex && style.EndY is { } ey ? new SKPoint((float)(ex * width), (float)(ey * height)) : new SKPoint(width - inset.X, height - inset.Y);
            if (style.StrokeEnabled && style.StrokeOptions != null)
            {
                using var centerline = VectorStrokeGeometry.Line(style, width, height);
                using var ink = VectorStrokeGeometry.Build(centerline, style, thickness);
                paint.Style = SKPaintStyle.Fill; paint.PathEffect = null;
                canvas.DrawPath(ink, paint);
            }
            else if (style.StrokeEnabled) canvas.DrawLine(from, to, paint);
        }
        else
        {
            var inset = strokeWidth / 2;
            var rect = new SKRect(inset, inset, width - inset, height - inset);
            void Draw()
            {
                if ((style.IsRadial() || style.Corners != null ? style.ParametricOutline(width, height, inset) : style.Path) is { } geometry)
                {
                    using var path = gradientPath == null ? geometry.Build(width, height, closedOnly: false, straightEdges: straightEdges) : null;
                    canvas.DrawPath(gradientPath ?? path!, paint);
                }
                else if (style.Kind == ShapeKind.Ellipse) canvas.DrawOval(rect, paint);
                else if (style.Kind == ShapeKind.RoundedRectangle)
                {
                    var radius = (float)Math.Max(0, Math.Min(style.CornerRadius, Math.Min(width, height) / 2.0) - inset);
                    canvas.DrawRoundRect(rect, radius, radius, paint);
                }
                else canvas.DrawRect(rect, paint);
            }
            if (style.FillEnabled && !style.FillOpenContours && style.Path is { Closed: true, IsFullyClosed: false } mixed)
            {
                using var closedContours = mixed.Build(width, height, closedOnly: true, straightEdges: straightEdges);
                canvas.DrawPath(closedContours, paint);
            }
            else if (style.FillEnabled) Draw();
            if (style.StrokeEnabled && style.Stroke is { } stroke && strokeWidth > 0)
            {
                paint.Shader = strokeShader;
                paint.SetColor((SKColorF)new SKColor(stroke), profile.Space);
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = strokeWidth;
                paint.PathEffect = dash;
                if (style.RoundCaps) paint.StrokeCap = SKStrokeCap.Round;
                if (style.StrokeOptions != null && style.Path is { } path)
                {
                    using var centerline = path.Build(width, height);
                    using var ink = VectorStrokeGeometry.Build(centerline, style, (float)style.StrokeWidth);
                    paint.Style = SKPaintStyle.Fill; paint.PathEffect = null;
                    canvas.DrawPath(ink, paint);
                }
                else Draw();
            }
        }
    }

    internal static VectorPath ShapeOutline(ShapeStyle style, SKSizeI pixels)
    {
        double w=pixels.Width, h=pixels.Height;
        if (style.IsRadial() || style.Corners != null) return style.ParametricOutline(w, h, style.OutlineInset(w, h));
        var nodes=new List<BezierNode>();
        void Corner(double x,double y)
        {
            var point=BezierNode.Corner(x/w,y/h);
            if(nodes.Count==0 || nodes[^1].X!=point.X || nodes[^1].Y!=point.Y) nodes.Add(point);
        }
        void Arc(double x1,double y1,double x2,double y2,double x,double y)
        {
            nodes[^1]=nodes[^1] with { OutX=x1/w, OutY=y1/h };
            nodes.Add(BezierNode.Corner(x/w,y/h) with { InX=x2/w, InY=y2/h });
        }
        bool line=style.Kind==ShapeKind.Line;
        if(line)
        {
            double dx=Math.Min(style.LineWidth,w)/2, dy=Math.Min(style.LineWidth,h)/2;
            Corner(style.StartX*w ?? dx, style.StartY*h ?? dy);
            Corner(style.EndX*w ?? w-dx, style.EndY*h ?? h-dy);
            if(nodes.Count==1) nodes.Add(nodes[0]);
        }
        else
        {
            double inset=style.OutlineInset(w,h);
            double l=inset,t=inset,r=w-inset,b=h-inset;
            double radius=style.Kind==ShapeKind.RoundedRectangle ? Math.Clamp(style.CornerRadius-(style.StrokeOptions == null ? inset : 0),0,Math.Min(r-l,b-t)/2) : 0;
            double rx=style.Kind==ShapeKind.Ellipse ? (r-l)/2 : radius;
            double ry=style.Kind==ShapeKind.Ellipse ? (b-t)/2 : radius;
            if(rx==0 || ry==0) { Corner(l,t); Corner(r,t); Corner(r,b); Corner(l,b); }
            else
            {
                const double k=.5522847498307936;
                Corner(r-rx,t); Arc(r-rx+k*rx,t,r,t+ry-k*ry,r,t+ry);
                Corner(r,b-ry); Arc(r,b-ry+k*ry,r-rx+k*rx,b,r-rx,b);
                Corner(l+rx,b); Arc(l+rx-k*rx,b,l,b-ry+k*ry,l,b-ry);
                Corner(l,t+ry); Arc(l,t+ry-k*ry,l+rx-k*rx,t,l+rx,t);
                if(nodes[^1].X==nodes[0].X && nodes[^1].Y==nodes[0].Y)
                {
                    nodes[0]=nodes[0] with { InX=nodes[^1].InX,InY=nodes[^1].InY };
                    nodes.RemoveAt(nodes.Count-1);
                }
            }
        }
        return new VectorPath { Nodes=nodes.ToArray(), Closed=!line };
    }
}
