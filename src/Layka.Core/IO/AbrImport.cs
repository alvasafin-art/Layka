using Layka.IO.Psd;
using Layka.Model;
using Layka.Painting;
using static Layka.IO.Psd.PsdDescriptor;

namespace Layka.IO;

public sealed record AbrResult(IReadOnlyList<BrushPreset> Brushes, int TipsOnly, int Skipped,
    IReadOnlySet<int>? StaticTips = null);

/// <summary>Photoshop brush interchange. Never infer a sample association from the order of descriptors.</summary>
public static partial class AbrImport
{
    private static InvalidDataException Invalid() => new("Invalid or unsupported Photoshop brush data.");

    public static AbrResult Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > DocumentLimits.MaxBrushFileBytes) throw Invalid();
        var file = new PsdCursor(bytes);
        int version = file.U16(), sub = file.U16(), budget = DocumentLimits.MaxBrushSamples;
        var brushes = new List<BrushPreset>();
        var staticTips = new HashSet<int>();
        int skipped = 0, tipsOnly = 0;
        void Add(string? name, BrushSettings brush)
        {
            if (brushes.Count >= DocumentLimits.MaxBrushPresets) throw Invalid();
            if (string.IsNullOrWhiteSpace(name)) name = $"ABR {brushes.Count + 1}";
            brushes.Add(new(name[..Math.Min(name.Length, 100)], brush.ForEditor() with { StampMode = true }));
        }
        if (version is 1 or 2)
        {
            if (sub > DocumentLimits.MaxBrushPresets) throw Invalid();
            for (int i = 0; i < sub; i++)
            {
                int type = file.U16();
                var entry = new PsdCursor(file.Bytes(file.U32()));
                if (type is not (1 or 2)) { skipped++; continue; }
                entry.Skip(4);
                var brush = BrushSettings.PaintDefaults with { Spacing = Math.Clamp(entry.U16() / 100d, .01, 10), PressureSize = false };
                if (type == 1)
                    Add(null, brush with { Size = entry.U16(), Roundness = Math.Clamp(entry.U16() / 100d, .1, 1),
                        Angle = entry.I16() % 360, Hardness = Math.Clamp(entry.U16() / 100d, 0, 1) });
                else
                {
                    var name = version == 2 ? entry.Unicode() : null;
                    entry.Skip(9);
                    var tip = ReadMask(ref entry, ref budget);
                    Add(name, brush with { Tip = tip, Size = Math.Max(tip.Width, tip.Height) });
                }
            }
        }
        else
        {
            if (version is not (6 or 7 or 9 or 10) || sub is not (1 or 2)) throw Invalid();
            var samples = new Dictionary<string, BrushMask>();
            var patterns = new Dictionary<string, BrushMask>();
            var used = new HashSet<string>();
            List<object?>? presets = null;
            while (file.Remaining > 0)
            {
                if (file.Ascii(4) != "8BIM") throw Invalid();
                var tag = file.Ascii(4);
                var section = new PsdCursor(file.Bytes(file.U32()));
                if (tag == "desc" && section.Length <= 16 * 1024 * 1024)
                    presets = List(ReadVersioned(ref section), "Brsh");
                if (tag == "patt") ReadPatterns(ref section, patterns, ref budget);
                if (tag != "samp") continue;
                while (section.Remaining > 0)
                {
                    var length = section.U32();
                    var entry = new PsdCursor(section.Bytes(length));
                    section.Skip((4 - length % 4) % 4);
                    if (samples.Count >= DocumentLimits.MaxBrushPresets) throw Invalid();
                    var key = entry.Ascii(entry.U8());
                    entry.Skip(sub == 1 ? 10 : 264);
                    if (!samples.TryAdd(key, ReadMask(ref entry, ref budget))) throw Invalid();
                }
            }
            foreach (var raw in presets ?? [])
            {
                if (raw is not Dictionary<string, object?> item || Child(item, "Brsh") is not { } shape)
                { skipped++; continue; }
                var id = PsdDescriptor.Text(shape, "sampledData");
                BrushMask? tip = null;
                if (id != null)
                {
                    if (!samples.TryGetValue(id, out tip)) { skipped++; continue; }
                    used.Add(id);
                }
                else if (!shape.ContainsKey("Hrdn"))
                {
                    if (!TryStaticTip(shape, ref budget, out tip)) { skipped++; continue; }
                    staticTips.Add(brushes.Count);
                }
                var useDynamics = Flag(item, "useTipDynamics") == true;
                var size = Child(item, "szVr");
                var rotation = Child(item, "angleDynamics");
                var scatter = Child(item, "scatterDynamics");
                var options = Child(item, "toolOptions");
                var dual = Child(item, "dualBrush");
                var secondary = Flag(dual, "useDualBrush") == true ? Child(dual, "Brsh") : null;
                BrushMask? second = null, grain = null;
                if (PsdDescriptor.Text(secondary, "sampledData") is { } secondId && samples.TryGetValue(secondId, out second))
                    used.Add(secondId);
                if (Flag(item, "useTexture") == true && PsdDescriptor.Text(Child(item, "Txtr"), "Idnt") is { } texture)
                    patterns.TryGetValue(texture, out grain);
                var diameter = Number(shape, "Dmtr") ?? 40;
                var brush = BrushSettings.PaintDefaults with
                {
                    Tip = tip, Size = diameter, Secondary = second, Grain = grain,
                    SecondaryScale = second == null ? 1 : Math.Clamp((Number(secondary, "Dmtr") ?? diameter) / Math.Max(1, diameter), .05, 4),
                    SecondaryAngle = second == null ? 0 : Math.IEEERemainder((Number(secondary, "Angl") ?? 0) - (Number(shape, "Angl") ?? 0), 360),
                    GrainScale = Math.Clamp((Number(item, "textureScale") ?? 100) / 100, .05, 100),
                    GrainDepth = Percent(item, "textureDepth", 100),
                    InvertGrain = Flag(item, "InvT") == true,
                    Opacity = Percent(options, "Opct", 100),
                    Flow = Percent(options, "flow", 100),
                    Smoothing = Flag(options, "smoothing") == true ? Math.Clamp(Number(options, "smoothingValue") ?? 0, 0, 100) : 0,
                    TiltSize = useDynamics && Number(size, "bVTy") == 3
                        ? Math.Clamp((Number(item, "tiltScale") ?? 100) / 100, 0, 3) : 0,
                    Orientation = !useDynamics ? BrushOrientation.Fixed : Number(rotation, "bVTy") switch
                    {
                        3 => BrushOrientation.Tilt, 5 => BrushOrientation.Direction, 6 => BrushOrientation.Twist,
                        _ => BrushOrientation.Fixed
                    },
                    Angle = (Number(shape, "Angl") ?? 0) % 360,
                    Roundness = Math.Clamp((Number(shape, "Rndn") ?? 100) / 100, .1, 1),
                    Hardness = Percent(shape, "Hrdn", Number(shape, "dtipsType") == 1 ? 0 : 100),
                    Spacing = Math.Clamp((Number(shape, "Spcn") ?? 10) / 100, .01, 10),
                    PressureSize = useDynamics && Number(size, "bVTy") == 2,
                    MinimumSize = Percent(item, "minimumDiameter"),
                    SizeJitter = useDynamics ? Percent(size, "jitter") : 0,
                    RotationJitter = useDynamics ? 180 * Percent(rotation, "jitter") : 0,
                    Scatter = Flag(item, "useScatter") == true ? Math.Clamp((Number(scatter, "jitter") ?? 0) / 100, 0, 10) : 0,
                    PressureFlow = Flag(item, "usePaintDynamics") == true && (Number(Child(item, "flowDynamics"), "bVTy") == 2 ||
                        Number(Child(item, "prVr"), "bVTy") == 2 || Number(Child(item, "opVr"), "bVTy") == 2)
                };
                Add(PsdDescriptor.Text(item, "Nm  ") ?? PsdDescriptor.Text(shape, "Nm  "), brush);
            }
            foreach (var (key, tip) in samples)
            {
                if (used.Contains(key)) continue;
                Add(null, BrushSettings.PaintDefaults with { Tip = tip, Size = Math.Max(tip.Width, tip.Height), Spacing = .1 });
                tipsOnly++;
            }
        }
        if (brushes.Count == 0) throw Invalid();
        return new(brushes, tipsOnly, skipped, staticTips);
    }

    // Photoshop stores a tiled pattern as a virtual array of channels. Each record has
    // its own boundary, so a color mode we do not support need not discard the brush.
    private static void ReadPatterns(ref PsdCursor section, Dictionary<string, BrushMask> patterns, ref int budget)
    {
        while (section.Remaining > 0)
        {
            var length = section.U32();
            var pattern = new PsdCursor(section.Bytes(length));
            section.Skip((4 - length % 4) % 4);
            if (pattern.U32() != 1) continue;
            var mode = pattern.U32();
            if (mode is not (1 or 3)) continue;
            pattern.Skip(4);
            _ = pattern.Unicode();
            var id = pattern.Ascii(pattern.U8());
            if (pattern.U32() != 3) continue;
            var data = new PsdCursor(pattern.Bytes(pattern.U32()));
            data.Skip(16);
            var count = data.U32();
            if (count > 64) continue;
            var channels = mode == 1 ? 1 : 3;
            int width = 0, height = 0;
            byte[]? gray = null;
            for (var i = 0; i < channels; i++)
            {
                if (data.U32() != 1) break;
                var plane = new PsdCursor(data.Bytes(data.U32()));
                if (plane.Length < 23 || plane.U32() is not (8 or 16)) break;
                var channel = ReadPlane(ref plane, ref budget, out var w, out var h);
                if (i == 0) { width = w; height = h; }
                if (w != width || h != height) break;
                if (channels == 3)
                {
                    gray ??= new byte[channel.Length];
                    int weight = i switch { 0 => 54, 1 => 183, _ => 19 };
                    for (int j = 0; j < gray.Length; j++)
                        gray[j] += (byte)((weight * channel[j] + 128) >> 8);
                }
                if (i + 1 == channels)
                {
                    if (patterns.Count >= DocumentLimits.MaxBrushPresets) throw Invalid();
                    patterns.TryAdd(id, new BrushMask(width, height, gray ?? channel));
                }
            }
        }
    }

    private static double Percent(Dictionary<string, object?>? data, string key, double fallback = 0) =>
        Math.Clamp((Number(data, key) ?? fallback) / 100, 0, 1);

    private static BrushMask ReadMask(ref PsdCursor entry, ref int budget)
    {
        var data = ReadPlane(ref entry, ref budget, out var width, out var height);
        return new BrushMask(width, height, data);
    }

    private static byte[] ReadPlane(ref PsdCursor entry, ref int budget, out int width, out int height)
    {
        var top = entry.I32();
        var left = entry.I32();
        height = checked(entry.I32() - top);
        width = checked(entry.I32() - left);
        BrushMask.CheckSize(width, height);
        if ((budget -= width * height) < 0) throw Invalid();
        var depth = entry.U16();
        if (depth is not (1 or 8 or 16)) throw Invalid();
        var stride = (width * depth + 7) / 8;
        var compression = entry.U8();
        byte[] data;
        if (compression == 0) data = entry.Bytes(stride * height).ToArray();
        else if (compression == 1)
        {
            var lengths = new int[height];
            for (var y = 0; y < height; y++) lengths[y] = entry.U16();
            data = new byte[stride * height];
            PsdChannels.UnpackRows(entry.Bytes(entry.Remaining), lengths, stride, height, data, 0);
        }
        else throw Invalid();
        if (depth == 8) return data;
        var alpha = new byte[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            alpha[y * width + x] = depth == 16 ? data[y * stride + x * 2] :
                (byte)((data[y * stride + x / 8] & (128 >> (x % 8))) == 0 ? 0 : 255);
        return alpha;
    }
}
