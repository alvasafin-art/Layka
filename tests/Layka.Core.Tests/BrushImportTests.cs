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
            if (name == "sample-and-pattern") Assert.NotNull(first.Settings.Tip);
            File.AppendAllText(Path.Combine(path, "abr.log"), $"{name}  {result.Brushes.Count}  {result.TipsOnly}  {result.Skipped}  {first.Name}\n");
        }
    }

    [Fact]
    public void Native_set_shares_masks_and_round_trips_parameters()
    {
        var mask = new BrushMask(2, 2, [0, 100, 255, 44]);
        var settings = BrushSettings.PaintDefaults with { Tip = mask, Grain = mask, Orientation = BrushOrientation.Tilt, TiltSize = .5 };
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
