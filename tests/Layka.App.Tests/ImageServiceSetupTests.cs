using System.Net;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Dialogs;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public class ImageServiceSetupTests
{
    private static T Find<T>(Window window, string name) where T : Control =>
        Assert.Single(window.GetVisualDescendants().OfType<T>(), item => item.Name == name);

    private static void Click(Window window, string name)
    {
        var button = Find<Button>(window, name);
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled, name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }

    private static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    private static AiTaskService Service(Settings settings) =>
        new(() => settings.ComfyServerUrl, Path.Combine(AppContext.BaseDirectory, "ai", "engines"));

    [AvaloniaTheory]
    [InlineData("ru", "Stability AI", "stable-image/generate/core")]
    [InlineData("en", "Replicate", "black-forest-labs/flux-schnell")]
    public async Task A_new_profile_can_go_from_the_wizard_to_an_image_after_restart(string language, string service, string id)
    {
        Assert.False(Settings.Persist);
        var previous = Locale.Language;
        var settings = new Settings();
        var owner = new Window();
        owner.Show();
        try
        {
            Locale.Language = language;
            var wizard = new AiSetupWizard(settings, Service(settings), null);
            wizard.LoadInventory([]);
            var window = wizard.CreateWindow(owner);
            var finished = window.Ask(owner);
            window.Width = 760;
            Pump();
            Click(window, "Start_api");
            Find<ComboBox>(window, "ImageServiceProvider").SelectedItem = service;
            Pump();
            Assert.False(Find<ToggleButton>(window, "ImageServiceAdvanced").IsChecked);
            Assert.False(Find<Button>(window, "CheckImageService").IsEffectivelyVisible);
            Assert.True(Find<Button>(window, "EnterImageModelId").IsEffectivelyVisible);
            Assert.Contains(language == "ru" ? "Ключ не проверялся" : "key has not been tested",
                Find<TextBlock>(window, "ImageServiceStatus").Text);
            Assert.True(Screenshots.Save(window, "api-onboarding-" + language));
            Find<TextBox>(window, "ImageServiceKey").Text = "local-fixture";
            Pump();
            var binary = service == "Stability AI";
            if (binary)
            {
                var toggle = Assert.Single(window.GetVisualDescendants().OfType<CheckBox>(),
                    item => item.Name == "UseCatalogModel" && Equals(item.Tag, id));
                Assert.True(toggle.IsEffectivelyEnabled && toggle.IsEffectivelyVisible);
                toggle.IsChecked = true;
                Pump();
            }
            else
            {
                Click(window, "EnterImageModelId");
                var input = Find<TextBox>(window, "ApiId");
                input.Text = "not-a-model";
                Pump();
                Assert.False(Find<CheckBox>(window, "ApiRoleGenerate").IsEnabled);
                Click(window, "AddModel");
                Assert.True(input.IsEffectivelyVisible);
                input.Text = id;
                Pump();
                Assert.True(Find<CheckBox>(window, "ApiRoleGenerate").IsChecked);
                Assert.False(Find<CheckBox>(window, "ApiRoleEdit").IsChecked);
                Assert.False(Find<CheckBox>(window, "ApiRoleEdit").IsEnabled);
                Click(window, "AddModel");
            }
            Click(window, "Next");
            Click(window, "Next");
            Click(window, "Finish");
            Assert.True(await finished.WaitAsync(TimeSpan.FromSeconds(5)));
            var serialized = JsonSerializer.Serialize(settings);
            Assert.DoesNotContain("local-fixture", serialized);
            var reopened = Settings.FromJson(serialized);
            var generator = DirectImageGenerator.For(reopened, AiTaskKind.GenerateImage);
            Assert.Equal(id, generator.Model);
            Assert.Equal(DirectImageProtocol.Service, generator.Contract(AiTaskKind.GenerateImage)?.Protocol);
            Assert.Null(generator.Contract(AiTaskKind.ImageEdit));
            using var bitmap = Pixels.NewColor(8, 8);
            bitmap.Erase(SKColors.Purple);
            var png = DirectImageEdit.EncodePng(bitmap);
            int calls = 0;
            using var http = new HttpClient(new ImageRuntimeHandler((request, _) =>
            {
                Assert.Equal(1, ++calls);
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal(binary ? "https://api.stability.ai/v2beta/stable-image/generate/core"
                    : "https://api.replicate.com/v1/models/black-forest-labs/flux-schnell/predictions", request.RequestUri!.AbsoluteUri);
                Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = binary ? new ByteArrayContent(png) : System.Net.Http.Json.JsonContent.Create(
                        new { status = "succeeded", output = DirectImageApi.DataUrl(png) })
                });
            }));
            using var result = await generator.GenerateAsync("tree", 512, 512, TestContext.Current.CancellationToken,
                draftKey: "local-fixture", transport: http);
            Assert.Equal(SKColors.Purple, result.GetPixel(0, 0));
            Assert.Equal(1, calls);
        }
        finally { owner.Close(); Locale.Language = previous; }
    }

    [AvaloniaFact]
    public async Task Confirming_an_edit_does_not_create_an_unsupported_background_or_expose_technical_fields()
    {
        var profile = new ImageApiConnection("sample", "Studio", "https://studio.example/v1", ImageApiProvider.Automatic);
        var api = profile.Api;
        using var model = JsonDocument.Parse("""
            {"supported_parameters":["steps","sampler","negative_prompt","guidance_scale","strength"]}
            """);
        var fields = ImageApiOptions.Read(model.RootElement)!;
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", profile.Address, "sample")
        {
            Task = AiTaskKind.ImageEdit, Connection = profile,
            ModelParameters = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>
                { [profile.CatalogScope(api.CredentialEndpoint)] = new() { ["sample"] = fields } }
        };
        var owner = new Window { Width = 980, Height = 740 };
        owner.Show();
        try
        {
            AiOperationSettings? saved = null;
            var initial = new AiOperationSettings { ApiProviderFields = new() { ["steps"] = "12", ["sampler"] = "euler" } };
            var pending = AiDialogs.Advanced(owner, new Settings(), task: generator.Task, initialProfile: initial,
                acceptDraft: value => saved = value, direct: generator, directEngine: generator.PromptProfile());
            Pump();
            var dialog = Assert.Single(owner.OwnedWindows);
            var options = dialog.GetVisualDescendants().OfType<Control>()
                .Where(control => control.Name?.StartsWith("ImageApiParameter_") == true);
            Assert.Equal("ImageApiParameter_strength", Assert.Single(options).Name);
            dialog.Close(true);
            Assert.True(await pending);
            var updated = Assert.IsType<AiOperationSettings>(saved);
            Assert.Equal(initial.NanoBananaBackground, updated.NanoBananaBackground);
            Assert.Equal(initial.ApiProviderFields, updated.ApiProviderFields);
            using var body = api.CreateBody("sample", "tree", 512, 512, new([new byte[] { 1 }]),
                new Dictionary<string, object?> { [ImageApiFields.Setting] = updated.ApiProviderFields,
                    [GeminiImageProfile.BackgroundSetting] = updated.NanoBananaBackground }, fields);
            var raw = (await body.ReadAsStringAsync(TestContext.Current.CancellationToken)).Replace("\"", "");
            Assert.DoesNotContain("name=background", raw);
            Assert.Contains("name=steps\r\n\r\n12", raw);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task A_saved_seed_is_preserved_but_never_exposed_even_when_the_catalog_advertises_it()
    {
        const string id = "black-forest-labs/flux-3-image-klein";
        var profile = new ImageApiConnection("polza-test", "Studio", "https://polza.ai/api/v1", ImageApiProvider.Automatic);
        var api = profile.Api;
        var token = TestContext.Current.CancellationToken;
        var raw = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "ImageCatalogFixtures", api.Host + ".json"), token);
        using var client = new HttpClient(new ImageRuntimeHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(raw) })));
        var entry = Assert.Single(await ImageApiCatalog.ReadAsync(api, null, token, client), m => m.Id == id);
        var scope = profile.CatalogScope(api.CredentialEndpoint);
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", profile.Address, id)
        {
            Task = AiTaskKind.GenerateImage, Connection = profile,
            ModelParameters = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>
                { [scope] = new() { [id] = entry.Parameters! } }
        };
        var owner = new Window { Width = 980, Height = 740 };
        owner.Show();
        try
        {
            AiOperationSettings? saved = null;
            var initial = new AiOperationSettings { ApiProviderFields = new() { ["seed"] = "127" } };
            var pending = AiDialogs.Advanced(owner, new Settings(), task: generator.Task, initialProfile: initial,
                acceptDraft: value => saved = value, direct: generator, directEngine: generator.PromptProfile());
            Pump();
            var dialog = Assert.Single(owner.OwnedWindows);
            Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<Control>(), c => c.Name == "ImageApiParameter_seed");
            Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<TextBlock>(), label => label.Text == Locale.T("Seed"));
            dialog.Close(true);
            Assert.True(await pending);
            var fields = Assert.IsType<AiOperationSettings>(saved).ApiProviderFields;
            Assert.Equal("127", fields["seed"]);
            var settings = new Dictionary<string, object?> { [ImageApiFields.Setting] = fields };
            using var body = api.CreateBody(id, "tree", 1024, 1024, null, settings, generator.AdvertisedParameters);
            using var json = JsonDocument.Parse(await body.ReadAsStringAsync(token));
            Assert.Equal(127, json.RootElement.GetProperty("input").GetProperty("seed").GetInt32());
            Assert.False(json.RootElement.TryGetProperty("seed", out _));
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(ImageApiProtocol.GenerateContent, false)]
    [InlineData(ImageApiProtocol.Interactions, true)]
    public async Task Google_search_controls_follow_the_active_protocol(ImageApiProtocol selection, bool search)
    {
        var connection = new ImageApiConnection("google-test", "Studio", "https://generativelanguage.googleapis.com/v1beta",
            ImageApiProvider.Gemini) { Protocol = selection };
        var generator = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "", NanoBanana.Model3)
            { Task = AiTaskKind.GenerateImage }.OnConnection(connection);
        var owner = new Window { Width = 980, Height = 740 };
        owner.Show();
        try
        {
            var pending = AiDialogs.Advanced(owner, new Settings(), task: generator.Task,
                direct: generator, directEngine: generator.PromptProfile());
            Pump();
            var dialog = Assert.Single(owner.OwnedWindows);
            foreach (var label in new[] { "Thinking level", "Google web search", "Google image search" })
                Assert.Equal(search, dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == Locale.T(label)));
            dialog.Close(false);
            Assert.False(await pending);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task Settings_show_examples_without_a_catalog_and_recompute_roles_when_the_id_changes()
    {
        var settings = new Settings();
        var owner = new Window { Width = 1050, Height = 800 };
        owner.Show();
        try
        {
            var completed = AiDialogs.SettingsDialog(owner, settings, Service(settings), page: 5);
            Pump();
            var dialog = Assert.Single(owner.OwnedWindows);
            var provider = Find<ComboBox>(dialog, "ImageConnectionService");
            provider.SelectedItem = "Replicate";
            Pump();
            Assert.False(Find<Button>(dialog, "FetchImageApiModels").IsEffectivelyVisible);
            Assert.True(Find<CheckBox>(dialog, "UseCatalogModel").IsEffectivelyVisible);
            provider.SelectedItem = "fal.ai";
            Pump();
            Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<CheckBox>(), box => Equals(box.Tag, "black-forest-labs/flux-schnell"));
            Click(dialog, "AddImageApiModel");
            var id = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(), field => field.IsEffectivelyVisible &&
                Avalonia.Automation.AutomationProperties.GetName(field) == Locale.T("Model ID"));
            id.Text = "invalid";
            Pump();
            Assert.False(Find<CheckBox>(dialog, "CatalogRoleGenerate").IsEnabled);
            Click(dialog, "SaveCatalogModel");
            Assert.True(id.IsEffectivelyVisible);
            id.Text = "fal-ai/custom-image";
            Pump();
            Assert.True(Find<CheckBox>(dialog, "CatalogRoleGenerate").IsChecked);
            Assert.False(Find<CheckBox>(dialog, "CatalogRoleEdit").IsEnabled);
            Click(dialog, "SaveCatalogModel");
            dialog.Close(true);
            Assert.True(await completed);
            var saved = settings.CopyPreferences();
            var profile = Assert.Single(saved.ImageApiConnections);
            var scope = profile.CatalogScope(profile.Api.CredentialEndpoint);
            Assert.Equal(["generate"], saved.ImageApiParameters[scope]["fal-ai/custom-image"][ImageApiCatalog.ConfiguredRoles]);
        }
        finally { owner.Close(); }
    }
}
