using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Dialogs;
using Layka.Editing;
using Layka.Rendering;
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
        var gatewayModel = models.Single(model => model.Id == "gemini-nano-banana-3");
        Assert.Equal(DirectImageProtocol.GeminiContent,
            DirectImageProtocols.Resolve(api, gatewayModel.Id, AiTaskKind.GenerateImage, gatewayModel.Parameters)?.Protocol);
        Assert.Null(DirectImageProtocols.Resolve(api, gatewayModel.Id, AiTaskKind.Upscale, gatewayModel.Parameters));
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

    [Fact]
    public async Task The_result_is_downloaded_without_the_generation_key()
    {
        using var server = new Server("/studio/v1");
        using var timeout = Timeout();
        var api = DirectImageApi.Parse(server.Address);
        var image = api.GenerateAsync("fixture-key", "fixture-image", "A test shape", 32, 32, null, timeout.Token);
        await server.Reply("POST /studio/v1/images/generations", "Authorization", "Bearer fixture-key",
            $$"""{"data":[{"url":"{{server.Address}}/files/sample.png"}]}""", timeout.Token);
        await server.Reply("GET /studio/v1/files/sample.png", "Authorization", null, "", timeout.Token, image: Png());
        using var result = await image;
        Assert.Equal(SKColors.SteelBlue, result.GetPixel(0, 0));
        Assert.False(server.Pending);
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
            [model] = new()
            {
                ["aspect_ratio"] = ["1:1", "2:3"], ["quality"] = ["fine"], ["output_format"] = ["webp"],
                ["background"] = ["transparent"], ["upscale_factor"] = ["2", "4"],
                [ImageApiCatalog.ConfiguredRoles] = ["generate", "edit", "upscale", "remove_background"]
            }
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
            Assert.Contains("name=upscale_factor", body);
            Assert.Contains("\r\n2\r\n", body);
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
            Snapshot("welcome");
            Press("Start_api");
            Snapshot("start");
            var preset = Find<ComboBox>("ImageServiceProvider");
            var protocol = Find<ComboBox>("ApiFormat");
            Assert.DoesNotContain(protocol.Items.OfType<string>(), name => name.Contains("Polza") || name.Contains("OpenRouter"));
            Assert.Contains("OpenAI Chat Completions", protocol.Items.OfType<string>());
            preset.SelectedItem = "BetterToken";
            Dispatcher.UIThread.RunJobs();
            Assert.False(Find<TextBox>("ImageServiceUrl").IsEffectivelyVisible);
            Snapshot("preset");
            Assert.True(Find<TextBox>("ImageServiceKey").IsFocused);
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.True(Find<ToggleButton>("ImageServiceAdvanced").IsFocused);
            preset.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            Find<TextBox>("ImageServiceUrl").Text = failed.Address;
            Find<TextBox>("ImageServiceKey").Text = "test-old";
            await failed.Reply("GET /old/v1/models", "Authorization", "Bearer test-old", "{}", timeout.Token, "401 Unauthorized");
            await WaitFor(() => Find<TextBlock>("ImageServiceStatus").Text?.Contains(Locale.Message("The API refused authorization. Check the key.")) == true);
            Snapshot("authorization");
            Find<TextBox>("ImageServiceUrl").Text = ready.Address;
            Assert.True(string.IsNullOrEmpty(Find<TextBox>("ImageServiceKey").Text));
            Find<TextBox>("ImageServiceKey").Text = "test-new";
            await WaitFor(() => Find<TextBlock>("ImageServiceStatus").Text?.Contains(language == "ru" ? "Читаем" : "Reading") == true);
            Snapshot("loading");
            await ready.Reply("GET /gateway/v1/models", "Authorization", "Bearer test-new", """
                {"data":[{"id":"nano-banana-3","display_name":"Nano Banana 3","supported_endpoint_types":["openai-images","gemini"],
                    "capabilities":{"output_modalities":["image"],"input_modalities":["text","image"],
                    "operations":["generate","edit","upscale","remove_background"]},
                    "supported_parameters":{"upscale_factor":[2,4],"quality":{"enum":["good","best"]},"size":["1024x1024"],"output_format":["png","webp"]}},
                    {"id":"ordinary-text","output_modalities":["text"]},{"id":"experimental-asset","name":"Experimental asset"}]}
                """, timeout.Token);
            await WaitFor(() => window.GetVisualDescendants().OfType<CheckBox>().Any(box => box.Name == "UseCatalogModel" && box.IsEffectivelyVisible));
            Snapshot("recommendations");
            Press("ChooseImageModels");
            var chooser = Assert.Single(window.OwnedWindows);
            var search = chooser.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "ImageCatalogSearch");
            Assert.True(Screenshots.Save(chooser, $"direct-setup-{language}-{theme}-list"));
            search.Text = "missing-model";
            Dispatcher.UIThread.RunJobs();
            Assert.True(Screenshots.Save(chooser, $"direct-setup-{language}-{theme}-empty"));
            search.Text = "experimental";
            Dispatcher.UIThread.RunJobs();
            var matches = chooser.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "ImageCatalogResults");
            matches.SelectedIndex = 0;
            Assert.True(Screenshots.Save(chooser, $"direct-setup-{language}-{theme}-selection"));
            chooser.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.False(chooser.IsVisible);
            Dispatcher.UIThread.RunJobs();
            var useModel = Find<CheckBox>("UseCatalogModel");
            Assert.False(useModel.IsChecked);
            var switchAt = useModel.TranslatePoint(new Point(12, useModel.Bounds.Height / 2), window)!.Value;
            window.MouseDown(switchAt, MouseButton.Left);
            window.MouseUp(switchAt, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.True(Find<CheckBox>("UseCatalogModel").IsChecked);
            Find<CheckBox>("UseCatalogModel").IsChecked = false;
            Assert.False(Find<Button>("Next").IsEnabled);
            Find<CheckBox>("UseCatalogModel").IsChecked = true;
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
            var reopened = new AiSetupWizard(settings, engine, null);
            reopened.LoadInventory([]);
            var reopenedWindow = reopened.CreateWindow();
            try
            {
                reopenedWindow.Width = width;
                reopenedWindow.Show();
                reopenedWindow.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Start_api")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.True(Screenshots.Save(reopenedWindow, $"direct-setup-{language}-{theme}-reopen"));
            }
            finally { reopenedWindow.Close(); }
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
    public async Task Explicit_server_denials_survive_a_saved_profile_and_prevent_paid_requests()
    {
        using var server = new Server("/workspace/v1");
        using var timeout = Timeout();
        var preset = new ImageApiConnection("deny-fixture", "Test gateway", server.Address, ImageApiProvider.OpenAiImages);
        var api = preset.Api;
        var get = ImageApiCatalog.ReadAsync(api, "fixture-only", timeout.Token);
        await server.Reply("GET /workspace/v1/models", "Authorization", "Bearer fixture-only", """
            {"data":[{"id":"gpt-image-2","output_modalities":["image"],"image_input":false,
                "operations":["generate"],"supported_endpoint_types":["openai-images"],"mask_protocols":[],
                "supported_parameters":{"mask":false,"upscale_factor":false,"quality":{"supported":false},"seed":{"type":"integer"}}}]}
            """, timeout.Token);
        var model = Assert.Single(await get);
        var fields = model.Parameters!;
        fields[ImageApiCatalog.ConfiguredRoles] = ["generate", "edit", "upscale", "remove_background"];
        var settings = new Settings { ImageApiConnectionsConfigured = true, ImageApiConnections = [preset] };
        var scope = preset.CatalogScope(api.CredentialEndpoint);
        settings.ImageApiCatalogs[scope] = new() { [model.Id] = model.Name };
        settings.ImageApiParameters[scope] = new() { [model.Id] = fields };
        foreach (var task in new[] { AiTaskKind.GenerateImage, AiTaskKind.ImageEdit, AiTaskKind.Upscale, AiTaskKind.ObjectSelection })
        {
            settings.ImageOperationRoutes[task] = ImageGenerationRoute.DirectApi;
            settings.ImageOperationApiConnections[task] = preset.Id;
            settings.ImageOperationApiModels[task] = model.Id;
        }
        var dir = Directory.CreateTempSubdirectory("layka-test-denials-");
        var path = Path.Combine(dir.FullName, "settings.json");
        var target = preset.KeyTarget(api.CredentialEndpoint);
        try
        {
            Assert.True(settings.SaveTo(path));
            var restarted = Settings.LoadFrom(path);
            UserApiKeys.WriteSession(target, "fixture-only");
            var direct = DirectImageGenerator.For(restarted, AiTaskKind.GenerateImage);
            Assert.False(direct.UsesNativeMask);
            Assert.NotNull(direct.Availability(AiTaskKind.GenerateImage, references: 1));
            Assert.Empty(direct.Options.Choices("quality"));
            Assert.Equal("seed", Assert.Single(direct.Options.ProviderFields).Name);
            Assert.Empty(direct.AdvertisedParameters!["mask_protocols"]);
            Assert.True(ImageApiOptions.IsDenied(direct.AdvertisedParameters, "upscale_factor"));
            var edit = DirectImageGenerator.For(restarted, AiTaskKind.ImageEdit);
            var upscale = DirectImageGenerator.For(restarted, AiTaskKind.Upscale);
            Assert.NotNull(edit.Availability(AiTaskKind.ImageEdit));
            Assert.NotNull(upscale.Availability(AiTaskKind.Upscale));
            Assert.NotNull(DirectImageGenerator.For(restarted, AiTaskKind.SelectSubject).Availability(AiTaskKind.SelectSubject));
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => edit.GenerateAsync("fixture", 32, 32,
                timeout.Token, files: new([Png()], Png()), edit: true));
            using var bitmap = new SKBitmap(32, 32);
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => DirectImageUtilities.UpscaleAsync(upscale, bitmap, 2, timeout.Token));
            Assert.False(server.Pending);
            var post = direct.GenerateAsync("fixture", 32, 32, timeout.Token);
            var request = await server.Reply("POST /workspace/v1/images/generations", "Authorization", "Bearer fixture-only",
                $$"""{"data":[{"b64_json":"{{Convert.ToBase64String(Png())}}"}]}""", timeout.Token);
            Assert.DoesNotContain("unsupported_image_parameters", request);
            Assert.DoesNotContain("quality", request);
            using var result = await post;
            Assert.Equal(SKColors.SteelBlue, result.GetPixel(0, 0));
        }
        finally
        {
            UserApiKeys.WriteSession(target, null);
            File.Delete(path);
            dir.Delete();
        }
    }

    [Theory]
    [InlineData("white_foreground", true)]
    [InlineData("black_foreground", false)]
    public async Task Cutout_uses_the_declared_separate_mask_without_requesting_rgba(string polarity, bool whiteForeground)
    {
        using var server = new Server("/segmentation/v3");
        using var timeout = Timeout();
        var profile = new ImageApiConnection("mask-only", "Mask only gateway", server.Address, ImageApiProvider.OpenAiImages);
        var api = profile.Api;
        var lookup = ImageApiCatalog.ReadAsync(api, "mask-fixture", timeout.Token);
        await server.Reply("GET /segmentation/v3/models", "Authorization", "Bearer mask-fixture", $$"""
            {"data":[{"id":"segmentor","type":"image","image_input":true,"operations":["remove_background"],
                "supported_endpoint_types":["openai-images"],"capabilities":{"mask_output":"{{polarity}}"},
                "supported_parameters":{"background":false} } ] }
            """, timeout.Token);
        var model = Assert.Single(await lookup);
        Assert.True(ImageModelCapabilities.Supports(api, model.Id, model.Parameters, ImageModelRoles.Cutout));
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "", model.Id)
        {
            Task = AiTaskKind.ObjectSelection,
            ModelParameters = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>
            {
                [profile.CatalogScope(api.CredentialEndpoint)] = new() { [model.Id] = model.Parameters! }
            }
        }.OnConnection(profile);
        var keyTarget = profile.KeyTarget(api.CredentialEndpoint);
        try
        {
            UserApiKeys.WriteSession(keyTarget, "mask-fixture");
            Assert.Null(generator.Availability(AiTaskKind.ObjectSelection));
            Assert.False(generator.UsesNativeMask);
            using var source = new SKBitmap(32, 32);
            source.Erase(SKColors.Red);
            using var stencil = new SKBitmap(32, 32);
            stencil.Erase(whiteForeground ? SKColors.Black : SKColors.White);
            stencil.SetPixel(12, 14, whiteForeground ? SKColors.White : SKColors.Black);
            var mask = Convert.ToBase64String(DirectImageEdit.EncodePng(stencil));
            var call = DirectImageUtilities.SelectAsync(generator, source, timeout.Token);
            var request = await server.Reply("POST /segmentation/v3/images/edits", "Authorization", "Bearer mask-fixture",
                $$"""{"data":[{"mask":"{{mask}}"}]}""", timeout.Token);
            Assert.DoesNotContain("name=mask_output", request);
            Assert.DoesNotContain("name=background", request);
            Assert.Contains("segmentor", request);
            using var result = await call;
            Assert.Equal((byte)255, result.GetPixel(12, 14).Alpha);
            Assert.Equal((byte)0, result.GetPixel(0, 0).Alpha);
            Assert.False(server.Pending);
        }
        finally { UserApiKeys.WriteSession(keyTarget, null); }
    }

    [Theory]
    [InlineData(ImageApiProvider.OpenAiImages)]
    [InlineData(ImageApiProvider.Gemini)]
    public async Task BetterToken_preserves_the_literal_id_and_both_advertised_transports(ImageApiProvider format)
    {
        using var client = new HttpClient(new CatalogFixture());
        var models = await ImageApiCatalog.ReadAsync(DirectImageApi.Parse("https://bettertoken.ai/v1", format), "fixture-only",
            TestContext.Current.CancellationToken, client);
        var model = Assert.Single(models);
        Assert.Equal("nano-banana-3", model.Id);
        Assert.True(model.AcceptsImages);
        Assert.Equal(["openai-images", "gemini", "openai-chat"], model.Parameters![ImageApiCatalog.EndpointTypes]);
        Assert.Equal(["gemini"], model.Parameters["mask_protocols"]);
        Assert.Contains("transparent", model.Parameters["background"]);
        Assert.False(ImageModelCapabilities.Supports(DirectImageApi.Parse("https://bettertoken.ai/v1", format), model.Id, model.Parameters, ImageModelRoles.Upscale));
        Assert.DoesNotContain("8K", model.Parameters["image_size"]);
        Assert.Equal(["1K", "2K"], ImageApiOptions.ForTask(ImageApiProvider.OpenAiImages, model.Id, model.Parameters,
            AiTaskKind.GenerativeFill).ResolutionChoices);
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
        settings.ImageApiCatalogs[secondScope] = new() { ["studio-image"] = "Studio Image", ["generate-only"] = "Generation only" };
        settings.ImageApiParameters[secondScope] = new() { ["studio-image"] = new()
        {
            ["size"] = ["640x640", "1024x768"], ["quality"] = ["draft", "fine"],
            ["output_format"] = ["png", "webp"], ["background"] = ["opaque"],
            [ImageApiFields.Schema] = [JsonSerializer.Serialize(
                new ImageApiField("seed", "Seed", "integer", [], 0, 1000000, 1, "42", null, ["generate"]))]
        }, ["generate-only"] = new()
        {
            [ImageApiCatalog.ImageOutput] = ["true"], [ImageApiCatalog.ImageInput] = ["false"],
            [ImageApiCatalog.Operations] = ["generate"], [ImageApiCatalog.ConfiguredRoles] = ["generate"]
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
            Find<ToggleButton>(dialog, "ImageApiAdvanced").IsChecked = true;
            Assert.True(Screenshots.Save(dialog, $"direct-advanced-{language}-{theme}"));
            dialog.Height = 930;
            Assert.True(Screenshots.Save(dialog, $"direct-details-{language}-{theme}"));
            dialog.Height = 660;
            Find<ToggleButton>(dialog, "ImageApiAdvanced").IsChecked = false;
            dialog.SetRenderScaling(1.25);
            Assert.True(Screenshots.Save(dialog, $"direct-profiles-{language}-{theme}-125"));
            dialog.SetRenderScaling(1);
            profiles.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            dialog.GetVisualDescendants().OfType<Button>().Last(item => item.Name == "EditCatalogModel")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var unavailable = Assert.Single(dialog.GetVisualDescendants().OfType<CheckBox>(),
                box => box.Name == "CatalogRoleEdit" && !box.IsEnabled && box.IsChecked == false);
            unavailable.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            Assert.True(Screenshots.Save(dialog, $"direct-unavailable-{language}-{theme}"));
            profiles.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Find<Button>(dialog, "AssignImageModels").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(6, Assert.Single(dialog.GetVisualDescendants().OfType<StudioSettingsPages>()).SelectedIndex);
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
            Assert.DoesNotContain(advancedDialog.GetVisualDescendants().OfType<Control>(), c => c.Name == "ImageApiParameter_seed");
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

    [Fact]
    public void Switching_transport_preserves_credential_and_catalog_only_for_the_same_gateway_and_profile()
    {
        const string address = "https://bettertoken.ai/v1";
        var original = new ImageApiConnection("one", "Studio", address, ImageApiProvider.OpenAiImages);
        var native = original.WithEndpoint(address, ImageApiProvider.Gemini);
        var stored = System.Text.Json.JsonSerializer.Deserialize<ImageApiConnection>(
            System.Text.Json.JsonSerializer.Serialize(native))!;
        Assert.Equal(ImageApiProvider.Gemini, stored.Provider);
        Assert.Equal(original.KeyTarget(original.Api.CredentialEndpoint), stored.KeyTarget(stored.Api.CredentialEndpoint));
        Assert.Equal(original.CatalogScope(original.Api.CredentialEndpoint), stored.CatalogScope(stored.Api.CredentialEndpoint));
        Assert.Equal(original, stored.WithEndpoint(address, original.Provider));
        foreach (var other in new[] { stored with { Id = "two" }, stored.WithEndpoint("https://other.example/v1", stored.Provider) })
            Assert.NotEqual(original.KeyTarget(original.Api.CredentialEndpoint), other.KeyTarget(other.Api.CredentialEndpoint));
    }

    [Theory]
    [InlineData("https://unrelated.example/v1", "nano-banana-3", "openai")]
    [InlineData("https://bettertoken.ai/v1", "unknown", "openai")]
    [InlineData("https://bettertoken.ai/v1", "nano-banana-3", "openai-images")]
    [InlineData("https://bettertoken.ai/v1", "nano-banana-3", null)]
    public void Family_expansion_never_invents_capabilities_or_overrides_explicit_endpoints(string address, string model, string? type)
    {
        Dictionary<string, string[]> fields = new() { [ImageApiCatalog.EndpointTypes] = type == null ? [] : [type] };
        var result = ImageApiCatalog.NormalizeEndpoints(DirectImageApi.Parse(address), model, fields);
        Assert.Equal(fields[ImageApiCatalog.EndpointTypes], result![ImageApiCatalog.EndpointTypes]);
    }

    private sealed class CatalogFixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://bettertoken.ai/v1/models", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer fixture-only", request.Headers.Authorization!.ToString());
                Assert.False(request.Headers.Contains("x-goog-api-key"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"data":[{"id":"nano-banana-3","supported_endpoint_types":["openai"]},
                        {"id":"studio-text","supported_endpoint_types":["openai"]}]}
                    """, Encoding.UTF8, "application/json")
            });
        }
    }

    [AvaloniaFact]
    public async Task Large_picker_preserves_selection_when_filtering_and_shows_long_names()
    {
        var previous = Locale.Language;
        var owner = new Window { Width = 820, Height = 660 };
        owner.Show();
        try
        {
            Locale.Language = "ru";
            var models = Enumerable.Range(1, 520).Select(index => new ImageApiCatalog.Model(
                $"studio/ink-{index:000}", index == 1 ? "Ink 001 · Studio Edition · Fine detail · High resolution · Architectural illustration · Watercolor and ink" : $"Ink {index:000}",
                true, new() { [ImageApiCatalog.ImageOutput] = ["true"], [ImageApiCatalog.Operations] = ["generate", "edit"] }, null)).ToArray();
            var pending = ImageApiModelPicker.Show(owner, DirectImageApi.Parse("https://studio.example/v1"), "Studio", models, new HashSet<string>());
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(owner.OwnedWindows);
            var search = dialog.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "ImageCatalogSearch");
            Assert.True(search.IsFocused);
            var list = dialog.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "ImageCatalogResults");
            Assert.Equal(520, list.ItemCount);
            Screenshots.WaitForCanvas(dialog);
            var toggle = list.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Layka.App.Controls.EditorSwitch>().Single();
            var center = toggle.TranslatePoint(new Avalonia.Point(12, toggle.Bounds.Height / 2), dialog)!.Value;
            dialog.MouseDown(center, MouseButton.Left);
            dialog.MouseUp(center, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.True(toggle.IsChecked);
            Assert.Equal("studio/ink-001", Assert.IsType<ImageApiCatalog.Model>(list.SelectedItem).Id);
            dialog.SetRenderScaling(1.25);
            Assert.True(Screenshots.Save(dialog, "direct-catalog-ru-125"));
            search.Text = "ink-520";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, list.ItemCount);
            list.SelectedIndex = 0;
            search.Text = "";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, list.SelectedItems!.Count);
            dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.IsVisible);
            Assert.Equal(["studio/ink-001", "studio/ink-520"], (await pending)!.Select(model => model.Id).Order());
        }
        finally { owner.Close(); Locale.Language = previous; }
    }

    [AvaloniaFact]
    public async Task Toolbar_connects_an_empty_canvas_to_a_fixture_and_runs_one_explicit_generation()
    {
        var app = (App)Application.Current!;
        var previous = (Locale.Language, app.CurrentTheme);
        Locale.Language = "ru";
        using var timeout = Timeout();
        using var server = new Server("/studio/v1");
        var window = new MainWindow { Width = 1440, Height = 880 };
        string? target = null;
        const string secret = "toolbar-fixture";
        void Press(Window owner, string name)
        {
            var button = owner.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name && b.IsEffectivelyVisible);
            Assert.True(button.IsEffectivelyEnabled, name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        async Task Until(Func<bool> complete)
        {
            while (!complete())
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(15, timeout.Token);
            }
        }
        try
        {
            app.ApplyTheme(EditorTheme.Classic);
            window.Settings.CheckForUpdates = false;
            window.Settings.ComfyServerUrl = "http://127.0.0.1:1";
            window.Show();
            var doc = EditorSession.NewCanvas(640, 420);
            window.AddSession(doc);
            window.ApplyEditorArrangement(EditorLayoutPreset.Modern, AiPanelPlacement.Toolbar);
            Dispatcher.UIThread.RunJobs();
            Press(window, "AiToolsToggle");
            Assert.True(Screenshots.Save(window, "ux-toolbar-connect"));
            Press(window, "ConnectAiModels");
            var dialog = Assert.Single(window.OwnedWindows);
            Press(dialog, "ConnectionOverview");
            Assert.True(Screenshots.Save(dialog, "ux-toolbar-overview"));
            Press(dialog, "ConfigureConnection5");
            Assert.True(Screenshots.Save(dialog, "ux-toolbar-api"));
            var input = dialog.GetVisualDescendants().OfType<TextBox>().ToArray();
            input.Single(box => box.Name == "ImageGenerationApiUrl").Text = server.Address;
            input.Single(box => box.Name == "ImageApiKey").Text = secret;
            Dispatcher.UIThread.RunJobs();
            Press(dialog, "FetchImageApiModels");
            await server.Reply("GET /studio/v1/models", "Authorization", "Bearer " + secret, """
                {"data":[{"id":"gpt-image-2","display_name":"Studio Image","output_modalities":["image"],
                "pricing":{"currency":"RUB","per_image":6},
                "supported_endpoint_types":["openai-images"],"capabilities":{"operations":["generate"]}}]}
                """, timeout.Token);
            await Until(() => dialog.GetVisualDescendants().OfType<CheckBox>().Any(b => b.Name == "UseCatalogModel" && b.IsEffectivelyVisible));
            Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<Button>(), b => b.Name == "ChooseImageModels" && b.IsEffectivelyVisible);
            Assert.True(Screenshots.Save(dialog, "ux-toolbar-discovered"));
            CheckBox ModelSwitch() => dialog.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "UseCatalogModel");
            Assert.False(ModelSwitch().IsChecked);
            ModelSwitch().IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(ModelSwitch().IsChecked);
            Assert.True(Screenshots.Save(dialog, "ux-toolbar-enabled"));
            ModelSwitch().IsChecked = false;
            Assert.False(ModelSwitch().IsChecked);
            ModelSwitch().IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Press(dialog, "AssignImageModels");
            var picker = dialog.GetVisualDescendants().OfType<ComboBox>().Single(box => box.Name == "DefaultModelGenerateImage");
            var item = picker.Items.OfType<ImageModelChoice>().Single(choice => choice.Direct?.Model == "gpt-image-2");
            picker.SelectedItem = null;
            picker.SelectedItem = item;
            Dispatcher.UIThread.RunJobs();
            Assert.True(Screenshots.Save(dialog, "ux-toolbar-assigned"));
            Assert.IsType<StudioSettingsWindow>(dialog).FooterButtons.Children.OfType<Button>().Last()
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => !dialog.IsVisible && window.Settings.ImageApiConnections.Count > 0);
            var connection = Assert.Single(window.Settings.ImageApiConnections);
            target = connection.KeyTarget(connection.Api.CredentialEndpoint);
            // The isolated host disables OS credential writes. Supply the same test key in its session.
            UserApiKeys.WriteSession(target, secret);
            Assert.Equal("gpt-image-2", DirectImageGenerator.For(window.Settings, AiTaskKind.GenerateImage).Model);
            // Loopback servers are usable immediately, even before a session key is supplied.
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "ConnectAiModels" && button.IsEffectivelyVisible);
            var reopen = window.ShowAiSettings(0);
            Dispatcher.UIThread.RunJobs();
            var reopened = Assert.IsType<StudioSettingsWindow>(Assert.Single(window.OwnedWindows));
            Press(reopened, "ConnectionOverview");
            Press(reopened, "ConfigureConnection5");
            Assert.True(Screenshots.Save(reopened, "ux-toolbar-saved"));
            reopened.FooterButtons.Children.OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => !reopened.IsVisible);
            await reopen;
            Dispatcher.UIThread.RunJobs();
            var prompt = window.GetVisualDescendants().OfType<AiPromptField>().Single(field => field.IsEffectivelyVisible);
            prompt.Text = "Градиент от тёмно-синего к песочному";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                label => label.IsEffectivelyVisible && label.Text == "≈6 RUB");
            Assert.True(Screenshots.Save(window, "ux-toolbar-ready"));
            using var pixels = TestArtwork.Create(640, 420);
            var payload = Convert.ToBase64String(DirectImageEdit.EncodePng(pixels));
            Press(window, "AiRun");
            var body = await server.Reply("POST /studio/v1/images/generations", "Authorization", "Bearer " + secret,
                "{\"data\":[{\"b64_json\":\"" + payload + "\"}]}", timeout.Token,
                beforeReply: () => { Assert.True(Screenshots.Save(window, "ux-toolbar-running")); return Task.CompletedTask; });
            Assert.Contains("gpt-image-2", body);
            await Until(() => window.AiTasks.OperationFor(doc)?.Status is AiOperationStatus.Completed or AiOperationStatus.Failed);
            Assert.Equal(AiOperationStatus.Completed, window.AiTasks.OperationFor(doc)?.Status);
            Assert.True(Screenshots.Save(window, "ux-toolbar-result"));
            Assert.False(server.Pending);
        }
        finally
        {
            if (target != null) UserApiKeys.WriteSession(target, null);
            window.Close();
            Locale.Language = previous.Language;
            app.ApplyTheme(previous.CurrentTheme);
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
        internal bool Pending => listener.Pending();

        internal Server(string prefix)
        {
            listener.Start();
            Address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}{prefix}";
        }

        internal async Task<string> Reply(string request, string header, string? key, string json, CancellationToken token,
            string status = "200 OK", Func<Task>? beforeReply = null, byte[]? image = null)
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
            if (key == null) Assert.False(headers.ContainsKey(header));
            else Assert.Equal(key, headers[header]);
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
            var bytes = image ?? Encoding.UTF8.GetBytes(json);
            var contentType = image == null ? "application/json" : "image/png";
            var metadata = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
            if (beforeReply != null) await beforeReply();
            await stream.WriteAsync(metadata, token);
            await stream.WriteAsync(bytes, token);
            return body.ToString();
        }

        public void Dispose() => listener.Stop();
    }
}
