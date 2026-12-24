using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using AngleSharp.Css.Dom;
using Layka.Model;
using Meziantou.Framework.Fonts;
using SkiaSharp;

namespace Layka.IO;

/// <summary>Only embedded font data is eligible. No font installation, file access or URL loader.</summary>
internal sealed class SvgFonts
{
    private sealed record Face(string Family, int Weight, bool Italic, SKTypeface Typeface, string Data, string Mime, string? Range);
    private readonly List<Face> faces = [];

    public SKTypeface? Match(TextFace requested, int code)
    {
        var weight = requested.FontStyle?.Weight ?? (requested.Bold ? 700 : 400);
        Face? result = null;
        foreach (var face in faces)
        {
            if (!face.Family.Equals(requested.FontFamily, StringComparison.OrdinalIgnoreCase) ||
                face.Italic != requested.Italic || (code != 0 && face.Typeface.GetGlyph(code) == 0)) continue;
            if (result == null || Math.Abs(face.Weight - weight) < Math.Abs(result.Weight - weight)) result = face;
        }
        return result?.Typeface;
    }

    internal IEnumerable<string> Definitions(string family)
    {
        foreach (var face in faces)
        {
            if (!face.Family.Equals(family, StringComparison.OrdinalIgnoreCase)) continue;
            var escaped = face.Family.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\n", " ").Replace("\r", " ");
            var style = face.Italic ? "italic" : "normal";
            var range = string.IsNullOrWhiteSpace(face.Range) ? "" : $"unicode-range:{face.Range}; ";
            yield return $"@font-face {{ font-family:'{escaped}'; font-weight:{face.Weight}; font-style:{style}; {range}src:url(data:font/{face.Mime};base64,{face.Data}) }}";
        }
    }

    internal static SvgFonts Load(Stream stream)
    {
        using var source = stream;
        using var reader = XmlReader.Create(source, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null, MaxCharactersInDocument = SmartObjectSource.MaxOriginalSvgBytes });
        var result = new SvgFonts();
        var parser = SvgImporter.StyleParser();
        var remaining = 16 * 1024 * 1024;
        var attempts = 0;
        foreach (var sheet in XDocument.Load(reader).Descendants().Where(e => e.Name.LocalName == "style"))
        foreach (var rule in parser.ParseStyleSheet(sheet.Value).Rules.OfType<ICssFontFaceRule>())
        {
            var match = Regex.Match(rule.Source ?? "", """url\(\s*["']?data:[^,;]+;base64,([a-zA-Z0-9+/=]+)""",
                RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
            if (!match.Success || ++attempts > 32 || remaining < 1024) continue;
            try
            {
                var encoded = Convert.FromBase64String(match.Groups[1].Value);
                var limits = new FontResourceLimits { MaxFontBytes = remaining, MaxCollectionFaces = 1 };
                var font = FontLoader.Load(encoded, new PooledFontEnvironment(limits, 64 * 1024 * 1024)).Single();
                var sfnt = font.Data.Bytes;
                remaining -= sfnt.Length;
                if (remaining < 0) break;
                using var data = SKData.CreateCopy(sfnt.Span);
                if (SKTypeface.FromData(data) is not { } typeface) continue;
                var mime = encoded.AsSpan().StartsWith("wOF2"u8) ? "woff2" :
                    encoded.AsSpan().StartsWith("wOFF"u8) ? "woff" :
                    encoded.AsSpan().StartsWith("OTTO"u8) ? "otf" : "ttf";
                result.faces.Add(new(rule.Family.Trim(' ', '"', '\''), int.TryParse(rule.Weight, out var w) ? w :
                    rule.Weight == "bold" ? 700 : 400, rule.Style is "italic" or "oblique", typeface, match.Groups[1].Value, mime, rule.Range));
            }
            catch (Exception e) when (e is FormatException or FontException or InvalidDataException or InvalidOperationException)
            {
                // Invalid web fonts fall through to the next face or system font.
            }
        }
        return result;
    }
}
