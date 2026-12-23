using System.Buffers.Binary;
using Layka.Painting;
using static Layka.IO.Psd.PsdDescriptor;

namespace Layka.IO;

public static partial class AbrImport
{
    // These tips change as Photoshop simulates the stroke. Keep their initial footprint
    // and flag that approximation in the review instead of silently claiming full fidelity.
    private static bool TryStaticTip(Dictionary<string, object?> shape, ref int budget, out BrushMask? tip)
    {
        tip = null;
        if (Number(shape, "dtipsType") == 0 && Number(shape, "dtipsGridSize") is { } grid &&
            Data(shape, "dtipsErodibleTipHeightMap") is { } heights)
        {
            if (grid is < 1 or > 1024 || grid != Math.Truncate(grid)) return false;
            var side = (int)grid;
            if (heights.Length != side * side * 4) return false;
            if ((budget -= side * side) < 0) throw Invalid();
            var contact = new byte[side * side];
            float maximum = 0;
            for (int i = 0; i < contact.Length; i++)
            {
                // The float array inside tdta is little-endian even though ABR fields are big-endian.
                var h = BinaryPrimitives.ReadSingleLittleEndian(heights.AsSpan(i * 4));
                if (!float.IsFinite(h) || h < 0 || h > 1) return false;
                maximum = Math.Max(maximum, h);
            }
            if (maximum == 0) return false;
            var power = 1 + 3 * Percent(shape, "dtipsHardness");
            for (int i = 0; i < contact.Length; i++)
            {
                var h = BinaryPrimitives.ReadSingleLittleEndian(heights.AsSpan(i * 4));
                contact[i] = (byte)Math.Round(255 * Math.Pow(h / maximum, power));
            }
            tip = new(side, side, contact);
            return true;
        }

        // An airbrush has no fixed samples. Use a soft footprint with the linked grain and dual mask.
        if (Number(shape, "dtipsType") == 1 && shape.ContainsKey("dtipsAirbrushCutoffAngle")) return true;
        if (Number(shape, "Shp ") is not (>= 0 and <= 9) || Number(shape, "Dnst") is not { } density ||
            Number(shape, "thickness") is not { } thickness) return false;

        const int width = 96;
        var flat = Number(shape, "Shp ") >= 5;
        var height = flat ? 38 : width;
        if ((budget -= height * width) < 0) throw Invalid();
        var samples = new byte[width * height];
        var noise = new Random(137);
        int hairs = (int)(width * height * Math.Clamp(density, .02, 1));
        var radius = 1 + (int)(4 * Math.Clamp(thickness, 0, 1));
        for (int i = 0; i < hairs; i++)
        {
            int x = noise.Next(radius, width - radius), y = noise.Next(radius, height - radius);
            var dx = 2d * x / width - 1;
            var dy = 2d * y / height - 1;
            if (!flat && dx * dx + dy * dy > .94) continue;
            var value = (byte)noise.Next(48, 256);
            for (int j = -radius; j <= radius; j++)
            for (int k = -radius; k <= radius; k++)
                if (k * k + j * j <= radius * radius) samples[(y + j) * width + x + k] = value;
        }
        tip = new(width, height, samples);
        return true;
    }
}
