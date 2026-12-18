using SkiaSharp;

namespace Layka.App.Tests;

internal static class TestArtwork
{
    public static SKBitmap Create(int width = 900, int height = 600)
    {
        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        using var shade = SKShader.CreateLinearGradient(new(0, 0), new(width, height),
            [new(35, 64, 91), new(185, 124, 91), new(237, 220, 157)], null, SKShaderTileMode.Clamp);
        using var fill = new SKPaint { Shader = shade };
        canvas.DrawPaint(fill);
        return bitmap;
    }
}
