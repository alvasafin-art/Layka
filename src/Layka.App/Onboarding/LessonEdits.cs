using Layka.AI;
using Layka.App.AI;
using Layka.Editing;
using Layka.Model;
using SkiaSharp;

namespace Layka.App.Onboarding;

// The recorder and the player share the exact same editor operations and model geometry.
internal static class LessonEdits
{
    internal static DirectImageGenerator Generator => new(ImageGenerationRoute.DirectApi, "",
        "https://bettertoken.ai/v1beta", "nano-banana-3") { ApiProvider = ImageApiProvider.Gemini };

    internal static DirectImageGenerator Profile(string id)
    {
        var model = Generator;
        // Removal and expansion were recorded using Layka's reference-mask path.
        if (id is not ("08" or "expand")) return model;
        return model with
        {
            ModelParameters = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>
            {
                [model.CatalogScope] = new() { [model.Model] = new() { ["mask"] = ["false"] } }
            }
        };
    }

    internal static readonly SKRectI Vase = new(300, 377, 593, 742);
    internal static readonly SKRectI Hiker = new(459, 422, 580, 639);
    // Match the original 16:9 recording pixel-for-pixel. Only the source needs downsampling.
    internal static readonly SKRectI Expansion = new(-370, 0, 974, 756);
    internal static readonly PromptRegion[] Boxes =
    [
        new(1, 95, 680, 347, 903, "Замени на красный чайник"),
        new(2, 570, 782, 824, 966, "Перекрась в зелёный")
    ];

    // Only the two labelled teaching variants illustrate the drift a full-frame edit can introduce.
    // The real model response stays intact for the standard Pixel Perfect pipeline.
    internal static SKBitmap SimulateDrift(SKBitmap source)
    {
        using var smaller = EditorSession.Resample(source, Math.Max(1, source.Width * 2 / 3), Math.Max(1, source.Height * 2 / 3));
        var image = Layka.Rendering.Pixels.NewColor(source.Width, source.Height);
        using var canvas = new SKCanvas(image);
        using var shift = SKColorFilter.CreateColorMatrix(new float[] {
            .97f,0,0,0,-.01f, 0,.99f,0,0,0, 0,0,1.03f,0,.018f, 0,0,0,1,0 });
        using var paint = new SKPaint { ColorFilter = shift };
        canvas.DrawImage(Layka.Rendering.Pixels.ImageOf(smaller), SKRect.Create(source.Width, source.Height),
            new SKSamplingOptions(SKFilterMode.Linear), paint);
        return image;
    }

    internal static string Prompt(string id) => id switch
    {
        "02а" => "Замени центральную синюю вазу на красную керамическую вазу с ручками",
        "02б" => "Замени жёлтую кружку слева на красный заварочный чайник. Сохрани остальные предметы, их положение и освещение",
        "02в" => "Сохрани остальные предметы, свет и фон",
        "09" => "Замени обивку кресла по образцу. Сохрани форму, швы, ножки и интерьер",
        "expand" => AiPromptDefaults.Expand,
        _ => ""
    };

    internal static AiTaskKind TaskFor(string id) => id switch
    {
        "02а" => AiTaskKind.GenerativeFill, "08" => AiTaskKind.RemoveObject,
        "expand" => AiTaskKind.GenerativeExpand, "10" => AiTaskKind.Harmonize, _ => AiTaskKind.ImageEdit
    };

    internal static AiTaskRequest Request(string id, EditorSession target, SKBitmap? fabric = null) => new()
    {
        Task = TaskFor(id), Prompt = Prompt(id), CollectVariants = true,
        Regions = id == "02в" ? target.Document.PromptRegions.ToArray() : [],
        RegionDelivery = RegionDelivery.Coordinates,
        RemoveObject = new() { Feather = 0, Dilation = 0 },
        ReferenceImages = fabric == null ? [] : [fabric],
        ExpansionBounds = id == "expand" ? Expansion : null,
        Settings = new() { Width = 1024, Height = 1024, Variants = id == "02а" ? 2 : 1,
            Values = new() { ["apiQuality"] = "1K" } }
    };
}
