using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Preset = Layka.App.AI.ImageApiProviders.Preset;

namespace Layka.App.AI;

// These services do not implement an OpenAI-compatible model catalog. Bind their
// contracts to canonical HTTPS roots only, independently of saved format numbers.
internal sealed record ImageServiceAdapter(ImageAuthorization Authorization, string ModelPattern,
    Func<string, string> Path, Func<ImageServiceInput, HttpContent> Body,
    ImageJobKind Job = ImageJobKind.Immediate, Func<string, ImageServiceLayout>? Layout = null)
{
    private const string Segment = @"[a-zA-Z0-9][a-zA-Z0-9._-]*";
    private const string OwnerModel = Segment + "/" + Segment;
    private const string ArtModel = "art://" + OwnerModel + "(?:/" + Segment + ")?";

    private static readonly ImageServiceAdapter Yandex = new(ImageAuthorization.Yandex, ArtModel, _ => "imageGenerationAsync",
        input => JsonContent.Create(new
        {
            modelUri = input.Model, messages = new[] { new { text = input.Prompt } },
            generationOptions = new { mimeType = "image/png", aspectRatio = new
            {
                widthRatio = input.Aspect.Width, heightRatio = input.Aspect.Height
            } }
        }), ImageJobKind.Yandex);

    internal static IEnumerable<Preset> Presets()
    {
        yield return Service("fal.ai", "https://queue.fal.run", "https://docs.fal.ai/model-apis/model-endpoints/queue",
            ["fal-ai/flux/schnell"], new(ImageAuthorization.Fal, OwnerModel + "(?:/" + Segment + ")*", id => id,
                input => input.Pixels is { } pixels
                    ? JsonContent.Create(new { prompt = input.Prompt, image_size = new { width = pixels.Width, height = pixels.Height }, output_format = input.Parameters["output_format"] })
                    : JsonContent.Create(input.Parameters), ImageJobKind.Fal, _ => ImageServiceLayout.FalSchnell));
        yield return Service("Replicate", "https://api.replicate.com/v1", "https://replicate.com/docs/topics/predictions/create-a-prediction/",
            ["black-forest-labs/flux-schnell"], new(ImageAuthorization.Bearer, OwnerModel, id => $"models/{id}/predictions",
                input => JsonContent.Create(new { input = input.Parameters }), ImageJobKind.Replicate, _ => ImageServiceLayout.ExtendedRatios));
        yield return Service("Stability AI", "https://api.stability.ai/v2beta", "https://platform.stability.ai/docs/api-reference/",
            ["stable-image/generate/core", "stable-image/generate/ultra"], new(ImageAuthorization.Bearer, "stable-image/generate/" + Segment,
                id => id, Form, ImageJobKind.Binary, _ => ImageServiceLayout.Stability));
        yield return Service("Black Forest Labs", "https://api.bfl.ai/v1", "https://docs.bfl.ai/flux_2/flux2_text_to_image",
            ["flux-2-pro-preview"], new(ImageAuthorization.Bfl, Segment, id => id, Flux, ImageJobKind.Bfl, _ => ImageServiceLayout.Flux), edit: true, limit: 8);
        yield return Service("Ideogram", "https://api.ideogram.ai/v2", "https://developer.ideogram.ai/v2/api-reference/images/generate",
            ["ideogram-4-5", "ideogram-4-6"], new(ImageAuthorization.Ideogram, Segment, id => "image/generate/" + id,
                input => input.Images.Count == 0 ? JsonContent.Create(input.Parameters) : Form(input),
                Layout: id => id == "ideogram-4-5" ? ImageServiceLayout.IdeogramPresets : ImageServiceLayout.Ideogram), edit: true, limit: 5);
        yield return Service("Fireworks AI", "https://api.fireworks.ai/inference/v1",
            "https://docs.fireworks.ai/api-reference/generate-or-edit-image-using-flux-kontext",
            ["flux-kontext-pro"], new(ImageAuthorization.Bearer, Segment, id => "workflows/accounts/fireworks/models/" + id, Flux,
                ImageJobKind.Fireworks, _ => ImageServiceLayout.ExtendedRatios), edit: true, limit: 1);
    }

    private static Preset Service(string name, string address, string docs, string[] models, ImageServiceAdapter adapter,
        bool edit = false, int? limit = null) => new(name, address, ImageApiProvider.OpenAiImages, docs, models,
            edit ? models : [], [], CatalogMayBeAbsent: true, Adapter: adapter with { ReferenceLimit = limit });

    internal int? ReferenceLimit { get; init; }

    internal static bool IsAzure(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.IdnHost.EndsWith(".openai.azure.com", StringComparison.Ordinal) && uri.AbsolutePath.StartsWith("/openai/", StringComparison.Ordinal);
    internal static bool ValidAzureVersion(Uri uri) => IsAzure(uri) &&
        Regex.IsMatch(uri.Query, @"^\?api-version=(?:preview|[0-9]{4}-[0-9]{2}-[0-9]{2}(?:-preview)?)\z");

    internal static bool IsVertex(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort &&
        Regex.IsMatch(uri.IdnHost, @"^(?:[a-z0-9-]+-)?aiplatform\.googleapis\.com\z") &&
        Regex.IsMatch(uri.AbsolutePath, @"^/v1(?:beta1)?/projects/[^/]+/locations/[^/]+/publishers/google(?:/|\z)");

    internal static Preset? ProjectService(Uri uri, ImageApiProvider format)
    {
        if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo != "" || uri.Fragment != "") return null;
        var root = uri.AbsoluteUri.TrimEnd('/');
        if (IsVertex(uri) && format is ImageApiProvider.Automatic or ImageApiProvider.Gemini)
            return new("Google Vertex AI", root, ImageApiProvider.Gemini,
                "https://docs.cloud.google.com/gemini/platform/models/capabilities/image-generation", [], CatalogMayBeAbsent: true);
        if (format is not (ImageApiProvider.OpenAiImages or ImageApiProvider.Automatic)) return null;
        // Previously saved URLs retain their wire contract and credential scope.
        // These endpoints are not presets, and are never offered during setup.
        if (root == "https://ai.api.cloud.yandex.net/foundationModels/v1")
            return Service(uri.IdnHost, root, "", [], Yandex);
        if (root == "https://ai.api.cloud.yandex.net/v1")
            return Service(uri.IdnHost, root, "", [], new(ImageAuthorization.Yandex, ArtModel, _ => "images/generations",
                input => JsonContent.Create(new { model = input.Model, prompt = input.Prompt })));
        if (root == "https://api.proxyapi.ru/v1")
            return new(uri.IdnHost, root, ImageApiProvider.OpenAiImages, "", ["qwen/qwen-image-3"], Parameters: []);
        if (root == "https://api.vsegpt.ru/v1")
            return new(uri.IdnHost, root, ImageApiProvider.OpenAiImages, "", ["dall-e-3", "openai/dall-e-3"],
                Parameters: ["size", "n"], Kind: ImageServiceKind.VseGpt);
        if (IsAzure(uri)) return new("Azure OpenAI", root, ImageApiProvider.OpenAiImages,
            "https://learn.microsoft.com/en-us/azure/foundry/reference/rest/images-create-image", [], CatalogMayBeAbsent: true);
        if (uri.IdnHost == "api.cloudflare.com" && Regex.IsMatch(uri.AbsolutePath, @"^/client/v4/accounts/[a-zA-Z0-9_-]+/ai/run/?\z"))
            return Service("Cloudflare Workers AI", root, "https://developers.cloudflare.com/ai/models/%40cf/black-forest-labs/flux-1-schnell/",
                ["@cf/black-forest-labs/flux-1-schnell"], new(ImageAuthorization.Bearer, "@cf/" + OwnerModel, id => id,
                    input => JsonContent.Create(new { prompt = input.Prompt }), ImageJobKind.Cloudflare));
        return null;
    }

    internal bool ValidModel(string model) => model.Length is > 0 and <= 256 && Regex.IsMatch(model, @"\A" + ModelPattern + @"\z");

    internal void Authorize(HttpRequestMessage request, string key)
    {
        switch (Authorization)
        {
            case ImageAuthorization.Bfl: request.Headers.Add("x-key", key); break;
            case ImageAuthorization.Ideogram: request.Headers.Add("Api-Key", key); break;
            case ImageAuthorization.Yandex: request.Headers.Authorization = new("Api-Key", key); break;
            case ImageAuthorization.Fal: request.Headers.Authorization = new("Key", key); break;
            case ImageAuthorization.Bearer: request.Headers.Authorization = new("Bearer", key); break;
            default: throw new ArgumentOutOfRangeException(nameof(Authorization));
        }
    }

    private static HttpContent Flux(ImageServiceInput input)
    {
        var images = input.Images;
        var body = input.Parameters.ToDictionary(pair => pair.Key, pair => (object)pair.Value);
        body["output_format"] = "png";
        if (input.Pixels is { } pixels)
        {
            body["width"] = pixels.Width;
            body["height"] = pixels.Height;
        }
        for (var i = 0; i < images.Count; i++)
            body[i == 0 ? "input_image" : $"input_image_{i + 1}"] = Convert.ToBase64String(images[i]);
        return JsonContent.Create(body);
    }

    private static MultipartFormDataContent Form(ImageServiceInput input)
    {
        var images = input.Images;
        var form = new MultipartFormDataContent();
        foreach (var (name, value) in input.Parameters) form.Add(new StringContent(value), name);
        for (var i = 0; i < images.Count; i++)
        {
            var part = new ByteArrayContent(images[i]);
            part.Headers.ContentType = new("image/png");
            form.Add(part, "images", $"image-{i + 1}.png");
        }
        return form;
    }
}

internal sealed record ImageServiceInput(string Model, string Prompt, IReadOnlyList<byte[]> Images, (int Width, int Height) Target)
{
    internal Dictionary<string, string> Parameters { get; } = new() { ["prompt"] = Prompt };
    internal (int Width, int Height)? Pixels { get; set; }

    internal (string Width, string Height) Aspect
    {
        get
        {
            var (a, b) = Target;
            while (b != 0) (a, b) = (b, a % b);
            return ((Target.Width / a).ToString(System.Globalization.CultureInfo.InvariantCulture),
                (Target.Height / a).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }
}

internal enum ImageAuthorization { Bearer, Yandex, Fal, Bfl, Ideogram }

internal enum ImageJobKind { Binary, Immediate, Cloudflare, Fal, Replicate, Bfl, Fireworks, Yandex }
