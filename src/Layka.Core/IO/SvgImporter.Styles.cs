using System.Xml.Linq;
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

    // SVG accepts unitless lengths and comma-separated dash lists. Keep their original
    // tokens through CSS parsing instead of dropping valid SVG values as invalid CSS lengths.
    private static string PreserveSvgUnits(string css) => Regex.Replace(css,
        @"(^|[;{])(\s*)(stroke-width|stroke-dasharray|stroke-dashoffset|font-size|letter-spacing)(\s*:)",
        "$1$2--layka-$3$4", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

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
            foreach (var rule in parser.ParseStyleSheet(PreserveSvgUnits(sheet.Value)).Rules)
            {
                if (rule is ICssFontFaceRule)
                {
                    if (root.Annotation<SvgSource>() == null) root.AddAnnotation(source);
                    continue;
                }
                if (rule is not ICssStyleRule style || style.Rules.Length > 0 || style.SelectorText.Length > 1024)
                    return false;
                if (style.Selector is IMultiSelector && style.Selector is IEnumerable<ISelector> list)
                    foreach (var selector in list) rules.Add((selector, style.Style));
                else rules.Add((style.Selector, style.Style));
                if (rules.Count > 4096 || (long)rules.Count * elements.Length > 8_000_000) return false;
            }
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
        foreach (var element in elements)
        {
            if (element.Name == SvgNamespace + "style") { element.Remove(); continue; }
            var winners = new Dictionary<string, (bool Important, Priority Priority, string Value)>();
            foreach (var (selector, style) in rules)
                if (selector.Match(mirror[element], mirror[root])) Cascade(style, selector.Specificity);
            if (element.Attribute("style") is { } inline)
            {
                if (parser.ParseDeclaration(PreserveSvgUnits(inline.Value)) is not { } declarations) return false;
                Cascade(declarations, Priority.Inline);
                inline.Remove();
            }

            foreach (var (name, declaration) in winners)
            {
                var value = declaration.Value;
                if ((remaining -= name.Length + value.Length) < 0) return false;
                switch (name)
                {
                    case "text-rendering": case "shape-rendering": case "image-rendering":
                    case "color-rendering": case "pointer-events": case "cursor": case "user-select":
                        continue;
                    case "fill": case "stroke": case "fill-opacity": case "stroke-opacity":
                    case "stroke-width": case "fill-rule": case "stroke-linecap": case "stroke-linejoin":
                    case "stroke-dasharray": case "stroke-dashoffset": case "stroke-miterlimit":
                    case "color": case "opacity": case "display": case "visibility": case "clip-rule":
                    case "font-family": case "font-size": case "font-weight": case "font-style":
                    case "letter-spacing": case "text-anchor": case "stop-color": case "stop-opacity":
                    case "transform": case "clip-path": case "mask": case "filter":
                    case "x": case "y": case "width": case "height": case "cx": case "cy": case "r": case "rx": case "ry":
                        break;
                    default: return false;
                }
                if (value.StartsWith("url(\"#", StringComparison.Ordinal) && value.EndsWith("\")", StringComparison.Ordinal))
                    value = "url(" + value[5..^2] + ")";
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

    // Expand local instances only. Bound the entire expanded tree, including copied data URLs.
    private static bool ExpandInstances(XElement root)
    {
        XName use = SvgNamespace + "use";
        if (!root.Descendants(use).Any()) return true;
        var ids = root.Descendants().Where(e => e.Attribute("id") != null)
            .DistinctBy(e => (string)e.Attribute("id")!).ToDictionary(e => (string)e.Attribute("id")!);
        var remaining = MaxSvgCharacters;
        var nodes = Editing.EditorSession.MaxLayers;
        var visiting = new HashSet<string>();
        return Expand(root, 0);

        bool Expand(XElement parent, int depth)
        {
            if (depth > 64) return false;
            foreach (var element in parent.Elements().ToArray())
            {
                if (element.Name == SvgNamespace + "defs" || element.Name == SvgNamespace + "symbol") continue;
                if (element.Name != use)
                {
                    if (!Expand(element, depth + 1)) return false;
                    continue;
                }
                var href = (string?)element.Attribute("href") ?? (string?)element.Attribute(XName.Get("href", "http://www.w3.org/1999/xlink"));
                if (href is not ['#', ..] || !ids.TryGetValue(href[1..], out var target) || !visiting.Add(href)) return false;
                foreach (var node in target.DescendantsAndSelf())
                {
                    if (--nodes < 0) return false;
                    foreach (var a in node.Attributes()) if ((remaining -= a.Value.Length) < 0) return false;
                    foreach (var t in node.Nodes().OfType<XText>()) if ((remaining -= t.Value.Length) < 0) return false;
                }
                var clone = new XElement(target);
                if (clone.Name == SvgNamespace + "symbol")
                {
                    clone.Name = SvgNamespace + "g";
                    if (clone.Attribute("viewBox") != null)
                    {
                        var box = Values((string?)clone.Attribute("viewBox"));
                        if (box.Length != 4 || box[2] <= 0 || box[3] <= 0) return false;
                        var w = Length(element, "width", box[2]);
                        var h = Length(element, "height", box[3]);
                        var k = Math.Min(w / box[2], h / box[3]);
                        clone.SetAttributeValue("transform", FormattableString.Invariant(
                            $"translate({(w - box[2] * k) / 2 - box[0] * k} {(h - box[3] * k) / 2 - box[1] * k}) scale({k})"));
                    }
                }
                var offset = FormattableString.Invariant($"translate({Length(element, "x", 0)} {Length(element, "y", 0)})");
                element.Name = SvgNamespace + "g";
                element.SetAttributeValue("transform", (string?)element.Attribute("transform") + " " + offset);
                element.ReplaceNodes(clone);
                if (!Expand(element, depth + 1)) return false;
                visiting.Remove(href);
            }
            return true;
        }
    }
}
