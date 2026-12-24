using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Layka.AI;
using Layka.App.AI;
using Layka.App.Dialogs;

namespace Layka.App.Tests;

public class AiSetupWizardTests
{
    private static AiSetupWizard Wizard(Settings settings) =>
        new(settings, new AiTaskService(() => settings.ComfyServerUrl, Path.Combine(AppContext.BaseDirectory, "ai", "engines")), null);

    private static T Find<T>(Window window, string id) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == id);

    private static void Press(Window window, string id)
    {
        Find<Button>(window, id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    [AvaloniaTheory]
    [InlineData("ru", 900)]
    [InlineData("en", 820)]
    public void First_run_screens_use_real_empty_inventory(string language, int width)
    {
        var app = (App)Application.Current!;
        var previous = (Locale.Language, app.CurrentTheme);
        try
        {
            foreach (var theme in new[] { EditorTheme.Classic, EditorTheme.LightNeutral })
            {
                Locale.Language = language;
                app.ApplyTheme(theme);
                var setup = Wizard(new Settings());
                setup.LoadInventory([]);
                var window = setup.CreateWindow();
                window.Width = width;
                window.Show();
                void Capture(string step) => Assert.True(Screenshots.Save(window, $"first-{language}-{theme}-{step}"));
                try
                {
                    Capture("start");
                    foreach (var route in new[] { "api", "cli", "comfy" })
                    {
                        Press(window, "Start_" + route);
                        Capture(route);
                        Press(window, "Back");
                    }
                    Press(window, "Start_none");
                    Capture("local");
                    Press(window, "LocalDetail");
                    Capture("detail");
                    Find<ToggleButton>(window, "PackageDetails").IsChecked = true;
                    window.Height = 920;
                    var detail = Find<ToggleButton>(window, "PackageDetails");
                    detail.BringIntoView();
                    Dispatcher.UIThread.RunJobs();
                    var terms = window.GetVisualDescendants().OfType<Button>().Select(button => ToolTip.GetTip(button)?.ToString()).ToArray();
                    Assert.Contains(terms, tip => tip?.Contains("/MobileSAM/blob/master/LICENSE") == true);
                    Assert.Contains(terms, tip => tip?.EndsWith("/LICENSE-BiRefNet-MIT.txt") == true);
                    Assert.Contains(terms, tip => tip?.EndsWith("/BiRefNet-V2_lite-DIS5K#license") == true);
                    Capture("licences");
                    window.Height = 566;
                    Press(window, "LocalFast");
                    Press(window, "Next");
                    Capture("review");
                }
                finally { window.Close(); }
            }
        }
        finally { Locale.Language = previous.Language; app.ApplyTheme(previous.CurrentTheme); }
    }

    [AvaloniaTheory]
    [InlineData("neutral", "ru")]
    [InlineData("blue", "ru")]
    [InlineData("mint", "en")]
    [InlineData("terracotta", "en")]
    [InlineData("lilac", "en")]
    public void Light_setup_fields_and_accent_text_have_contrast(string accent, string language)
    {
        static double Contrast(Color first, Color second)
        {
            static double Linear(byte value)
            {
                var channel = value / 255d;
                return channel <= .04045 ? channel / 12.92 : Math.Pow((channel + .055) / 1.055, 2.4);
            }
            static double Luminance(Color color) => .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
            var a = Luminance(first);
            var b = Luminance(second);
            return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        }

        var app = Assert.IsType<App>(Application.Current);
        var previous = (app.CurrentTheme, app.CurrentAccent, Locale.Language);
        Locale.Language = language;
        app.ApplyTheme(EditorTheme.LightNeutral, accent);
        var window = Wizard(new Settings()).CreateWindow();
        try
        {
            window.Show();
            Press(window, "Start_api");
            var url = Find<TextBox>(window, "ImageServiceUrl");
            var key = Find<TextBox>(window, "ImageServiceKey");
            url.Text = "https://example.invalid/v1";
            Assert.Same(Palette.Field, url.Background);
            Assert.Same(Palette.Foreground, url.Foreground);
            Assert.Same(Palette.Secondary, url.PlaceholderForeground);
            var placeholder = key.GetVisualDescendants().OfType<TextBlock>()
                .Single(label => label.Name == "PART_Placeholder");
            Assert.Equal(1, placeholder.Opacity);
            Assert.Same(Brushes.Transparent, url.BorderBrush);
            Assert.Equal(Palette.Field.Color.R, Palette.Field.Color.G);
            Assert.Equal(Palette.Field.Color.G, Palette.Field.Color.B);
            Assert.True(Contrast(Palette.Field.Color, Palette.Window.Color) >= 1.13);
            Assert.True(Contrast(Palette.Foreground.Color, Palette.Field.Color) >= 4.5);
            Assert.True(Contrast(Palette.Secondary.Color, Palette.Field.Color) >= 4.5);
            // Small labels such as X, Y, W, H and inline units sit directly on the field.
            Assert.True(Contrast(Palette.Weak.Color, Palette.Field.Color) >= 4.5);
            Assert.True(Contrast(Palette.Weak.Color, Palette.Selected.Color) >= 4.5);
            Assert.True(Contrast(Palette.Secondary.Color, Palette.Window.Color) >= 4.5);
            Assert.True(Contrast(Palette.OnPrimary.Color, Palette.Accent.Color) >= 4.5);
            key.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(Palette.ActiveIndicator, key.BorderBrush);
            Assert.True(Contrast(Palette.ActiveIndicator.Color, Palette.FieldEditing.Color) >= 3);
            Find<Button>(window, "Back").Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(Brushes.Transparent, key.BorderBrush);
            Assert.True(Screenshots.Save(window, $"editor-ux-light-accent-{accent}"));
        }
        finally
        {
            window.Close();
            Locale.Language = previous.Language;
            app.ApplyTheme(previous.CurrentTheme, previous.CurrentAccent);
        }
    }

    [AvaloniaTheory]
    [InlineData("ru", EditorTheme.LightNeutral)]
    [InlineData("ru", EditorTheme.DarkNeutral)]
    [InlineData("en", EditorTheme.Classic)]
    public async Task Narrow_settings_keep_categories_aligned_and_disabled_models_in_place(string language, EditorTheme theme)
    {
        var app = Assert.IsType<App>(Avalonia.Application.Current);
        var previousTheme = app.CurrentTheme;
        var previousLanguage = Locale.Language;
        var owner = new Window();
        owner.Show();
        var settings = new Settings();
        var engine = new AiTaskService(() => settings.ComfyServerUrl, Path.Combine(AppContext.BaseDirectory, "ai", "engines"));
        try
        {
            Locale.Language = language;
            app.ApplyTheme(theme);
            var pending = AiDialogs.SettingsDialog(owner, settings, engine, page: 1);
            var dialog = Assert.Single(owner.OwnedWindows);
            dialog.Width = 820;
            dialog.Height = 640;
            Dispatcher.UIThread.RunJobs();
            Press(dialog, "Details_ideogram-4.6-dev");
            var category = Find<Button>(dialog, "ModelCategory0");
            var title = Find<Button>(dialog, "Files_ideogram-4.6-dev");
            var card = title.GetVisualAncestors().OfType<Border>().First(b => b.Child is StackPanel);
            Assert.Equal(category.TranslatePoint(default, dialog)!.Value.Y, card.TranslatePoint(default, dialog)!.Value.Y, 1);
            var toggle = card.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "ShowImageModel");
            Assert.True(toggle.TranslatePoint(default, dialog)!.Value.X + toggle.Bounds.Width < dialog.Width);
            toggle.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(Find<Button>(dialog, "Files_ideogram-4.6-dev").GetVisualAncestors().OfType<Border>()
                .First(b => b.Child is StackPanel).GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "ShowImageModel").IsChecked);
            Assert.True(Screenshots.Save(dialog, "studio-narrow-models-" + theme));
            Assert.Single(dialog.GetVisualDescendants().OfType<StudioSettingsPages>()).SelectedIndex = 6;
            Dispatcher.UIThread.RunJobs();
            Press(dialog, "Advanced");
            Assert.True(Screenshots.Save(dialog, "studio-narrow-operations-" + theme));
            Assert.Single(dialog.GetVisualDescendants().OfType<StudioSettingsPages>()).SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Press(dialog, "Tab_Layka");
            var selection = Find<Border>(dialog, "LocalSelectionModels");
            selection.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            var labels = selection.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToArray();
            foreach (var name in new[] { "MobileSAM INT8", "ViTMatte Small D646", "BiRefNet V1 Lite Matting", "BiRefNet V2 Lite DIS5K FP16" })
                Assert.Contains(labels, label => label?.StartsWith(name, StringComparison.Ordinal) == true);
            Assert.True(Screenshots.Save(dialog, "studio-narrow-selection-" + language + "-" + theme));
            var weightTerms = Find<StackPanel>(dialog, "MoGeWeightTerms");
            var copy = Assert.Single(weightTerms.Children.OfType<TextBlock>()).Text!;
            Assert.Contains("CC BY-NC-SA 4.0", copy);
            Assert.Contains(language == "ru" ? "для некоммерческого использования" : "for non-commercial use", copy);
            Assert.Equal(2, weightTerms.GetVisualDescendants().OfType<Button>().Count());
            weightTerms.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            Assert.True(weightTerms.IsVisible);
            Assert.True(weightTerms.Bounds.Width > 0);
            Assert.InRange(weightTerms.TranslatePoint(default, dialog)!.Value.X + weightTerms.Bounds.Width, 0, dialog.Width);
            Assert.True(Screenshots.Save(dialog, "studio-narrow-moge-terms-" + theme));
            Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<ToggleButton>(), button => button.Name == "LocalObjectSelection");
            dialog.Close(true);
            Assert.True(await pending);
            Assert.Single(settings.HiddenImageModels);
        }
        finally { owner.Close(); Locale.Language = previousLanguage; app.ApplyTheme(previousTheme); }
    }

    [AvaloniaFact]
    public async Task Reopening_api_retains_catalog_roles_and_keeps_credentials_out_of_fields()
    {
        var settings = new Settings { ImageGenerationApiUrl = "http://127.0.0.1:1/v1", ImageApiDisplayName = "Studio" };
        var scope = DirectImageGenerator.From(settings).Api.CredentialEndpoint.AbsoluteUri;
        settings.ImageApiCatalogs[scope] = new() { ["art"] = "Art", ["detail"] = "Detail" };
        settings.ImageApiUpscalers[scope] = ["detail"];
        var owner = new Window();
        owner.Show();
        try
        {
            var dialog = Wizard(settings).CreateWindow(owner);
            var result = dialog.Ask(owner);
            Dispatcher.UIThread.RunJobs();
            Press(dialog, "Start_api");
            Assert.Equal("Studio", Find<TextBox>(dialog, "ImageServiceName").Text);
            Assert.True(string.IsNullOrEmpty(Find<TextBox>(dialog, "ImageServiceKey").Text));
            Find<TextBox>(dialog, "ImageServiceKey").Text = "test-secret";
            Dispatcher.UIThread.RunJobs();
            Press(dialog, "Next");
            Press(dialog, "Next");
            Press(dialog, "Finish");
            Assert.True(await result.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal(2, settings.ImageApiCatalogs[scope].Count);
            Assert.Contains("detail", settings.ImageApiUpscalers[scope]);
            Assert.Equal("detail", settings.ImageOperationApiModels[AiTaskKind.Upscale]);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task Api_is_blank_until_configured_and_only_applied_after_review()
    {
        Assert.False(Settings.Persist);
        var settings = new Settings();
        var owner = new Window();
        owner.Show();
        try
        {
            var dialog = Wizard(settings).CreateWindow(owner);
            var result = dialog.Ask(owner);
            Dispatcher.UIThread.RunJobs();
            Press(dialog, "Start_api");
            Assert.True(string.IsNullOrEmpty(Find<TextBox>(dialog, "ImageServiceKey").Text));
            Find<ToggleButton>(dialog, "ImageServiceAdvanced").IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(Find<ToggleSwitch>(dialog, "EnablePromptApi").IsChecked);
            Press(dialog, "Next");
            Find<TextBox>(dialog, "ImageServiceName").Text = "Studio";
            Find<TextBox>(dialog, "ImageServiceUrl").Text = "http://127.0.0.1:1/v1";
            Find<TextBox>(dialog, "ImageServiceKey").Text = "test-secret";
            Find<ToggleSwitch>(dialog, "EnablePromptApi").IsChecked = true;
            Find<TextBox>(dialog, "PromptModelId").Text = "text-id";
            Press(dialog, "AddById");
            Find<TextBox>(dialog, "ApiAlias").Text = "Test";
            Find<TextBox>(dialog, "ApiId").Text = "image-id";
            Press(dialog, "AddModel");
            Press(dialog, "Next");
            Press(dialog, "Next");
            Assert.Empty(settings.ImageGenerationApiUrl);
            Press(dialog, "Finish");
            Assert.True(await result.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal("Test", ImageOperationModels.ApiCatalog(settings)["image-id"]);
            Assert.Equal("image-id", settings.ImageOperationApiModels[AiTaskKind.ImageEdit]);
            Assert.Equal(ImageGenerationRoute.DirectApi, settings.ImageRouteFor(AiTaskKind.GenerateImage));
            Assert.Equal(ImageGenerationRoute.BuiltIn, settings.ImageRouteFor(AiTaskKind.ObjectSelection));
            Assert.Equal("text-id", settings.EnhancerApiModel);
            Assert.Equal(settings.ImageGenerationApiUrl, settings.EnhancerApiUrl);
            Assert.DoesNotContain("test-secret", JsonSerializer.Serialize(settings));
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public void ReviewShowsThatOptionalRuntimeAddsToDiskEstimate()
    {
        var language = Locale.Language;
        Locale.Language = "en";
        var dialog = Wizard(new Settings()).CreateWindow();
        dialog.Show();
        try
        {
            Press(dialog, "Start_none");
            Press(dialog, "LocalDetail");
            Find<ToggleButton>(dialog, "PackageDetails").IsChecked = true;
            Assert.True(Find<StackPanel>(dialog, "MoGeWeightTerms").IsEffectivelyVisible);
            Press(dialog, "Next");
            Find<ToggleButton>(dialog, "PackageDetails").IsChecked = true;
            Assert.True(Find<StackPanel>(dialog, "MoGeWeightTerms").IsEffectivelyVisible);
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text?.Contains("outside this estimate") == true);
        }
        finally { dialog.Close(); Locale.Language = language; }
    }

    [AvaloniaFact]
    public void Setup_shows_moge_weight_terms_when_choosing_and_reviewing_download()
    {
        var dialog = Wizard(new Settings()).CreateWindow();
        dialog.Show();
        try
        {
            Press(dialog, "Start_none");
            Press(dialog, "LocalDetail");
            Find<ToggleButton>(dialog, "PackageDetails").IsChecked = true;
            var terms = Find<StackPanel>(dialog, "MoGeWeightTerms");
            Assert.Contains(terms.GetVisualDescendants().OfType<Button>(),
                link => ToolTip.GetTip(link)?.ToString()?.Contains("/microsoft/moge-3-vitl") == true);
            Press(dialog, "Next");
            Assert.True(Find<StackPanel>(dialog, "MoGeWeightTerms").IsVisible);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public void Package_switch_keeps_core_tools_and_cancelling_leaves_profile_untouched()
    {
        var settings = new Settings();
        var wizard = Wizard(settings);
        var dialog = wizard.CreateWindow();
        dialog.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Press(dialog, "Start_none");
            Assert.Contains(wizard.SelectedGroups, g => g.Name == "Metric3Dv2 ViT-Small");
            Assert.Contains(wizard.SelectedGroups, g => g.Name == "MoGe-2 ViT-S");
            Press(dialog, "LocalDetail");
            Assert.Contains(wizard.SelectedGroups, g => g.Name == "Marigold v1.1 INT8");
            Assert.Contains(wizard.SelectedGroups, g => g.Name == "MoGe-3 ViT-L FP16");
            Assert.DoesNotContain(wizard.SelectedGroups, g => g.Name.StartsWith("Metric3D"));
            Assert.Contains(wizard.SelectedGroups, g => g.Name == "4x NMKD Siax 200k");
            Assert.Contains(wizard.SelectedGroups, g => g.Name == "MobileSAM INT8");
            Assert.Contains(wizard.SelectedGroups, g => g.Name == "ViTMatte Small D646");
            Assert.Contains(wizard.SelectedGroups, g => g.Name == "BiRefNet V1 Lite Matting");
            Assert.Contains(wizard.SelectedGroups, g => g.Name == "BiRefNet V2 Lite DIS5K FP16");
            Assert.Empty(wizard.RemovalPlan());
            Press(dialog, "Back");
            Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<Button>(), b => b.Name == "Skip");
            Assert.False(SettingsTransfer.IsBusy);
        }
        finally { dialog.Close(); }
        Assert.Empty(settings.ImageOperationRoutes);
    }
}
