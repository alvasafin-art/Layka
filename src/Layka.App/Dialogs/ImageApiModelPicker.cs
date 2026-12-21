using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Layka.App.AI;
using static Layka.App.Dialogs.StudioSettingsLayout;

namespace Layka.App.Dialogs;

internal static class ImageApiModelPicker
{
    internal static ImageApiCatalog.Model[] Recommend(IEnumerable<ImageApiCatalog.Model> models, ImageApiProvider provider,
        EngineCatalog engines)
    {
        var paid = engines.Profiles.Where(engine => engine.PaidApi && engine.ApiModel != null)
            .Select(engine => engine.ApiModel!).ToArray();
        int Rank(string id)
        {
            var leaf = id.Split('/').Last();
            if (paid.Contains(id) || paid.Contains(leaf)) return ImageOperationModels.DefaultPriority("", leaf, true);
            if (leaf is "nano-banana-3" or "gemini-nano-banana-3") return 0;
            if (leaf.StartsWith("gpt-image-", StringComparison.Ordinal) || leaf.Contains("flash-image", StringComparison.Ordinal)) return 1;
            if (leaf.Contains("seedream", StringComparison.OrdinalIgnoreCase)) return 2;
            return 3;
        }
        var known = models.Where(model => model.ProducesImages == true)
            .Select(model => (Model: model, Roles: ImageModelCapabilities.Confirmed(model.Parameters, provider)))
            .Where(item => item.Roles != ImageModelRoles.None)
            .OrderBy(item => Rank(item.Model.Id)).ThenBy(item => item.Model.Id, StringComparer.Ordinal).ToArray();
        return known.Where(item => item.Roles.HasFlag(ImageModelRoles.Generate)).Take(3)
            .Concat(known.Where(item => item.Roles.HasFlag(ImageModelRoles.Upscale)).Take(1))
            .Concat(known.Where(item => item.Roles.HasFlag(ImageModelRoles.Cutout)).Take(1))
            .Select(item => item.Model).DistinctBy(model => model.Id).ToArray();
    }

    internal static async Task<IReadOnlyList<ImageApiCatalog.Model>?> Show(Window owner, ImageApiProvider provider,
        string service, IEnumerable<ImageApiCatalog.Model> catalog, IReadOnlySet<string> configured)
    {
        var candidates = catalog.Where(model => !configured.Contains(model.Id) && model.ProducesImages != false &&
                model.Parameters?.ContainsKey(ImageApiCatalog.MissingFromCatalog) != true)
            .OrderByDescending(model => model.ProducesImages).ThenBy(model => model.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        var search = SetupInput(new TextBox { Name = "ImageCatalogSearch", PlaceholderText = Locale.T("Search models") });
        var count = Caption("");
        var role = ImageModelRoles.None;
        DialogWindow dialog = null!;
        ListBox list = null!;
        TextBlock empty = null!;
        var filter = SetupInput(Ui.Combo(ImageModelCapabilities.RoleFields.Select(field => field.Role).Prepend(ImageModelRoles.None),
            role, value => value == ImageModelRoles.None ? Locale.T("All operations") :
                Locale.T(ImageModelCapabilities.RoleFields.Single(item => item.Role == value).Label),
            value => { role = value; Refresh(); }, double.NaN));
        list = new ListBox
        {
            Name = "ImageCatalogResults", Height = 300,
            SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle,
            ItemTemplate = new FuncDataTemplate<ImageApiCatalog.Model>((model, _) =>
            {
                if (model == null) return new TextBlock();
                var roles = ImageModelCapabilities.Confirmed(model.Parameters, provider);
                var labels = ImageModelCapabilities.RoleFields.Where(item => roles.HasFlag(item.Role))
                    .Select(item => Locale.T(item.Label));
                return Ui.Column(3, Heading(model.Name, 13),
                    Caption(string.Join(" · ", new[] { service, model.Id }.Concat(labels))),
                    model.ProducesImages == null ? Caption(Locale.T("Image support unspecified")) : new Border());
            })
        };
        empty = Caption(Locale.T("No matching models. You can add a model by ID."));
        dialog = new DialogWindow("Choose models", new Border
        {
            Width = Math.Clamp(owner.Bounds.Width - 90, 350, 580),
            Child = Ui.Column(8, SetupColumns(search, filter), count, empty, list)
        }, "Add selected models");
        bool refreshing = false;
        void UpdateCount()
        {
            count.Text = string.Format(Locale.T("{0} selected"), chosen.Count);
            dialog.CanAccept = chosen.Count > 0;
        }
        void Refresh()
        {
            var query = search.Text?.Trim() ?? "";
            var visible = candidates.Where(model =>
                (model.Id.Contains(query, StringComparison.OrdinalIgnoreCase) || model.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) &&
                (role == ImageModelRoles.None || ImageModelCapabilities.Supports(model.Parameters, provider, role) == true)).ToArray();
            refreshing = true;
            list.ItemsSource = visible;
            list.SelectedItems!.Clear();
            foreach (var item in visible.Where(model => chosen.Contains(model.Id))) list.SelectedItems.Add(item);
            refreshing = false;
            empty.IsVisible = visible.Length == 0;
            UpdateCount();
        }
        list.SelectionChanged += (_, change) =>
        {
            if (refreshing) return;
            foreach (var item in change.RemovedItems.OfType<ImageApiCatalog.Model>()) chosen.Remove(item.Id);
            foreach (var item in change.AddedItems.OfType<ImageApiCatalog.Model>()) chosen.Add(item.Id);
            UpdateCount();
        };
        search.TextChanged += (_, _) => Refresh();
        Refresh();
        return await dialog.Ask(owner) ? candidates.Where(item => chosen.Contains(item.Id)).ToArray() : null;
    }

    internal static WrapPanel RolePicker(string name, ImageModelRoles roles, Func<ImageModelRoles, bool?> supports,
        Action<ImageModelRoles> changed)
    {
        var row = new WrapPanel { ItemSpacing = 10, LineSpacing = 4 };
        foreach (var (role, _, label) in ImageModelCapabilities.RoleFields)
        {
            var choice = new CheckBox { Name = name + role, Content = Locale.T(label), IsChecked = roles.HasFlag(role) };
            var support = supports(role);
            choice.IsEnabled = support != false || choice.IsChecked == true;
            ToolTip.SetTip(choice, Locale.T(support switch
            {
                true => "Supported",
                false => "Operation unavailable for this model",
                null => "Operation support unspecified"
            }));
            choice.IsCheckedChanged += (_, _) =>
            {
                roles = choice.IsChecked == true ? roles | role : roles & ~role;
                if (support == false) choice.IsEnabled = choice.IsChecked == true;
                changed(roles);
            };
            row.Children.Add(choice);
        }
        return row;
    }
}
