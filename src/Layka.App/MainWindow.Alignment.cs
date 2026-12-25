using Avalonia.Controls;
using Avalonia.Layout;
using Layka.Editing;
using Layka.Model;

namespace Layka.App;

public sealed partial class MainWindow
{
    private AlignmentReference alignmentReference = AlignmentReference.Selection;
    private double objectGap = 16;
    private int artboardGap = 16;

    private Control ObjectSpacing(EditorSession s, bool artboards = false)
    {
        var number = Ui.Number(artboards ? artboardGap : objectGap, -DocumentLimits.MaxSide, DocumentLimits.MaxSide, value =>
            {
                if (artboards) artboardGap = (int)Math.Round(value);
                else objectGap = value;
            },
            format: artboards ? "0" : "0.##", width: double.NaN);
        number.Name = "ObjectGap";
        var input = PropertyNumber(number, Icons.Ruler, Locale.T("Gap (px)"), Ui.Label(Locale.T("px"), Palette.Secondary, 12));
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 4 };
        row.Children.Add(input);
        foreach (var horizontal in new[] { true, false })
        {
            var button = Ui.IconButton(Icons.Packed(horizontal ? "distribute-x" : "distribute-y"),
                horizontal ? "Set horizontal gap from the leftmost object" : "Set vertical gap from the topmost object",
                () =>
                {
                    if (session != s) return;
                    if (artboards) s.DistributeArtboardGaps(horizontal, artboardGap);
                    else s.DistributeObjectGaps(horizontal, (float)objectGap);
                }, 16);
            button.Name = horizontal ? "SetHorizontalGap" : "SetVerticalGap";
            button.Width = button.Height = 30;
            button.MinWidth = 0;
            button.Padding = default;
            AddAt(row, button, horizontal ? 1 : 2);
        }
        row.IsEnabled = artboards ? s.HasMultipleArtboardsSelected : s.CanSetObjectSpacing;
        return Ui.Column(6, InspectorHeading("Spacing"), row, InspectorRule());
    }

    private void BuildAlignmentFields(StackPanel row, bool artboards = false)
    {
        var s = session!;
        if (!artboards)
        {
            var reference = Ui.Combo(new[] { AlignmentReference.Selection, AlignmentReference.Canvas }, alignmentReference,
                v => v == AlignmentReference.Canvas ? "Align to Canvas" : "Selection", v => { alignmentReference = v; refreshOptions?.Invoke(); }, 127);
            reference.Name = "AlignmentReference";
            Locale.Tip(reference, "Align to the selection bounds. Click a selected object again to keep it in place as the key object.");
            row.Children.Add(reference);
        }
        var alignButtons = new List<Button>();
        var distributeButtons = new List<Button>();
        Button AlignmentButton(string name, string glyph, string tip, Action click)
        {
            var button = Ui.IconButton(Icons.Packed(glyph), tip, click, 16);
            button.Name = name;
            button.Classes.Add("alignment");
            button.Width = 26;
            button.Height = 28;
            button.MinWidth = button.MinHeight = 0;
            button.Padding = new Avalonia.Thickness(4, 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            return button;
        }
        foreach (var (alignment, glyph) in new[]
        {
            (ObjectAlignment.Left, "align-object-left"), (ObjectAlignment.Center, "align-object-center"),
            (ObjectAlignment.Right, "align-object-right"), (ObjectAlignment.Top, "align-object-top"),
            (ObjectAlignment.Middle, "align-object-middle"), (ObjectAlignment.Bottom, "align-object-bottom")
        })
        {
            var button = AlignmentButton("Align" + alignment, glyph, "Align " + alignment.ToString().ToLowerInvariant(),
                () =>
                {
                    if (artboards) s.AlignArtboards(alignment);
                    else s.AlignObjects(alignment, alignmentReference);
                    refreshOptions?.Invoke();
                });
            alignButtons.Add(button);
        }
        foreach (var horizontal in new[] { true, false })
        {
            var button = AlignmentButton(horizontal ? "DistributeHorizontal" : "DistributeVertical", horizontal ? "distribute-x" : "distribute-y",
                horizontal ? "Equal horizontal gaps (3+ objects)" : "Equal vertical gaps (3+ objects)",
                () =>
                {
                    if (artboards) s.DistributeArtboardGaps(horizontal);
                    else s.DistributeObjectGaps(horizontal);
                    refreshOptions?.Invoke();
                });
            distributeButtons.Add(button);
        }
        refreshOptions += () =>
        {
            var count = artboards ? s.SelectedArtboardCount : s.AlignableObjectCount;
            foreach (var button in alignButtons) button.IsEnabled = count >= (artboards ? 2 : 1);
            foreach (var button in distributeButtons) button.IsEnabled = count >= 3;
        };
        var alignGroup = Ui.Row(1, alignButtons.ToArray());
        var distributeGroup = Ui.Row(1, distributeButtons.ToArray());
        var alignmentActions = Ui.Row(8, alignGroup, distributeGroup);
        alignmentActions.Resources[Icons.StyleResource] = IconStyle.Filled;
        alignmentActions.Margin = new Avalonia.Thickness(8, 0, 0, 0);
        row.Children.Add(alignmentActions);
        if (artboards) { refreshOptions?.Invoke(); return; }
        var flips = Ui.Row(1);
        flips.Name = "TransformActions";
        flips.Resources[Icons.StyleResource] = IconStyle.Filled;
        foreach (var horizontal in new[] { true, false })
        {
            var button = new Button { Classes = { "flat", "alignment" }, Padding = new Avalonia.Thickness(4, 0), HorizontalContentAlignment = HorizontalAlignment.Center, Width = 28, Name = horizontal ? "FlipHorizontal" : "FlipVertical",
                Content = Icons.Create(Icons.Packed(horizontal ? "flip-x" : "flip-y"), 16) };
            Locale.Tip(button, Locale.T(horizontal ? "Flip Layer Horizontal" : "Flip Layer Vertical"));
            button.Click += (_, _) => { s.FlipLayers(horizontal); refreshOptions?.Invoke(); };
            refreshOptions += () => button.IsEnabled = s.ActiveLayer != null && !s.IsInteracting;
            flips.Children.Add(button);
        }
        row.Children.Add(flips);
        var turns = Ui.Row(2);
        turns.Margin = new Avalonia.Thickness(2, 0, 0, 0);
        foreach (var (angle, name, tip, glyph) in new[]
        {
            (-90, "RotateLeft", "Rotate Layer 90° Counterclockwise", "rotate-left"),
            (90, "RotateRight", "Rotate Layer 90° Clockwise", "rotate-right")
        })
        {
            var button = Ui.IconButton(Icons.Packed(glyph), tip, () => s.RotateLayers(angle));
            button.Classes.Add("flat");
            button.Classes.Add("alignment");
            button.Name = name;
            button.Width = 28;
            button.MinWidth = 0;
            button.Padding = default;
            refreshOptions += () => button.IsEnabled = s.ActiveLayer != null && !s.IsInteracting;
            turns.Children.Add(button);
        }
        row.Children.Add(turns);
        refreshOptions?.Invoke();
    }
}
