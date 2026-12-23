using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Layka.AI;
using Layka.Editing;
using Layka.Model;
using Layka.Rendering;
using SkiaSharp;

namespace Layka.App.Onboarding;

/// <summary>Only the course can create a lesson. A filename, project tag or prompt cannot
/// opt a normal document into replay. The association lives exactly as long as its tab.</summary>
internal sealed class LessonSession
{
    private static readonly ConditionalWeakTable<EditorSession, LessonSession> Lessons = new();
    private readonly long initialState;
    private readonly Guid? source;
    private readonly string? prompt;
    private readonly SKBitmap? result;
    private readonly SKBitmap? cutout;

    private LessonSession(EditorSession editor, string? prompt = null, SKBitmap? result = null, SKBitmap? cutout = null)
    {
        initialState = editor.History.CurrentId;
        source = editor.Document.ActiveLayerId;
        this.prompt = prompt;
        this.result = result;
        this.cutout = cutout;
    }

    // The caller supplies a fresh template and, optionally, one predecoded full-frame edit.
    // Session registration precedes AddSession and is never disabled by undo or missing data.
    internal static EditorSession Create(Document template, string? prompt = null, SKBitmap? result = null)
    {
        var editor = new EditorSession(template);
        Lessons.Add(editor, new LessonSession(editor, prompt, result));
        return editor;
    }

    internal static EditorSession BackgroundRemoval(SKBitmap photo, SKBitmap? cutout, string layerName)
    {
        var template = new Document(photo.Width, photo.Height);
        var layer = Layer.Raster(layerName, photo);
        template.Layers.Add(layer);
        template.SetActive(layer.Id);
        var editor = new EditorSession(template);
        Lessons.Add(editor, new LessonSession(editor, cutout: cutout));
        return editor;
    }

    private long? cutoutState;
    internal bool CutoutApplied(EditorSession editor) => cutoutState == editor.History.CurrentId;

    internal bool RemoveBackground(EditorSession editor)
    {
        if (cutout == null || cutout.Handle == IntPtr.Zero || !Find(editor, out var owner) || owner != this ||
            !IsOriginal(editor) || !editor.ApplyBackgroundRemoval(cutout)) return false;
        cutoutState = editor.History.CurrentId;
        return true;
    }

    private bool IsOriginal(EditorSession editor) =>
        !editor.IsInteracting && editor.History.CurrentId == initialState &&
        editor.Document.ActiveLayerId == source && editor.Selection == null &&
        editor.Document.PromptRegions.Count == 0 && editor.ActiveArtboard == null;

    internal static bool Find([NotNullWhen(true)] EditorSession? editor, [NotNullWhen(true)] out LessonSession? lesson)
    {
        lesson = null;
        return editor != null && Lessons.TryGetValue(editor, out lesson);
    }

    internal const string Unavailable = "This action has no offline example. Reopen the lesson or skip this step.";
    internal const string WrongInput = "Restore the lesson image and prompt to try this example.";

    internal AiTaskAvailability Availability(EditorSession editor, AiTaskKind task)
    {
        if (task != AiTaskKind.ImageEdit || string.IsNullOrWhiteSpace(prompt) || result == null ||
            result.Handle == IntPtr.Zero || result.ColorType != SKColorType.Rgba8888 || result.Width != editor.Document.Width ||
            result.Height != editor.Document.Height)
            return new(task, false, Unavailable);
        if (!IsOriginal(editor))
            return new(task, false, WrongInput);
        return new(task, true, null);
    }

    internal string? Replay(EditorSession editor, AiTaskKind task, string text, int variants, int references)
    {
        if (!Find(editor, out var owner) || owner != this) return Unavailable;
        if (Availability(editor, task).Reason is { } reason) return reason;
        if (variants != 1 || references != 0 || !string.Equals(prompt, text.Trim(), StringComparison.Ordinal))
            return WrongInput;
        editor.InsertAiOutput(task, [new AiOutput(Locale.T("Lesson result"), Pixels.Clone(result!))], group: true);
        return null;
    }
}
