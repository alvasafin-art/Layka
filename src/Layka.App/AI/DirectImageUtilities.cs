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
        Action<ImageApiRate>? onCharge = null, IProgress<TransferProgress>? progress = null,
        IReadOnlyDictionary<string, object?>? settings = null, HttpClient? transport = null)
    {
        var result = await UpscaleForReviewAsync(connection, source, factor, token, onCharge, progress, settings, transport);
        if (result.UnappliedReason == null) return result.Image;
        result.Image.Dispose();
        throw new InvalidDataException(result.UnappliedReason);
    }

    internal readonly record struct UpscaleResult(SKBitmap Image, string? UnappliedReason = null);

    internal static async Task<UpscaleResult> UpscaleForReviewAsync(DirectImageGenerator connection, SKBitmap source, int factor,
        CancellationToken token, Action<ImageApiRate>? onCharge, IProgress<TransferProgress>? progress,
        IReadOnlyDictionary<string, object?>? settings, HttpClient? transport)
    {
        RequireConfiguredOperation(connection, AiTaskKind.Upscale);
        if (factor is not (2 or 4)) throw new ArgumentException("Choose an upscale factor of ×2 or ×4.");
        var width = checked(source.Width * factor);
        var height = checked(source.Height * factor);
        if (!DocumentLimits.FitsSurface(width, height))
            throw new InvalidOperationException("The selected upscale factor exceeds the maximum image size.");
        bool apiUpscale = false, costReported = false;
        SKBitmap result;
        if (connection.Route == ImageGenerationRoute.LocalCodex)
            result = await RunCliAsync("realesrgan-ncnn-vulkan", connection.UtilityPath, DirectImageEdit.EncodePng(source),
                (input, output) => ["-i", input, "-o", output, "-s", factor.ToString(System.Globalization.CultureInfo.InvariantCulture), "-f", "png"], token);
        else if (connection.UsesConfiguredUpscaler)
        {
            var api = connection.Api;
            var key = connection.ConnectionKey(api.CredentialEndpoint)
                ?? throw new InvalidOperationException("Add the image API key in Connections.");
            var contract = connection.Contract(AiTaskKind.Upscale)
                ?? throw new AiOperationUnavailableException("This image API model does not offer upscaling.");
            if (contract.Protocol == DirectImageProtocol.GeminiInteractions)
            {
                var geminiSettings = new Dictionary<string, object?>(settings ?? new Dictionary<string, object?>())
                    { ["apiQuality"] = factor == 4 ? "4K" : "2K" };
                using var reply = await connection.RunGeminiAsync(AiTaskKind.Upscale, "", source.Width, source.Height,
                    new([DirectImageEdit.EncodePng(source)]), geminiSettings, token, progress, key, transport, onCharge, contract);
                result = reply.TakeFirst();
            }
            else
            {
                apiUpscale = true;
                ValidateApiUpscaleSize(width, height, api.UpscaleResponseLimit(connection.Model, contract.Protocol));
                result = await api.UpscaleAsync(key, connection.Model, DirectImageEdit.EncodePng(source), factor, width, height,
                    token, ReportApiCharge, progress, connection.AdvertisedParameters, contract.Protocol, settings, transport);
            }
        }
        else
        {
            apiUpscale = true;
            ValidateApiUpscaleSize(width, height);
            result = await DirectImageApi.Parse(PolzaAddress).UpscaleAsync(ApiKey(upscale: true)!, DirectImageEdit.EncodePng(source),
                factor, token, progress, ReportApiCharge);
        }
        if (result.Width == width && result.Height == height) return new(result);
        if (apiUpscale && connection.Route == ImageGenerationRoute.DirectApi)
        {
            var message = string.Format(Locale.T("The upscaler returned {0} × {1} px. The requested size was {2} × {3} px."),
                result.Width, result.Height, width, height);
            return new(result, DirectImageHttp.WithChargeStatus(message, costReported));
        }
        result.Dispose();
        const string sizeMismatch = "The upscaler returned dimensions that do not match the requested scale.";
        throw new InvalidDataException(apiUpscale ? DirectImageHttp.WithChargeStatus(sizeMismatch, costReported) : sizeMismatch);

        void ReportApiCharge(ImageApiRate rate)
        {
            costReported = true;
            onCharge?.Invoke(rate);
        }
    }

    internal static void ValidateApiUpscaleSize(int width, int height, int maximumBytes = DirectImageApi.MaximumResponseBytes)
    {
        if (!DirectImageGenerator.FitsDecodedImage(width, height, maximumBytes))
            throw new InvalidOperationException("The requested upscale exceeds the image API result size limit. Choose a smaller scale or source image.");
    }

    internal static async Task<SKBitmap> SelectAsync(DirectImageGenerator connection, SKBitmap source, CancellationToken token,
        IProgress<TransferProgress>? progress = null, Action<ImageApiRate>? onCharge = null,
        IReadOnlyDictionary<string, object?>? settings = null, HttpClient? transport = null)
    {
        RequireConfiguredOperation(connection, AiTaskKind.ObjectSelection);
        var contract = connection.UsesConfiguredCutout
            ? connection.Contract(connection.Task) ?? throw new AiOperationUnavailableException("This image API model does not offer a foreground mask or transparent image.")
            : null;
        var png = DirectImageEdit.EncodePng(source);
        using var result = connection.Route == ImageGenerationRoute.LocalCodex
            ? await RunCliAsync("rembg", connection.UtilityPath, png, (input, output) =>
                string.IsNullOrWhiteSpace(connection.UtilityModel) ? ["i", "-om", input, output]
                    : ["i", "-m", connection.UtilityModel, "-om", input, output], token)
            : connection.UsesConfiguredCutout
                ? await CutoutThroughApiAsync(connection, contract!, source, png, token, progress, onCharge, settings, transport)
            : await SelectThroughApiAsync(png, ApiKey(upscale: false)!, token, progress, transport);
        if (Math.Abs((double)result.Width / result.Height / ((double)source.Width / source.Height) - 1) > 0.025)
            throw new InvalidDataException("The segmentation model returned a mask with a different aspect ratio.");
        if (contract?.MaskOutput is { } polarity)
        {
            if (result.Info.Size != source.Info.Size)
                throw new InvalidDataException("The foreground mask dimensions must match the source image.");
            return SeparateMaskCoverage(result, polarity == "black_foreground", token);
        }
        return connection.Route == ImageGenerationRoute.LocalCodex ? MaskCoverage(result, token) :
            contract != null ? CutoutMask(result, token) : SeparateMaskCoverage(result, false, token);
    }

    private static async Task<SKBitmap> CutoutThroughApiAsync(DirectImageGenerator connection, DirectImageContract contract,
        SKBitmap source, byte[] png, CancellationToken token, IProgress<TransferProgress>? progress, Action<ImageApiRate>? onCharge,
        IReadOnlyDictionary<string, object?>? settings, HttpClient? transport)
    {
        var options = new Dictionary<string, object?>(settings ?? new Dictionary<string, object?>());
        var prompt = contract.MaskOutput != null ? "Return a foreground mask matching the source image and framing."
            : "Remove the background. Return the original subject on transparent pixels, without moving or rescaling it.";
        if (contract.MaskOutput == null)
        {
            if (DirectImageRequestOptions.IsExplicit(settings, GeminiImageProfile.BackgroundSetting) &&
                options[GeminiImageProfile.BackgroundSetting] is not "transparent")
                throw new AiOperationUnavailableException("Background removal requires transparent output.");
            options[GeminiImageProfile.BackgroundSetting] = "transparent";
        }
        if (!contract.IsGemini)
            return await connection.GenerateAsync(prompt, source.Width, source.Height, token, files: new([png]),
                edit: true, progress: progress, onCharge: onCharge, settings: options, transport: transport);

        using var padded = NanoBanana.Pad(source, out var content);
        var paddedPng = DirectImageEdit.EncodePng(padded);
        var output = await connection.GenerateAsync(prompt, padded.Width, padded.Height, token, files: new([paddedPng]),
            edit: true, progress: progress, onCharge: onCharge, settings: options, transport: transport);
        return NanoBanana.Unpad(output, content, padded.Info.Size);
    }

    private static void RequireConfiguredOperation(DirectImageGenerator connection, AiTaskKind task)
    {
        if (connection.Route != ImageGenerationRoute.DirectApi) return;
        if (connection.ConnectionDisabled || connection.Connection != null && connection.Model.Length == 0 ||
            connection.Model.Length > 0 && connection.Contract(task) == null)
            throw new InvalidOperationException("This operation is unavailable for the selected model. Choose another model in AI Settings.");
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
                    transparent |= color.Alpha == 0;
                    foreground |= color.Alpha > 0;
                    pixels[y * mask.RowBytes + x] = color.Alpha;
                }
            }
            if (transparent && foreground) { Pixels.Invalidate(mask); return mask; }
            throw new InvalidDataException("The service did not return an image with both foreground and transparent background.");
        }
        catch { mask.Dispose(); throw; }
    }

    internal static SKBitmap SeparateMaskCoverage(SKBitmap image, bool blackForeground, CancellationToken token)
    {
        var mask = Pixels.NewMask(image.Width, image.Height);
        try
        {
            var plane = mask.GetPixelSpan();
            byte minimum = 255, maximum = 0;
            for (var y = 0; y < image.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = 0; x < image.Width; x++)
                {
                    var color = image.GetPixel(x, y);
                    if (color.Alpha != 255 || color.Red != color.Green || color.Green != color.Blue)
                        throw new InvalidDataException("The foreground mask must be an opaque grayscale image.");
                    var coverage = blackForeground ? (byte)(255 - color.Red) : color.Red;
                    plane[y * mask.RowBytes + x] = coverage;
                    minimum = Math.Min(minimum, coverage);
                    maximum = Math.Max(maximum, coverage);
                }
            }
            if (minimum == maximum)
                throw new InvalidDataException("The foreground mask has no distinct foreground and background.");
            Pixels.Invalidate(mask);
            return mask;
        }
        catch { mask.Dispose(); throw; }
    }

    internal static SKBitmap MaskCoverage(SKBitmap image, CancellationToken token, bool invert = false)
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
                    var intensity = (pixel.Red * 54 + pixel.Green * 183 + pixel.Blue * 19) >> 8;
                    plane[y * mask.RowBytes + x] = (byte)((invert ? 255 - intensity : intensity) * pixel.Alpha / 255);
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

    private static async Task<SKBitmap> SelectThroughApiAsync(byte[] png, string key, CancellationToken token,
        IProgress<TransferProgress>? progress, HttpClient? transport)
    {
        var bodyContent = CreateSegmentationBody(png);
        using var request = new HttpRequestMessage(HttpMethod.Post, FalEndpoint)
        {
            Content = new MeasuredHttpContent(bodyContent, progress, "Waiting for image provider…", singleUpload: true)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Key", DirectImageHttp.RequireKey(key));
        request.Headers.Add("X-Fal-Store-IO", "0");
        using var deadline = DirectImageHttp.StartDeadline(token);
        var stage = "Could not reach the segmentation API or read its response.";
        try
        {
            using var response = await (transport ?? DirectImageHttp.ApiClient(FalEndpoint)).SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode)
                throw await DirectImageHttp.FailureAsync(response, deadline.Token);
            await using var body = await DirectImageHttp.ReadBoundedAsync(response.Content, progress, DirectImageApi.MaximumResponseBytes, deadline.Token);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: deadline.Token);
            stage = "Could not obtain the image API result.";
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("image", out var image) ||
                image.ValueKind != JsonValueKind.Object || !image.TryGetProperty("url", out var url) || url.ValueKind != JsonValueKind.String
                || url.GetString() is not { } data)
                throw new InvalidDataException("The segmentation API returned no PNG mask.");
            return await DirectImageHttp.ReadImageAsync(data, FalEndpoint, DirectImageApi.MaximumResponseBytes, progress, deadline.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException(Locale.T("The selected AI operation timed out.") + " " + DirectImageHttp.WithChargeStatus(stage)); }
        catch (Exception error) when (error is HttpRequestException or IOException)
        { throw new InvalidOperationException(DirectImageHttp.WithChargeStatus(stage)); }
        catch (JsonException)
        { throw new InvalidDataException(DirectImageHttp.WithChargeStatus("The image API returned an invalid image response.")); }
        catch (InvalidDataException error)
        { throw new InvalidDataException(DirectImageHttp.WithChargeStatus(error.Message)); }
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
        using var deadline = DirectImageHttp.StartDeadline(token);
        var workspace = Directory.CreateTempSubdirectory("layka-image-cli-");
        try
        {
            var input = Path.Combine(workspace.FullName, "input.png");
            var output = Path.Combine(workspace.FullName, "output.png");
            await File.WriteAllBytesAsync(input, png, deadline.Token);
            var exit = await LocalCodex.RunAsync(executable, Path.GetDirectoryName(executable)!, arguments(input, output), null, deadline.Token);
            if (exit != 0 || !File.Exists(output))
                throw new InvalidOperationException($"{command} did not produce an image (exit code {exit}). Check the installation and model.");
            using var stream = File.OpenRead(output);
            return DirectImageGenerator.Decode(stream);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("The image generator timed out."); }
        finally
        {
            try { workspace.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
