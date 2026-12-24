using Avalonia;
using Layka.Editing;
using Layka.Model;

namespace Layka.App.Controls;

public sealed partial class CanvasView
{
    private Guid? contextLayerId;

    internal bool CanOpenEditorContext => session != null && !FilterWorkspaceActive && drag == Drag.None && !spaceDown &&
        (session.IsEditingText || session.FreeTransform != null || !session.IsInteracting) && !session.IsPreviewing &&
        session.WarpEdit == null && session.ColorRange == null && !HasCrop && penDraft.Count == 0 &&
        mockup == null && depthDraft == null && cameraPose == null && geometryHarmonize == null && sceneModelDraft == null;

    internal bool PreferTransformContext(Point? position) =>
        session?.Tool == Tool.Move && ShowTransformControls && CurrentFrame() is { } frame &&
        (position is { } point
            ? HitFrame(frame, point, allowRotate: true) is var handle && handle != TransformHandle.None &&
                (transformSelection != null || handle != TransformHandle.Move)
            : transformSelection != null);

    internal bool IsCanvasPoint(Point point)
    {
        if (session == null || point.X < RulerInset || point.Y < RulerInset) return false;
        var p = ToDocument(point);
        return p.X >= 0 && p.Y >= 0 && p.X < session.Document.Width && p.Y < session.Document.Height;
    }

    internal bool IsRulerPoint(Point point) => point.X < RulerInset || point.Y < RulerInset;

    internal Layer? ContextLayer(Point? point) => point is { } p && IsCanvasPoint(p)
        ? MoveLayerAt(ToDocument(p), pickChild: false)
        : session?.ActiveLayer;

    internal List<Layer> LayersUnderPointer(Point point)
    {
        var stack = new List<Layer>();
        if (session != null && IsCanvasPoint(point))
            PickLayer(session.Document.Layers, ToDocument(point), (float)zoom, true, [], null, 0, stack);
        return stack;
    }

    internal void PreviewContextLayer(Layer? layer)
    {
        var id = layer?.Id;
        if (contextLayerId == id) return;
        contextLayerId = id;
        InvalidateCanvas();
    }
}
