using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Dialogs;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class DirectApiSetupTests
{
    [Theory]
    [InlineData("https://example.test/studio/v3", "/studio/v3/models")]
    [InlineData("https://example.test/studio/v3/images/edits", "/studio/v3/models")]
    [InlineData("https://example.test/studio/v3/images/generations/", "/studio/v3/models")]
    [InlineData("https://example.test/studio/v3/models", "/studio/v3/models")]
    [InlineData("https://example.test", "/v1/models")]
    public void Catalog_and_operation_share_the_configured_version(string url, string models)
    {
        var api = DirectImageApi.Parse(url);
        Assert.Equal(models, api.CatalogEndpoint.AbsolutePath);
        Assert.Equal(models[..^"/models".Length] + "/images/generations", api.CredentialEndpoint.AbsolutePath);
    }

    [Fact]
    public async Task Gemini_lists_graphic_models_across_pages_and_skips_text_and_predict_only_models()
    {
        using var server = new Server("/proxy/v1beta");
        using var timeout = Timeout();
        var catalog = ImageApiCatalog.ReadAsync(DirectImageApi.Parse(server.Address, ImageApiProvider.Gemini), "test-google", timeout.Token);
        await server.Reply("GET /proxy/v1beta/models?pageSize=1000", "x-goog-api-key", "test-google", """
            {"models":[{"name":"models/gemini-2.5-flash-image","outputModalities":["IMAGE"],"supportedGenerationMethods":["generateContent"]},
                {"name":"models/gemini-2.5-flash","supportedGenerationMethods":["generateContent"]},
                {"name":"models/imagen-test","outputModalities":["IMAGE"],"supportedGenerationMethods":["predict"]}],
              "nextPageToken":"a+b"}
            """, timeout.Token);
        await server.Reply("GET /proxy/v1beta/models?pageSize=1000&pageToken=a%2Bb", "x-goog-api-key", "test-google", """
            {"models":[{"name":"models/gemini-nano-banana-3","outputModalities":["IMAGE"],"supportedGenerationMethods":["generateContent"]},
                {"name":"models/image-preview-x","outputModalities":["IMAGE"],"supportedGenerationMethods":["generateContent"]}]}
            """, timeout.Token);
        var models = await catalog;
        Assert.Equal(["gemini-2.5-flash-image", "gemini-nano-banana-3", "image-preview-x"],
            models.Select(model => model.Id).ToArray());
        var api = DirectImageApi.Parse(server.Address, ImageApiProvider.Gemini);
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", server.Address, "image-preview-x")
        {
            ApiProvider = ImageApiProvider.Gemini,
            Task = AiTaskKind.GenerateImage,
            ModelParameters = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>
            {
                [api.CredentialEndpoint.AbsoluteUri] = models.Where(model => model.Parameters != null)
                    .ToDictionary(model => model.Id, model => model.Parameters!)
            }
        };
        Assert.Contains(ImageOperationModels.DirectChoices(generator, models.Select(model => (model.Id, model.Name)), "Gemini", true),
            choice => choice.Identifier == "image-preview-x");
    }

    [Theory]
    [InlineData("404 Not Found", "no model catalog")]
    [InlineData("401 Unauthorized", "refused authorization")]
    [InlineData("429 Too Many Requests", "rate-limited")]
    public async Task Catalog_reports_failures_without_echoing_provider_body(string status, string expected)
    {
        using var server = new Server("/proxy/v1");
        using var timeout = Timeout();
        var catalog = ImageApiCatalog.ReadAsync(DirectImageApi.Parse(server.Address), "test-catalog", timeout.Token);
        await server.Reply("GET /proxy/v1/models", "Authorization", "Bearer test-catalog", "test-catalog", timeout.Token, status);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => catalog);
        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("test-catalog", error.ToString());
    }

    [AvaloniaFact]
    public async Task A_late_catalog_reply_cannot_replace_the_new_profiles_catalog()
    {
        using var slow = new Server("/slow/v1");
        using var fast = new Server("/fast/v1");
        using var timeout = Timeout();
        var url = new TextBox { Text = slow.Address };
        var key = new TextBox { Text = "test-slow" };
        DirectImageApi Api() => DirectImageApi.Parse(url.Text ?? "");
        var catalog = new ConnectionModelCatalog([], url, key, new TextBox(),
            () => (Api().CredentialEndpoint, Api().CatalogEndpoint), _ => key.Text, timeout.Token, images: true, imageApi: Api);
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowRequest = catalog.FetchAsync(timeout.Token);
        var slowReply = slow.Reply("GET /slow/v1/models", "Authorization", "Bearer test-slow",
            """{"data":[{"id":"obsolete","output_modalities":["image"]}]}""", timeout.Token,
            beforeReply: async () => { opened.SetResult(); await release.Task.WaitAsync(timeout.Token); });
        try
        {
            await opened.Task.WaitAsync(timeout.Token);
            url.Text = fast.Address;
            key.Text = "test-fast";
            Dispatcher.UIThread.RunJobs();
            catalog.SelectEndpoint();
            var empty = catalog.FetchAsync(timeout.Token);
            await fast.Reply("GET /fast/v1/models", "Authorization", "Bearer test-fast", """{"data":[]}""", timeout.Token);
            Assert.Equal(0, await empty);
            var fastRequest = catalog.FetchAsync(timeout.Token);
            await fast.Reply("GET /fast/v1/models", "Authorization", "Bearer test-fast",
                """{"data":[{"id":"current","output_modalities":["image"]}]}""", timeout.Token);
            Assert.Equal(1, await fastRequest);
            release.SetResult();
            Assert.Equal(0, await slowRequest);
            Assert.Empty(catalog.Models);
            Assert.Equal("current", Assert.Single(catalog.Detected).Id);
        }
        finally
        {
            release.TrySetResult();
            try { await slowReply; }
            catch (IOException) { } // The canceled request can close its socket before the test writes the old response.
        }
    }

    [AvaloniaFact]
    public async Task Two_servers_keep_equal_model_ids_keys_parameters_and_saved_roles_separate()
    {
        using var timeout = Timeout();
        using var first = new Server("/studio/images/v3");
        using var second = new Server("/service/v1");
        var a = new ImageApiConnection("one", "Studio", first.Address, ImageApiProvider.Automatic);
        var b = new ImageApiConnection("two", "Studio", second.Address, ImageApiProvider.OpenAiImages);
        var aKey = a.KeyTarget(a.Api.CredentialEndpoint);
        var bKey = b.KeyTarget(b.Api.CredentialEndpoint);
        var settings = new Settings { ImageApiConnections = [a, b], ImageApiConnectionsConfigured = true };
        const string model = "lab/custom-picture";
        foreach (var (task, connection) in new[]
        {
            (AiTaskKind.GenerateImage, a), (AiTaskKind.ImageEdit, b), (AiTaskKind.GenerativeFill, b),
            (AiTaskKind.Upscale, b), (AiTaskKind.ObjectSelection, b)
        })
        {
            settings.ImageOperationRoutes[task] = ImageGenerationRoute.DirectApi;
            settings.ImageOperationApiModels[task] = model;
            settings.ImageOperationApiConnections[task] = connection.Id;
        }
        settings.ImageApiParameters[a.CatalogScope(a.Api.CredentialEndpoint)] = new()
        {
            [model] = new() { ["size"] = ["768x512"], ["quality"] = ["draft"], ["output_format"] = ["jpeg"] }
        };
        settings.ImageApiParameters[b.CatalogScope(b.Api.CredentialEndpoint)] = new()
        {
            [model] = new() { ["aspect_ratio"] = ["1:1", "2:3"], ["quality"] = ["fine"], ["output_format"] = ["webp"] }
        };
        UserApiKeys.WriteSession(aKey, "test-a");
        UserApiKeys.WriteSession(bKey, "test-b");
        try
        {
            var json = JsonSerializer.Serialize(settings);
            Assert.DoesNotContain("test-a", json);
            Assert.DoesNotContain("test-b", json);
            settings = Settings.FromJson(json);
            var generate = DirectImageGenerator.For(settings, AiTaskKind.GenerateImage);
            var edit = DirectImageGenerator.For(settings, AiTaskKind.ImageEdit);
            var scale = DirectImageGenerator.For(settings, AiTaskKind.Upscale);
            var select = DirectImageGenerator.For(settings, AiTaskKind.SelectSubject);
            Assert.Equal(b.Id, scale.Connection?.Id);
            Assert.Equal(b.Id, select.Connection?.Id);
            Assert.Equal(model, select.Model);
            Assert.NotEqual(ImageOperationModels.DirectChoice(generate).SelectionKey, ImageOperationModels.DirectChoice(edit).SelectionKey);
            Assert.NotEqual(generate.OptionsProfileId, edit.OptionsProfileId);
            var options = new Dictionary<string, object?> { [ImageApiOptions.QualitySetting] = "draft",
                [ImageApiOptions.FormatSetting] = "jpeg" };
            var pending = generate.GenerateAsync("test prompt", 768, 512, timeout.Token, settings: options);
            var image = Png();
            var response = JsonSerializer.Serialize(new { data = new[] { new { b64_json = Convert.ToBase64String(image) } } });
            var body = await first.Reply("POST /studio/images/v3/images/generations", "Authorization", "Bearer test-a",
                response, timeout.Token);
            using (var sent = JsonDocument.Parse(body))
            {
                Assert.Equal(model, sent.RootElement.GetProperty("model").GetString());
                Assert.Equal("draft", sent.RootElement.GetProperty("quality").GetString());
                Assert.Equal("768x512", sent.RootElement.GetProperty("size").GetString());
                Assert.Equal("jpeg", sent.RootElement.GetProperty("output_format").GetString());
            }
            using var generated = await pending;
            options = new() { [ImageApiOptions.QualitySetting] = "fine", [ImageApiOptions.AspectSetting] = "2:3",
                [ImageApiOptions.FormatSetting] = "webp" };
            pending = edit.GenerateAsync("test edit", 768, 512, timeout.Token, files: new DirectImageFiles([image]), edit: true,
                settings: options);
            body = await second.Reply("POST /service/v1/images/edits", "Authorization", "Bearer test-b", response, timeout.Token);
            Assert.Contains(model, body);
            Assert.Contains("fine", body);
            Assert.Contains("2:3", body);
            Assert.Contains("webp", body);
            using var edited = await pending;

            using var source = SKBitmap.Decode(image);
            var upscaling = DirectImageUtilities.UpscaleAsync(scale, source, 2, timeout.Token);
            var scaledResponse = JsonSerializer.Serialize(new
            {
                data = new[] { new { b64_json = Convert.ToBase64String(Png(64)) } }
            });
            body = await second.Reply("POST /service/v1/images/edits", "Authorization", "Bearer test-b",
                scaledResponse, timeout.Token);
            Assert.Contains(model, body);
            Assert.Contains("64x64", body);
            using var scaled = await upscaling;
            Assert.Equal(64, scaled.Width);

            using var cutout = new SKBitmap(32, 32);
            cutout.Erase(SKColors.Transparent);
            cutout.SetPixel(16, 16, SKColors.SteelBlue);
            var cutoutResponse = JsonSerializer.Serialize(new
            {
                data = new[] { new { b64_json = Convert.ToBase64String(DirectImageEdit.EncodePng(cutout)) } }
            });
            var selecting = DirectImageUtilities.SelectAsync(select, source, timeout.Token);
            body = await second.Reply("POST /service/v1/images/edits", "Authorization", "Bearer test-b",
                cutoutResponse, timeout.Token);
            Assert.Contains(model, body);
            Assert.Contains("Remove the background.", body);
            using var selected = await selecting;
            Assert.Equal((byte)255, selected.GetPixelSpan()[16 * selected.RowBytes + 16]);
            Assert.Equal((byte)0, selected.GetPixelSpan()[0]);

            settings.ImageApiConnections[1] = b with { Address = first.Address };
            var changed = DirectImageGenerator.For(settings, AiTaskKind.ImageEdit);
            Assert.Null(changed.ConnectionKey(changed.Api.CredentialEndpoint));
            settings.ImageApiConnections.RemoveAt(1);
            Assert.Contains("removed", DirectImageGenerator.For(settings, AiTaskKind.ImageEdit).Availability(AiTaskKind.ImageEdit));
        }
        finally
        {
            UserApiKeys.WriteSession(aKey, null);
            UserApiKeys.WriteSession(bKey, null);
        }
    }

    [AvaloniaTheory]
    [InlineData("en", EditorTheme.Classic, 900)]
    [InlineData("ru", EditorTheme.LightNeutral, 760)]
    public async Task Clean_setup_recovers_after_catalog_failure_and_stages_graphic_model_roles(string language, EditorTheme theme, int width)
    {
        using var failed = new Server("/old/v1");
        using var ready = new Server("/gateway/v1");
        using var timeout = Timeout();
        var app = (App)Application.Current!;
        var previous = (Locale.Language, app.CurrentTheme);
        var settings = new Settings();
        var engine = new AiTaskService(() => settings.ComfyServerUrl, Path.Combine(AppContext.BaseDirectory, "ai", "engines"));
        var wizard = new AiSetupWizard(settings, engine, null);
        wizard.LoadInventory([]);
        Locale.Language = language;
        app.ApplyTheme(theme);
        var window = wizard.CreateWindow();
        try
        {
            window.Width = width;
            window.Show();
            Press("Start_api");
            Snapshot("start");
            Find<TextBox>("ImageServiceUrl").Text = failed.Address;
            Find<TextBox>("ImageServiceKey").Text = "test-old";
            await failed.Reply("GET /old/v1/models", "Authorization", "Bearer test-old", "{}", timeout.Token, "401 Unauthorized");
            await WaitFor(() => Find<TextBlock>("ImageServiceStatus").Text?.Contains(Locale.Message("The API refused authorization. Check the key.")) == true);
            Snapshot("authorization");
            Find<TextBox>("ImageServiceUrl").Text = ready.Address;
            Assert.True(string.IsNullOrEmpty(Find<TextBox>("ImageServiceKey").Text));
            Find<TextBox>("ImageServiceKey").Text = "test-new";
            await ready.Reply("GET /gateway/v1/models", "Authorization", "Bearer test-new", """
                {"data":[{"id":"nano-banana-3","display_name":"Nano Banana 3","supported_endpoint_types":["openai-images","gemini"],
                    "capabilities":{"output_modalities":["image"],"input_modalities":["text","image"],
                    "operations":["generate","edit","upscale","remove_background"]},
                    "supported_parameters":{"upscale_factor":[2,4],"quality":{"enum":["good","best"]},"size":["1024x1024"],"output_format":["png","webp"]}},
                    {"id":"ordinary-text","output_modalities":["text"]},{"id":"experimental-asset","name":"Experimental asset"}]}
                """, timeout.Token);
            await WaitFor(() => Find<Button>("UseRecommendedModels").IsEffectivelyVisible);
            Snapshot("recommendations");
            Press("ChooseImageModels");
            var chooser = Assert.Single(window.OwnedWindows);
            var search = chooser.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "ImageCatalogSearch");
            search.Text = "experimental";
            var matches = chooser.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "ImageCatalogResults");
            matches.SelectedIndex = 0;
            Assert.True(Screenshots.Save(chooser, $"direct-setup-{language}-{theme}-selection"));
            chooser.Close(false);
            Dispatcher.UIThread.RunJobs();
            Press("UseRecommendedModels");
            await WaitFor(() => window.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Nano Banana 3"));
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), label => label.Text?.Contains("ordinary-text") == true);
            Snapshot("ready");
            Press("Next");
            Assert.True(string.IsNullOrEmpty(settings.ImageGenerationApiUrl));
            Press("Next");
            Press("Finish");
            await WaitFor(() => !window.IsVisible);
            Assert.Equal("nano-banana-3", DirectImageGenerator.For(settings, AiTaskKind.GenerateImage).Model);
            Assert.Equal("nano-banana-3", DirectImageGenerator.For(settings, AiTaskKind.ImageEdit).Model);
        }
        finally
        {
            window.Close();
            Locale.Language = previous.Language;
            app.ApplyTheme(previous.CurrentTheme);
        }

        T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(item => item.Name == name);
        void Press(string name)
        {
            Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        void Snapshot(string stage) => Assert.True(Screenshots.Save(window, $"direct-setup-{language}-{theme}-{stage}"));
        async Task WaitFor(Func<bool> condition)
        {
            while (!condition()) await Task.Delay(25, timeout.Token);
        }
    }

    [Fact]
    public async Task BetterToken_preserves_the_literal_id_and_both_advertised_transports()
    {
        using var client = new HttpClient(new CatalogFixture());
        var models = await ImageApiCatalog.ReadAsync(DirectImageApi.Parse("https://bettertoken.ai/v1"), "fixture-only",
            TestContext.Current.CancellationToken, client);
        var model = Assert.Single(models);
        Assert.Equal("nano-banana-3", model.Id);
        Assert.True(model.AcceptsImages);
        Assert.Equal(["openai-images", "gemini"], model.Parameters![ImageApiCatalog.EndpointTypes]);
        Assert.Equal(["gemini"], model.Parameters["mask_protocols"]);
        Assert.Contains("transparent", model.Parameters["background"]);
    }

    [AvaloniaTheory]
    [InlineData("en", EditorTheme.LightNeutral, 940)]
    [InlineData("ru", EditorTheme.Classic, 820)]
    public async Task Settings_show_saved_roles_and_options_and_cancel_leaves_profiles_unchanged(string language, EditorTheme theme, int width)
    {
        var app = (App)Application.Current!;
        var previous = (Locale.Language, app.CurrentTheme);
        var owner = new Window { Width = width, Height = 700 };
        var first = new ImageApiConnection("test-profile-nano", "Studio Gemini", "http://127.0.0.1:1/gemini/v1beta", ImageApiProvider.Gemini);
        var second = new ImageApiConnection("test-profile-lab", "Studio Lab", "http://127.0.0.1:2/studio/v1", ImageApiProvider.OpenAiImages);
        var settings = new Settings { ImageApiConnections = [first, second], ImageApiConnectionsConfigured = true };
        var roles = new[] { AiTaskKind.ImageEdit, AiTaskKind.GenerativeFill, AiTaskKind.Upscale, AiTaskKind.ObjectSelection };
        foreach (var task in roles.Append(AiTaskKind.GenerateImage))
        {
            settings.ImageOperationRoutes[task] = ImageGenerationRoute.DirectApi;
            settings.ImageOperationApiConnections[task] = task == AiTaskKind.GenerateImage ? second.Id : first.Id;
            settings.ImageOperationApiModels[task] = task == AiTaskKind.GenerateImage ? "studio-image" : NanoBanana.Model3;
        }
        var firstScope = first.CatalogScope(first.Api.CredentialEndpoint);
        var secondScope = second.CatalogScope(second.Api.CredentialEndpoint);
        settings.ImageApiCatalogs[firstScope] = new() { [NanoBanana.Model3] = "Nano Banana 3" };
        settings.ImageApiCutouts[firstScope] = [NanoBanana.Model3];
        settings.ImageApiUpscalers[firstScope] = [NanoBanana.Model3];
        settings.ImageApiCatalogs[secondScope] = new() { ["studio-image"] = "Studio Image" };
        settings.ImageApiParameters[secondScope] = new() { ["studio-image"] = new()
        {
            ["size"] = ["640x640", "1024x768"], ["quality"] = ["draft", "fine"],
            ["output_format"] = ["png", "webp"], ["background"] = ["opaque"]
        } };
        var firstKey = first.KeyTarget(first.Api.CredentialEndpoint);
        var secondKey = second.KeyTarget(second.Api.CredentialEndpoint);
        UserApiKeys.WriteSession(firstKey, "fixture-nano");
        UserApiKeys.WriteSession(secondKey, "fixture-lab");
        try
        {
            Locale.Language = language;
            app.ApplyTheme(theme);
            owner.Show();
            var engine = new AiTaskService(() => settings.ComfyServerUrl, Path.Combine(AppContext.BaseDirectory, "ai", "engines"));
            var pending = AiDialogs.SettingsDialog(owner, settings, engine, page: 5);
            var dialog = Assert.Single(owner.OwnedWindows);
            dialog.Width = width;
            dialog.Height = 660;
            Dispatcher.UIThread.RunJobs();
            var profiles = Find<ComboBox>(dialog, "ImageApiConnections");
            Assert.Equal(2, profiles.Items.Count);
            profiles.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.True(string.IsNullOrEmpty(Find<TextBox>(dialog, "ImageApiKey").Text));
            Assert.True(Screenshots.Save(dialog, $"direct-profiles-{language}-{theme}"));
            Assert.Single(dialog.GetVisualDescendants().OfType<StudioSettingsPages>()).SelectedIndex = 6;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(first.Id, DirectImageGenerator.For(settings, AiTaskKind.SelectSubject).Connection?.Id);
            foreach (var task in roles)
                Assert.Equal(NanoBanana.Model3, DirectImageGenerator.For(settings, task).Model);
            Assert.True(Screenshots.Save(dialog, $"direct-roles-{language}-{theme}"));
            dialog.Close(false);
            Assert.False(await pending);
            Assert.Equal((ImageApiConnection[])[first, second], settings.ImageApiConnections);
            var direct = DirectImageGenerator.For(settings, AiTaskKind.GenerateImage);
            var advanced = AiDialogs.Advanced(owner, settings, task: AiTaskKind.GenerateImage, direct: direct,
                directEngine: direct.PromptProfile());
            var advancedDialog = Assert.Single(owner.OwnedWindows);
            Assert.True(Screenshots.Save(advancedDialog, $"direct-options-{language}-{theme}"));
            advancedDialog.Close(false);
            Assert.False(await advanced);
        }
        finally
        {
            owner.Close();
            UserApiKeys.WriteSession(firstKey, null);
            UserApiKeys.WriteSession(secondKey, null);
            Locale.Language = previous.Language;
            app.ApplyTheme(previous.CurrentTheme);
        }

        static T Find<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    }

    private sealed class CatalogFixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://bettertoken.ai/v1/models", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer fixture-only", request.Headers.Authorization!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"data":[{"id":"nano-banana-3","supported_endpoint_types":["openai-images","gemini"]},
                        {"id":"studio-text","supported_endpoint_types":["openai"]}]}
                    """, Encoding.UTF8, "application/json")
            });
        }
    }

    private static CancellationTokenSource Timeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        return timeout;
    }

    private static byte[] Png(int side = 32)
    {
        using var bitmap = new SKBitmap(side, side);
        bitmap.Erase(SKColors.SteelBlue);
        return DirectImageEdit.EncodePng(bitmap);
    }

    private sealed class Server : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        internal string Address { get; }

        internal Server(string prefix)
        {
            listener.Start();
            Address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}{prefix}";
        }

        internal async Task<string> Reply(string request, string header, string key, string json, CancellationToken token,
            string status = "200 OK", Func<Task>? beforeReply = null)
        {
            using var client = await listener.AcceptTcpClientAsync(token);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.Latin1, leaveOpen: true);
            Assert.Equal(request + " HTTP/1.1", await reader.ReadLineAsync(token));
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (await reader.ReadLineAsync(token) is { Length: > 0 } line)
            {
                var split = line.IndexOf(':');
                headers.Add(line[..split], line[(split + 1)..].Trim());
            }
            Assert.Equal(key, headers[header]);
            var body = new StringBuilder();
            if (headers.GetValueOrDefault("Transfer-Encoding") == "chunked")
            {
                while (await reader.ReadLineAsync(token) is { Length: > 0 } size && Convert.ToInt32(size, 16) is var count && count > 0)
                {
                    await ReadBody(count);
                    Assert.Equal("", await reader.ReadLineAsync(token));
                }
            }
            else if (int.Parse(headers.GetValueOrDefault("Content-Length", "0")) is var length && length > 0)
                await ReadBody(length);

            async Task ReadBody(int count)
            {
                var chars = new char[count];
                Assert.Equal(count, await reader.ReadBlockAsync(chars.AsMemory(), token));
                body.Append(chars);
            }
            var bytes = Encoding.UTF8.GetBytes(json);
            var metadata = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
            if (beforeReply != null) await beforeReply();
            await stream.WriteAsync(metadata, token);
            await stream.WriteAsync(bytes, token);
            return body.ToString();
        }

        public void Dispose() => listener.Stop();
    }
}
