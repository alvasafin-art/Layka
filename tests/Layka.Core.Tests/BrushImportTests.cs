using Layka.IO;
using Layka.Painting;

namespace Layka.Core.Tests;

public class BrushImportTests
{
    [Fact]
    public void External_brush_interchange_samples()
    {
        if (Environment.GetEnvironmentVariable("LAYKA_ABR_FIXTURES") is not { } path) return;
        foreach (var name in new[] { "simple", "tilt", "sample-and-pattern", "special" })
        {
            var result = AbrImport.Read(File.ReadAllBytes(Path.Combine(path, name + ".abr")));
            Assert.NotEmpty(result.Brushes);
            var first = result.Brushes.First();
            if (name == "simple")
            {
                Assert.Equal("Soft Round", first.Name);
                Assert.Equal(0, first.Settings.Hardness);
                Assert.Equal(30, first.Settings.Size);
            }
            if (name == "special")
            {
                Assert.Equal(6, result.StaticTips?.Count);
                Assert.Equal(0, result.Skipped);
                Assert.Equal(0, result.TipsOnly);
                Assert.Equal(2, result.Brushes.Count(p => p.Settings.Secondary != null));
                Assert.Equal(4, result.Brushes.Count(p => p.Settings.Grain != null));
                var pencil = result.Brushes.Single(p => p.Name == "Pencil").Settings.Tip!;
                Assert.Equal(5, pencil.Width);
                Assert.Equal(255, pencil.Samples.Span[12]);
                Assert.Equal(0, pencil.Samples.Span[0]);
            }
            if (name == "tilt") Assert.Equal(2, first.Settings.TiltSize);
            if (name == "sample-and-pattern")
            {
                Assert.NotNull(first.Settings.Tip);
                Assert.Equal(595, first.Settings.Grain?.Width);
                Assert.Equal(597, first.Settings.Grain?.Height);
                Assert.Equal(.66, first.Settings.GrainScale);
                Assert.True(first.Settings.PressureFlow);
            }
            File.AppendAllText(Path.Combine(path, "abr.log"), $"{name}  {result.Brushes.Count}  {result.TipsOnly}  {result.Skipped}  {first.Name}\n");
        }
    }

    [Fact]
    public void Default_json_options_round_trip_brushes_with_and_without_a_resource()
    {
        var brush = BrushSettings.PaintDefaults;
        foreach (var value in new[] { brush, brush with { Tip = new BrushMask(2, 1, [17, 240]) } })
        {
            var json = System.Text.Json.JsonSerializer.Serialize(value);
            Assert.Equal(value, System.Text.Json.JsonSerializer.Deserialize<BrushSettings>(json));
        }
    }

    [Fact]
    public void Older_native_library_uses_stamps_without_guessing_from_spacing()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
        writer.Write("LKBR"u8);
        writer.Write(1);
        writer.Write(0);
        var data = """[{"Name":"Dot","Settings":{"Spacing":0.08}}]"""u8;
        writer.Write(data.Length);
        writer.Write(data);
        stream.Position = 0;
        var brush = Assert.Single(BrushFile.Read(stream));
        Assert.True(brush.Settings.SeparateStamps);
        Assert.True(brush.RestoreSize);
    }

    [Fact]
    public void Native_set_shares_masks_and_round_trips_parameters()
    {
        var mask = new BrushMask(2, 2, [0, 100, 255, 44]);
        var settings = BrushSettings.PaintDefaults with { Tip = mask, Grain = mask, Secondary = mask, Pickup = .4, SizeResponse = new(.12, .4, .95), Orientation = BrushOrientation.Tilt, TiltSize = .5 };
        BrushPreset[] presets = [new("Уголь", settings), new("Pencil", settings with { Size = 18 })];
        using var stream = new MemoryStream();
        BrushFile.Write(stream, presets);
        stream.Position = 0;
        var read = BrushFile.Read(stream);
        Assert.Equal(presets.AsEnumerable(), read);
        Assert.Same(read[0].Settings.Grain, read[1].Settings.Tip);
        stream.Position = 0;
        stream.SetLength(stream.Length - 1);
        Assert.Throws<InvalidDataException>(() => BrushFile.Read(stream));
    }

    [Fact]
    public void Legacy_computed_and_packbits()
    {
        byte[] data = [0,1, 0,2, 0,1, 0,0,0,14, 0,0,0,0, 0,25, 0,50, 0,80, 255,226, 0,70,
            0,2, 0,0,0,38, 0,0,0,0, 0,15, 1, 0,0,0,0,0,0,0,0,
            0,0,0,0, 0,0,0,0, 0,0,0,1, 0,0,0,3, 0,8,1, 0,2, 254,200];
        var read = AbrImport.Read(data);
        Assert.Equal(-30, read.Brushes[0].Settings.Angle);
        Assert.Equal(.7, read.Brushes[0].Settings.Hardness);
        Assert.Equal(new byte[] { 200, 200, 200 }, read.Brushes[1].Settings.Tip!.Samples.ToArray());
        Assert.ThrowsAny<IOException>(() => AbrImport.Read(data[..^1]));
    }
}
