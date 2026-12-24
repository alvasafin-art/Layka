using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Layka.AI;
using Layka.IO;
using Layka.Model;

namespace Layka.App.AI;

internal sealed partial class DirectImageApi
{
    // Images endpoints opt in through their catalog. A normal array of generation
    // alternatives is never interpreted as a layer stack by the standard image decoder.
    internal async Task<ImageGenerationResult> GenerateArtworkAsync(string key, string model, AiTaskKind task,
        string prompt, int width, int height, DirectImageFiles? files, IReadOnlyDictionary<string, object?>? settings,
        IReadOnlyDictionary<string, string[]>? advertised, DirectImageContract contract, CancellationToken token,
        IProgress<TransferProgress>? progress, HttpClient? transport, Action<ImageApiRate> onCharge)
    {
        var edit = files is { Images.Count: > 0 };
        var svg = task == AiTaskKind.GenerateSvg;
        if (contract.Protocol != DirectImageProtocol.Images || !(svg ? contract.Svg : contract.Layers) ||
            !(edit ? contract.Edit : contract.Generate))
            throw new AiOperationUnavailableException("The image endpoint cannot perform this operation with these inputs.");
        if (svg)
            prompt = "Return one self-contained editable SVG with named groups, vector paths and live text. " +
                "Use embedded images only for photographic content. " + prompt;
        var endpoint = new Uri(baseAddress.AbsoluteUri.TrimEnd('/') + (edit ? EditPath : GenerationPath));
        using var deadline = DirectImageHttp.StartDeadline(token);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new MeasuredHttpContent(CreateBody(model, prompt, width, height, files, settings,
                advertised, protocol: contract.Protocol, operation: task), progress, "Waiting for image provider…", singleUpload: true)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", DirectImageHttp.RequireKey(key));
        var output = new ImageGenerationResult();
        try
        {
            using var response = await SendAsync(transport ?? DirectImageHttp.ApiClient(endpoint), request, deadline.Token);
            using var stream = await DirectImageHttp.ReadBoundedAsync(response.Content, progress,
                svg ? 2 * SmartObjectSource.MaxOriginalSvgBytes : MaximumLargeImageResponseBytes, deadline.Token);
            if (svg && string.Equals(response.Content.Headers.ContentType?.MediaType, "image/svg+xml", StringComparison.OrdinalIgnoreCase))
            {
                output.Svg = stream.ToArray();
                return output;
            }
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token);
            var root = json.RootElement;
            if (ImageApiRate.FromResponse(root, null) is { } charge) onCharge(charge);
            if (!TryProperty(root, "data", out var data) &&
                (WireProfile().ResultArray is not { } field || !TryProperty(root, field, out data)))
                throw new InvalidDataException("The image API returned no artwork.");
            if (svg)
            {
                if (data.ValueKind == JsonValueKind.Array)
                {
                    if (data.GetArrayLength() != 1) throw new InvalidDataException(Locale.T("Expected one SVG source from the provider."));
                    data = data[0];
                }
                output.Svg = await ReadSourceAsync(data, progress, deadline.Token);
            }
            else
            {
                if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() is < 2 or > 32)
                    throw new InvalidDataException(Locale.T("Expected separate layers with the same canvas size."));
                long pixels = 0;
                foreach (var entry in data.EnumerateArray())
                {
                    var plane = await ReadPlaneAsync(entry, MaximumResponseBytes, progress, deadline.Token);
                    output.Images.Add(plane);
                    pixels += (long)plane.Width * plane.Height;
                    if (pixels > DocumentLimits.DocumentPixelBudget)
                        throw new InvalidDataException(Locale.T("The generated layers exceed the document limits."));
                }
            }
            deadline.Token.ThrowIfCancellationRequested();
            return output;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            output.Dispose();
            throw new TimeoutException(Locale.T("The image API request timed out."));
        }
        catch { output.Dispose(); throw; }
    }

    private async Task<byte[]> ReadSourceAsync(JsonElement entry, IProgress<TransferProgress>? progress, CancellationToken token)
    {
        if (TryProperty(entry, "svg", out var inline) && inline.ValueKind == JsonValueKind.String)
            return Encoding.UTF8.GetBytes(inline.GetString()!);
        if (TryProperty(entry, "b64_json", out var encoded) && encoded.ValueKind == JsonValueKind.String)
        {
            var value = encoded.GetString()!;
            if (value.StartsWith("data:image/svg+xml;base64,", StringComparison.OrdinalIgnoreCase))
                value = value[(value.IndexOf(',') + 1)..];
            return Convert.FromBase64String(value);
        }
        if (TryProperty(entry, "url", out var url) && url.ValueKind == JsonValueKind.String)
        {
            var value = url.GetString()!;
            if (value.StartsWith("data:image/svg+xml;base64,", StringComparison.OrdinalIgnoreCase))
                return Convert.FromBase64String(value[(value.IndexOf(',') + 1)..]);
            using var stream = await DirectImageHttp.DownloadResultAsync(value, baseAddress,
                SmartObjectSource.MaxOriginalSvgBytes, progress, token);
            return stream.ToArray();
        }
        throw new InvalidDataException(Locale.T("The provider returned no SVG source."));
    }
}
