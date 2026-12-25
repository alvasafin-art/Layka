using System.Text.Json;
using System.Text.Json.Serialization;
using Layka.Model;
using Layka.Painting;

namespace Layka.IO;

/// <summary>Versioned, self-contained brush library. Mask references only resolve inside the package.</summary>
public static class BrushFile
{
    private static InvalidDataException Invalid() => new("Invalid or unsupported brush library.");
    private const int ManifestLimit = 8 * 1024 * 1024;

    public static void Write(Stream output, IReadOnlyList<BrushPreset> brushes)
    {
        Check(brushes);
        var masks = new Dictionary<string, BrushMask>();
        var options = new JsonSerializerOptions { Converters = { new MaskReference(null, mask => masks.TryAdd(mask.Id, mask)) } };
        var json = JsonSerializer.SerializeToUtf8Bytes(brushes, options);
        if (json.Length > ManifestLimit || masks.Values.Sum(m => (long)m.Samples.Length) > DocumentLimits.MaxBrushSamples)
            throw Invalid();
        using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write("LKBR"u8);
        writer.Write(1);
        writer.Write(masks.Count);
        foreach (var mask in masks.Values) WriteMask(writer, mask);
        writer.Write(json.Length);
        writer.Write(json);
    }

    public static IReadOnlyList<BrushPreset> Read(Stream input)
    {
        using var reader = new BinaryReader(input, System.Text.Encoding.UTF8, leaveOpen: true);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("LKBR"u8) || reader.ReadInt32() != 1) throw Invalid();
        var count = reader.ReadInt32();
        if (count < 0 || count > DocumentLimits.MaxBrushPresets * 3) throw Invalid();
        var masks = new Dictionary<string, BrushMask>();
        var budget = DocumentLimits.MaxBrushSamples;
        for (var i = 0; i < count; i++)
        {
            var mask = ReadMask(reader, ref budget);
            if (!masks.TryAdd(mask.Id, mask)) throw Invalid();
        }
        var size = reader.ReadInt32();
        if (size is < 1 or > ManifestLimit) throw Invalid();
        var manifest = reader.ReadBytes(size);
        if (manifest.Length != size) throw Invalid();
        var options = new JsonSerializerOptions { MaxDepth = 12, Converters = { new MaskReference(id =>
            masks.TryGetValue(id, out var mask) ? mask : throw Invalid()) } };
        using var json = JsonDocument.Parse(manifest, new JsonDocumentOptions { MaxDepth = options.MaxDepth });
        var presets = json.RootElement.Deserialize<List<BrushPreset>>(options) ?? throw Invalid();
        Check(presets);
        // Original v1 files predate continuous strokes. Only migrate missing
        // fields, so a new brush can keep any spacing while in continuous mode.
        for (int i = 0; i < presets.Count; i++)
        {
            var preset = presets[i];
            if (!json.RootElement[i].GetProperty(nameof(BrushPreset.Settings)).TryGetProperty(nameof(BrushSettings.StampMode), out _))
                presets[i] = preset with { Settings = preset.Settings with { StampMode = true } };
        }
        return presets;
    }

    private static void Check(IReadOnlyList<BrushPreset> brushes)
    {
        if (brushes.Count is < 1 or > DocumentLimits.MaxBrushPresets) throw Invalid();
        foreach (var preset in brushes)
        {
            if (preset?.Settings is not { } s || string.IsNullOrWhiteSpace(preset.Name) || preset.Name.Length > 100 ||
                !Enum.IsDefined(s.Combine) || s.SecondaryScale is < .05 or > 4 || s.SecondaryDepth is < 0 or > 1 ||
                s.SecondaryAngle is < -360 or > 360 || s.Pickup is < 0 or > 1 || s.Dilution is < 0 or > 1 ||
                s.Depletion is < 0 or > 1 || s.SpeedSize is < 0 or > 1 || s.SpeedFlow is < 0 or > 1 ||
                s.SizeResponse?.Valid() == false || s.FlowResponse?.Valid() == false ||
                !Enum.IsDefined(s.Stabilizer) || !Enum.IsDefined(s.Orientation) ||
                s.Size is < 1 or > BrushSettings.MaxEditorDiameter || s.Hardness is < 0 or > 1 ||
                s.Opacity is < 0 or > 1 || s.Flow is < 0 or > 1 || s.Angle is < -360 or > 360 ||
                s.Roundness is < .1 or > 1 || s.Spacing is < .01 or > 10 || s.Smoothing is < 0 or > 100 ||
                s.PressureSmoothing is < 0 or > 1 || s.MinimumSize is < 0 or > 1 ||
                s.PressureCurve is < .2 or > 5 || s.FlowCurve is < .2 or > 5 || s.TiltSize is < 0 or > 3 ||
                s.Scatter is < 0 or > 10 || s.SizeJitter is < 0 or > 1 || s.RotationJitter is < 0 or > 180 ||
                s.GrainScale is < .05 or > 100 || s.GrainDepth is < 0 or > 1) throw Invalid();
        }
    }

    public static void WriteMask(BinaryWriter writer, BrushMask mask)
    {
        writer.Write(mask.Width);
        writer.Write(mask.Height);
        writer.Write(mask.Samples.Span);
    }

    public static BrushMask ReadMask(BinaryReader reader, ref int budget)
    {
        int width = reader.ReadInt32(), height = reader.ReadInt32();
        BrushMask.CheckSize(width, height);
        if ((budget -= width * height) < 0) throw Invalid();
        return new(width, height, reader.ReadBytes(width * height));
    }

    public sealed class MaskReference(Func<string, BrushMask?>? load, Action<BrushMask>? remember = null) : JsonConverter<BrushMask>
    {
        public override BrushMask? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var id = reader.GetString();
            if (id is not { Length: 64 } || !id.All(char.IsAsciiHexDigit)) throw Invalid();
            return load!(id);
        }

        public override void Write(Utf8JsonWriter writer, BrushMask value, JsonSerializerOptions options)
        {
            remember?.Invoke(value);
            writer.WriteStringValue(value.Id);
        }
    }
}
