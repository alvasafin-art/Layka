using System.Runtime.CompilerServices;
using Layka.AI;
using Layka.Editing;
using SkiaSharp;

namespace Layka.App.AI;

public sealed partial class AiTaskService
{
    private sealed class DocumentOperation
    {
        internal AiOperationState? State;
        internal CancellationTokenSource? Cancellation;
        internal (DirectImageGenerator Generator, ImageApiRate Rate)? Charge;
    }

    private readonly ConditionalWeakTable<EditorSession, DocumentOperation> documentOperations = new();
    private readonly SemaphoreSlim operationSlot = new(1);
    private DocumentOperation? activeDocumentOperation;
    private AiOperationState? lastOperation;
    private (DirectImageGenerator Generator, ImageApiRate Rate)? lastCharge;

    public AiOperationState? Operation
    {
        get => lastOperation;
        private set
        {
            lastOperation = value;
            if (activeDocumentOperation != null) activeDocumentOperation.State = value;
        }
    }

    internal (DirectImageGenerator Generator, ImageApiRate Rate)? LastDirectImageCharge
    {
        get => lastCharge;
        private set
        {
            lastCharge = value;
            if (activeDocumentOperation != null) activeDocumentOperation.Charge = value;
        }
    }

    internal AiOperationState? OperationFor(EditorSession? document) =>
        document != null && documentOperations.TryGetValue(document, out var info) ? info.State : null;

    internal (DirectImageGenerator Generator, ImageApiRate Rate)? DirectChargeFor(EditorSession? document) =>
        document != null && documentOperations.TryGetValue(document, out var info) ? info.Charge : null;

    internal void SetOperationForTests(EditorSession document, AiOperationState? state)
    {
        documentOperations.GetOrCreateValue(document).State = state;
        StateChanged?.Invoke();
    }

    internal void Cancel(EditorSession? document)
    {
        if (document != null && documentOperations.TryGetValue(document, out var info))
            info.Cancellation?.Cancel();
    }

    private async Task<bool> RunQueuedAsync(EditorSession document, AiTaskRequest request, Func<bool>? available,
        Func<AiTaskRequest, CancellationToken, Task<bool>> run, CancellationToken token, bool localExample = false)
    {
        // Automation and repeat commands can bypass the toolbar. Never enqueue a lesson
        // for a real provider, even when the expected local result is unavailable.
        if (Onboarding.LessonSession.Find(document, out _) != localExample)
            throw new InvalidOperationException(Locale.T(Onboarding.LessonSession.Unavailable));
        var info = documentOperations.GetOrCreateValue(document);
        if (info.Cancellation != null) throw new InvalidOperationException("An AI operation is already queued for this document.");
        var revision = document.Revision;
        var layer = document.Document.ActiveLayerId;
        var selection = document.Selection;
        var artboard = document.ActiveArtboard?.Id;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        info.Cancellation = cancellation;
        var acquired = false;
        var references = new List<SKBitmap>();
        try
        {
            EnsureTargetAvailable(available, cancellation.Token);
            // Keep independent handles while the request waits. The tab can remove or replace
            // a reference thumbnail without releasing pixels that the queued request captured.
            request = request with
            {
                ReferenceImage = request.ReferenceImage == null ? null : Retain(request.ReferenceImage),
                ReferenceImages = request.ReferenceImages.Select(Retain).ToArray()
            };
            var slot = operationSlot.WaitAsync(cancellation.Token);
            if (!slot.IsCompleted)
            {
                info.State = new() { Status = AiOperationStatus.Queued, Stage = "Queued" };
                StateChanged?.Invoke();
            }
            await slot;
            acquired = true;
            EnsureTargetAvailable(available, cancellation.Token);
            if (document.Revision != revision || document.Document.ActiveLayerId != layer ||
                document.Selection != selection || document.ActiveArtboard?.Id != artboard)
                throw new InvalidOperationException("The document changed while the image request was in the queue.");
            activeDocumentOperation = info;
            LastDirectImageCharge = null;
            Operation = new() { Status = AiOperationStatus.Queued, Stage = "Preparing inputs" };
            var result = await run(request, cancellation.Token);
            return result;
        }
        catch (OperationCanceledException)
        {
            if (info.State is not { Status: AiOperationStatus.Cancelled, DirectCharge: not null })
                info.State = new() { Status = AiOperationStatus.Cancelled, Stage = "Cancelled" };
            if (ReferenceEquals(activeDocumentOperation, info)) Operation = info.State;
            throw;
        }
        catch (Exception error)
        {
            if (info.State?.Status != AiOperationStatus.Failed)
                info.State = new() { Status = AiOperationStatus.Failed, Stage = "Failed", Error = error.Message };
            if (ReferenceEquals(activeDocumentOperation, info)) Operation = info.State;
            throw;
        }
        finally
        {
            foreach (var reference in references) reference.Dispose();
            info.Cancellation = null;
            if (acquired)
            {
                activeDocumentOperation = null;
                operationSlot.Release();
            }
            StateChanged?.Invoke();
        }

        SKBitmap Retain(SKBitmap source)
        {
            var handle = new SKBitmap();
            references.Add(handle);
            if (!source.ExtractSubset(handle, source.Info.Rect))
                throw new InvalidOperationException("Unable to retain the reference image.");
            return handle;
        }
    }
}
