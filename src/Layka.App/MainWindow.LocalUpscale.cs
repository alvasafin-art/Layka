using Avalonia.Controls;
using Layka.App.Dialogs;
using Layka.Editing;
using Layka.Model;
using Layka.Rendering;
using Layka.Vision;
using SkiaSharp;

namespace Layka.App;

public sealed partial class MainWindow
{
    private bool localUpscaleBusy;
    private TaskCompletionSource<int>? upscaleChoice;

    private void BuildUpscaleProperties(StackPanel body, TaskCompletionSource<int> choice)
    {
        body.Children.Add(ScenePair(SceneButton("×2", () => choice.TrySetResult(2), "Upscale2"),
            SceneButton("×4", () => choice.TrySetResult(4), "Upscale4")));
        var cancel = SceneButton("Cancel", () => choice.TrySetResult(0), "UpscaleCancel");
        cancel.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        body.Children.Add(cancel);
    }

    internal async Task UpscaleLocal(Layer? target, int factor = 0)
    {
        if (localUpscaleBusy || session is not { } editor || IsDragging || editor.IsInteracting) return;
        localUpscaleBusy = true;
        SKBitmap? result = null;
        try
        {
            var current = CaptureLocalModelTarget(editor);
            var scale = factor;
            if (scale == 0)
            {
                var choice = upscaleChoice = new(TaskCreationOptions.RunContinuationsAsynchronously);
                if (settings.CanvasOnly) SetCanvasOnly(false);
                var section = dock.Section("Properties");
                dock.SetVisible(section, true);
                dock.Activate(section);
                RebuildPropertyContent();
                scale = await choice.Task;
                upscaleChoice = null;
                RebuildPropertyContent();
            }
            if (scale is not (2 or 4) || !current()) return;
            if (target != null && (!editor.CanUpscaleLayer(target) || target != editor.ActiveLayer)) return;
            if (!await EnsureBuiltInModels([SiaxUpscaler.Model]) || !current()) return;
            var bitmap = target?.Pixels ?? editor.Composite();
            using var source = Pixels.ConvertWorking(bitmap, Pixels.DepthOf(bitmap), Pixels.ProfileOf(bitmap));
            using var cancel = new CancellationTokenSource();
            using var complete = new CancellationTokenSource();
            var bar = new ProgressBar { Name = "UpscaleProgress", IsIndeterminate = true, Maximum = 1 };
            var status = Ui.Label(Locale.T("Loading model"));
            status.Name = "UpscaleStatus";
            var report = new Progress<double>(fraction =>
            {
                bar.IsIndeterminate = false;
                bar.Value = fraction;
                status.Text = $"{fraction:P0}";
            });
            var shown = ShowPropertiesEditor("Upscale", Ui.Column(8, status, bar), dismiss: cancel.Cancel,
                cancelOnly: true, completionToken: complete.Token);
            try
            {
                using var worker = SiaxUpscaler.UsesSharedIntelGpu ? new SiaxWorker() : null;
                result = await Task.Run(() => SiaxUpscaler.Run(source, scale, cancel.Token, report,
                    worker == null ? null : worker.Run), cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
            }
            finally { complete.Cancel(); await shown; }
            if (!current()) return;
            if (target == null)
            {
                var document = new Document(result.Width, result.Height) { Depth = editor.Document.Depth, Profile = editor.Document.Profile,
                    Resolution = editor.Document.Resolution };
                var enlarged = new EditorSession(document) { SuggestedName = editor.Title + " · " + scale + "×" };
                enlarged.AddImageLayer(editor.Title, result, fit: false);
                result = null;
                AddSession(enlarged);
            }
            else if (target == editor.ActiveLayer && editor.CanUpscaleLayer(target))
            {
                editor.ApplyUpscaledLayer(target, result, scale);
                result = null;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { ShowProblem(error.Message); }
        finally { result?.Dispose(); localUpscaleBusy = false; }
    }
}
