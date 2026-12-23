using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.Editing;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class DirectImageRecoveryTests
{
    [AvaloniaTheory]
    [InlineData(1, "aspect", false, false)]
    [InlineData(2, "download", true, false)]
    [InlineData(2, "download", true, true)]
    [InlineData(1, "empty", true, false)]
    public async Task Partial_fill_recovers_the_prefix_and_never_submits_past_the_failure(
        int successful, string failure, bool apply, bool changeDocument)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var origin = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var posts = 0;
        var previousKey = Environment.GetEnvironmentVariable("LAYKA_IMAGE_API_KEY");
        Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", "offline-fixture");
        try
        {
            var document = EditorSession.NewCanvas(256, 256, SKColors.CornflowerBlue);
            document.SelectRect(new(88, 88, 168, 168));
            var task = AiTaskKind.GenerativeFill;
            var originalLayer = document.ActiveLayer!;
            Guid? existingGroup = null;
            if (apply && failure == "download" && !changeDocument)
            {
                var previous = Pixels.NewColor(256, 256);
                previous.Erase(SKColors.CornflowerBlue);
                document.InsertAiOutput(task, [new AiOutput("Earlier variant", previous)], variants: true);
                existingGroup = document.AiVariantGroup!.Id;
            }
            var request = new AiTaskRequest
            {
                Task = task, Prompt = "Recolor the scene", AlignMaskedEdits = failure == "empty",
                AppendToVariants = existingGroup, VariantSourceLayer = originalLayer.Id,
                Settings = new() { Variants = 3 }
            };
            var initial = document.History.CurrentId;
            var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", origin + "/v1", "gpt-image-2");
            var service = new AiTaskService(() => origin, Path.Combine(AppContext.BaseDirectory, "ai", "engines"));
            using var client = new HttpClient(new ImageRuntimeHandler(async (message, token) =>
            {
                Assert.Equal(HttpMethod.Post, message.Method);
                Assert.Equal("/v1/images/edits", message.RequestUri!.AbsolutePath);
                var index = ++posts;
                Assert.InRange(index, 1, successful + 1);
                if (index > successful && failure == "download")
                    return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
                    {
                        data = new[] { new { url = origin + "/lost.png" } },
                        bettertoken_image_billing = changeDocument ? new { settled_amount = "0.2", currency = "RUB" } : null
                    }) };
                using var source = await ReadSource(message, token);
                if (index > successful && failure == "empty") return Encoded(source);
                using var result = index > successful
                    ? new SKBitmap(232, 127)
                    : new SKBitmap(source.Width, source.Height);
                result.Erase(index == 2 ? SKColors.DarkRed : SKColors.OrangeRed);
                return Encoded(result);
            }));
            service.NanoBananaTransport = client;

            var offers = 0;
            var run = service.RunDirectImageAsync(new EditorCommandService(document), generator, request, () => true, timeout.Token,
                offerRecovery: (recovery, _) =>
                {
                    offers++;
                    if (offers == 1)
                    {
                        Assert.Equal(successful, recovery.Applicable);
                        Assert.Equal(failure == "download" ? successful : successful + 1, recovery.Images.Count);
                        Assert.Equal(SKColors.OrangeRed, recovery.Images[0].GetPixel(10, 10));
                        if (successful == 2) Assert.Equal(SKColors.DarkRed, recovery.Images[1].GetPixel(10, 10));
                        Assert.Contains(failure == "download" ? "2 of 3" : $"{successful + 1} of 3", recovery.Reason);
                        if (failure == "aspect")
                        {
                            Assert.Contains("Expected ", recovery.Reason);
                            Assert.Contains("received 232 × 127", recovery.Reason);
                            Assert.Equal(new SKSizeI(232, 127), recovery.Images[^1].Info.Size);
                        }
                        if (changeDocument)
                        {
                            document.Begin("User edit");
                            document.ActiveLayer!.Name = "Changed";
                            document.Commit();
                        }
                        return Task.FromResult(apply);
                    }
                    Assert.Equal(0, recovery.Applicable);
                    Assert.Equal(changeDocument ? successful : 1, recovery.Images.Count);
                    return Task.FromResult(false);
                });
            if (failure == "download") await RefuseDownload(listener, timeout.Token);
            if (apply && !changeDocument)
            {
                await run;
                var group = Assert.IsType<Layka.Model.Layer>(document.AiVariantGroup);
                if (existingGroup != null) Assert.Equal(existingGroup, group.Id);
                Assert.Equal(successful + (existingGroup == null ? 0 : 1), group.Children.Count);
                Assert.All(group.Children.TakeLast(successful), layer => Assert.NotNull(layer.Mask));
                using var composite = document.Composite();
                Assert.Equal(SKColors.OrangeRed, composite.GetPixel(128, 128));
                Assert.Equal(SKColors.CornflowerBlue, composite.GetPixel(6, 6));
                document.Undo();
                Assert.Equal(initial, document.History.CurrentId);
                if (existingGroup != null) Assert.True(Assert.Single(document.AiVariantGroup!.Children).Visible);
            }
            else
            {
                if (changeDocument) await Assert.ThrowsAsync<InvalidOperationException>(() => run);
                else await Assert.ThrowsAsync<InvalidDataException>(() => run);
                Assert.Single(document.Document.Layers);
                if (changeDocument) Assert.Equal("Changed", document.ActiveLayer?.Name);
                if (!changeDocument) Assert.Equal(initial, document.History.CurrentId);
            }

            Assert.Equal(successful + 1, posts);
            Assert.Equal(changeDocument || failure == "empty" ? 2 : 1, offers);
            Assert.Equal(AiOperationStatus.Failed, service.Operation?.Status);
            var charged = changeDocument ? 0.6m : 0.4m;
            var known = new ImageApiRate(charged, charged, "RUB").Label;
            Assert.Contains(known, service.Operation?.DirectCharge);
            if (failure == "download" && !changeDocument) Assert.Contains("unreported for 1 request", service.Operation?.DirectCharge);
            else Assert.Equal(known, service.Operation?.DirectCharge);
        }
        finally { Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", previousKey); }
    }

    [AvaloniaTheory]
    [InlineData("en", EditorTheme.Classic, 1280, true)]
    [InlineData("ru", EditorTheme.LightNeutral, 800, false)]
    public async Task The_editor_can_open_both_decoded_images_or_decline(string language, EditorTheme theme, int width, bool open)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var previous = (Locale.Language, Environment.GetEnvironmentVariable("LAYKA_IMAGE_API_KEY"));
        var app = Assert.IsType<App>(Avalonia.Application.Current);
        var previousTheme = app.CurrentTheme;
        Locale.Language = language;
        Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", "offline-fixture");
        var window = new MainWindow { Width = width, Height = 760 };
        try
        {
            app.ApplyTheme(theme);
            window.Settings.CheckForUpdates = false;
            window.Settings.ImageGenerationApiUrl = "http://127.0.0.1:1/v1";
            window.Settings.ImageGenerationApiModel = "gpt-image-2";
            window.Settings.ImageOperationRoutes[AiTaskKind.GenerativeFill] = ImageGenerationRoute.DirectApi;
            window.Show();
            var other = EditorSession.NewCanvas(64, 64, SKColors.Green);
            window.AddSession(other);
            var original = EditorSession.NewCanvas(256, 256, SKColors.CornflowerBlue);
            original.SelectRect(new(88, 88, 168, 168));
            window.AddSession(original);
            var before = original.History.CurrentId;
            var posts = 0;
            using var client = new HttpClient(new ImageRuntimeHandler(async (message, token) =>
            {
                Assert.Equal(HttpMethod.Post, message.Method);
                Assert.InRange(++posts, 1, 2);
                using var source = await ReadSource(message, token);
                using var image = posts == 1 ? new SKBitmap(source.Width, source.Height) : new SKBitmap(232, 127);
                image.Erase(SKColors.OrangeRed);
                return Encoded(image);
            }));
            window.AiTasks.NanoBananaTransport = client;
            var run = window.RunAiForTests(AiTaskKind.GenerativeFill, "Recolor", runCount: 3);
            while (window.OwnedWindows.Count == 0 && !run.IsCompleted)
                await Task.Delay(20, timeout.Token);
            var dialog = Assert.Single(window.OwnedWindows);
            Assert.True(Screenshots.Save(dialog, $"direct-partial-recovery-{language}-{theme}-{width}"));
            var alternate = language == "ru" ? "Открыть в новых вкладках" : "Open in new tabs";
            var action = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, alternate));
            if (open) action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else dialog.Close(false);
            await run.WaitAsync(timeout.Token);
            Assert.Equal(2, posts);
            Assert.Equal(before, original.History.CurrentId);
            Assert.Single(original.Document.Layers);
            Assert.Single(other.Document.Layers);
            Assert.Equal(SKColors.Green, other.ActiveLayer?.Pixels?.GetPixel(0, 0));
            var recovered = window.Sessions.Where(session => session != original && session != other).ToArray();
            Assert.Equal(open ? 2 : 0, recovered.Length);
            if (open)
            {
                Assert.All(recovered, session =>
                {
                    Assert.True(session.IsModified);
                    Assert.Null(session.FilePath);
                    Assert.Equal(SKColors.OrangeRed, session.ActiveLayer?.Pixels?.GetPixel(10, 10));
                });
                Assert.Equal((232, 127), (recovered[1].Document.Width, recovered[1].Document.Height));
            }
        }
        finally
        {
            foreach (var session in window.Sessions) session.MarkEmbeddedSaved();
            window.Close();
            app.ApplyTheme(previousTheme);
            Locale.Language = previous.Language;
            Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", previous.Item2);
        }
    }

    [AvaloniaFact]
    public async Task Cancelling_the_second_request_neither_applies_nor_offers_results()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var document = EditorSession.NewCanvas(256, 256, SKColors.CornflowerBlue);
        document.SelectRect(new(88, 88, 168, 168));
        var before = document.History.CurrentId;
        var address = "http://127.0.0.1:1/v1";
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", address, "gpt-image-2");
        var service = new AiTaskService(() => address, Path.Combine(AppContext.BaseDirectory, "ai", "engines"));
        var posts = 0;
        var previousKey = Environment.GetEnvironmentVariable("LAYKA_IMAGE_API_KEY");
        Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", "offline-fixture");
        try
        {
            using var client = new HttpClient(new ImageRuntimeHandler(async (message, token) =>
            {
                if (++posts == 2)
                {
                    cancellation.Cancel();
                    token.ThrowIfCancellationRequested();
                }
                using var source = await ReadSource(message, token);
                source.Erase(SKColors.OrangeRed);
                return Encoded(source);
            }));
            service.NanoBananaTransport = client;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RunDirectImageAsync(new EditorCommandService(document), generator,
                new AiTaskRequest { Task = AiTaskKind.GenerativeFill, Prompt = "Recolor", AlignMaskedEdits = false, Settings = new() { Variants = 3 } },
                () => true, cancellation.Token, offerRecovery: (_, _) => throw new InvalidOperationException("Cancellation must not offer results.")));
            Assert.Equal(2, posts);
            Assert.Equal(before, document.History.CurrentId);
            Assert.Equal(AiOperationStatus.Cancelled, service.Operation?.Status);
            Assert.Contains("1 of 3", service.Operation?.Error);
            Assert.Contains("unreported for 1 request", service.Operation?.DirectCharge);
        }
        finally { Environment.SetEnvironmentVariable("LAYKA_IMAGE_API_KEY", previousKey); }
    }

    private static async Task<SKBitmap> ReadSource(HttpRequestMessage message, CancellationToken token)
    {
        var bytes = await message.Content!.ReadAsByteArrayAsync(token);
        var body = Encoding.Latin1.GetString(bytes);
        var filename = body.IndexOf("image-1.png", StringComparison.Ordinal);
        Assert.True(filename >= 0);
        var start = body.IndexOf("\r\n\r\n", filename, StringComparison.Ordinal) + 4;
        var end = body.IndexOf("\r\n--", start, StringComparison.Ordinal);
        return SKBitmap.Decode(bytes[start..end]);
    }

    private static HttpResponseMessage Encoded(SKBitmap image) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new
        {
            data = new[] { new { b64_json = Convert.ToBase64String(DirectImageEdit.EncodePng(image)) } },
            bettertoken_image_billing = new { settled_amount = "0.2", currency = "RUB" }
        })
    };

    private static async Task RefuseDownload(TcpListener listener, CancellationToken token)
    {
        using var socket = await listener.AcceptTcpClientAsync(token);
        using var stream = socket.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        Assert.Equal("GET /lost.png HTTP/1.1", await reader.ReadLineAsync(token));
        while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
        await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
    }
}
