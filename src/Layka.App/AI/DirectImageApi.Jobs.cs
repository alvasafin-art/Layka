using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Layka.AI;
using Layka.IO;
using SkiaSharp;

namespace Layka.App.AI;

internal sealed partial class DirectImageApi
{
    private async Task<SKBitmap> GenerateServiceImageAsync(ImageServiceAdapter adapter, string key, string model, string prompt,
        DirectImageFiles? files, CancellationToken token, IProgress<TransferProgress>? progress, HttpClient? transport,
        TimeSpan? requestTimeout, Action<ImageApiRate>? onCharge, (int Width, int Height) target,
        IReadOnlyDictionary<string, object?>? settings, IReadOnlyDictionary<string, string[]>? advertised, AiTaskKind? operation)
    {
        key = RequestKey(key);
        if (!adapter.ValidModel(model)) throw new FormatException("Check the image model ID for this service.");
        var images = files?.Images ?? [];
        if (files?.Mask != null || images.Count > 0 && Service?.Edit?.Contains(model) != true ||
            advertised?.GetValueOrDefault("reference_limit") is [var max] && int.TryParse(max, out var cap) && images.Count > cap ||
            adapter.ReferenceLimit is { } limit && images.Count > limit)
            throw new AiOperationUnavailableException("This image API model does not support the requested inputs.");
        var task = operation ?? (images.Count > 0 ? AiTaskKind.ImageEdit : AiTaskKind.GenerateImage);
        var input = new ImageServiceInput(model, prompt, images, target);
        LayoutFor(model)?.Prepare(input, task, settings, advertised);
        var endpoint = new Uri(baseAddress.AbsoluteUri.TrimEnd('/') + "/" + adapter.Path(model));
        using var deadline = DirectImageHttp.StartDeadline(token, requestTimeout);
        var ct = deadline.Token;
        var charged = false;
        try
        {
            using var create = new HttpRequestMessage(HttpMethod.Post, endpoint);
            create.Content = new MeasuredHttpContent(adapter.Body(input), progress,
                "Waiting for image provider…", singleUpload: true);
            if (adapter.Authorization == ImageAuthorization.Yandex && adapter.Job == ImageJobKind.Immediate)
                create.Headers.Add("OpenAI-Project", model["art://".Length..].Split('/')[0]);
            if (adapter.Job == ImageJobKind.Binary)
            {
                create.Headers.Accept.ParseAdd("image/*");
                adapter.Authorize(create, key);
                using var response = await SendAsync(transport ?? DirectImageHttp.ApiClient(endpoint), create, ct);
                using var stream = await DirectImageHttp.ReadBoundedAsync(response.Content, progress, MaximumResponseBytes, ct);
                return DirectImageHttp.CompleteImage(DirectImageGenerator.Decode(stream, pngOnly: false, maximumBytes: MaximumResponseBytes), ct);
            }
            if (adapter.Job == ImageJobKind.Replicate) create.Headers.Add("Prefer", "wait=30");
            using var initial = await Send(create);
            var root = initial.RootElement;
            switch (adapter.Job)
            {
                case ImageJobKind.Immediate:
                    return await ReadImageAsync(root, ct, progress, MaximumResponseBytes);
                case ImageJobKind.Cloudflare:
                    return Inline(root, "result");
                case ImageJobKind.Replicate when State(root) == "succeeded":
                    return await Download(Output(root));
                case ImageJobKind.Yandex when Done(root):
                    return Inline(root, "response");
            }

            // Construct every authenticated URL from the configured service and a single safe ID.
            // In particular, fal status URLs omit the suffix after owner/app.
            var id = Value(root, "request_id") ?? Value(root, "id");
            if (id == null || !Regex.IsMatch(id, @"^[A-Za-z0-9_-]{1,160}\z")) throw InvalidResult();
            var poll = adapter.Job switch
            {
                ImageJobKind.Fal => new Uri(baseAddress, "/" + string.Join("/", model.Split('/').Take(2)) + "/requests/" + id),
                ImageJobKind.Replicate => new Uri(baseAddress, "/v1/predictions/" + id),
                ImageJobKind.Yandex => new Uri("https://operation.api.cloud.yandex.net/operations/" + id),
                ImageJobKind.Bfl => BflResult(Value(root, "polling_url"), id),
                ImageJobKind.Fireworks => new Uri(endpoint.AbsoluteUri + "/get_result"),
                _ => throw InvalidResult()
            };
            if (adapter.Job == ImageJobKind.Replicate && State(root) is not ("starting" or "processing" or "queued"))
                throw InvalidResult();
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
                using var request = adapter.Job switch
                {
                    ImageJobKind.Fireworks => new HttpRequestMessage(HttpMethod.Post, poll) { Content = JsonContent.Create(new { id }) },
                    ImageJobKind.Fal => new HttpRequestMessage(HttpMethod.Get, poll.AbsoluteUri + "/status"),
                    _ => new HttpRequestMessage(HttpMethod.Get, poll)
                };
                using var status = await Send(request);
                var row = status.RootElement;
                if (adapter.Job == ImageJobKind.Yandex)
                {
                    if (Done(row)) return Inline(row, "response");
                    continue;
                }
                switch (adapter.Job, State(row))
                {
                    case (ImageJobKind.Fal, "IN_QUEUE" or "IN_PROGRESS"):
                    case (ImageJobKind.Replicate, "starting" or "processing" or "queued"):
                    case (ImageJobKind.Fireworks or ImageJobKind.Bfl, "Pending" or "Processing"):
                        continue;
                    case (ImageJobKind.Fal, "COMPLETED"):
                        using (var resultRequest = new HttpRequestMessage(HttpMethod.Get, poll))
                        using (var result = await Send(resultRequest))
                            return await Download(Value(result.RootElement.GetProperty("images")[0], "url"));
                    case (ImageJobKind.Replicate, "succeeded"):
                        return await Download(Output(row));
                    case (ImageJobKind.Fireworks or ImageJobKind.Bfl, "Ready"):
                        return await Download(Value(row.GetProperty("result"), "sample"));
                    default:
                        throw InvalidResult();
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException(DirectImageHttp.WithChargeStatus("The image API request timed out.", charged));
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or IndexOutOfRangeException or
            IOException or FormatException or HttpRequestException or InvalidDataException)
        {
            throw new InvalidDataException(DirectImageHttp.WithChargeStatus("Could not obtain the image API result.", charged), error);
        }

        async Task<JsonDocument> Send(HttpRequestMessage request)
        {
            adapter.Authorize(request, key);
            using var response = await SendAsync(transport ?? DirectImageHttp.ApiClient(request.RequestUri!), request, ct);
            using var bytes = await DirectImageHttp.ReadBoundedAsync(response.Content, progress, MaximumResponseBytes, ct);
            var json = await JsonDocument.ParseAsync(bytes, cancellationToken: ct);
            if (!charged && ImageApiRate.FromResponse(json.RootElement, null, Service?.Name) is { } charge)
            {
                charged = true;
                onCharge?.Invoke(charge);
            }
            return json;
        }

        Task<SKBitmap> Download(string? value) => DirectImageHttp.ReadImageAsync(value ?? throw InvalidResult(),
            baseAddress, MaximumResponseBytes, progress, ct);
        SKBitmap Inline(JsonElement row, string field) => DirectImageHttp.CompleteImage(
            DirectImageHttp.DecodeBase64(Value(row.GetProperty(field), "image") ?? throw InvalidResult(), MaximumResponseBytes), ct);
        static bool Done(JsonElement row)
        {
            if (TryProperty(row, "error", out var error) && error.ValueKind == JsonValueKind.Object) throw InvalidResult();
            if (TryProperty(row, "done", out var done) && done.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return done.ValueKind == JsonValueKind.True;
            if (Value(row, "id") != null) return false;
            throw InvalidResult();
        }
        static string? State(JsonElement row) => Value(row, "status");
        static string? Value(JsonElement row, string key) =>
            TryProperty(row, key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        static string? Output(JsonElement row) => row.GetProperty("output") switch
        {
            { ValueKind: JsonValueKind.String } single => single.GetString(),
            { ValueKind: JsonValueKind.Array } list when list.GetArrayLength() > 0 && list[0].ValueKind == JsonValueKind.String => list[0].GetString(),
            _ => null
        };
        static InvalidDataException InvalidResult() => new("The image provider did not complete the request.");
    }

    private static Uri BflResult(string? url, string id)
    {
        var path = "/v1/get_result?id=" + id;
        if (url == null) return new Uri("https://api.bfl.ai" + path);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.PathAndQuery != path ||
            uri.IdnHost is not ("api.bfl.ai" or "api.eu1.bfl.ai" or "api.us1.bfl.ai"))
            throw new InvalidDataException("Invalid polling address.");
        return new Uri("https://" + uri.IdnHost + path);
    }
}
