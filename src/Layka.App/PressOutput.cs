using Layka.IO;
using SkiaSharp;
using System.Buffers.Binary;

namespace Layka.App;

internal static class PressOutput
{
    public static byte[] ReadProfile(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length is < 132 or > 16777216) throw new InvalidDataException();
        byte[] bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        if (BinaryPrimitives.ReadUInt32BigEndian(bytes) != bytes.Length ||
            !bytes.AsSpan(36, 4).SequenceEqual("acsp"u8) || !bytes.AsSpan(12, 4).SequenceEqual("prtr"u8) ||
            !bytes.AsSpan(16, 4).SequenceEqual("CMYK"u8)) throw new InvalidDataException();
        return bytes;
    }

    public static byte[] Encode(SKBitmap bitmap, byte[] profile, double? resolution, CancellationToken token)
    {
        var rgb = ImageFiles.Encode(bitmap, ExportFormat.Tiff, resolution: resolution);
        token.ThrowIfCancellationRequested();
#if BUNDLED_IMAGEMAGICK
        using var image = new ImageMagick.MagickImage(rgb);
        var output = new ImageMagick.ColorProfile(profile);
        if (image.GetColorProfile() == null) image.SetProfile(ImageMagick.ColorProfiles.SRGB);
        if (!image.TransformColorSpace(output) || image.ColorSpace != ImageMagick.ColorSpace.CMYK ||
            image.GetColorProfile() == null) throw new InvalidDataException("CMYK conversion failed.");
        return image.ToByteArray(ImageMagick.MagickFormat.Tiff);
#else
        var tool = ImageMagickTool.Find() ?? throw new IOException("Install ImageMagick to use an ICC profile.");
        var dir = Directory.CreateTempSubdirectory("layka-press-").FullName;
        var input = Path.Combine(dir, "original.tif");
        var destination = Path.Combine(dir, "press.icc");
        try
        {
            File.WriteAllBytes(input, rgb);
            File.WriteAllBytes(destination, profile);
            using var process = tool.Start(input, "-regard-warnings", "-profile", destination, "tiff:-")
                ?? throw new IOException("ImageMagick could not start.");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            using var registration = deadline.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            });
            var errors = process.StandardError.ReadToEndAsync();
            using var result = new MemoryStream();
            process.StandardOutput.BaseStream.CopyTo(result);
            process.WaitForExit();
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || result.Length == 0 || errors.Result.Length > 0)
                throw new InvalidDataException("CMYK conversion failed.");
            return result.ToArray();
        }
        finally { File.Delete(input); File.Delete(destination); Directory.Delete(dir); }
#endif
    }
}
