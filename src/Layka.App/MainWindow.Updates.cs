using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Media;
using System.Net.Http;
using System.Text.Json;
using Layka.App.Dialogs;

namespace Layka.App;

/// <summary>
/// Checks release metadata and offers a deliberate download and restart on packaged Windows installations.
/// </summary>
public sealed partial class MainWindow
{
    private DeltaUpdates? deltaUpdates;
    private Velopack.VelopackAsset? preparedUpdate;
    private bool downloadingUpdate, restartForUpdate;
    private readonly CancellationTokenSource updateLifetime = new();
    private UpdateCheck NewUpdateCheck() => new((IReleaseSource?)deltaUpdates ?? new GitHubReleaseSource(), settings);

    private async Task ShowReleaseNotes()
    {
        if (pendingUpdateVersion is not { } version) return;
        var url = pendingUpdateUrl ?? AppInfo.ReleasesUrl;
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Text = Locale.T("Loading release notes…") };
        var link = Ui.TextButton("Open Releases", () => UpdateNotice.OpenInBrowser(url));
        Grid.SetRow(link, 1);
        var dialog = new StudioWindow
        {
            Title = $"{Locale.T("What's new")} · Layka {version}", Width = 580, Height = 440,
            MinWidth = 320, MinHeight = 220, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Grid { Margin = new(20), RowDefinitions = new("*,Auto"), RowSpacing = 16,
                Children = { new ScrollViewer { Content = text }, link } }
        };
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
        var token = lifetime.Token;
        dialog.Closed += (_, _) => lifetime.Cancel();
        var closed = dialog.ShowDialog(this);
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 2_000_000 };
            var endpoint = $"https://api.github.com/repos/{AppInfo.GitHubRepository}/releases/tags/v{version}";
            using var response = await GitHubReleaseSource.ReadReleaseResponse(client, endpoint, token);
            using var release = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            if (!release.RootElement.TryGetProperty("body", out var body) || string.IsNullOrWhiteSpace(body.GetString()))
                throw new InvalidDataException();
            text.Text = body.GetString();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or
                                    ReleaseRateLimitedException or InvalidDataException or InvalidOperationException)
        {
            text.Text = Locale.T("Could not load release notes.");
        }
        await closed;
    }

    private void ConfigureUpdates()
    {
        if (!Settings.Persist) return; // Transient/headless windows do not make background network requests.
        deltaUpdates = DeltaUpdates.ForInstallation();
        Closed += (_, _) => updateLifetime.Cancel();
        updateNotice.OpenReleasePage += () => _ = ShowReleaseNotes();
        updateNotice.Install += () => _ = InstallUpdate();
        updateNotice.Skip += () =>
        {
            deltaUpdates?.CancelOfflineRetry();
            settings.SkippedVersion = pendingUpdateVersion?.ToString();
            settings.Save();
        };

        // A staged package is ready to install even while the computer is offline.
        if (deltaUpdates?.UpdatePendingRestart is { } staged
            && ReleaseVersion.TryParse(staged.Version.ToString(), out var version)
            && settings.SkippedVersion != version.ToString())
            OfferUpdate(new UpdateResult(UpdateOutcome.Available, version, AppInfo.ReleasesUrl + "/tag/v" + version));

        Opened += (_, _) => Dispatcher.UIThread.Post(() => _ = CheckForUpdatesAtStartup(), DispatcherPriority.Background);
    }

    private async Task CheckForUpdatesAtStartup()
    {
        var result = await NewUpdateCheck().Run(manual: false, updateLifetime.Token);
        if (result.ShouldNotify && !updateLifetime.IsCancellationRequested) OfferUpdate(result);
    }

    private ReleaseVersion? pendingUpdateVersion;
    private string? pendingUpdateUrl;

    private void OfferUpdate(UpdateResult result)
    {
        if (downloadingUpdate) return;
        pendingUpdateVersion = result.Version;
        pendingUpdateUrl = result.Url;
        preparedUpdate = deltaUpdates?.UpdatePendingRestart;
        if (preparedUpdate?.Version.ToString() != result.Version.ToString()) preparedUpdate = null;
        updateNotice.Show(result.Version, deltaUpdates != null);
        if (preparedUpdate != null)
        {
            if (preparedUpdate.Version.ToString() == Program.FailedUpdateVersion) updateNotice.ShowApplyFailure(result.Version);
            else updateNotice.SetAction("Restart to update", true);
        }
    }

    private async Task InstallUpdate()
    {
        if (deltaUpdates == null || pendingUpdateVersion == null || downloadingUpdate) return;
        if (preparedUpdate != null)
        {
            restartForUpdate = true;
            Close(); // OnClosing commits edits and handles the normal Save / Discard / Cancel flow.
            return;
        }
        downloadingUpdate = true;
        updateNotice.SetAction("Preparing…", false);
        var progress = new Progress<int>(percent =>
        {
            if (downloadingUpdate) updateNotice.SetAction($"Updating {percent}%", false);
        });
        try
        {
            preparedUpdate = await deltaUpdates.Prepare(pendingUpdateVersion.Value,
                ((IProgress<int>)progress).Report, updateLifetime.Token);
            updateNotice.SetAction("Restart to update", true);
        }
        catch (Exception ex)
        {
            updateNotice.SetAction("Retry update", true);
            if (!updateLifetime.IsCancellationRequested) await Prompts.Alert(this, "Update", ex.Message);
        }
        finally { downloadingUpdate = false; }
    }

    /// <summary>Help &gt; Check for Updates. Unlike the automatic check, this always reports what happened.</summary>
    private async Task CheckForUpdatesNow()
    {
        if (UpdateCheck.Channel == UpdateChannel.Managed)
        {
            await Prompts.Alert(this, "Check for Updates",
                $"Layka {AppInfo.Version} was installed through your package manager, which is where updates come from. " +
                "Use it to upgrade, rather than downloading a build that it does not know about.");
            return;
        }

        var result = await NewUpdateCheck().Run(manual: true, updateLifetime.Token);
        if (updateLifetime.IsCancellationRequested) return;
        switch (result.Outcome)
        {
            case UpdateOutcome.Available:
                OfferUpdate(result);
                break;
            case UpdateOutcome.RateLimited:
                var retry = result.RetryAfter!.Value.ToLocalTime();
                var message = string.Format(Locale.T("GitHub has temporarily limited update checks. Try again after {0:g}, or open the Releases page."), retry);
                if (await Prompts.Confirm(this, "Check for Updates", message, "Open Releases"))
                    UpdateNotice.OpenInBrowser(AppInfo.ReleasesUrl);
                break;
            case UpdateOutcome.Failed:
                // Someone who asked deserves an answer, even when the answer is that it did not work.
                await Prompts.Alert(this, "Check for Updates",
                    "Could not reach the release page to check for a newer version. Please try again later.");
                break;
            default:
                await Prompts.Alert(this, "Check for Updates", $"Layka {AppInfo.Version} is the latest version.");
                break;
        }
    }
}
