using Avalonia.Controls;
using Layka.App.Controls;
using Layka.App.Dialogs;
using Layka.Editing;
using Avalonia;
using Avalonia.Media;
using Avalonia.Layout;
using Avalonia.Controls.Primitives;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Layka.Painting;

namespace Layka.App;

public sealed partial class MainWindow
{
    private Button BrushAdvanced(EditorSession target)
    {
        var flyout = new Flyout();
        var button = new Button
        {
            Name = "BrushDynamics", Flyout = flyout, MinHeight = 28, Padding = Palette.CapsuleTextPadding,
            Content = Ui.Row(7, Ui.Label(Locale.T("Advanced settings")), Ui.DropArrow())
        };
        flyout.Opening += (_, _) =>
        {
            var original = target.Brush;
            flyout.Closed += Persist;
            void Persist(object? sender, EventArgs args)
            {
                flyout.Closed -= Persist;
                if (target.Brush != original) RememberToolSettings();
            }
            var spacing = Ui.SliderField("Spacing", target.Brush.Spacing * 100, 1, 1000,
                v => target.Brush = target.Brush with { Spacing = v / 100 }, width: 260, reset: BrushSettings.DefaultPaintSpacing * 100);
            var smoothing = Ui.SliderField("Smoothing", target.Brush.Smoothing, 0, 100,
                v => target.Brush = target.Brush with { Smoothing = v }, width: 260);
            spacing.Width = smoothing.Width = double.NaN;
            spacing.HorizontalAlignment = smoothing.HorizontalAlignment = HorizontalAlignment.Stretch;
            flyout.Content = new StackPanel
            {
                Width = 260, Spacing = 6,
                Children =
                {
                    spacing, smoothing,
                    Ui.Combo(Enum.GetValues<BrushStabilizer>(), target.Brush.Stabilizer,
                        m => m == BrushStabilizer.Adaptive ? "Adaptive" : "Pulled string",
                        m => target.Brush = target.Brush with { Stabilizer = m }, 260),
                    Ui.Separator(false),
                    Ui.Label(Locale.T("Dynamics"), Palette.Secondary, 11),
                    Ui.Switch("Pressure size", target.Brush.PressureSize, v => target.Brush = target.Brush with { PressureSize = v }),
                    Ui.Switch("Pressure flow", target.Brush.PressureFlow, v => target.Brush = target.Brush with { PressureFlow = v }),
                    Ui.Switch("Full brush outline", target.Brush.FullCursor, v =>
                    {
                        target.Brush = target.Brush with { FullCursor = v };
                        canvas.InvalidateBrushCursor();
                    }),
                    Ui.TextButton("Brush studio…", () => { flyout.Hide(); _ = EditBrush(target); })
                }
            };
        };
        return button;
    }

    private sealed class TipSample : Control
    {
        private readonly int side;
        private BrushSettings brush;
        private Bitmap? bitmap;

        public TipSample(BrushSettings brush, int side)
        {
            this.side = side;
            this.brush = ForSample(brush);
            Width = Height = side;
            IsHitTestVisible = false;
        }

        public void Update(BrushSettings settings)
        {
            settings = ForSample(settings);
            if (brush == settings) return;
            brush = settings;
            ReleaseBitmap();
            InvalidateVisual();
        }

        private BrushSettings ForSample(BrushSettings settings) => settings with
        {
            Size = Math.Clamp(settings.Size, 1, side - 4),
            Scatter = 0, SizeJitter = 0, RotationJitter = 0
        };

        public override void Render(DrawingContext context)
        {
            if (bitmap == null)
            {
                using var preview = BrushStroke.RenderTip(brush, side);
                bitmap = Ui.ToAvaloniaBitmap(preview, side);
            }
            context.DrawImage(bitmap, new Rect(Bounds.Size));
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            ReleaseBitmap();
            base.OnDetachedFromVisualTree(e);
        }

        private void ReleaseBitmap()
        {
            bitmap?.Dispose();
            bitmap = null;
        }
    }

    private Button BrushLibrary(EditorSession target, out Action refresh)
    {
        bool eraser = target.Tool == Tool.Eraser;
        var custom = eraser ? settings.EraserPresets : settings.BrushPresets;
        var title = eraser ? "Eraser presets" : "Brush presets";
        var sample = new TipSample(target.Brush, 16);
        var flyout = new Flyout();
        var button = new Button
        {
            Name = "BrushPresetPicker", Flyout = flyout,
            Content = Ui.Row(7, sample, Ui.Label(Locale.T("Presets")), Ui.DropArrow())
        };
        Locale.Tip(button, title);
        Action? refreshOpen = null;
        var changed = false;
        void Refresh()
        {
            sample.Update(target.Brush);
            refreshOpen?.Invoke();
        }

        flyout.Opening += (_, _) =>
        {
            changed = false;
            var list = Ui.Column(4);
            var entries = new List<(BrushSettings Settings, Button Button, TextBlock Status)>();
            var preview = new TipSample(target.Brush, 60);
            var tipFields = Ui.Column(6);
            void UpdateTip(BrushSettings brush)
            {
                target.Brush = brush;
                changed = true;
                Refresh();
                canvas.InvalidateBrushCursor();
            }

            void BuildTipFields()
            {
                const double width = 177;
                var roundness = Ui.SliderField("Roundness", target.Brush.TipRoundness * 100, BrushSettings.MinRoundness * 100, 100,
                    v => UpdateTip(target.Brush with { Roundness = v / 100 }), width: width, reset: 100);
                roundness.Name = "BrushTipRoundness";
                if (ToolTip.GetTip(roundness) is Control sliderHelp)
                    Locale.Tip(roundness, Ui.Column(6, Ui.Label(Locale.T("100% is a circle. Lower values make an oval.")), sliderHelp));
                var angle = Ui.AngleField("Tip angle", target.Brush.TipAngle, -180, 180,
                    v => UpdateTip(target.Brush with { Angle = v }), width, Controls.AngleDialStyle.Line, reset: 0);
                angle.Name = "BrushTipAngle";
                tipFields.Children.Clear();
                tipFields.Children.Add(roundness);
                tipFields.Children.Add(angle);
            }

            void Entry(BrushPreset preset, bool saved)
            {
                var (entry, status) = BrushPresetRow(preset, saved);
                if (saved)
                {
                    var rename = new MenuItem { Header = Locale.T("Rename…") };
                    var delete = new MenuItem { Header = Locale.T("Delete…") };
                    rename.Click += async (_, _) =>
                    {
                        flyout.Hide();
                        var name = new TextBox { Text = preset.Name, Width = 250, MaxLength = 100 };
                        var error = Ui.Label("", Palette.Secondary, 12);
                        var dialog = new DialogWindow("Rename…", Ui.Column(6, name, error));
                        dialog.ValidateAccept = () =>
                        {
                            var value = name.Text?.Trim();
                            error.Text = string.IsNullOrEmpty(value) ? Locale.T("Enter a name") :
                                custom.Keys.Any(k => k != preset.Name && k.Equals(value, StringComparison.OrdinalIgnoreCase))
                                ? Locale.T("This name is already in use") : "";
                            return error.Text.Length == 0;
                        };
                        if (!await dialog.Ask(this)) return;
                        custom.Remove(preset.Name);
                        custom[name.Text!.Trim()] = preset.Settings;
                        settings.SaveInBackground();
                    };
                    delete.Click += async (_, _) =>
                    {
                        flyout.Hide();
                        if (!await Prompts.Confirm(this, "Delete preset?", preset.Name, "Delete")) return;
                        custom.Remove(preset.Name);
                        settings.SaveInBackground();
                    };
                    var menu = new ContextMenu { Items = { rename, delete } };
                    entry.ContextMenu = menu;
                }
                entry.Click += (_, _) =>
                {
                    target.Brush = preset.Settings.ForEditor();
                    BuildTipFields();
                    refreshOptions?.Invoke();
                    RememberToolSettings();
                    changed = false;
                    canvas.InvalidateBrushCursor();
                };
                entries.Add((preset.Settings, entry, status));
                list.Children.Add(entry);
            }

            var search = new TextBox { PlaceholderText = Locale.T("Find a brush"), MaxLength = 100 };
            var available = BrushPresets.All.Select(p => (Preset: p, Saved: false))
                .Concat(custom.OrderBy(p => p.Key, StringComparer.CurrentCultureIgnoreCase)
                    .Select(p => (new BrushPreset(p.Key, p.Value), true))).ToArray();
            void Populate(int offset = 0)
            {
                if (offset == 0) { entries.Clear(); list.Children.Clear(); }
                var matches = available.Where(p => (p.Item2 ? p.Item1.Name : Locale.T(p.Item1.Name))
                    .Contains(search.Text?.Trim() ?? "", StringComparison.CurrentCultureIgnoreCase)).Skip(offset).Take(41).ToArray();
                bool? group = null;
                foreach (var (preset, saved) in matches.Take(40))
                {
                    if (group != saved)
                        list.Children.Add(Ui.Label(Locale.T(saved ? "My presets" : "Built-in presets"), Palette.Secondary, 11));
                    group = saved;
                    Entry(preset, saved);
                }
                if (matches.Length > 40)
                    list.Children.Add(Ui.TextButton("Show more", () =>
                    {
                        list.Children.RemoveAt(list.Children.Count - 1);
                        Populate(offset + 40);
                    }));
                Refresh();
            }
            search.TextChanged += (_, _) => Populate();
            Populate();

            BuildTipFields();
            refreshOpen = () =>
            {
                preview.Update(target.Brush);
                foreach (var (preset, entry, status) in entries)
                {
                    UpdateBrushPresetRow(entry, status, preset, target.Brush);
                }
            };
            Refresh();
            var save = Ui.TextButton("Save preset…", () => { flyout.Hide(); _ = SaveBrushPreset(target.Brush, eraser); });
            flyout.Content = Ui.Column(8, Ui.Label(Locale.T(title), weight: FontWeight.SemiBold),
                search, new ScrollViewer { Content = list, MaxHeight = 185 },
                Ui.Separator(vertical: false), Ui.Label(Locale.T("Brush tip"), weight: FontWeight.SemiBold),
                Ui.Row(10, preview, tipFields), save,
                Ui.Row(6, Ui.TextButton("Brush studio…", () => { flyout.Hide(); _ = EditBrush(target); }),
                    Ui.TextButton("Import…", () => { flyout.Hide(); _ = ImportBrushes(target); })));
            ((Control)flyout.Content).Width = 270;
        };
        flyout.Closed += (_, _) =>
        {
            refreshOpen = null;
            if (changed) RememberToolSettings();
        };
        refresh = Refresh;
        return button;
    }

    private Control BuildContextBrushPresets(EditorSession target, Action<BrushSettings> apply)
    {
        var eraser = target.Tool == Tool.Eraser;
        var saved = eraser ? settings.EraserPresets : settings.BrushPresets;
        var list = Ui.Column(4);
        var entries = new List<(BrushSettings Settings, Button Button, TextBlock Status)>();
        void Add(BrushPreset preset, bool userPreset)
        {
            var (button, status) = BrushPresetRow(preset, userPreset);
            button.Click += (_, _) =>
            {
                apply(preset.Settings);
                foreach (var entry in entries)
                    UpdateBrushPresetRow(entry.Button, entry.Status, entry.Settings, target.Brush);
            };
            UpdateBrushPresetRow(button, status, preset.Settings, target.Brush);
            entries.Add((preset.Settings, button, status));
            list.Children.Add(button);
        }
        foreach (var preset in BrushPresets.All) Add(preset, false);
        if (saved.Count > 0) list.Children.Add(Ui.Label(Locale.T("My presets"), Palette.Secondary, 11));
        foreach (var (name, brush) in saved.OrderBy(pair => pair.Key, StringComparer.CurrentCultureIgnoreCase))
            Add(new BrushPreset(name, brush), true);
        return new ScrollViewer { Content = list, MaxHeight = 190 };
    }

    private static (Button Button, TextBlock Status) BrushPresetRow(BrushPreset preset, bool userPreset)
    {
        var name = userPreset ? preset.Name : Locale.T(preset.Name);
        var label = Ui.Label(name);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        var status = Ui.Label("", Palette.Secondary, 11);
        var row = new Button
        {
            Classes = { "flat" }, CornerRadius = Palette.FieldRadius, Padding = new Thickness(12, 5),
            Content = PaintLayout.Columns("22,*,Auto", 8, new TipSample(preset.Settings, 20), label, status),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        ToolTip.SetTip(row, name);
        return (row, status);
    }

    private static void UpdateBrushPresetRow(Button button, TextBlock status, BrushSettings preset, BrushSettings current)
    {
        var selected = preset == current;
        button.Background = selected ? Palette.Selected : Brushes.Transparent;
        status.Text = selected ? "✓" : preset.Tip != null ? $"{preset.Size:0} px" : $"{preset.Hardness:P0}";
    }

    private async Task SaveBrushPreset(BrushSettings brush, bool eraser)
    {
        var presets = eraser ? settings.EraserPresets : settings.BrushPresets;
        var name = new TextBox { Text = Locale.T(eraser ? "My eraser" : "My brush"), Width = 240, MaxLength = 100 };
        var error = Ui.Label("", Palette.Secondary, 12);
        var dialog = new DialogWindow(eraser ? "Save eraser preset" : "Save brush preset", Ui.Column(5, Ui.Label(Locale.T("Name")), name, error));
        dialog.ValidateAccept = () =>
        {
            var value = name.Text?.Trim();
            error.Text = string.IsNullOrEmpty(value) ? Locale.T("Enter a name") :
                presets.Keys.Contains(value, StringComparer.OrdinalIgnoreCase)
                    ? Locale.T("This name is already in use") : "";
            return error.Text.Length == 0;
        };
        if (!await dialog.Ask(this)) return;
        presets[name.Text!.Trim()] = brush;
        settings.Save();
        RebuildOptions();
    }
}
