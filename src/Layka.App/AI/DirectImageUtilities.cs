using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Layka.AI;
using Layka.IO;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.AI;

internal static class DirectImageUtilities
{
    internal const string PolzaAddress = "https://polza.ai/api/v1";
    internal static readonly Uri FalEndpoint = new("https://fal.run/fal-ai/birefnet/v2");
    internal static readonly string PolzaKeyTarget = UserApiKeys.Target("UpscaleApi", DirectImageGenerator.Endpoint(PolzaAddress));
    internal static readonly string FalKeyTarget = UserApiKeys.Target("SegmentationApi", FalEndpoint);

    private static string? ApiKey(bool upscale) =>
        (Settings.Persist ? UserApiKeys.Read(upscale ? PolzaKeyTarget : FalKeyTarget) : null)
        ?? (upscale
            ? Environment.GetEnvironmentVariable("LAYKA_UPSCALE_API_KEY")
            : Environment.GetEnvironmentVariable("FAL_KEY"));

    internal static string? Availability(DirectImageGenerator connection)
    {
        var upscale = connection.Task == AiTaskKind.Upscale;
        if (connection.Route == ImageGenerationRoute.LocalCodex)
        {
            var command = upscale ? "realesrgan-ncnn-vulkan" : "rembg";
            return FindExecutable(command, connection.UtilityPath) == null
                ? (upscale ? "Real-ESRGAN CLI was not found." : "rembg CLI was not found.") : null;
        }
        try
        {
            return !string.IsNullOrWhiteSpace(ApiKey(upscale)) ? null
                : upscale ? "Add the Polza AI key in AI Settings → Image generation." : "Add the fal API key in AI Settings → Image generation.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return "Layka could not read the saved image API key.";
        }
    }

    internal static async Task<SKBitmap> UpscaleAsync(DirectImageGenerator connection, SKBitmap source, int factor, CancellationToken token,
        Action<ImageApiRate>? onCharge = null, IProgress<TransferProgress>? progress = null)
    {
        if (factor is not (2 or 4)) throw new ArgumentException("Choose an upscale factor of ×2 or ×4.");
        var width = checked(source.Width * factor);
        var height = checked(source.Height * factor);
        if (!DocumentLimits.FitsSurface(width, height))
            throw new InvalidOperationException("The selected upscale factor exceeds the maximum image size.");
        var png = DirectImageEdit.EncodePng(source);
        SKBitmap result;
        if (connection.Route == ImageGenerationRoute.LocalCodex)
            result = await RunCliAsync("realesrgan-ncnn-vulkan", connection.UtilityPath, png, (input, output) =>
                ["-i", input, "-o", output, "-s", factor.ToString(System.Globalization.CultureInfo.InvariantCulture), "-f", "png"], token);
        else if (connection.UsesConfiguredUpscaler)
        {
            var api = connection.Api;
            var key = DirectImageGenerator.ReadKey(api.CredentialEndpoint)
                ?? throw new InvalidOperationException("Add the image API key in Connections.");
            var contract = connection.Contract(AiTaskKind.Upscale)
                ?? throw new AiOperationUnavailableException("This image API model does not offer upscaling.");
            if (contract.Protocol == DirectImageProtocol.GeminiInteractions)
            {
                var settings = new Dictionary<string, object?> { ["apiQuality"] = factor == 4 ? "4K" : "2K" };
                using var reply = await connection.RunGeminiAsync(AiTaskKind.Upscale, "", source.Width, source.Height,
                    new([png]), settings, token, progress, key, onCharge: onCharge, contract: contract);
                result = reply.TakeFirst();
            }
            else
                result = await api.UpscaleAsync(key, connection.Model, png, factor, width, height, token, onCharge,
                    progress, connection.AdvertisedParameters, contract.Protocol);
        }
        else
            result = await DirectImageApi.Parse(PolzaAddress).UpscaleAsync(ApiKey(upscale: true)!, png, factor, token, progress);
        if (result.Width == width && result.Height == height) return result;
        result.Dispose();
        throw new InvalidDataException("The upscaler returned dimensions that do not match the requested scale.");
    }

    internal static async Task<SKBitmap> SelectAsync(DirectImageGenerator connection, SKBitmap source, CancellationToken token,
        IProgress<TransferProgress>? progress = null, Action<ImageApiRate>? onCharge = null)
    {
        var png = DirectImageEdit.EncodePng(source);
        using var result = connection.Route == ImageGenerationRoute.LocalCodex
            ? await RunCliAsync("rembg", connection.UtilityPath, png, (input, output) =>
                string.IsNullOrWhiteSpace(connection.UtilityModel) ? ["i", "-om", input, output]
                    : ["i", "-m", connection.UtilityModel, "-om", input, output], token)
            : connection.UsesConfiguredCutout
                ? await CutoutThroughApiAsync(connection, source, png, token, progress, onCharge)
            : await SelectThroughApiAsync(png, ApiKey(upscale: false)!, token, progress);
        if (Math.Abs((double)result.Width / result.Height / ((double)source.Width / source.Height) - 1) > 0.025)
            throw new InvalidDataException("The segmentation model returned a mask with a different aspect ratio.");
        return connection.UsesConfiguredCutout ? CutoutMask(result, token) : MaskCoverage(result, token);
    }

    private static async Task<SKBitmap> CutoutThroughApiAsync(DirectImageGenerator connection, SKBitmap source,
        byte[] png, CancellationToken token, IProgress<TransferProgress>? progress, Action<ImageApiRate>? onCharge)
    {
        const string prompt = "Remove the background. Return the original subject on transparent pixels, without moving or rescaling it.";
        var options = new Dictionary<string, object?> { [GeminiImageProfile.BackgroundSetting] = "transparent" };
        if (connection.Contract(connection.Task) is not { IsGemini: true })
            return await connection.GenerateAsync(prompt, source.Width, source.Height, token, files: new([png]),
                edit: true, progress: progress, onCharge: onCharge, settings: options);

        using var padded = NanoBanana.Pad(source, out var content);
        var paddedPng = DirectImageEdit.EncodePng(padded);
        var output = await connection.GenerateAsync(prompt, padded.Width, padded.Height, token, files: new([paddedPng]),
            edit: true, progress: progress, onCharge: onCharge, settings: options);
        return NanoBanana.Unpad(output, content, padded.Info.Size);
    }

    internal static SKBitmap CutoutMask(SKBitmap image, CancellationToken token)
    {
        var mask = Pixels.NewMask(image.Width, image.Height);
        try
        {
            bool transparent = false, foreground = false;
            var pixels = mask.GetPixelSpan();
            for (int y = 0; y < image.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < image.Width; x++)
                {
                    var color = image.GetPixel(x, y);
                    transparent |= color.Alpha < 255;
                    foreground |= color.Alpha > 0;
                    pixels[y * mask.RowBytes + x] = color.Alpha;
                }
            }
            if (transparent && foreground) { Pixels.Invalidate(mask); return mask; }
            throw new InvalidDataException("The service did not return an image with both foreground and transparent background.");
        }
        catch { mask.Dispose(); throw; }
    }

    internal static SKBitmap MaskCoverage(SKBitmap image, CancellationToken token)
    {
        var mask = Pixels.NewMask(image.Width, image.Height);
        try
        {
            var plane = mask.GetPixelSpan();
            for (var y = 0; y < image.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = 0; x < image.Width; x++)
                {
                    var pixel = image.GetPixel(x, y);
                    plane[y * mask.RowBytes + x] = (byte)((pixel.Red * 54 + pixel.Green * 183 + pixel.Blue * 19) * pixel.Alpha / (255 * 256));
                }
            }
            Pixels.Invalidate(mask);
            return mask;
        }
        catch { mask.Dispose(); throw; }
    }

    internal static HttpContent CreateSegmentationBody(byte[] png) => JsonContent.Create(new
    {
        image_url = DirectImageApi.DataUrl(png), mask_only = true, sync_mode = true, output_format = "png"
    });

    private static async Task<SKBitmap> SelectThroughApiAsync(byte[] png, string key, CancellationToken token, IProgress<TransferProgress>? progress)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = ComfyServerAddress.UseProxy(FalEndpoint) })
            { MaxResponseContentBufferSize = DirectImageApi.MaximumResponseBytes, Timeout = Timeout.InfiniteTimeSpan };
        var bodyContent = CreateSegmentationBody(png);
        using var request = new HttpRequestMessage(HttpMethod.Post, FalEndpoint)
        {
            Content = progress == null ? bodyContent : new MeasuredHttpContent(bodyContent, progress, "Waiting for image provider…")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Key", key.Trim());
        request.Headers.Add("X-Fal-Store-IO", "0");
        using var deadline = DirectImageHttp.StartDeadline(token);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode)
                throw await DirectImageHttp.FailureAsync(response, deadline.Token);
            await using var body = await DirectImageHttp.ReadBoundedAsync(response.Content, progress, DirectImageApi.MaximumResponseBytes, deadline.Token);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: deadline.Token);
            if (!json.RootElement.TryGetProperty("image", out var image) || !image.TryGetProperty("url", out var url)
                || url.GetString() is not { } data)
                throw new InvalidDataException("The segmentation API returned no PNG mask.");
            return await DirectImageHttp.ReadImageAsync(data, FalEndpoint, DirectImageApi.MaximumResponseBytes, progress, deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException("The selected AI operation timed out."); }
        catch (HttpRequestException)
        { throw new InvalidOperationException("Could not reach the segmentation API or read its response."); }
    }

    private static string? FindExecutable(string command, string selectedPath)
    {
        bool IsExecutable(string path) => Path.IsPathFullyQualified(path) && File.Exists(path)
            && (!OperatingSystem.IsWindows() || Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(selectedPath)) return IsExecutable(selectedPath) ? selectedPath : null;
        var file = OperatingSystem.IsWindows() ? command + ".exe" : command;
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(directory.Trim('"'), file);
            if (IsExecutable(candidate)) return candidate;
        }
        return null;
    }

    private static async Task<SKBitmap> RunCliAsync(string command, string path, byte[] png,
        Func<string, string, string[]> arguments, CancellationToken token)
    {
        var executable = FindExecutable(command, path) ?? throw new InvalidOperationException($"Could not find {command}.");
        var workspace = Directory.CreateTempSubdirectory("layka-image-cli-");
        try
        {
            var input = Path.Combine(workspace.FullName, "input.png");
            var output = Path.Combine(workspace.FullName, "output.png");
            await File.WriteAllBytesAsync(input, png, token);
            var exit = await LocalCodex.RunAsync(executable, Path.GetDirectoryName(executable)!, arguments(input, output), null, token);
            if (exit != 0 || !File.Exists(output))
                throw new InvalidOperationException($"{command} did not produce an image (exit code {exit}). Check the installation and model.");
            using var stream = File.OpenRead(output);
            return DirectImageGenerator.Decode(stream);
        }
        finally
        {
            try { workspace.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
