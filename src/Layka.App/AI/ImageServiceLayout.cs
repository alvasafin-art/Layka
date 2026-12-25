using Layka.AI;

namespace Layka.App.AI;

// Describes only documented model inputs. Transport code never infers an option from a host or a model substring.
internal sealed record ImageServiceLayout(ImageFramePolicy? Frame = null, string[]? Ratios = null,
    bool SourceSize = false, string[]? Sizes = null, bool Png = false,
    string[]? Qualities = null, string[]? Backgrounds = null, ImageFramePolicy? VeryLowFrame = null,
    string[]? TextOnlyQualities = null)
{
    internal static readonly ImageServiceLayout FalSchnell = new(new(1, 1, 14142), Png: true);
    internal static readonly ImageServiceLayout Flux = new(new(32, 64, Layka.Model.DocumentLimits.MaxSide / 32 * 32, 2048 * 2048), Png: true);
    internal static readonly ImageServiceLayout Stability = new(Ratios:
        ["1:1", "16:9", "9:16", "3:2", "2:3", "4:5", "5:4", "21:9", "9:21"], Png: true);
    internal static readonly ImageServiceLayout ExtendedRatios = Stability with
        { Ratios = [..Stability.Ratios!, "4:3", "3:4"] };
    private static readonly ImageFramePolicy Ideogram2K = new(32, 256, 4608, 2048 * 2048, 6);
    internal static readonly ImageServiceLayout Ideogram = new(new(32, 256, 8192, 4096 * 4096, 6), SourceSize: true,
        Qualities: ["very_low", "low", "medium", "high"], Backgrounds: ImageApiOptions.Backgrounds, VeryLowFrame: Ideogram2K);
    internal static readonly ImageServiceLayout IdeogramPresets = Ideogram with
    {
        Frame = Ideogram2K,
        TextOnlyQualities = ["low", "medium", "high"],
        // Intersect ResolutionV4 with the 4.5 method's required 32-pixel grid.
        Sizes = ["1024x1024", "896x1120", "1120x896", "864x1152", "1152x864", "832x1248", "1248x832",
            "800x1280", "1280x800", "2048x2048", "1440x2880", "2880x1440", "1664x2496", "2496x1664",
            "1792x2240", "2240x1792", "1440x2560", "2560x1440", "1600x2560", "2560x1600", "1728x2304",
            "2304x1728", "1152x2944", "2944x1152", "1248x3328", "3328x1248", "1280x3072", "3072x1280",
            "1024x3072", "3072x1024", "512x1536", "1536x512"]
    };

    internal void Describe(Dictionary<string, string[]> fields)
    {
        if (Backgrounds != null) fields["background"] = Backgrounds;
        if (Qualities != null) fields["quality"] = Qualities;
    }

    internal (int Width, int Height)? Aspect(int width, int height) =>
        Ratios == null ? null : new ImageApiOptions(new Dictionary<string, string[]> { ["aspect_ratio"] = Ratios })
            .Aspect(width, height);

    internal ImageApiOptions Options(bool hasImages, IReadOnlyDictionary<string, string[]>? advertised)
    {
        var supported = new Dictionary<string, string[]>();
        Describe(supported);
        if (!hasImages && TextOnlyQualities != null) supported["quality"] = TextOnlyQualities;
        foreach (var name in supported.Keys.ToArray())
        {
            if (DirectImageProtocols.Denied(advertised, name)) supported.Remove(name);
            else if (advertised?.GetValueOrDefault(name) is { Length: > 0 } values)
            {
                var allowed = supported[name].Intersect(values).ToArray();
                if (allowed.Length == 0) supported.Remove(name);
                else supported[name] = allowed;
            }
        }
        return new(supported);
    }

    internal void Prepare(ImageServiceInput input, AiTaskKind task, IReadOnlyDictionary<string, object?>? settings,
        IReadOnlyDictionary<string, string[]>? advertised)
    {
        var (width, height) = input.Target;
        var parameters = input.Parameters;
        if (Png) parameters["output_format"] = "png";
        if (Aspect(width, height) is { } ratio) parameters["aspect_ratio"] = $"{ratio.Width}:{ratio.Height}";
        if (Frame != null)
        {
            var frame = settings?.GetValueOrDefault(ImageApiOptions.QualitySetting) as string == "very_low"
                ? VeryLowFrame ?? Frame : Frame;
            var pixels = frame.Fit(width, height);
            if (SourceSize)
            {
                if (task != AiTaskKind.GenerateImage && input.Images.Count > 0) parameters["size"] = "source";
                else
                {
                    if (Sizes != null)
                    {
                        var choices = new ImageApiOptions(new Dictionary<string, string[]> { ["size"] = Sizes });
                        pixels = choices.FixedSize(null, width, height, preferAspect: true) ?? pixels;
                    }
                    parameters["size"] = $"{pixels.Width}x{pixels.Height}";
                }
            }
            else input.Pixels = pixels;
        }
        if (Backgrounds == null && Qualities == null) return;
        var options = Options(input.Images.Count > 0, advertised);
        foreach (var (field, value) in options.Request(input.Model, width, height, settings))
            if (value != "auto" && options.Choices(field).Contains(value)) parameters[field] = value;
        DirectImageRequestOptions.ValidateLegacy(settings, parameters, advertised);
    }
}
