using System.Xml.Linq;
using System.Xml;
using System.Text.RegularExpressions;
using AngleSharp.Css;
using AngleSharp.Css.Dom;
using AngleSharp.Css.Parser;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Layka.Model;

namespace Layka.IO;

public static partial class SvgImporter
{
    internal static CssParser StyleParser() => new(new CssParserOptions
    {
        IsIncludingUnknownDeclarations = true, IsIncludingUnknownRules = true,
        IsNotResolvingRelativeUrls = true, MaxNestingDepth = 32, MaxValueNestingDepth = 32
    });

    // SVG accepts unitless lengths, comma-separated dash lists and paint fallbacks after a url().
    // Keep their original tokens through CSS parsing instead of dropping valid SVG values as
    // invalid CSS values. The --layka- prefix is stripped again during the cascade.
    private static string PreserveSvgUnits(string css)
    {
        css = Regex.Replace(css,
            @"(^|[;{])(\s*)(stroke-width|stroke-dasharray|stroke-dashoffset|font-size|letter-spacing)(\s*:)",
            "$1$2--layka-$3$4", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
        return Regex.Replace(css,
            @"(^|[;{])(\s*)(fill|stroke)\s*:\s*(url\([^;{}]*\)[^;{}]*)",
            "$1$2--layka-$3: $4", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    }

    // The XML reader remains authoritative for case, namespaces, geometry and embedded data.
    // Mirror the tree in an inert DOM solely for selector matching, with no resource loader.
    private static bool ResolveStyles(XElement root, SvgSource source)
    {
        var elements = root.DescendantsAndSelf().ToArray();
        if (elements.Length > 4 * Editing.EditorSession.MaxLayers ||
            elements.Any(e => e.Ancestors().Take(66).Count() > 64)) return false;
        var parser = StyleParser();
        var rules = new List<(ISelector Selector, ICssStyleDeclaration Style)>();
        foreach (var sheet in elements.Where(e => e.Name == SvgNamespace + "style"))
        {
            ICssRule[] parsed;
            try { parsed = parser.ParseStyleSheet(PreserveSvgUnits(sheet.Value)).Rules.ToArray(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // A malformed stylesheet is not a reason to rasterize the artwork: the
                // presentation attributes already on the elements remain authoritative.
                continue;
            }
            foreach (var rule in parsed)
            {
                if (rule is ICssFontFaceRule)
                {
                    if (root.Annotation<SvgSource>() == null) root.AddAnnotation(source);
                    continue;
                }
                // @media, @supports, @keyframes and editor-specific at-rules do not describe
                // the static artwork; skipping them keeps the document editable.
                if (rule is not ICssStyleRule style) continue;
                CollectRule(style, null, 0);
                if (rules.Count > 4096 || (long)rules.Count * elements.Length > 8_000_000) break;
            }
        }

        void CollectRule(ICssStyleRule style, string? parentSelector, int depth)
        {
            if (depth > 8 || rules.Count > 4096) return;
            var selectorText = style.SelectorText.Trim();
            if (selectorText.Length > 1024) return;
            if (parentSelector != null)
            {
                selectorText = selectorText.Contains('&')
                    ? selectorText.Replace("&", parentSelector, StringComparison.Ordinal)
                    : parentSelector + " " + selectorText;
                if (selectorText.Length > 2048) return;
                try
                {
                    if (parser.ParseStyleSheet(selectorText + "{}").Rules.OfType<ICssStyleRule>().FirstOrDefault() is { } flat)
                        Add(flat.Selector, style.Style);
                }
                catch (Exception error) when (error is not OutOfMemoryException) { }
            }
            else if (style.Selector != null) Add(style.Selector, style.Style);
            foreach (var nested in style.Rules.OfType<ICssStyleRule>())
                CollectRule(nested, selectorText, depth + 1);
        }

        void Add(ISelector selector, ICssStyleDeclaration declarations)
        {
            if (selector is IMultiSelector && selector is IEnumerable<ISelector> list)
                foreach (var item in list) rules.Add((item, declarations));
            else rules.Add((selector, declarations));
        }

        using var document = new HtmlParser().ParseDocument("");
        var mirror = new Dictionary<XElement, IElement>();
        if (rules.Count != 0)
        {
            foreach (var element in elements)
            {
                var node = document.CreateElement(element.Name.NamespaceName, element.Name.LocalName);
                mirror.Add(element, node);
                foreach (var attr in element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.None))
                    node.SetAttribute(attr.Name.LocalName, attr.Value);
                if (element.Parent != null) mirror[element.Parent].AppendChild(node);
                else document.ReplaceChild(node, document.DocumentElement!);
            }
        }

        var remaining = MaxSvgCharacters;
        var variables = new Dictionary<XElement, Dictionary<string, string>>();
        foreach (var element in elements)
        {
            if (element.Name == SvgNamespace + "style") continue;
            var winners = new Dictionary<string, (bool Important, Priority Priority, string Value)>();
            foreach (var (selector, style) in rules)
                // HtmlDocument only recognizes an HTML root. The mirror's scope is the XML root.
                if (selector.Text == ":root" ? element == root : selector.Match(mirror[element], mirror[root]))
                    Cascade(style, selector.Specificity);
            if (element.Attribute("style") is { } inline)
            {
                try
                {
                    if (parser.ParseDeclaration(PreserveSvgUnits(inline.Value)) is { } declarations)
                        Cascade(declarations, Priority.Inline);
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // A malformed inline declaration is ignored; resolved attributes still apply.
                }
            }

            // A custom property is computed where it is declared. Descendant overrides must
            // not change references already resolved on a parent.
            var local = new Dictionary<string, string>();
            foreach (var (name, declaration) in winners)
                if (name.StartsWith("--", StringComparison.Ordinal)) local[name] = declaration.Value;
            string? Lookup(string key)
            {
                for (var scope = element.Parent; scope != null; scope = scope.Parent)
                    if (variables.TryGetValue(scope, out var values) && values.TryGetValue(key, out var value)) return value;
                return null;
            }
            if (local.Count != 0)
            {
                var computed = variables[element] = new();
                foreach (var (key, raw) in local)
                {
                    if ((remaining -= raw.Length) < 0 ||
                        Substitute(raw, k => local.GetValueOrDefault(k) ?? Lookup(k), ref remaining) is not { } value)
                        return false;
                    computed[key] = value;
                }
            }
            string? Resolve(string key) => variables.GetValueOrDefault(element)?.GetValueOrDefault(key) ?? Lookup(key);
            foreach (var attr in element.Attributes())
            {
                if (attr.Name.LocalName is not ("fill" or "stroke" or "stop-color" or "color" or "opacity" or
                    "fill-opacity" or "stroke-opacity" or "stroke-width" or "font-size" or "font-family") ||
                    winners.ContainsKey(attr.Name.LocalName)) continue;
                if (Substitute(attr.Value, Resolve, ref remaining) is not { } value) return false;
                attr.Value = value;
            }
            foreach (var (name, declaration) in winners)
            {
                if (name.StartsWith("--", StringComparison.Ordinal)) continue;
                if (Substitute(declaration.Value, Resolve, ref remaining) is not { } value) return false;
                if ((remaining -= name.Length + value.Length) < 0) return false;
                switch (name)
                {
                    case "text-rendering": case "shape-rendering": case "image-rendering":
                    case "color-rendering": case "pointer-events": case "cursor": case "user-select":
                    case "enable-background": case "paint-order": case "white-space":
                    case "text-decoration": case "text-decoration-line": case "text-decoration-color":
                    case "text-decoration-style": case "text-decoration-thickness": case "text-underline-offset":
                    case "font-variant": case "font-variant-caps": case "font-variant-ligatures": case "font-variant-numeric":
                    case "font-feature-settings": case "font-variation-settings": case "font-stretch":
                    case "line-height": case "word-spacing": case "overflow-wrap": case "word-break": case "direction":
                    case "unicode-bidi": case "writing-mode": case "glyph-orientation-horizontal": case "glyph-orientation-vertical":
                    case "stroke-dashcorner": case "text-align": case "text-indent":
                        continue;
                    case "fill": case "stroke": case "fill-opacity": case "stroke-opacity":
                    case "stroke-width": case "fill-rule": case "stroke-linecap": case "stroke-linejoin":
                    case "stroke-dasharray": case "stroke-dashoffset": case "stroke-miterlimit":
                    case "color": case "opacity": case "display": case "visibility": case "clip-rule":
                    case "overflow": case "isolation": case "mix-blend-mode": case "vector-effect": case "dominant-baseline":
                    case "alignment-baseline": case "baseline-shift":
                    case "font-family": case "font-size": case "font-weight": case "font-style":
                    case "letter-spacing": case "font-kerning": case "text-anchor": case "stop-color": case "stop-opacity":
                    case "transform": case "clip-path": case "mask": case "mask-type": case "filter":
                    case "marker-start": case "marker-mid": case "marker-end": case "marker":
                    case "flood-color": case "flood-opacity": case "color-interpolation-filters": case "lighting-color":
                    case "x": case "y": case "width": case "height": case "cx": case "cy": case "r": case "rx": case "ry":
                        break;
                    default:
                        if (name.StartsWith("-", StringComparison.Ordinal)) continue;
                        // Unknown visual properties from newer editors or vendor extensions do
                        // not affect the native layer model; leave the element editable.
                        continue;
                }
                value = Regex.Replace(value, @"url\(\s*[""']?#([^""')]+)[""']?\s*\)", "url(#$1)",
                    RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
                if (value == "inherit") element.Attribute(name)?.Remove();
                else element.SetAttributeValue(name, value);
            }

            void Cascade(ICssStyleDeclaration style, Priority priority)
            {
                foreach (var property in style)
                {
                    var name = property.Name.StartsWith("--layka-", StringComparison.Ordinal) ? property.Name[8..].ToLowerInvariant() : property.Name;
                    if (winners.TryGetValue(name, out var previous) &&
                        (previous.Important != property.IsImportant ? previous.Important : previous.Priority > priority)) continue;
                    winners[name] = (property.IsImportant, priority, property.Value);
                }
            }
        }
        return true;
    }

    // Accept nested fallback values (including rgb functions), but bound both reference
    // chains and the total expanded length of untrusted input.
    private static string? Substitute(string value, Func<string, string?> lookup, ref int remaining)
    {
        for (int step = 0; ; step++)
        {
            var start = value.IndexOf("var(", StringComparison.Ordinal);
            if (start < 0) return value;
            if (step >= 32) return null;
            int end = start + 4, comma = -1, depth = 1;
            for (; end < value.Length; end++)
            {
                if (value[end] == '(') depth++;
                if (value[end] == ')' && --depth == 0) break;
                if (value[end] == ',' && depth == 1 && comma < 0) comma = end;
            }
            if (end == value.Length) return null;
            var key = value[(start + 4)..(comma < 0 ? end : comma)].Trim();
            if (!key.StartsWith("--", StringComparison.Ordinal)) return null;
            var replacement = lookup(key) ?? (comma < 0 ? null : value[(comma + 1)..end].Trim());
            if (replacement == null || (remaining -= value.Length + replacement.Length) < 0) return null;
            value = string.Concat(value.AsSpan(0, start), replacement, value.AsSpan(end + 1));
        }
    }

    // Expand local instances and relative SVG files inside the document directory. Remote or
    // missing resources are skipped; cyclic local references still abort the vector read.
    private static bool ExpandInstances(XElement root, string? basePath = null)
    {
        XName use = SvgNamespace + "use";
        if (!root.Descendants(use).Any()) return true;
        var ids = root.Descendants().Where(e => e.Attribute("id") != null)
            .DistinctBy(e => (string)e.Attribute("id")!).ToDictionary(e => (string)e.Attribute("id")!);
        var remaining = MaxSvgCharacters;
        var nodes = Editing.EditorSession.MaxLayers;
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        return Expand(root, 0, basePath);

        bool Expand(XElement parent, int depth, string? currentBase)
        {
            if (depth > 64) return false;
            foreach (var element in parent.Elements().ToArray())
            {
                if (element.Name == SvgNamespace + "defs")
                {
                    foreach (var definition in element.Elements().Where(e => e.Name.LocalName is "clipPath" or "mask" or "pattern" or "marker"))
                        if (!Expand(definition, depth + 1, currentBase)) return false;
                    continue;
                }
                if (element.Name == SvgNamespace + "symbol") continue;
                if (element.Name != use)
                {
                    if (!Expand(element, depth + 1, EffectiveBasePath(element, currentBase))) return false;
                    continue;
                }
                var useBase = EffectiveBasePath(element, currentBase);
                var href = (string?)element.Attribute("href") ?? (string?)element.Attribute(XName.Get("href", "http://www.w3.org/1999/xlink"));
                XElement target;
                string? externalBase = null;
                string? visitingKey = null;
                if (href is ['#', ..])
                {
                    if (!ids.TryGetValue(href[1..], out var localTarget)) continue;
                    if (!visiting.Add(href)) return false;
                    visitingKey = href;
                    target = new XElement(localTarget);
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(href) || href.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                        href.Contains("://", StringComparison.Ordinal) || href.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) continue;
                    if (useBase == null || !TryReadExternalSvg(href, useBase, out var externalRoot, out externalBase)) continue;
                    visitingKey = "file:" + externalBase + "|" + href;
                    if (!visiting.Add(visitingKey)) return false;
                    target = new XElement(externalRoot);
                    foreach (var idNode in target.DescendantsAndSelf())
                        if ((string?)idNode.Attribute("id") is { Length: > 0 } id) ids.TryAdd(id, idNode);
                }
                foreach (var node in target.DescendantsAndSelf())
                {
                    if (--nodes < 0) return false;
                    foreach (var a in node.Attributes()) if ((remaining -= a.Value.Length) < 0) return false;
                    foreach (var t in node.Nodes().OfType<XText>()) if ((remaining -= t.Value.Length) < 0) return false;
                }
                var clone = target;
                if (clone.Name == SvgNamespace + "symbol")
                {
                    // Reuse the nested viewport reader for alignment, clipping and percentage lengths.
                    clone.Name = SvgNamespace + "svg";
                    var box = Values((string?)clone.Attribute("viewBox"));
                    if (box.Length == 4)
                    {
                        if (clone.Attribute("width") == null) clone.SetAttributeValue("width", box[2]);
                        if (clone.Attribute("height") == null) clone.SetAttributeValue("height", box[3]);
                    }
                }
                if (clone.Name == SvgNamespace + "svg")
                {
                    if (element.Attribute("width") is { } useWidth) clone.SetAttributeValue("width", useWidth.Value);
                    if (element.Attribute("height") is { } useHeight) clone.SetAttributeValue("height", useHeight.Value);
                    clone.SetAttributeValue("x", 0);
                    clone.SetAttributeValue("y", 0);
                    if (externalBase != null) clone.SetAttributeValue(XmlNamespace + "base", externalBase + Path.DirectorySeparatorChar);
                }
                // Keep percentage offsets in the instance's viewport until layout.
                if (new[] { "x", "y" }.Any(key => Attr(element, key, "").TrimEnd().EndsWith('%')))
                {
                    element.Name = SvgNamespace + "svg";
                    element.SetAttributeValue("width", "100%");
                    element.SetAttributeValue("height", "100%");
                    element.SetAttributeValue("overflow", "visible");
                }
                else
                {
                    var offset = FormattableString.Invariant($"translate({Length(element, "x", 0)} {Length(element, "y", 0)})");
                    element.Name = SvgNamespace + "g";
                    element.SetAttributeValue("transform", (string?)element.Attribute("transform") + " " + offset);
                }
                element.ReplaceNodes(clone);
                if (!Expand(element, depth + 1, externalBase ?? useBase)) return false;
                if (visitingKey != null) visiting.Remove(visitingKey);
            }
            return true;
        }
    }

    private static bool TryReadExternalSvg(string href, string basePath, out XElement root, out string directory)
    {
        root = null!;
        directory = basePath;
        try
        {
            var relative = Uri.UnescapeDataString(href.Split('#', '?')[0]).Replace('/', Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(Path.Combine(basePath, relative));
            var rootPath = Path.GetFullPath(basePath);
            var rootPrefix = rootPath.EndsWith(Path.DirectorySeparatorChar) ? rootPath : rootPath + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootPrefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return false;
            if (!File.Exists(full) || new FileInfo(full).Length > MaxSvgCharacters) return false;
            using var stream = File.OpenRead(full);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxSvgCharacters
            });
            var document = XDocument.Load(reader);
            if (document.Root is not { } element || element.Name.LocalName != "svg") return false;
            foreach (var node in element.DescendantsAndSelf())
                if (node.Name.Namespace == XNamespace.None) node.Name = SvgNamespace + node.Name.LocalName;
            root = element;
            directory = Path.GetDirectoryName(full) ?? basePath;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
