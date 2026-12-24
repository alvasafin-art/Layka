using System.Text;
using Layka.IO;
using SkiaSharp;

namespace Layka.Model;

/// <summary>Original, immutable SVG shared across edits and history. Fonts are private to this artwork.</summary>
public sealed class SvgSource
{
    private readonly byte[] data;
    public ReadOnlyMemory<byte> Bytes => data;
    private readonly Lazy<SvgFonts> fonts;
    private SvgSource(byte[] bytes)
    {
        data = bytes;
        fonts = new(() => SvgFonts.Load(Open()));
    }

    public static SvgSource Read(Stream stream)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[32768];
        int count;
        while ((count = stream.Read(buffer)) != 0)
        {
            if (bytes.Length + count > SmartObjectSource.MaxOriginalSvgBytes)
                throw new InvalidDataException("The SVG exceeds the source size limit.");
            bytes.Write(buffer, 0, count);
        }
        return new(bytes.ToArray());
    }

    private MemoryStream Open() => new(data, writable: false);
    internal IEnumerable<string> FontDefinitions(string family) => fonts.Value.Definitions(family);
    internal SKTypeface? Match(TextFace face, string text, int index)
    {
        var code = index >= 0 && index < text.Length && Rune.TryGetRuneAt(text, index, out var rune) ? rune.Value : 0;
        return fonts.Value.Match(face, code);
    }
    internal Stream OpenRead() => Open();
}
