using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Media;
using Avalonia.Controls.Primitives;
using Layka.App.Controls;
using Avalonia.Styling;
using Layka.AI;
using Layka.App.AI;
using static Layka.App.Dialogs.StudioSettingsLayout;

namespace Layka.App.Dialogs;

internal static class ImageApiModelPicker
{
    private sealed class CatalogWindow : DialogWindow
    {
        public CatalogWindow(Control content) : base("Choose models", content, "Add selected models")
        {
            FrameBackground = CaptionBackground = Palette.Window;
        }
    }

    internal static ImageApiCatalog.Model[] Recommend(IEnumerable<ImageApiCatalog.Model> models, DirectImageApi api,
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
            .Select(model => (Model: model, Roles: ImageModelCapabilities.Confirmed(api, model)))
            .Where(item => item.Roles != ImageModelRoles.None)
            .OrderBy(item => Rank(item.Model.Id)).ThenBy(item => item.Model.Id, StringComparer.Ordinal).ToArray();
        return known.Where(item => item.Roles.HasFlag(ImageModelRoles.Generate))
            .OrderByDescending(item => DirectImageProtocols.Resolve(api, item.Model.Id, AiTaskKind.GenerateImage, item.Model.Parameters) != null).Take(3)
            .Concat(known.Where(item => item.Roles.HasFlag(ImageModelRoles.Upscale)).Take(1))
            .Concat(known.Where(item => item.Roles.HasFlag(ImageModelRoles.Cutout)).Take(1))
            .Select(item => item.Model).DistinctBy(model => model.Id).ToArray();
    }

    internal static async Task<IReadOnlyList<ImageApiCatalog.Model>?> Show(Window owner, DirectImageApi api,
        string service, IEnumerable<ImageApiCatalog.Model> catalog, IReadOnlySet<string> configured)
    {
        var candidates = catalog.Where(model => !configured.Contains(model.Id) && model.ProducesImages != false &&
                ImageModelCapabilities.Defaults(api, model.Id, model.Parameters, manual: false) != ImageModelRoles.None &&
                model.Parameters?.ContainsKey(ImageApiCatalog.MissingFromCatalog) != true)
            .OrderByDescending(model => model.ProducesImages).ThenBy(model => model.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        var search = SetupInput(new TextBox { Name = "ImageCatalogSearch", PlaceholderText = Locale.T("Search models") });
        var count = Caption("");
        var source = Caption(service);
        source.TextWrapping = TextWrapping.NoWrap;
        source.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(source, service);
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
            Name = "ImageCatalogResults", Height = 318, Background = Avalonia.Media.Brushes.Transparent,
            SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle,
            ItemTemplate = new FuncDataTemplate<ImageApiCatalog.Model>((model, _) =>
            {
                if (model == null) return new TextBlock();
                var roles = ImageModelCapabilities.Suggested(api, model);

                var check = new EditorSwitch { Inline = true, IsHitTestVisible = false, Focusable = false,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                IDisposable? selection = null;
                check.AttachedToVisualTree += (_, _) =>
                {
                    if (check.FindAncestorOfType<ListBoxItem>() is { } row)
                        selection = check.Bind(ToggleButton.IsCheckedProperty, new Avalonia.Data.Binding("IsSelected") { Source = row, Mode = Avalonia.Data.BindingMode.OneWay });
                };
                check.DetachedFromVisualTree += (_, _) => selection?.Dispose();
                var title = Heading(model.Name, 14);
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                title.TextWrapping = TextWrapping.NoWrap;
                var description = model.ProducesImages == null ? Locale.T("Image support unspecified") :
                    roles == ImageModelRoles.None ? Locale.T("Operation unavailable for this model") : Capabilities(api, model.Id, model.Parameters, roles);
                if (model.Inferred) description += Locale.Language == "ru" ? " (по ID модели)" : " (inferred from ID)";
                var detail = Caption(string.Join("  ·  ", new[] { description, model.Name == model.Id ? "" : model.Id }
                    .Where(part => part.Length > 0)));
                detail.TextTrimming = TextTrimming.CharacterEllipsis;
                detail.TextWrapping = TextWrapping.NoWrap;
                detail.IsVisible = detail.Text?.Length > 0;
                var line = Columns("*,Auto", Ui.Column(6, title, detail), check);
                line.ColumnSpacing = 20;
                ToolTip.SetTip(line, model.Name + "\n" + model.Id);
                return line;
            })
        };
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(Layoutable.MarginProperty, new Thickness(0, 0, 0, 10)),
                new Setter(TemplatedControl.BackgroundProperty, Palette.Panel),
                new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<ListBoxItem>((item, _) =>
                    new Border
                    {
                        CornerRadius = Palette.SettingsCardRadius,
                        Padding = new Thickness(18, 15),
                        [!Border.BackgroundProperty] = item[!TemplatedControl.BackgroundProperty],
                        Child = new Avalonia.Controls.Presenters.ContentPresenter
                        {
                            [!Avalonia.Controls.Presenters.ContentPresenter.ContentProperty] = item[!Avalonia.Controls.Presenters.ContentPresenter.ContentProperty],
                            [!Avalonia.Controls.Presenters.ContentPresenter.ContentTemplateProperty] = item[!Avalonia.Controls.Presenters.ContentPresenter.ContentTemplateProperty],
                            HorizontalContentAlignment = HorizontalAlignment.Stretch
                        }
                    }))
            }
        });
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(":pointerover"))
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, Palette.Hover) }
        });
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(":focus-visible"))
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, Palette.SettingsSelection) }
        });
        empty = Caption(Locale.T("No matching models. You can add a model by ID."));
        dialog = new CatalogWindow(new Border
        {
            Width = Math.Clamp(owner.Bounds.Width - 90, 350, 650),
            Child = Ui.Column(20, SetupColumns(search, filter), Ui.Column(12, Columns("*,Auto", source, count),
                new Grid { Children = { list, empty } }))
        });
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.VerticalAlignment = VerticalAlignment.Center;
        empty.IsHitTestVisible = false;
        dialog.Opened += (_, _) => search.Focus();
        bool refreshing = false;
        void UpdateCount()
        {
            count.Text = chosen.Count > 0 ? string.Format(Locale.T("{0} selected"), chosen.Count)
                : (Locale.Language == "ru" ? "Найдено " : "Found ") + list.ItemCount;
            dialog.CanAccept = chosen.Count > 0;
        }
        void Refresh()
        {
            var query = search.Text?.Trim() ?? "";
            var visible = candidates.Where(model =>
                (model.Id.Contains(query, StringComparison.OrdinalIgnoreCase) || model.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) &&
                (role == ImageModelRoles.None || ImageModelCapabilities.Supports(api, model.Id, model.Parameters, role) == true)).ToArray();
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

    internal static Border SuggestedRow(string id, string name, string capabilities, bool selected,
        Button edit, Action<bool> change, bool restoreFocus, bool recommended = true)
    {
        var title = Heading(string.IsNullOrWhiteSpace(name) ? id : name, 14);
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(title, title.Text + "\n" + id);
        var state = Caption(Locale.Language == "ru" ? "Рекомендуем" : "Recommended");
        state.IsVisible = recommended;
        state.Foreground = Palette.SettingsSuccessText;
        state.VerticalAlignment = VerticalAlignment.Center;
        var identity = Columns("*,Auto", title, state);
        identity.ColumnSpacing = 12;
        identity.HorizontalAlignment = HorizontalAlignment.Left;
        edit.IsVisible = selected;
        var selector = new EditorSwitch
        {
            Name = "UseCatalogModel", Tag = id, Inline = true, IsChecked = selected,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right
        };
        Avalonia.Automation.AutomationProperties.SetName(selector, title.Text);
        ToolTip.SetTip(selector, selected
            ? Locale.Language == "ru" ? "Убрать из добавленных моделей" : "Remove from added models"
            : Locale.Language == "ru" ? "Использовать модель" : "Use this model");
        selector.IsCheckedChanged += (_, _) => change(selector.IsChecked == true);
        if (restoreFocus)
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (selector.IsEffectivelyVisible) selector.Focus(); });
        var content = Columns("*,Auto,Auto", Ui.Column(6, identity, Caption(capabilities)), edit, selector);
        content.ColumnSpacing = 18;
        return SettingsGroup(content, 16);
    }

    internal static string DiscoveryStatus(DirectImageApi api, ImageApiCatalog.Discovery result)
    {
        if (!result.FromCatalog)
        {
            var ru = Locale.Language == "ru";
            if (result.Models.Length > 0) return ru ? "Примеры из документации. Можно указать другой ID. Ключ не проверялся."
                : "Examples from documentation. You can enter another ID. The key has not been tested.";
            return ru ? "Укажите ID модели вручную. Доступ не проверялся."
                : "Enter the model ID manually. Access has not been tested.";
        }
        var count = result.Models.Count(model => model.ProducesImages == true &&
            ImageModelCapabilities.Confirmed(api, model) != ImageModelRoles.None);
        if (result.Models.Any(model => model.Inferred)) return Locale.Language == "ru"
            ? "В каталоге также доступны модели с операциями, определёнными по ID. Доступ к генерации не проверялся."
            : "The catalog also includes operations inferred from model IDs. Generation access has not been tested.";
        return DiscoveryStatus(count);
    }

    internal static string DiscoveryStatus(int count)
    {
        if (count == 0) return Locale.Language == "ru" ? "Модели для изображений не подтверждены. Можно указать ID вручную."
            : "No confirmed image models. You can enter a model ID manually.";
        if (Locale.Language != "ru") return (count == 1 ? "Catalog · 1 image model" : $"Catalog · {count} image models") +
            ". Generation access has not been tested.";
        var noun = (count % 100, count % 10) switch
        {
            (>= 11 and <= 14, _) => "моделей", (_, 1) => "модель", (_, >= 2 and <= 4) => "модели", _ => "моделей"
        };
        return $"В каталоге {count} {noun} для изображений. Доступ к генерации не проверялся.";
    }

    internal static string Capabilities(DirectImageApi api, string id, Dictionary<string, string[]>? metadata, ImageModelRoles roles)
    {
        if (roles == ImageModelRoles.None) return RoleSummary(roles);
        var fields = ImageApiCatalog.ParametersFor(api, id, metadata, includeRoles: false) ?? new(StringComparer.Ordinal);
        fields[ImageApiCatalog.ConfiguredRoles] = ImageModelCapabilities.WriteRoles(roles);
        var parts = new List<string>();
        foreach (var (role, _, _) in ImageModelCapabilities.RoleFields)
        {
            if (!roles.HasFlag(role)) continue;
            if (role == ImageModelRoles.Generate && DirectImageProtocols.Resolve(api, id, AiTaskKind.GenerateSvg, fields) != null)
            {
                if (DirectImageProtocols.Resolve(api, id, AiTaskKind.GenerateImage, fields) != null) parts.Add(RoleLabel(role));
                parts.Add(fields.ContainsKey("reference_min") ? Locale.Language == "ru" ? "SVG из изображения" : "Image to SVG" : "SVG");
                continue;
            }
            if (role == ImageModelRoles.Edit && DirectImageProtocols.Resolve(api, id, AiTaskKind.DecomposeImage, fields) != null)
            {
                if (DirectImageProtocols.Resolve(api, id, AiTaskKind.ImageEdit, fields) != null) parts.Add(RoleLabel(role));
                parts.Add(Locale.Language == "ru" ? "Слои" : "Layers");
                continue;
            }
            parts.Add(RoleLabel(role));
        }
        return string.Join(" · ", parts);
    }

    internal static string RoleSummary(ImageModelRoles roles)
    {
        if (roles == ImageModelRoles.None) return Locale.Language == "ru" ? "Роли не выбраны" : "No roles selected";
        return string.Join(" · ", ImageModelCapabilities.RoleFields.Where(item => roles.HasFlag(item.Role))
            .Select(item => RoleLabel(item.Role)));
    }

    private static string RoleLabel(ImageModelRoles role) => (role, Locale.Language == "ru") switch
    {
        (ImageModelRoles.Generate, true) => "Создание", (ImageModelRoles.Generate, false) => "Create",
        (ImageModelRoles.Edit, true) => "Правка", (ImageModelRoles.Edit, false) => "Edit",
        (ImageModelRoles.Upscale, true) => "Апскейл", (ImageModelRoles.Upscale, false) => "Upscale",
        (_, true) => "Удаление фона", _ => "Remove background"
    };

    internal static WrapPanel RolePicker(string name, ImageModelRoles roles, Func<ImageModelRoles, bool?> supports,
        Action<ImageModelRoles> changed)
    {
        var row = new WrapPanel { ItemSpacing = 20, LineSpacing = 10 };
        foreach (var (role, _, label) in ImageModelCapabilities.RoleFields)
        {
            var choice = new EditorSwitch { Inline = true, Name = name + role, Content = RoleLabel(role), IsChecked = roles.HasFlag(role) };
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
