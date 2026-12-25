using Layka.AI;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.AI;

internal sealed record DirectImageFiles(IReadOnlyList<byte[]> Images, byte[]? Mask = null, bool MaskReference = false)
{
    internal bool HasMask => Mask != null || MaskReference;
}

/// <summary>Uses the editor's context crop and finishing, with a model-sized frame shared by the source and mask.</summary>
internal sealed class DirectImageEdit : IDisposable
{
    private readonly PartnerImageInputs inputs;
    private readonly SKRectI frame;
    private readonly SKRectI content;
    private readonly SKSizeI expectedFrame;
    private readonly bool gemini;
    private readonly bool pixelPerfect;
    private readonly bool directApi;
    private readonly bool ordinaryDirectFill;
    private readonly string? nativeMaskSize;
    private readonly string? explicitFillSize;

    internal int Width => frame.Width;
    internal int Height => frame.Height;
    internal IReadOnlyDictionary<string, object?> ResolutionSettings(DirectImageGenerator generator,
        IReadOnlyDictionary<string, object?> settings, bool hasNativeMask)
    {
        var planned = new Dictionary<string, object?>(settings)
        {
            [ImageApiOptions.TargetWidth] = inputs.ModelBounds.Width,
            [ImageApiOptions.TargetHeight] = inputs.ModelBounds.Height
        };
        if (explicitFillSize != null) planned[ImageApiOptions.ResolutionSetting] = explicitFillSize;
        if (hasNativeMask && nativeMaskSize != null) planned["apiQuality"] = nativeMaskSize;
        else if (generator.IsGemini && NanoBanana.IsAutoResolution(settings.GetValueOrDefault("apiQuality") as string))
        {
            var originalFrame = NanoBanana.PaddedSize(inputs.ModelBounds.Width, inputs.ModelBounds.Height);
            planned["apiQuality"] = NanoBanana.Resolution(NanoBanana.AutoResolution, NanoBanana.Model3,
                originalFrame.Width, originalFrame.Height, hasNativeMask ? GeminiImageProfile.MaskSizes : null);
        }
        return planned;
    }

    internal SKBitmap? OutputMask() => inputs.OutputMask();

    internal SKBitmap? FillOutputMask(SKBitmap selection)
    {
        // A feathered or uniformly faint selection already supplies its own coverage.
        // A hard outline can still have a single antialiased contour.
        var pixels = selection.GetPixelSpan();
        var stride = selection.RowBytes;
        var opaque = false;
        ReadOnlySpan<byte> previous = default;
        for (var y = 0; y < selection.Height; y++)
        {
            var row = pixels.Slice(y * stride, selection.Width);
            opaque |= row.Contains(byte.MaxValue);
            var start = row.IndexOfAnyExcept((byte)0, byte.MaxValue);
            if (start >= 0)
            {
                var next = y + 1 < selection.Height ? pixels.Slice((y + 1) * stride, selection.Width) : default;
                for (var x = start; x < row.Length; x++)
                {
                    if (!Partial(row[x])) continue;
                    if (!previous.IsEmpty && x + 1 < row.Length && Partial(row[x + 1]) &&
                        Partial(previous[x]) && Partial(previous[x + 1])) return null;
                    // A detached thin stroke is not antialiasing. Normalizing it would
                    // either drop it or turn it into an opaque stroke with a halo.
                    var left = Math.Max(0, x - 1);
                    var length = Math.Min(row.Length, x + 2) - left;
                    // A tapered antialiased tip can take several pixels to reach full opacity.
                    var threshold = (byte)(row[x] + 1);
                    if (!row.Slice(left, length).ContainsAnyInRange(threshold, byte.MaxValue) &&
                        (previous.IsEmpty || !previous.Slice(left, length).ContainsAnyInRange(threshold, byte.MaxValue)) &&
                        (next.IsEmpty || !next.Slice(left, length).ContainsAnyInRange(threshold, byte.MaxValue))) return null;
                }
            }
            previous = row;
        }
        return opaque ? OutputMask() : null;

        static bool Partial(byte alpha) => alpha is > 0 and < 255;
    }

    internal string RegionPromptFor(string prompt, AiTaskRequest request) =>
        pixelPerfect ? new PixelPerfectFrame(content, frame.Size).Prompt(prompt, request, inputs.ModelBounds)
            : RegionPrompt.MaskedPrompt(prompt, request, inputs.ModelBounds, content, new SKSizeI(Width, Height));

    internal DirectImageEdit(AiTaskInputs prepared, AiTaskRequest request, DirectImageGenerator? generator = null,
        bool? nativeMask = null)
    {
        pixelPerfect = PixelPerfect.Enabled(request);
        directApi = generator?.Route == ImageGenerationRoute.DirectApi && !request.BlackEditRegion;
        ordinaryDirectFill = directApi && request.Task == AiTaskKind.GenerativeFill;
        var contract = generator?.Contract(generator.Task, prepared.ReferenceImages.Count > 0, masked: nativeMask);
        gemini = contract?.IsGemini == true;
        var nativeFrame = contract is { Protocol: DirectImageProtocol.GeminiContent, Mask: true } &&
            (nativeMask == true || request.Task is AiTaskKind.GenerativeFill or AiTaskKind.RemoveObject ||
                request.Task == AiTaskKind.GenerativeExpand && request.ExpansionMode != AiExpansionMode.WholeImage);
        if (nativeFrame) DirectImageRequestOptions.ValidateTier(request.Settings.Values, GeminiImageProfile.MaskSizes);
        inputs = new PartnerImageInputs(prepared, request, planPartnerOutput: false,
            fullMaskInput: generator?.IsNanoBanana3 == true && NanoBanana.HasMaskMode(request.Task) &&
                NanoBanana.UsesFullImage(request.Settings.Values.GetValueOrDefault(NanoBanana.MaskModeSetting) as string));
        var source = inputs.Images["apiSource"];
        var (width, height) = generator?.GenerationSize(inputs.DesiredSize.Width, inputs.DesiredSize.Height)
            ?? DirectImageGenerator.RequestSize(source.Width, source.Height);
        var apiOptions = generator is { Route: ImageGenerationRoute.DirectApi, IsGemini: false } ? generator.Options : null;
        var fill = request.Task == AiTaskKind.GenerativeFill;
        var selectedSize = request.Settings.Values.GetValueOrDefault(ImageApiOptions.ResolutionSetting) as string;
        var selectedAspect = fill ? request.Settings.Values.GetValueOrDefault(ImageApiOptions.AspectSetting) as string : null;
        var requestedAspect = gemini ? NanoBanana.Ratio(source.Width, source.Height)
            : apiOptions?.Aspect(source.Width, source.Height, selectedAspect) ??
              (apiOptions != null ? generator!.Api.LayoutFor(generator.Model)?.Aspect(source.Width, source.Height) : null);
        SKSizeI? declaredSize = null;
        if (nativeFrame)
        {
            var tier = DirectImageRequestOptions.RequestedTier(request.Settings.Values);
            nativeMaskSize = tier?.Equals("2K", StringComparison.OrdinalIgnoreCase) == true ||
                tier == null && Math.Max(source.Width, source.Height) > 1024 ? "2K" : "1K";
            // The gateway documents matching standard 1K/2K inputs. A square frame preserves
            // the original aspect through letterboxing, using the same transform for the mask.
            width = height = nativeMaskSize == "2K" ? 2048 : 1024;
        }
        else if (apiOptions?.FixedSize(fill && selectedSize == "auto" ? null : selectedSize,
            inputs.ModelBounds.Width, inputs.ModelBounds.Height) is { } fixedSize)
        {
            // Keep Auto in preferences, but send the concrete size used for the edit frame.
            if (fill && selectedSize == "auto") explicitFillSize = $"{fixedSize.Width}x{fixedSize.Height}";
            declaredSize = new(fixedSize.Width, fixedSize.Height);
            var uploadScale = Math.Min(1d, 2048d / Math.Max(fixedSize.Width, fixedSize.Height));
            (width, height) = (Math.Max(1, (int)Math.Round(fixedSize.Width * uploadScale)),
                Math.Max(1, (int)Math.Round(fixedSize.Height * uploadScale)));
        }
        else if (requestedAspect is { } ratio)
        {
            var maximum = Math.Max(1, (int)Math.Floor(Math.Sqrt(2048.0 * 2048 / ratio.Item1 / ratio.Item2)));
            var minimum = Math.Min(maximum, (int)Math.Ceiling(512.0 / Math.Min(ratio.Item1, ratio.Item2)));
            var fit = (int)Math.Ceiling(Math.Max((double)source.Width / ratio.Item1, (double)source.Height / ratio.Item2));
            var units = Math.Clamp(fit, minimum, maximum);
            (width, height) = (ratio.Item1 * units, ratio.Item2 * units);
        }
        frame = SKRectI.Create(width, height);
        expectedFrame = declaredSize ?? frame.Size;
        var scale = Math.Min((double)width / source.Width, (double)height / source.Height);
        var w = Math.Max(1, (int)Math.Round(source.Width * scale));
        var h = Math.Max(1, (int)Math.Round(source.Height * scale));
        content = SKRectI.Create((width - w) / 2, (height - h) / 2, w, h);
    }

    internal DirectImageFiles Encode(AiTaskInputs prepared, SKBitmap? selection, bool nativeMask, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var sampling = (pixelPerfect || directApi) && content.Size == inputs.Images["apiSource"].Info.Size
            ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKCubicResampler.Mitchell);
        using var source = Pixels.NewColor(Width, Height);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(Pixels.ImageOf(inputs.Images["apiSource"]), content, sampling);
        }
        if (pixelPerfect || directApi) PixelPerfectFrame.Extend(source, content);
        var images = new List<byte[]> { EncodePng(source) };
        foreach (var reference in prepared.ReferenceImages)
        {
            token.ThrowIfCancellationRequested();
            images.Add(EncodePng(reference));
        }
        if (selection == null) return new(images);

        using var coverage = Pixels.NewMask(Width, Height);
        using (var canvas = new SKCanvas(coverage))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(Pixels.ImageOf(selection), inputs.ModelBounds, content, new SKSamplingOptions(SKFilterMode.Nearest));
        }
        if (coverage.GetPixelSpan().IndexOfAnyExcept((byte)0) < 0)
            throw new InvalidOperationException("The mask is empty at the requested image size.");
        using var mask = Pixels.NewColor(Width, Height);
        if (gemini && nativeMask)
        {
            var alpha = coverage.GetPixelSpan();
            var rgba = mask.GetPixelSpan();
            for (var y = 0; y < Height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = 0; x < Width; x++)
                {
                    var offset = y * mask.RowBytes + x * 4;
                    var value = (byte)(alpha[y * coverage.RowBytes + x] > 0 ? 255 : 0);
                    rgba[offset] = rgba[offset + 1] = rgba[offset + 2] = value;
                    rgba[offset + 3] = 255;
                }
            }
            Pixels.Invalidate(mask);
            return new(images, EncodePng(mask));
        }
        using (var canvas = new SKCanvas(mask))
        {
            canvas.Clear(SKColors.Black);
            using var paint = new SKPaint { Color = SKColors.White, BlendMode = nativeMask ? SKBlendMode.DstOut : SKBlendMode.SrcOver };
            canvas.DrawImage(Pixels.ImageOf(coverage), 0, 0, paint);
        }
        var encoded = EncodePng(mask);
        if (nativeMask) return new(images, encoded);
        images.Add(encoded);
        return new(images, MaskReference: true);
    }

    internal bool MatchesFrame(SKBitmap generated) =>
        Math.Abs((double)generated.Width / generated.Height / ((double)Width / Height) - 1) <= 0.025;

    internal SKBitmap Finish(SKBitmap generated, CancellationToken token = default, bool retainInput = false)
    {
        if (!MatchesFrame(generated))
        {
            var received = generated.Info.Size;
            if (!retainInput) generated.Dispose();
            throw new InvalidDataException(string.Format(Locale.T("The model returned a different aspect ratio. Expected frame {0} × {1} and received {2} × {3}."),
                expectedFrame.Width, expectedFrame.Height, received.Width, received.Height));
        }
        if (ordinaryDirectFill && content == frame)
        {
            if (!retainInput) return inputs.FinishUnmasked(generated, token);
            var picture = new SKBitmap();
            if (generated.ExtractSubset(picture, generated.Info.Rect))
                return inputs.FinishUnmasked(picture, token);
            picture.Dispose();
            throw new InvalidDataException("Unable to retain the generated image.");
        }
        using var ownedInput = retainInput ? null : generated;
        var crop = inputs.ModelBounds;
        var fitted = Pixels.NewColor(crop.Width, crop.Height);
        try
        {
            var area = new SKRect((float)content.Left / Width * generated.Width, (float)content.Top / Height * generated.Height,
                (float)content.Right / Width * generated.Width, (float)content.Bottom / Height * generated.Height);
            using var canvas = new SKCanvas(fitted);
            canvas.DrawImage(Pixels.ImageOf(generated), area, SKRect.Create(crop.Width, crop.Height),
                (pixelPerfect || ordinaryDirectFill) && generated.Info.Size == frame.Size && content.Size == crop.Size
                    ? new SKSamplingOptions(SKFilterMode.Nearest)
                    : new SKSamplingOptions(ordinaryDirectFill ? SKCubicResampler.CatmullRom : SKCubicResampler.Mitchell));
        }
        catch { fitted.Dispose(); throw; }
        return inputs.FinishUnmasked(fitted, token);
    }

    internal static byte[] EncodePng(SKBitmap bitmap)
    {
        using var encoded = Pixels.ImageOf(bitmap).Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidDataException("Layka could not encode an image input.");
        return encoded.ToArray();
    }

    public void Dispose() => inputs.Dispose();
}
