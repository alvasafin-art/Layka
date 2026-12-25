using Layka.Painting;
using SkiaSharp;

namespace Layka.Editing;

public sealed partial class EditorSession
{
    // The owner filters input immediately (including pressure, stabilizer and
    // cursor). Only one job can advance the private coverage of a stroke.
    // No worker reads controls, session state or a live layer bitmap.
    private readonly List<BrushSample> pendingSamples = [];
    private Task<SKRectI>? coverageJob;
    public bool BrushInputPending => coverageJob != null || pendingSamples.Count != 0;

    public void QueueBrushSamples(ReadOnlySpan<BrushSample> points, Action<Action> dispatch)
    {
        if (stroke is not { CanSweep: true } current || IsEditingComponent)
        {
            ContinueBrushSamples(points);
            return;
        }
        var idle = !BrushInputPending;
        foreach (var point in points)
        {
            if (!FilterInput(point)) continue;
            lastStrokeEnd = strokeInput.Current.Position;
            pendingSamples.Add(ToLayerSample(lastStrokeEnd.Value));
        }
        // Drain one input burst together. Cursor feedback above stays synchronous.
        if (idle && pendingSamples.Count > 0)
            dispatch(() =>
            {
                if (stroke == current && coverageJob == null && pendingSamples.Count > 0)
                    StartCoverage(current, dispatch);
            });
    }

    private void StartCoverage(BrushStroke current, Action<Action> dispatch)
    {
        var samples = pendingSamples.ToArray();
        pendingSamples.Clear();
        var job = coverageJob = Task.Run(() => current.CalculateCoverage(samples));
        _ = job.ContinueWith(_ => dispatch(() =>
        {
            // End, cancel and document switches retire the previous job.
            if (coverageJob != job) return;
            FinishCoverage(current);
            if (stroke == current && coverageJob == null && pendingSamples.Count > 0)
                StartCoverage(current, dispatch);
        }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void FinishCoverage(BrushStroke current)
    {
        var job = coverageJob!;
        coverageJob = null;
        var damage = job.GetAwaiter().GetResult();
        current.ApplyCoverage(damage);
        PublishStrokeDamage(current, damage);
    }

    // Commit and synchronous API calls are barriers. No future dispatcher
    // callback is needed to complete a job, even on immediate button-up.
    private void FlushBrushInput()
    {
        if (stroke is not { } current || !BrushInputPending) return;
        if (coverageJob != null) FinishCoverage(current);
        if (stroke != current || pendingSamples.Count == 0) return;
        var samples = pendingSamples.ToArray();
        pendingSamples.Clear();
        PublishStrokeDamage(current, current.AddPoints(samples));
    }
}
