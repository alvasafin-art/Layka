using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Layka.App.Dialogs;
using Layka.Editing;
using Layka.IO;
using Layka.Model;
using Layka.Painting;

namespace Layka.App;

public sealed partial class MainWindow
{
    private async Task EditBrush(EditorSession target)
    {
        var studio = new BrushStudio(target, canvas.TabletPressure);
        var eraser = target.Tool == Tool.Eraser;
        var index = eraser ? settings.EraserIndex : settings.BrushIndex;
        var saved = eraser ? settings.EraserPresets : settings.BrushPresets;
        studio.AddSecondaryAction("Export brush…", () => _ = ExportBrushes(studio,
            [index.ExportCurrent(target, Locale.T("My brush"), studio.Result)], false));
        if (saved.Count != 0)
            studio.AddSecondaryAction("Export set…", () => _ = ExportBrushes(studio,
                saved.Select(b => index.ExportSaved(b.Key, b.Value)).ToArray(), true));
        studio.ValidateAcceptAsync = async () =>
        {
            try
            {
                await Task.Run(() => BrushResources.Store([studio.Result]));
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await Prompts.Alert(studio, "Brush studio", e.Message);
                return false;
            }
        };
        if (!await studio.Ask(this) || session != target || (target.Tool == Tool.Eraser) != eraser) return;
        target.Brush = studio.Result;
        canvas.TabletPressure = settings.TabletPressure = studio.Calibration;
        RememberToolSettings();
        refreshOptions?.Invoke();
        canvas.InvalidateBrushCursor();
    }

    private static async Task ExportBrushes(Window owner, IReadOnlyList<BrushPreset> presets, bool set)
    {
        var ext = set ? "lkbrushset" : "lkbrush";
        try
        {
            var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Locale.T(set ? "Export set…" : "Export brush…"), DefaultExtension = ext,
                SuggestedFileName = (set ? "Brushes." : "Brush.") + ext,
                FileTypeChoices = [new FilePickerFileType("Layka") { Patterns = ["*." + ext] }]
            });
            if (file?.TryGetLocalPath() is not { } path) return;
            await Task.Run(() =>
            {
                var temp = path + "." + Guid.NewGuid().ToString("N");
                try
                {
                    using (var output = File.Create(temp)) BrushFile.Write(output, presets);
                    File.Move(temp, path, true);
                }
                finally { File.Delete(temp); }
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (owner.IsVisible) await Prompts.Alert(owner, "Brush studio", e.Message);
        }
    }

    private async Task ImportBrushes(EditorSession target)
    {
        var tool = target.Tool;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Locale.T("Import brushes"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Layka / Photoshop") { Patterns = ["*.lkbrush", "*.lkbrushset", "*.abr"] }]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
            var abr = Path.GetExtension(path).Equals(".abr", StringComparison.OrdinalIgnoreCase);
            var result = await Task.Run(() =>
            {
                using var input = File.OpenRead(path);
                if (input.Length > DocumentLimits.MaxBrushFileBytes) throw new InvalidDataException();
                if (!abr) return new AbrResult(BrushFile.Read(input), 0, 0);
                var bytes = new byte[input.Length];
                input.ReadExactly(bytes);
                return AbrImport.Read(bytes);
            });
            if (session != target || target.Tool != tool) return;
            var presets = tool == Tool.Eraser ? settings.EraserPresets : settings.BrushPresets;
            var names = new HashSet<string>(presets.Keys, StringComparer.OrdinalIgnoreCase);
            var add = new List<BrushPreset>();
            var list = Ui.Column(4);
            foreach (var item in result.Brushes)
            {
                var name = item.Name;
                for (int copy = 2; !names.Add(name); copy++)
                    name = $"{item.Name[..Math.Min(90, item.Name.Length)]} ({copy})";
                add.Add(item with { Name = name });
                if (list.Children.Count < 40)
                {
                    var label = Ui.Label(name);
                    label.MaxWidth = 260;
                    label.TextTrimming = TextTrimming.CharacterEllipsis;
                    var status = !abr ? "Layka" : result.StaticTips?.Contains(add.Count - 1) == true ? Locale.T("Static tip") :
                        add.Count > result.Brushes.Count - result.TipsOnly ? Locale.T("Tip only") : Locale.T("Basic settings");
                    list.Children.Add(Controls.PaintLayout.Columns("40,*,Auto", 8, new TipSample(item.Settings, 36), label,
                        Ui.Label(status, Palette.Secondary, 12)));
                }
            }
            var content = Ui.Column(10, Ui.Label($"{Locale.T("Brushes")} · {add.Count}"),
                new ScrollViewer { Content = list, MaxHeight = 300 });
            content.Width = 430;
            if (add.Count > 40) content.Children.Add(Ui.Label(Locale.T("Preview shows the first 40 brushes."), Palette.Secondary, 12));
            if (abr)
            {
                var textures = result.Brushes.Count(b => b.Settings.Grain != null);
                var dual = result.Brushes.Count(b => b.Settings.Secondary != null);
                content.Children.Add(Ui.Label($"{Locale.T("Grain")} · {textures}     {Locale.T("Dual tip")} · {dual}", Palette.Secondary, 12));
                if (result.StaticTips is { Count: > 0 } approximated)
                    content.Children.Add(Ui.Label($"{Locale.T("Static tip")} · {approximated.Count}", Palette.Secondary, 12));
                var message = Ui.Label(Locale.T("ABR conversion is approximate. Some dynamics, blending modes and bristle physics may differ."), Palette.Secondary, 12);
                message.TextWrapping = TextWrapping.Wrap;
                content.Children.Add(message);
                if (result.Skipped > 0) content.Children.Add(Ui.Label($"{Locale.T("Skipped")} · {result.Skipped}"));
            }
            var dialog = new DialogWindow("Import brushes", content, "Import");
            if (!await dialog.Ask(this)) return;
            await Task.Run(() => BrushResources.Store(add.Select(item => item.Settings)));
            if (session != target || target.Tool != tool) return;
            var index = tool == Tool.Eraser ? settings.EraserIndex : settings.BrushIndex;
            var collection = Path.GetFileNameWithoutExtension(path);
            foreach (var preset in add)
            {
                if (!presets.TryAdd(preset.Name, preset.Settings)) continue;
                index.Import(preset);
                if (add.Count > 1) index.Collections[BrushLibraryIndex.Key(preset.Name, true)] = collection;
            }
            target.Brush = index.Select(target, add[0], true);
            RememberToolSettings();
            RebuildOptions();
            canvas.InvalidateBrushCursor();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException
            or System.Text.Json.JsonException or ArgumentException)
        {
            if (IsVisible) await Prompts.Alert(this, "Import brushes", "Unable to read this brush set. Check the format and file size.");
        }
    }
}
