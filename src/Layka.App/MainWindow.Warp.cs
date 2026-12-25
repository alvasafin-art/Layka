using Layka.Editing;

namespace Layka.App;

public sealed partial class MainWindow
{
    public void StartWarp()
    {
        if (session?.CanWarp != true || IsDragging) return;
        SelectTool(Tool.Move);
        BeginManualEditing();
        canvas.StartWarp();
        RebuildOptions();
        UpdateStatus();
    }

    private bool CommitWarp(EditorSession target)
    {
        try
        {
            if (target.FreeTransform != null) target.CommitTransform();
            else target.CommitWarp();
            return true;
        }
        catch (Exception error) { ShowProblem(error.Message); return false; }
    }
}
