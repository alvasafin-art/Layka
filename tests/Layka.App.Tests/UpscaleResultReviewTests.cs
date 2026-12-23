using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Layka.Editing;
using SkiaSharp;

namespace Layka.App.Tests;

public sealed class UpscaleResultReviewTests
{
    [AvaloniaTheory]
    [InlineData("open", "ru", EditorTheme.LightNeutral, 820)]
    [InlineData("discard", "en", EditorTheme.Classic, 1140)]
    [InlineData("cancel", "en", EditorTheme.LightNeutral, 820)]
    [InlineData("save", "ru", EditorTheme.Classic, 1140)]
    [InlineData("cancel picker", "en", EditorTheme.Classic, 820)]
    public async Task Unapplied_result_can_be_kept_only_by_an_explicit_choice(string action, string language,
        EditorTheme theme, int width)
    {
        var app = (App)Application.Current!;
        var previousTheme = app.CurrentTheme;
        var previousLanguage = Locale.Language;
        Locale.Language = language;
        var window = new MainWindow { Width = width, Height = 720 };
        window.Settings.Theme = theme;
        app.ApplyTheme(theme);
        var original = EditorSession.NewCanvas(49, 33, SKColors.White);
        var revision = original.Revision;
        var history = original.History.CurrentId;
        using var token = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        token.CancelAfter(TimeSpan.FromSeconds(12));
        var directory = Directory.CreateTempSubdirectory("layka-upscale-review-");
        var path = Path.Combine(directory.FullName, "result.png");
        using var image = new SKBitmap(97, 66);
        image.Erase(SKColors.Transparent);
        image.SetPixel(13, 9, SKColors.OrangeRed);
        int picked = 0;
        try
        {
            window.Show();
            window.AddSession(original);
            var reason = string.Format(Locale.T("The upscaler returned {0} × {1} px. The requested size was {2} × {3} px."), 97, 66, 98, 66);
            var review = window.OfferUnappliedAiResult(image, reason, options =>
            {
                picked++;
                Assert.Equal("png", options.DefaultExtension);
                return Task.FromResult(action == "save" ? path : null);
            }, token.Token);
            var dialog = Assert.Single(window.OwnedWindows);
            Assert.Equal(language == "ru" ? "Открыть результат ИИ" : "Open AI result", dialog.Title);
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains(reason) == true);
            if (action is "open" or "discard") Assert.True(Screenshots.Save(dialog, $"api-upscale-review-final-{language}-{theme}-{width}"));
            Assert.False(File.Exists(path));
            switch (action)
            {
                case "open": dialog.Close(true); break;
                case "discard": dialog.Close(false); break;
                case "cancel": token.Cancel(); break;
                default:
                    var save = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button =>
                        Equals(button.Content, Locale.T("Save PNG…")));
                    save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (action == "cancel picker")
                    {
                        while ((window.OwnedWindows.Count == 0 || window.OwnedWindows.Contains(dialog)) && !review.IsCompleted)
                            await Task.Delay(15, token.Token);
                        Assert.Single(window.OwnedWindows).Close(true);
                    }
                    break;
            }
            await review.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            image.Dispose();
            Assert.Equal(revision, original.Revision);
            Assert.Equal(history, original.History.CurrentId);
            Assert.Equal((49, 33), (original.Document.Width, original.Document.Height));
            Assert.Equal(action is "save" or "cancel picker" ? 1 : 0, picked);
            if (action is "open" or "cancel picker")
            {
                var result = Assert.Single(window.Sessions, item => !ReferenceEquals(item, original));
                Assert.Equal((97, 66), (result.Document.Width, result.Document.Height));
                Assert.True(result.IsModified);
                AssertAlpha(result.ActiveLayer!.Pixels!);
            }
            else Assert.Same(original, Assert.Single(window.Sessions));

            if (action == "save")
            {
                using var saved = SKBitmap.Decode(path);
                Assert.Equal((97, 66), (saved.Width, saved.Height));
                AssertAlpha(saved);
            }
            else Assert.False(File.Exists(path));
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close(false);
            foreach (var item in window.Sessions) item.MarkEmbeddedSaved();
            window.Close();
            Locale.Language = previousLanguage;
            app.ApplyTheme(previousTheme);
            File.Delete(path);
            directory.Delete();
        }

        static void AssertAlpha(SKBitmap pixels)
        {
            Assert.Equal(SKColors.OrangeRed, pixels.GetPixel(13, 9));
            Assert.Equal(0, pixels.GetPixel(12, 9).Alpha);
        }
    }
}
