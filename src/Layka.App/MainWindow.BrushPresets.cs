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
using Layka.Rendering;
using SkiaSharp;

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
            var stamps = Ui.Switch("Separate stamps", target.Brush.StampMode ?? target.Brush.Spacing > .25, v =>
            {
                target.Brush = target.Brush with { StampMode = v };
                canvas.InvalidateBrushCursor();
            });
            var spacing = Ui.SliderField("Spacing", target.Brush.Spacing * 100, 1, 1000,
                v => target.Brush = target.Brush with { Spacing = v / 100 }, width: 260, reset: BrushSettings.DefaultPaintSpacing * 100);
            spacing.IsEnabled = stamps.IsChecked == true || !target.Brush.SupportsSweep;
            stamps.IsVisible = target.Brush.SupportsSweep;
            stamps.IsCheckedChanged += (_, _) => spacing.IsEnabled = stamps.IsChecked == true;
            var smoothing = Ui.SliderField("Smoothing", target.Brush.Smoothing, 0, 100,
                v => target.Brush = target.Brush with { Smoothing = v }, width: 260);
            spacing.Width = smoothing.Width = double.NaN;
            spacing.HorizontalAlignment = smoothing.HorizontalAlignment = HorizontalAlignment.Stretch;
            flyout.Content = new StackPanel
            {
                Width = 260, Spacing = 6,
                Children =
                {
                    stamps, spacing, smoothing,
                    Ui.Combo(Enum.GetValues<BrushStabilizer>(), target.Brush.Stabilizer,
                        m => m == BrushStabilizer.Adaptive ? "Adaptive" : "Pulled string",
                        m => target.Brush = target.Brush with { Stabilizer = m }, 260),
                    Ui.Separator(false),
                    Ui.Label(Locale.T("Dynamics"), Palette.Secondary, 11),
                    Ui.Switch("Pressure size", target.Brush.PressureSize, v => target.Brush = target.Brush with { PressureSize = v }),
                    Ui.Switch("Pressure flow", target.Brush.PressureFlow, v =>
                    {
                        target.Brush = target.Brush with { PressureFlow = v };
                        stamps.IsVisible = target.Brush.SupportsSweep;
                        spacing.IsEnabled = stamps.IsChecked == true || !stamps.IsVisible;
                        canvas.InvalidateBrushCursor();
                    }),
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
        private readonly bool stroke;
        private BrushSettings brush;
        private Bitmap? bitmap;

        public TipSample(BrushSettings brush, int side, bool stroke = false)
        {
            this.side = side;
            this.stroke = stroke;
            this.brush = ForSample(brush);
            Width = stroke ? 76 : side;
            Height = side;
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

        private BrushSettings ForSample(BrushSettings settings) => stroke ? settings with
        {
            Size = Math.Clamp(settings.Size, 4, 15) / Math.Max(1, settings.Scatter * 1.8)
        } : settings with
        {
            Size = Math.Clamp(settings.Size, 1, side - 4),
            Scatter = 0, SizeJitter = 0, RotationJitter = 0
        };

        private SKBitmap Preview(SKColor ink)
        {
            if (!stroke) return BrushStroke.RenderTip(brush, side, ink);
            using var source = Pixels.NewColor((int)Width, side);
            using var sample = new BrushStroke(source, brush, BrushMode.Paint, ink);
            for (int i = 0; i <= 30; i++)
            {
                var t = i / 30f;
                sample.AddSample(new(new(7 + 62 * t, side / 2f - 3 * MathF.Sin(t * MathF.Tau)),
                    .12f + .88f * MathF.Sin(t * MathF.PI), Time: i * 5));
            }
            return sample.Working;
        }

        public override void Render(DrawingContext context)
        {
            if (bitmap == null)
            {
                var color = Palette.Foreground.Color;
                using var preview = Preview(new SKColor(color.R, color.G, color.B));
                bitmap = Ui.ToAvaloniaBitmap(preview, (int)Width);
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
        var index = eraser ? settings.EraserIndex : settings.BrushIndex;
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
            var entries = new List<(BrushPreset Preset, bool Saved, Button Button, TextBlock Status)>();
            var preview = new TipSample(target.Brush, (int)AngleDial.DefaultSize);
            var tipFields = Ui.Column(12);
            void UpdateTip(BrushSettings brush)
            {
                target.Brush = brush;
                changed = true;
                Refresh();
                canvas.InvalidateBrushCursor();
            }

            void BuildTipFields()
            {
                const double width = double.NaN;
                var roundness = Ui.SliderField("Roundness", target.Brush.TipRoundness * 100, BrushSettings.MinRoundness * 100, 100,
                    v => UpdateTip(target.Brush with { Roundness = v / 100 }), width: width, reset: 100);
                roundness.Name = "BrushTipRoundness";
                if (ToolTip.GetTip(roundness) is Control sliderHelp)
                    Locale.Tip(roundness, Ui.Column(6, Ui.Label(Locale.T("100% is a circle. Lower values make an oval.")), sliderHelp));
                var angle = Ui.AngleField("Tip angle", target.Brush.TipAngle, -180, 180,
                    v => UpdateTip(target.Brush with { Angle = v }), width, Controls.AngleDialStyle.Line, reset: 0);
                angle.Name = "BrushTipAngle";
                if (preview.Parent is Grid previous) previous.Children.Remove(preview);
                tipFields.Children.Clear();
                roundness.Unit = " %";
                roundness.PanelLabelWidth = 90;
                var degrees = ((Grid)angle).Children.OfType<SliderField>().Single();
                degrees.PanelLabelWidth = 90;
                degrees.Unit = "°";
                tipFields.Children.Add(PaintLayout.Columns("40,*", 10, preview, roundness));
                tipFields.Children.Add(angle);
            }

            var category = 0;
            var collections = index.Collections.Values.Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            string Id(BrushPreset preset, bool saved) => BrushLibraryIndex.Key(preset.Name, saved);
            void Entry(BrushPreset preset, bool saved)
            {
                var (entry, status) = BrushPresetRow(preset, saved);
                var id = Id(preset, saved);
                var favorite = new MenuItem { Header = Locale.T(index.Favorites.Contains(id) ? "Remove from favorites" : "Add to favorites") };
                var menu = new ContextMenu { Items = { favorite } };
                entry.ContextMenu = menu;
                menu.Items.Add(SizePolicyItem(index, preset, saved, Refresh));
                favorite.Click += (_, _) =>
                {
                    if (!index.Favorites.Add(id)) index.Favorites.Remove(id);
                    settings.SaveInBackground();
                    Populate();
                };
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
                        index.Remove(preset.Name, name.Text.Trim());
                        settings.SaveInBackground();
                    };
                    delete.Click += async (_, _) =>
                    {
                        flyout.Hide();
                        if (!await Prompts.Confirm(this, "Delete preset?", preset.Name, "Delete")) return;
                        custom.Remove(preset.Name);
                        index.Remove(preset.Name);
                        settings.SaveInBackground();
                    };
                    var replace = new MenuItem { Header = Locale.T("Replace with current brush…") };
                    replace.Click += async (_, _) =>
                    {
                        flyout.Hide();
                        var current = target.Brush;
                        if (!await Prompts.Confirm(this, "Replace with current brush?", preset.Name, "Replace")) return;
                        custom[preset.Name] = current;
                        settings.SaveInBackground();
                    };
                    menu.Items.Add(replace);
                    menu.Items.Add(rename);
                    menu.Items.Add(delete);
                }
                entry.Click += (_, _) =>
                {
                    index.Use(id);
                    target.Brush = index.Resolve(preset, saved, target.Brush);
                    BuildTipFields();
                    refreshOptions?.Invoke();
                    RememberToolSettings();
                    changed = false;
                    canvas.InvalidateBrushCursor();
                };
                entries.Add((preset, saved, entry, status));
                list.Children.Add(entry);
            }

            var search = new TextBox { PlaceholderText = Locale.T("Find a brush"), MaxLength = 100 };
            var available = BrushPresets.All.Select(p => (Preset: p, Saved: false))
                .Concat(custom.OrderBy(p => p.Key, StringComparer.CurrentCultureIgnoreCase)
                    .Select(p => (new BrushPreset(p.Key, p.Value), true))).ToArray();
            void Populate(int offset = 0)
            {
                if (offset == 0) { entries.Clear(); list.Children.Clear(); }
                var filtered = category switch
                {
                    0 => available.AsEnumerable(),
                    1 => available.Where(p => p.Item2),
                    2 => available.Where(p => index.Favorites.Contains(Id(p.Item1, p.Item2))),
                    3 => available.Where(p => index.Recent.Contains(Id(p.Item1, p.Item2)))
                        .OrderBy(p => index.Recent.IndexOf(Id(p.Item1, p.Item2))),
                    _ => available.Where(p => index.Collections.GetValueOrDefault(Id(p.Item1, p.Item2)) == collections[category - 4])
                };
                var matches = filtered.Where(p => (p.Item2 ? p.Item1.Name : Locale.T(p.Item1.Name))
                    .Contains(search.Text?.Trim() ?? "", StringComparison.CurrentCultureIgnoreCase)).Skip(offset).Take(41).ToArray();
                if (matches.Length == 0) list.Children.Add(PaintLayout.Caption(Locale.T("No matching brushes")));
                bool? group = null;
                foreach (var (preset, saved) in matches.Take(40))
                {
                    if (category == 0 && group != saved)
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
            var labels = new[] { Locale.T("All brushes"), Locale.T("My presets"), Locale.T("Favorites"), Locale.T("Recent") }
                .Concat(collections).ToArray();
            var filter = Ui.Combo(Enumerable.Range(0, labels.Length), 0, i => labels[i], i =>
            {
                category = i;
                Populate();
            }, 148);
            filter.Name = "BrushCollection";
            PaintLayout.FormatInput(filter);
            search.TextChanged += (_, _) => Populate();
            Populate();

            BuildTipFields();
            refreshOpen = () =>
            {
                preview.Update(target.Brush);
                foreach (var (preset, saved, entry, status) in entries)
                {
                    UpdateBrushPresetRow(entry, status, index.Resolve(preset, saved, target.Brush), target.Brush);
                }
            };
            Refresh();
            var save = Ui.IconButton(Icons.Disk, "Save preset…", () => { flyout.Hide(); _ = SaveBrushPreset(target.Brush, eraser); });
            save.Name = "SaveBrushPreset";
            save.Classes.Remove("flat");
            save.CornerRadius = new CornerRadius(17);
            save.Width = 34;
            save.Padding = default;
            var studio = Ui.TextButton("Brush studio…", () => { flyout.Hide(); _ = EditBrush(target); });
            var import = Ui.TextButton("Import…", () => { flyout.Hide(); _ = ImportBrushes(target); });
            foreach (var action in new[] { studio, import, save })
            {
                action.Height = 34;
                action.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            search.Height = 32;
            var panel = Ui.Column(12, PaintLayout.Columns("*,148", 10, Ui.Label(Locale.T(title), weight: FontWeight.SemiBold), filter),
                search, new ScrollViewer { Content = list, MaxHeight = 198 },
                Ui.Separator(vertical: false), Ui.Label(Locale.T("Brush tip"), weight: FontWeight.SemiBold),
                tipFields, PaintLayout.Columns("*,*,34", 10, studio, import, save));
            panel.Width = 324;
            flyout.Content = panel;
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
        var index = eraser ? settings.EraserIndex : settings.BrushIndex;
        var list = Ui.Column(4);
        var entries = new List<(BrushPreset Preset, bool Saved, Button Button, TextBlock Status)>();
        void Add(BrushPreset preset, bool userPreset)
        {
            var (button, status) = BrushPresetRow(preset, userPreset);
            void RefreshRows()
            {
                foreach (var entry in entries)
                    UpdateBrushPresetRow(entry.Button, entry.Status, index.Resolve(entry.Preset, entry.Saved, target.Brush), target.Brush);
            }
            button.ContextMenu = new ContextMenu { Items = { SizePolicyItem(index, preset, userPreset, RefreshRows) } };
            button.Click += (_, _) =>
            {
                apply(index.Resolve(preset, userPreset, target.Brush));
                RefreshRows();
            };
            UpdateBrushPresetRow(button, status, index.Resolve(preset, userPreset, target.Brush), target.Brush);
            entries.Add((preset, userPreset, button, status));
            list.Children.Add(button);
        }
        foreach (var preset in BrushPresets.All) Add(preset, false);
        if (saved.Count > 0) list.Children.Add(Ui.Label(Locale.T("My presets"), Palette.Secondary, 11));
        foreach (var (name, brush) in saved.OrderBy(pair => pair.Key, StringComparer.CurrentCultureIgnoreCase))
            Add(new BrushPreset(name, brush), true);
        return new ScrollViewer { Content = list, MaxHeight = 190 };
    }

    private MenuItem SizePolicyItem(BrushLibraryIndex index, BrushPreset preset, bool saved, Action refresh)
    {
        var item = new MenuItem
        {
            Header = Locale.T("Use preset size"), ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = index.RestoresSize(preset, saved)
        };
        item.Click += (_, _) =>
        {
            index.UsePresetSize[BrushLibraryIndex.Key(preset.Name, saved)] = item.IsChecked;
            settings.SaveInBackground();
            refresh();
        };
        return item;
    }

    private static (Button Button, TextBlock Status) BrushPresetRow(BrushPreset preset, bool userPreset)
    {
        var name = userPreset ? preset.Name : Locale.T(preset.Name);
        var label = Ui.Label(name);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        var status = Ui.Label("", Palette.Secondary, 11);
        var row = new Button
        {
            Height = 34, Classes = { "flat" }, CornerRadius = Palette.FieldRadius, Padding = new Thickness(12, 5),
            Content = PaintLayout.Columns("76,*,Auto", 10, new TipSample(preset.Settings, 24, stroke: true), label, status),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        ToolTip.SetTip(row, name);
        return (row, status);
    }

    private static void UpdateBrushPresetRow(Button button, TextBlock status, BrushSettings preset, BrushSettings current)
    {
        var selected = preset == current;
        button.Background = selected ? Palette.Selected : Brushes.Transparent;
        status.Text = selected ? "✓" : $"{preset.Size:0} px";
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
        (eraser ? settings.EraserIndex : settings.BrushIndex).Use(BrushLibraryIndex.Key(name.Text.Trim(), true));
        settings.Save();
        RebuildOptions();
    }
}
