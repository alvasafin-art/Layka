using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Dialogs;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed partial class ImageConnectionTests
{
    [Theory]
    [InlineData(AiTaskKind.GenerateSvg)]
    [InlineData(AiTaskKind.DecomposeImage)]
    [InlineData(AiTaskKind.ImageEdit)]
    public void Gemini_picker_keeps_the_single_BetterToken_identifier(AiTaskKind task)
    {
        var draft = new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", "https://bettertoken.ai/v1", "nano-banana-3")
            { Task = task, ApiProvider = ImageApiProvider.Gemini };
        var options = ImageOperationModels.DirectChoices(draft, [("nano-banana-3", "Nano Banana 3")], "BetterToken", true);
        var choice = Assert.Single(options);
        Assert.Equal("nano-banana-3", choice.Identifier);
        Assert.Equal(DirectImageProtocol.GeminiContent, choice.Direct!.Contract(task)!.Protocol);
    }

    [Fact]
    public void Layered_svg_can_arrive_as_a_tool_result()
    {
        using var response = JsonDocument.Parse("""
            {"candidates":[{"content":{"parts":[{"toolCall":{"args":{"svg_code":"<svg/>"}}}]}}]}
            """);
        using var result = GeminiImageApi.ReadResult(response.RootElement, AiTaskKind.GenerateSvg);
        Assert.Equal("<svg/>", System.Text.Encoding.UTF8.GetString(result.Svg!));
    }

    [AvaloniaTheory]
    [InlineData("ru", EditorTheme.Classic, 1280, "https://bettertoken.ai/v1")]
    [InlineData("en", EditorTheme.LightNeutral, 910, "")]
    public async Task BetterToken_Gemini_format_survives_settings_roundtrip_and_only_posts_native_requests(
        string language, EditorTheme theme, int width, string initialAddress)
    {
        const string model = "nano-banana-3";
        const string key = "fixture-bettertoken-key";
        const string address = "https://bettertoken.ai/v1";
        var token = TestContext.Current.CancellationToken;
        var app = Assert.IsType<App>(Application.Current);
        var previousTheme = app.CurrentTheme;
        var previousLanguage = Locale.Language;
        var beforeApi = DirectImageApi.Parse(address);
        var settings = new Settings
        {
            ImageGenerationRoute = ImageGenerationRoute.DirectApi,
            ImageGenerationApiUrl = initialAddress, ImageGenerationApiModel = initialAddress.Length > 0 ? model : ""
        };
        settings.ImageOperationRoutes[AiTaskKind.GenerateImage] = ImageGenerationRoute.DirectApi;
        settings.ImageOperationRoutes[AiTaskKind.ImageEdit] = ImageGenerationRoute.DirectApi;
        settings.ImageOperationRoutes[AiTaskKind.GenerativeFill] = ImageGenerationRoute.DirectApi;
        var service = new AiTaskService(() => settings.ComfyServerUrl, Path.Combine(AppContext.BaseDirectory, "ai", "engines"));
        var owner = new Window { Width = width, Height = 830 };
        owner.Show();
        try
        {
            Locale.Language = language;
            app.ApplyTheme(theme);
            var firstDialog = AiDialogs.SettingsDialog(owner, settings, service, page: 5);
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(owner.OwnedWindows);
            dialog.Width = width;
            dialog.Height = 830;
            var picker = ProviderPicker(dialog);
            Assert.Single(picker.Items.OfType<string>(), name => name.StartsWith("BetterToken", StringComparison.Ordinal));
            picker.IsDropDownOpen = true;
            Assert.True(Screenshots.Save(dialog, $"api-runtime-bettertoken-{language}-providers"));
            picker.IsDropDownOpen = false;
            picker.SelectedItem = "BetterToken";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Locale.T("Auto"), FormatPicker(dialog).SelectedItem);
            Assert.Single(dialog.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>(),
                control => control.Name == "ImageApiAdvanced").IsChecked = true;
            var hint = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(), field => field.Name == "ImageProtocolHint");
            Assert.True(hint.IsVisible);
            Assert.Contains("Gemini", hint.Text);
            FormatPicker(dialog).SelectedItem = "Gemini generateContent";
            Dispatcher.UIThread.RunJobs();
            Assert.False(hint.IsVisible);
            if (initialAddress.Length == 0)
            {
                Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), item => item.Name == "AddImageApiModel")
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(), field => field.IsEffectivelyVisible &&
                    Avalonia.Automation.AutomationProperties.GetName(field) == Locale.T("Model ID")).Text = model;
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(address, Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(),
                field => field.Name == "ImageGenerationApiUrl").Text);
            Assert.True(Screenshots.Save(dialog, $"api-runtime-bettertoken-{language}-selected"));
            dialog.Close(true);
            Assert.True(await firstDialog);

            settings = settings.CopyPreferences();
            var secondDialog = AiDialogs.SettingsDialog(owner, settings, service, page: 5);
            Dispatcher.UIThread.RunJobs();
            dialog = Assert.Single(owner.OwnedWindows);
            Assert.Equal("BetterToken", ProviderPicker(dialog).SelectedItem);
            Assert.Equal("Gemini generateContent", FormatPicker(dialog).SelectedItem);
            dialog.Close(false);
            await secondDialog;

            var api = Assert.Single(settings.ImageApiConnections).Api;
            Assert.Equal(beforeApi.CredentialEndpoint, api.CredentialEndpoint);
            Assert.Equal(beforeApi.CatalogEndpoint, api.CatalogEndpoint);
            using var catalogClient = new HttpClient(new ImageRuntimeHandler((request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("https://bettertoken.ai/v1/models", request.RequestUri!.AbsoluteUri);
                Assert.Equal("Bearer " + key, request.Headers.Authorization?.ToString());
                Assert.False(request.Headers.Contains("x-goog-api-key"));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                    """{"data":[{"id":"nano-banana-3","supported_endpoint_types":["openai"]}]}""") });
            }));
            var fields = Assert.Single(await ImageApiCatalog.ReadAsync(api, key, token, catalogClient)).Parameters!;
            settings.ImageApiParameters[Assert.Single(settings.ImageApiConnections).CatalogScope(api.CredentialEndpoint)] = new() { [model] = fields };

            using var source = Pixels.NewColor(1024, 1024);
            source.Erase(SKColors.CornflowerBlue);
            using var mask = Pixels.NewColor(1024, 1024);
            mask.Erase(SKColors.Black);
            mask.SetPixel(739, 207, SKColors.White);
            var sourcePng = DirectImageEdit.EncodePng(source);
            var maskPng = DirectImageEdit.EncodePng(mask);
            var calls = 0;
            using var transport = new HttpClient(new ImageRuntimeHandler(async (request, active) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("https://bettertoken.ai/v1beta/models/nano-banana-3:generateContent", request.RequestUri?.AbsoluteUri);
                Assert.Equal(key, Assert.Single(request.Headers.GetValues("x-goog-api-key")));
                Assert.Null(request.Headers.Authorization);
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(active));
                var parts = body.RootElement.GetProperty("contents")[0].GetProperty("parts");
                switch (++calls)
                {
                    case 1:
                        Assert.Equal(1, parts.GetArrayLength());
                        break;
                    case 2:
                        Assert.Equal(2, parts.GetArrayLength());
                        Assert.False(parts[1].TryGetProperty("imageMetadata", out _));
                        Assert.Equal(sourcePng, parts[1].GetProperty("inlineData").GetProperty("data").GetBytesFromBase64());
                        break;
                    case 3:
                        Assert.Equal(3, parts.GetArrayLength());
                        Assert.Equal("BASE_IMAGE", parts[1].GetProperty("imageMetadata").GetProperty("referenceType").GetString());
                        Assert.Equal("MASK", parts[2].GetProperty("imageMetadata").GetProperty("referenceType").GetString());
                        Assert.Equal(maskPng, parts[2].GetProperty("inlineData").GetProperty("data").GetBytesFromBase64());
                        break;
                    case 4:
                        return new(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":{"code":"unsupported_parameter"}}""") };
                    default:
                        throw new InvalidOperationException("Unexpected retry or fallback.");
                }
                return ImageRuntimeHandler.Gemini(source);
            }));
            await Run(AiTaskKind.GenerateImage, null);
            await Run(AiTaskKind.ImageEdit, new([sourcePng]));
            await Run(AiTaskKind.GenerativeFill, new([sourcePng], maskPng));
            Assert.Equal(3, calls);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Run(AiTaskKind.ImageEdit, new([sourcePng])));
            Assert.Equal(4, calls);
            fields["supported_endpoint_types"] = ["openai-images"];
            await Assert.ThrowsAsync<AiOperationUnavailableException>(() => Run(AiTaskKind.GenerateImage, null));
            Assert.Equal(4, calls);

            async Task Run(AiTaskKind task, DirectImageFiles? files)
            {
                var generator = DirectImageGenerator.For(settings, task);
                Assert.Equal(model, generator.Model);
                using var result = await generator.GenerateAsync("Edit the fixture.", 1024, 1024, token,
                    draftKey: key, files: files, edit: files != null, transport: transport);
                Assert.Equal(SKColors.CornflowerBlue, result.GetPixel(0, 0));
            }
        }
        finally
        {
            Locale.Language = previousLanguage;
            app.ApplyTheme(previousTheme);
            owner.Close();
        }

        static ComboBox FormatPicker(Window dialog) =>
            Assert.Single(dialog.GetVisualDescendants().OfType<ComboBox>(), field => field.Name == "ImageApiProtocol");

        static ComboBox ProviderPicker(Window dialog) =>
            Assert.Single(dialog.GetVisualDescendants().OfType<ComboBox>(), field => field.Name == "ImageConnectionService");
    }
}
