using System.Net.Http;
using Layka.AI;
using Layka.App.AI;
using Layka.Editing;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class GenerativeFillTests
{
    [Theory]
    [InlineData("ромашка")]
    [InlineData("Replace the butterfly with a dragonfly and preserve the eye.")]
    [InlineData("Add a cup on the table.")]
    [InlineData("Remove the object and continue the wall behind it.")]
    [InlineData("Change the background and keep the subject.")]
    public void Paid_fill_keeps_the_requested_operation_and_details(string guidance)
    {
        var request = new AiTaskRequest { Task = AiTaskKind.GenerativeFill, Prompt = guidance, AdditionalPrompt = "Keep the grain." };
        var prompt = GenerativeFillPrompt.Compose(request, "Limit the change to the area indicated by the mask.", references: true);
        Assert.Contains("return its full view with the same framing", prompt);
        Assert.Contains("connected details across the edit boundary", prompt);
        Assert.Contains("Requested edit: " + guidance + "\n\nKeep the grain.", prompt);
        Assert.Contains("short description as the desired content", prompt);
        Assert.Contains("reference images", prompt);
        Assert.Contains("fit new standalone objects", prompt);
    }

    [Fact]
    public void Converted_expand_uses_the_expansion_instruction_without_a_fill_subject()
    {
        var request = new AiTaskRequest { Task = AiTaskKind.GenerativeFill, BlackEditRegion = true,
            Prompt = AiPromptDefaults.Expand, AdditionalPrompt = "Continue the horizon." };
        var prompt = GenerativeFillPrompt.Compose(request, "", references: false);
        Assert.Contains(AiPromptDefaults.Expand, prompt);
        Assert.Contains("Continue the horizon.", prompt);
        Assert.Equal(prompt.IndexOf(AiPromptDefaults.Expand, StringComparison.Ordinal),
            prompt.LastIndexOf(AiPromptDefaults.Expand, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(403, 71, 512, 256)]
    [InlineData(71, 403, 256, 512)]
    [InlineData(171, 169, 384, 384)]
    public async Task Auto_size_uses_the_same_aspect_for_wire_frame_mask_and_return(int width, int height, int frameWidth, int frameHeight)
    {
        const string model = "fixed-size-image";
        var session = EditorSession.NewCanvas(width, height, SKColors.Orange);
        session.SelectRect(new(0, 0, width, height));
        var request = new AiTaskRequest { Task = AiTaskKind.GenerativeFill,
            Settings = new() { Values = new() { [ImageApiOptions.ResolutionSetting] = "auto" } } };
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "https://example.com/v1", model)
        { Task = request.Task };
        generator = generator with { ModelParameters = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>
        {
            [generator.CatalogScope] = new() { [model] = new() { ["size"] = ["auto", "384x384", "512x256", "256x512"], ["mask"] = [] } }
        } };
        using var inputs = AiTaskInputPreparer.Prepare(session, request);
        using var edit = new DirectImageEdit(inputs, request, generator, nativeMask: true);
        Assert.Equal((frameWidth, frameHeight), (edit.Width, edit.Height));
        var token = TestContext.Current.CancellationToken;
        var files = edit.Encode(inputs, inputs.SelectionMask, nativeMask: true, token);
        using var image = SKBitmap.Decode(files.Images[0]);
        using var mask = SKBitmap.Decode(files.Mask);
        Assert.Equal(new SKSizeI(frameWidth, frameHeight), image.Info.Size);
        Assert.Equal(image.Info.Size, mask.Info.Size);
        var hasPadding = (long)width * frameHeight != (long)height * frameWidth;
        if (hasPadding)
        {
            Assert.Equal(255, image.GetPixel(0, 0).Alpha);
            Assert.Equal(255, mask.GetPixel(0, 0).Alpha);
        }
        Assert.Equal(0, mask.GetPixel(frameWidth / 2, frameHeight / 2).Alpha);
        var referenceFiles = edit.Encode(inputs, inputs.SelectionMask, nativeMask: false, token);
        Assert.True(referenceFiles.MaskReference);
        Assert.Null(referenceFiles.Mask);
        using var referenceMask = SKBitmap.Decode(referenceFiles.Images[^1]);
        Assert.Equal(image.Info.Size, referenceMask.Info.Size);
        Assert.Equal(SKColors.White, referenceMask.GetPixel(frameWidth / 2, frameHeight / 2));
        if (hasPadding) Assert.Equal(SKColors.Black, referenceMask.GetPixel(0, 0));
        var options = edit.ResolutionSettings(generator, request.Settings.Values, hasNativeMask: true);
        Assert.Equal("auto", request.Settings.Values[ImageApiOptions.ResolutionSetting]);
        using var wire = Assert.IsType<MultipartFormDataContent>(generator.Api.CreateBody(model, "edit", edit.Width, edit.Height, files,
            options, generator.AdvertisedParameters, protocol: DirectImageProtocol.Images, operation: request.Task));
        var size = Assert.Single(wire, part => part.Headers.ContentDisposition?.Name?.Trim('"') == "size");
        Assert.Equal($"{frameWidth}x{frameHeight}", await size.ReadAsStringAsync(token));
        using var finished = edit.Finish(SKBitmap.Decode(files.Images[0]), token);
        Assert.Equal(new SKSizeI(width, height), finished.Info.Size);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Direct_fill_matches_partner_finishing_for_the_same_square_response(bool align)
    {
        const string model = "gpt-image-2.5-flare";
        var session = EditorSession.NewCanvas(256, 256, SKColors.CornflowerBlue);
        session.SelectRect(new(96, 96, 160, 160));
        var request = new AiTaskRequest { Task = AiTaskKind.GenerativeFill, AlignMaskedEdits = align };
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "https://example.com/v1", model)
            { Task = request.Task };
        using var inputs = AiTaskInputPreparer.Prepare(session, request);
        using var partner = new PartnerImageInputs(inputs, request, model);
        using var edit = new DirectImageEdit(inputs, request, generator, nativeMask: true);
        using var expectedMask = partner.OutputMask();
        using var actualMask = edit.FillOutputMask(session.Selection!);
        Assert.NotNull(expectedMask);
        Assert.NotNull(actualMask);
        Assert.True(expectedMask.GetPixelSpan().SequenceEqual(actualMask.GetPixelSpan()));
        Assert.InRange(actualMask.GetPixel(95, 128).Alpha, 1, 254);
        Assert.Equal(0, actualMask.GetPixel(0, 0).Alpha);

        Assert.Equal(edit.Width, edit.Height);
        using var generated = Pixels.NewColor(512, 512);
        generated.Erase(SKColors.CornflowerBlue);
        using (var canvas = new SKCanvas(generated))
        using (var paint = new SKPaint { Color = SKColors.Orange })
            canvas.DrawCircle(256, 256, 61, paint);
        var token = TestContext.Current.CancellationToken;
        using var expected = partner.FinishUnmasked(Pixels.Clone(generated), token);
        using var actual = edit.Finish(generated, token, retainInput: true);
        Assert.True(expected.GetPixelSpan().SequenceEqual(actual.GetPixelSpan()));
        Assert.Equal(SKColors.Orange, generated.GetPixel(256, 256));
    }

    [Theory]
    [InlineData(160, 80)]
    [InlineData(64, 0)]
    [InlineData(192, 127)]
    public void A_separate_one_pixel_brush_stroke_keeps_its_opacity_beside_a_solid_selection(byte opacity, int y)
    {
        var session = EditorSession.NewCanvas(128, 128, SKColors.White);
        session.SelectRect(new(32, 32, 64, 64));
        var selection = session.Selection!;
        selection.GetPixelSpan().Slice(y * selection.RowBytes + 32, 32).Fill(opacity);
        Pixels.Invalidate(selection);
        var request = new AiTaskRequest { Task = AiTaskKind.GenerativeFill };
        using var inputs = AiTaskInputPreparer.Prepare(session, request);
        using var edit = new DirectImageEdit(inputs, request);
        using var transition = edit.FillOutputMask(selection);
        Assert.Equal(opacity, (transition ?? selection).GetPixel(45, y).Alpha);
        Assert.Equal(0, (transition ?? selection).GetPixel(45, y == 0 ? 1 : y - 1).Alpha);
    }

    [Fact]
    public void An_irregular_edge_selection_keeps_its_shape_inside_the_model_frame()
    {
        var session = EditorSession.NewCanvas(319, 119, SKColors.CornflowerBlue);
        session.SelectPolygon([new(0, 0), new(171, 0), new(0, 75)]);
        var request = new AiTaskRequest { Task = AiTaskKind.GenerativeFill, AlignMaskedEdits = false };
        using var inputs = AiTaskInputPreparer.Prepare(session, request);
        using var edit = new DirectImageEdit(inputs, request);
        var token = TestContext.Current.CancellationToken;
        var files = edit.Encode(inputs, inputs.SelectionMask, nativeMask: true, token);
        using var image = SKBitmap.Decode(files.Images[0]);
        using var mask = SKBitmap.Decode(files.Mask);
        // Locate the letterboxed source rather than treating the selection as the full frame.
        var firstRow = Enumerable.Range(0, image.Height).First(y => image.GetPixel(0, y).Alpha != 0);
        Assert.True(firstRow > 0);
        Assert.Equal(0, image.GetPixel(0, firstRow - 1).Alpha);
        Assert.Equal(255, mask.GetPixel(0, firstRow - 1).Alpha);
        Assert.Equal(0, mask.GetPixel(12, firstRow + 12).Alpha);
        Assert.Equal(255, mask.GetPixel(mask.Width - 12, firstRow + 12).Alpha);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Direct_fixed_frame_extends_edge_pixels_without_authorizing_padding(bool align)
    {
        const string model = "fixed-size-image";
        var session = EditorSession.NewCanvas(319, 119, SKColors.Transparent);
        var bitmap = Pixels.NewColor(319, 119);
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint { Color = SKColors.Orange.WithAlpha(127) })
            canvas.DrawRect(SKRect.Create(5, 0, 314, 119), paint);
        session.AddImageLayer("Source", bitmap, fit: false);
        session.SelectPolygon([new(0, 0), new(171, 0), new(0, 75)]);
        var request = new AiTaskRequest
        {
            Task = AiTaskKind.GenerativeFill, AlignMaskedEdits = align,
            Settings = new() { Values = new() { [ImageApiOptions.ResolutionSetting] = "256x512" } }
        };
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "https://example.com/v1", model)
            { Task = request.Task };
        generator = generator with { ModelParameters = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>
        {
            [generator.CatalogScope] = new() { [model] = new() { ["size"] = ["256x512", "512x256"], ["mask"] = [] } }
        } };
        using var inputs = AiTaskInputPreparer.Prepare(session, request);
        using var edit = new DirectImageEdit(inputs, request, generator, nativeMask: true);
        using var layerMask = edit.FillOutputMask(session.Selection!);
        Assert.NotNull(layerMask);
        Assert.Equal(255, layerMask.GetPixel(20, 20).Alpha);
        Assert.Equal(0, layerMask.GetPixel(172, 1).Alpha);
        var token = TestContext.Current.CancellationToken;
        var files = edit.Encode(inputs, session.Selection, nativeMask: true, token);
        using var image = SKBitmap.Decode(files.Images[0]);
        using var mask = SKBitmap.Decode(files.Mask);
        Assert.Equal(new SKSizeI(256, 512), image.Info.Size);
        Assert.Equal(image.Info.Size, mask.Info.Size);
        var context = inputs.MaskPlan!.Bounds;
        var contentHeight = (int)Math.Round((double)context.Height * image.Width / context.Width);
        var contentTop = (image.Height - contentHeight) / 2;
        Assert.True(contentTop > 5);
        Assert.Equal(0, image.GetPixel(0, 0).Alpha);
        Assert.Equal(127, image.GetPixel(32, 0).Alpha);
        Assert.Equal(image.GetPixel(32, contentTop), image.GetPixel(32, 0));
        Assert.Equal(255, mask.GetPixel(32, 0).Alpha);
        Assert.Equal(0, mask.GetPixel(32, contentTop + 8).Alpha);
        Assert.Equal(255, mask.GetPixel(240, contentTop + 8).Alpha);
        using var output = edit.Finish(SKBitmap.Decode(files.Images[0]), token);
        Assert.Equal(new SKSizeI(319, 119), output.Info.Size);
        Assert.Throws<InvalidDataException>(() => edit.Finish(Pixels.NewColor(256, 480), token));
    }
}
