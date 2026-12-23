using Layka.App.Dialogs;
using Layka.Editing;
using Layka.Vision;

namespace Layka.App;

public sealed partial class MainWindow
{
    private Func<bool> CaptureLocalModelTarget(EditorSession editor)
    {
        var revision = editor.Revision;
        var artboard = editor.ActiveArtboard?.Id;
        var layer = editor.ActiveLayer?.Id;
        var selection = editor.Selection;
        return () => session == editor && editor.Revision == revision && editor.ActiveArtboard?.Id == artboard &&
            editor.ActiveLayer?.Id == layer && ReferenceEquals(editor.Selection, selection) && !editor.IsInteracting && !IsDragging;
    }

    internal Task<bool> EnsureBuiltInModels(IReadOnlyList<OnnxModel> models) => EnsureBuiltInModels(this, models);

    internal static async Task<bool> EnsureBuiltInModels(Avalonia.Controls.Window owner, IReadOnlyList<OnnxModel> models)
    {
        if (owner is MainWindow { ActiveTutorial: { } lesson })
        {
            lesson.Feedback = Locale.T(Onboarding.LessonSession.Unavailable);
            return false;
        }
        var missing = await Task.Run(() => models.Where(model => !model.Verify()).DistinctBy(model => model.Sha256).ToArray());
        if (missing.Length == 0) return true;

        var total = missing.Sum(model => model.Bytes);
        var description = string.Format(Locale.T("Download {0} ({1:0.0} MB) to run this operation on this device."),
            string.Join(", ", missing.Select(model => model.Name)), total / 1_000_000d);
        if (!owner.IsVisible || !await Prompts.Confirm(owner, "Install built-in model", description, "Download")) return false;
        while (owner.IsVisible)
        {
            try
            {
                return await ProgressWindow.Run(owner, Locale.T("Downloading model…"), async (cancel, status) =>
                {
                    long complete = 0;
                    foreach (var model in missing)
                    {
                        var previous = complete;
                        var bytes = new Progress<long>(count =>
                        {
                            if (!cancel.IsCancellationRequested)
                                status.Report(model.Name + " · " + string.Format(Locale.T("{0:0.0} / {1:0.0} MB"),
                                    (previous + count) / 1_000_000d, total / 1_000_000d));
                        });
                        try { await Task.Run(() => LocalModelStore.DownloadAsync(model, bytes, cancel), cancel); }
                        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                        { throw new IOException(Locale.T("Model download timed out.")); }
                        cancel.ThrowIfCancellationRequested();
                        File.Delete(BuiltInModels.RemovalMarker(model));
                        complete += model.Bytes;
                    }
                    return true;
                });
            }
            catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException or InvalidDataException)
            {
                if (!await Prompts.Confirm(owner, "Model download failed", error.Message, "Retry")) return false;
            }
        }
        return false;
    }

    private async Task OpenBuiltInModel(OnnxModel model)
    {
        await ShowAiSettings(1, field: "builtin:" + model.Id);
    }

    private OnnxModel SelectedGeometryWeight => MockupDepthAnalyzer.SelectedVersion == MoGeVersion.MoGe3
        ? MoGeDepth.MoGe3LocalModel : MoGeDepth.LocalModel;
}
