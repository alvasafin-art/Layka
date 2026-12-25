using Avalonia;
using Avalonia.LogicalTree;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Layka.AI;
using Layka.App.AI;
using static Layka.App.Dialogs.StudioSettingsLayout;

namespace Layka.App.Dialogs;

internal sealed partial class AiSetupWizard
{
    private string apiName = "", endpoint = "", apiKey = "";
    private readonly Dictionary<AiTaskKind, string> assignments = [];
    private int sampleIndex;
    private bool useImageService = true;
    private bool enhancePrompts;
    private string textAddress = "", textKey = "", textModel = "";
    private static readonly string[] TextSamples = ["openai/gpt-4.1-mini", "gpt-4.1-mini", "gemini-2.5-flash"];
    private string TextEndpoint => !useImageService ? textAddress : Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && GeminiImageProfile.IsNativeAddress(uri)
        ? "https://generativelanguage.googleapis.com/v1beta/openai" : endpoint;
    private bool TextConfigured => enhancePrompts && !string.IsNullOrWhiteSpace(textModel) && !string.IsNullOrWhiteSpace(TextEndpoint);
#if DEBUG
    private Action<string, string, string>? applyText;
#endif

    private Control TextService(out TextBox model)
    {
        var addressField = Input(textAddress, "https://api.example.com/v1", v => textAddress = v);
        addressField.Name = "PromptServiceUrl";
        var secret = Input(textKey, "sk-…", v => textKey = v, true);
        secret.Name = "PromptServiceKey";
        var credentials = SetupColumns(Field(T("Адрес API для текста", "Text API URL"), addressField),
            Field(T("Ключ API для текста", "Text API key"), secret));
        credentials.IsVisible = !useImageService;
        var shared = Toggle("ShareApi", T("Общий адрес и ключ", "Share URL and key"), useImageService, value =>
        {
            useImageService = value;
            credentials.IsVisible = !value;
        });
        var sharedRow = Ui.Row(9, shared, Note(T("Использовать адрес и ключ сервиса изображений", "Use the image service URL and key"), size: 12));
        model = Input(textModel, "provider/model-id", v => textModel = v.Trim());
        model.Name = "PromptModelId";
        var modelField = Field(T("ID языковой модели", "Language model ID"), model);
        var format = Input("Chat Completions", "", _ => { });
        format.IsReadOnly = true;
        format.Name = "TextApiFormat";
        var fields = Ui.Column(11, SetupColumns(modelField, Field(T("Формат API для текста", "Text API format"), format)),
            sharedRow, credentials);
        fields.IsVisible = enhancePrompts;
        var title = T("Улучшение промптов", "Prompt enhancement");
        var enable = Toggle("EnablePromptApi", title, enhancePrompts, value =>
        {
            enhancePrompts = value;
            fields.IsVisible = value;
        });
        var heading = Heading(title, 15);
        heading.VerticalAlignment = VerticalAlignment.Center;
        return Ui.Column(11, Columns("*,Auto", heading, enable), fields);
    }
    private sealed record Entry(string Id, string Name, ImageModelRoles Roles)
    {
        internal bool Generates => Roles.HasFlag(ImageModelRoles.Generate);
        internal bool Edits => Roles.HasFlag(ImageModelRoles.Edit);
        internal bool Scales => Roles.HasFlag(ImageModelRoles.Upscale);
        internal bool RemovesBackground => Roles.HasFlag(ImageModelRoles.Cutout);
    }
    private readonly Dictionary<string, ImageApiCatalog.Model> discoveredImages = new(StringComparer.Ordinal);
    private ImageApiConnection? imageConnection;
    private static readonly (string Provider, string Url, Entry Model)[] Samples =
    [
        ("OpenRouter", "https://openrouter.ai/api/v1", new("google/gemini-nano-banana-3", "Nano Banana 3", ImageModelRoles.Generate | ImageModelRoles.Edit)),
        ("OpenAI", "https://api.openai.com/v1", new("gpt-image-2", "GPT Image", ImageModelRoles.Generate | ImageModelRoles.Edit)),
        ("Google Gemini", "https://generativelanguage.googleapis.com", new("gemini-nano-banana-3", "Nano Banana 3", ImageModelRoles.Generate | ImageModelRoles.Edit))
    ];
    private readonly List<Entry> entries = [];
    private Entry? requestedEdit;
    private bool requestedAdd;
#if DEBUG
    internal Control RegionSample(RegionDelivery method)
    {
        var picture = Example("region", T("Область на изображении", "Image region"), 180);
        var box = new Grid { Width = 180, Height = 120, Children = { picture } };
        bool overlay = method == RegionDelivery.Overlay;
        if (overlay) box.Children.Add(new Border { Margin = new Thickness(52, 12, 52, 12),
            BorderBrush = Brushes.Red, BorderThickness = new Thickness(2) });
        var copy = overlay ? T("Рамка будет нарисована на копии изображения.", "The frame is drawn on a copy of the image.")
            : T("В запрос передаются координаты. Изображение останется без разметки.", "The prompt includes coordinates. The image stays unmarked.");
        var legend = Ui.Column(6, Heading(T("1 · Сделать шар синим", "1 · Make the balloon blue"), 13),
            Note(overlay ? copy : "[100, 289, 900, 711]  ·  " + copy, size: 12));
        legend.VerticalAlignment = VerticalAlignment.Center;
        return Columns("Auto,*", box, legend);
    }
    private string CodexLabel => string.IsNullOrWhiteSpace(draft.ImageCodexDisplayName) ? "GPT Image" : draft.ImageCodexDisplayName;
    internal ImageModelChoice? DirectChoiceFor(string id)
    {
        if (id == "cli") return ImageOperationModels.DirectChoice(DirectImageGenerator.From(draft) with
            { Route = ImageGenerationRoute.LocalCodex }, CodexLabel);
        if (entries.FirstOrDefault(entry => id == "api:" + entry.Id) is not { } api) return null;
        return ImageOperationModels.DirectChoice(new DirectImageGenerator(ImageGenerationRoute.DirectApi, "", endpoint, api.Id), api.Name, apiName);
    }
    internal bool RegionsOnly => regionsOnly;
    internal bool EditingFromLibrary { get; private set; }
    private Action returnToLibrary = null!;
    private bool regionsOnly;
    private Action<string, AiTaskKind?> openFiles = null!;
    private Action<int> related = null!;
#endif
    private Action? updateApiAction;
    private Control ApiForm()
    {
        editingEntry = false;
        var models = Ui.Column(12);
        Action? updateSuggestions = null;
        ImageApiCatalog.Model[] suggestions = [];
        var paused = new Dictionary<string, Entry>(StringComparer.Ordinal);
        string? focusModel = null;
        Action? showEditor = null;
        updateApiAction = null;

        var id = Input(demo ? "studio/image-v2" : "", "provider/model-id", _ => {});
        var alias = Input(demo ? T("Моя модель", "My model") : "", T("Название в Layka", "Name in Layka"), _ => {});
        var roleHost = new ContentControl { Name = "ApiRoles" };
        ImageModelRoles selectedRoles = ImageModelRoles.None;
        var warning = Note("", Palette.SettingsWarningText, 12);
        warning.IsVisible = false;
        alias.Name = "ApiAlias";
        id.Name = "ApiId";

        Entry? editing = null;
        var add = Ui.Column(16);
        add.IsVisible = false;
        add.PropertyChanged += (_, e) => { if (e.Property == Control.IsVisibleProperty) editingEntry = add.IsVisible; };
        Button apply = null!;
        void UpdateRoles(bool reset = false)
        {
            var model = id.Text?.Trim() ?? "";
            DirectImageApi? api = null;
            if (!demo && model.Length > 0)
                try { api = ImageApi(); } catch (FormatException) { }
            var fields = discoveredImages.GetValueOrDefault(model)?.Parameters;
            if (reset && api != null)
                selectedRoles = editing?.Id == model ? editing.Roles : ImageModelCapabilities.Defaults(api, model, fields);
            roleHost.Content = ImageApiModelPicker.RolePicker("ApiRole", selectedRoles,
                role => api == null ? null : ImageModelCapabilities.Supports(api, model, fields, role),
                roles => selectedRoles = roles);
        }
        id.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty) { warning.IsVisible = false; UpdateRoles(reset: true); }
        };
        void Edit(Entry? entry)
        {
            showEditor?.Invoke();
            editing = entry;
            alias.Text = entry?.Name ?? (demo ? T("Моя модель", "My model") : "");
            id.Text = entry?.Id ?? (demo ? "studio/image-v2" : "");
            selectedRoles = entry?.Roles ?? (ImageModelRoles.Generate | ImageModelRoles.Edit);
            UpdateRoles();
            warning.IsVisible = false;
            add.IsVisible = true;
            updateApiAction?.Invoke();
            if (!inSettings && wizard.WindowState == WindowState.Normal && Math.Abs(wizard.Height - lastHeight) < 2 && lastHeight < 720)
            {
                var screen = wizard.Screens.ScreenFromWindow(wizard) ?? wizard.Screens.Primary;
                if (screen != null)
                {
                    lastHeight = wizard.Height = Math.Min(740, screen.WorkingArea.Height / screen.Scaling - 55);
                    wizard.Position = new PixelPoint(wizard.Position.X, screen.WorkingArea.Y +
                        Math.Max(0, (screen.WorkingArea.Height - (int)(lastHeight * screen.Scaling)) / 2));
                }
            }
            apply.Content = entry == null ? T("Добавить модель", "Add model") : T("Сохранить изменения", "Save changes");
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (add.IsEffectivelyVisible)
                {
                    if (entry == null) id.Focus(); else alias.Focus();
                    apply.BringIntoView();
                }
            }, Avalonia.Threading.DispatcherPriority.Background);
        }
        string Capabilities(Entry entry)
        {
            if (!demo)
                try { return ImageApiModelPicker.Capabilities(ImageApi(), entry.Id,
                    discoveredImages.GetValueOrDefault(entry.Id)?.Parameters, entry.Roles); }
                catch (FormatException) { }
            return ImageApiModelPicker.RoleSummary(entry.Roles);
        }
        void Refresh()
        {
            models.Children.Clear();
            models.IsVisible = entries.Count > 0 || suggestions.Length > 0;
            updateSuggestions?.Invoke();
            updateApiAction?.Invoke();
            foreach (var model in suggestions)
            {
                var active = entries.FirstOrDefault(row => row.Id == model.Id);
                var entry = active ?? paused.GetValueOrDefault(model.Id) ??
                    new Entry(model.Id, model.Name, ImageModelCapabilities.Confirmed(ImageApi(), model));
                var editSuggested = SetupLink(T("Изменить", "Edit"), () => Edit(entry), 12);
                editSuggested.Name = "EditApi_" + entries.IndexOf(entry);
                models.Children.Add(ImageApiModelPicker.SuggestedRow(entry.Id, entry.Name, Capabilities(entry), active != null,
                    editSuggested, enabled =>
                    {
                        if (enabled) { paused.Remove(entry.Id); entries.Add(entry); }
                        else
                        {
                            if (entry == editing) { add.IsVisible = false; editing = null; }
                            paused[entry.Id] = entry;
                            entries.Remove(entry);
                        }
                        focusModel = entry.Id;
                        Refresh();
                    }, focusModel == entry.Id));
            }
            focusModel = null;
            foreach (var entry in entries.Where(entry => suggestions.All(model => model.Id != entry.Id)))
            {
                var edit = SetupLink(T("Изменить", "Edit"), () => Edit(entry), 12);
                edit.Name = "EditApi_" + entries.IndexOf(entry);
                var remove = SetupLink(T("Убрать", "Remove"), () =>
                {
                    if (entry == editing) { add.IsVisible = false; editing = null; }
                    entries.Remove(entry);
                    Refresh();
                });
                var title = Heading(entry.Name, 14);
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                title.TextWrapping = TextWrapping.NoWrap;
                var detail = Note(Capabilities(entry) +
                    (discoveredImages.TryGetValue(entry.Id, out var item) && item.AcceptsImages == null
                        ? T(" · Поддержка референсов не заявлена", " · Reference support unspecified") : "") +
                    (entry.Name == entry.Id ? "" : " · " + entry.Id), size: 12);
                detail.MaxLines = 2;
                detail.TextTrimming = TextTrimming.CharacterEllipsis;
                var row = Columns("*,Auto,Auto", Ui.Column(6, title, detail), edit, remove);
                ToolTip.SetTip(row, entry.Name + "\n" + entry.Id);
                row.ColumnSpacing = 20;
                models.Children.Add(demo ? row : SettingsGroup(row, 16));
            }
        }
        Refresh();
        var open = AddModelById(() =>
        {
            if (add.IsVisible && editing == null) add.IsVisible = false;
            else Edit(null);
        });
        open.Name = "AddById";
        add.PropertyChanged += (_, e) => { if (e.Property == Control.IsVisibleProperty) { open.IsVisible = !add.IsVisible; updateApiAction?.Invoke(); } };
        add.Children.Add(SetupColumns(Field(T("Название в Layka", "Name in Layka"), alias), Field(T("Идентификатор модели", "Model ID"), id)));
        add.Children.Add(Field(T("Использовать для", "Use for"), roleHost));
        add.Children.Add(Note(T("Проверьте возможности модели у сервиса. Для апскейла и удаления фона нужен совместимый формат запроса.",
            "Check the provider’s model capabilities. Upscaling and background removal require compatible requests."), size: 12));
        add.Children.Add(warning);
        apply = ActionButton("AddModel", T("Добавить модель", "Add model"), () =>
        {
            var key = id.Text?.Trim() ?? "";
            var label = alias.Text?.Trim() ?? "";
            if (key == "" || entries.Any(e => e != editing && e.Id == key))
            {
                warning.Text = T("Укажите уникальный ID модели.", "Enter a unique model ID.");
                warning.IsVisible = true;
                return;
            }
            DirectImageApi? api = null;
            if (!demo)
            {
                try { api = ImageApi(); }
                catch (FormatException)
                {
                    warning.Text = T("Проверьте адрес сервиса.", "Check the service URL.");
                    warning.IsVisible = true;
                    return;
                }
            }
            if (api != null && (selectedRoles == ImageModelRoles.None || ImageModelCapabilities.Available(api, key,
                    discoveredImages.GetValueOrDefault(key)?.Parameters, selectedRoles) == ImageModelRoles.None))
            {
                warning.Text = T("Проверьте ID модели и выберите доступную операцию.", "Check the model ID and select an available operation.");
                warning.IsVisible = true;
                return;
            }
            var updated = new Entry(key, label.Length == 0 ? key : label, selectedRoles);
            if (editing is { } previous && entries.IndexOf(previous) is >= 0 and var index)
            {
                entries[index] = updated;
                foreach (var task in assignments.Keys.ToArray())
                    if (assignments[task] == "api:" + previous.Id) assignments[task] = "api:" + key;
            }
            else entries.Add(updated);
            editing = null;
            warning.IsVisible = add.IsVisible = false;
            id.Text = alias.Text = "";
            Refresh();
        });
        var cancel = SetupLink(T("Отмена", "Cancel"), () => { add.IsVisible = false; editing = null; }, 12);
        add.Children.Add(Ui.Row(16, apply, cancel));
        if (requestedAdd || requestedEdit != null)
        {
            Edit(requestedEdit);
            requestedEdit = null;
            requestedAdd = false;
        }
        var textService = TextService(out var promptModel);
        var sampleServices = Samples.Select(sample => sample.Provider).ToArray();
        var nameInput = Input(apiName, T("Например, Студия", "My studio"), v => apiName = v);
        var urlInput = Input(endpoint, "https://api.example.com/v1", v => { endpoint = v; Refresh(); });
        urlInput.Name = "ImageServiceUrl";
        nameInput.Name = "ImageServiceName";
        var name = Field(T("Название подключения", "Connection name"), nameInput);
        var samplePicker = Pick(sampleServices, sampleIndex, v =>
        {
            var previous = Samples[sampleIndex];
            if (useImageService && promptModel.Text == TextSamples[sampleIndex] && urlInput.Text == previous.Url)
                promptModel.Text = textModel = TextSamples[v];
            sampleIndex = v;
            if (urlInput.Text != previous.Url || add.IsVisible) return;
            var sample = Samples[v];
            if (nameInput.Text == previous.Provider) nameInput.Text = apiName = sample.Provider;
            urlInput.Text = endpoint = sample.Url;
            if (entries.IndexOf(previous.Model) is >= 0 and var i && !entries.Any(e => e.Id == sample.Model.Id))
                entries[i] = sample.Model;
            Refresh();
        });
        samplePicker.Name = "ApiFormat";
        var picker = new ImageProtocolPicker("ApiFormat");
        var format = Field(demo ? T("Сервис", "Service") : T("Протокол", "Protocol"),
            demo ? samplePicker : SetupInput(picker.Control));
        var url = Field(T("Базовый адрес API", "API base URL"), urlInput);
        var keyInput = Input(apiKey, !demo && ReusingApi ? T("Сохранённый ключ можно оставить", "Keep the saved key or enter a new one") : "sk-…", v => apiKey = v, true);
        if (!demo && !ReusingApi) keyInput.PlaceholderText = T("Вставьте ключ сервиса", "Paste your service key");
        keyInput.Name = "ImageServiceKey";
        var keyField = Field(T("Ключ API", "API key"), keyInput);
        if (!demo)
        {
            var presets = ImageProtocolPicker.Services;
            var selectedProvider = ImageProtocolPicker.ServiceIndex(presets, endpoint,
                providerOverride ?? imageConnection?.Provider ?? ImageApiProvider.Automatic);
            var syncingService = false;
            var editAddress = SetupLink(T("Изменить адрес API", "Change API URL"), () =>
            {
                url.IsVisible = true;
                urlInput.Focus();
            });
            editAddress.Click += (_, _) => editAddress.IsVisible = false;
            url.IsVisible = presets[selectedProvider].Url.Length == 0;
            editAddress.IsVisible = !url.IsVisible;
            Button choose = null!;
            var provider = SetupInput(new ComboBox { ItemsSource = presets.Select(item => item.Name).ToArray(),
                SelectedIndex = selectedProvider, FontSize = 12 });
            void ChooseService(int index)
            {
                var selected = presets[index];
                keyInput.Text = apiKey = "";
                providerOverride = selected.Provider;
                protocolPreference = ImageApiProtocol.Automatic;
                nameInput.Text = apiName = selected.Url.Length > 0 ? selected.Name : "";
                syncingService = true;
                urlInput.Text = endpoint = selected.Url;
                syncingService = false;
                url.IsVisible = selected.Url.Length == 0;
                editAddress.IsVisible = !url.IsVisible;
                RefreshProtocol();
                Avalonia.Threading.Dispatcher.UIThread.Post(() => (url.IsVisible ? urlInput : keyInput).Focus());
            }
            provider.Name = "ImageServiceProvider";
            var information = Note("", size: 12);
            information.VerticalAlignment = VerticalAlignment.Center;
            information.Name = "ImageServiceStatus";
            CancellationTokenSource? pendingCheck = null;
            var check = SetupLink(T("Обновить модели", "Refresh models"), () => { });
            var modelTitle = Heading(T("Модели", "Models"), 17);
            StackPanel modelSection = null!;
            check.Name = "CheckImageService";
            var manual = SetupLink(T("Ввести ID", "Enter ID"), () => Edit(null));
            manual.Name = "EnterImageModelId";
            var extra = Disclosure(T("Дополнительно", "Advanced"),
                Ui.Column(12, editAddress, SetupColumns(name, format), open, add, textService), out var extraToggle);
            choose = SetupLink(T("Все модели", "All models"), () => _ = PickModels());
            choose.Name = "ChooseImageModels";
            showEditor = () => extraToggle.IsChecked = true;
            modelTitle.VerticalAlignment = VerticalAlignment.Center;
            var retry = SetupLink(T("Повторить", "Retry"), () => { });
            retry.Click += (_, _) => _ = Discover(false);
            retry.IsVisible = false;
            var catalogHeading = Columns("*,Auto,Auto,Auto", modelTitle, choose, check, manual);
            catalogHeading.ColumnSpacing = 20;
            modelSection = Ui.Column(12, catalogHeading, models);
            check.Click += (_, _) => _ = Discover(false);
            var checkRow = Columns("*,Auto", information, retry);
            checkRow.ColumnSpacing = 18;
            void UpdateSectionsVisibility() => checkRow.IsVisible = !string.IsNullOrWhiteSpace(information.Text);
            information.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) UpdateSectionsVisibility(); };
            UpdateSectionsVisibility();
            void UpdateSections()
            {
                manual.IsVisible = !add.IsVisible && !extraToggle.IsChecked.GetValueOrDefault() && ImageScope() != null;
                modelSection.IsVisible = manual.IsVisible || entries.Count > 0 || suggestions.Length > 0 || choose.IsVisible || check.IsVisible;
            }
            extraToggle.IsCheckedChanged += (_, _) => UpdateSections();
            add.PropertyChanged += (_, change) => { if (change.Property == Control.IsVisibleProperty) UpdateSections(); };
            updateSuggestions = UpdateRecommendations;

            void AddSelected(IEnumerable<ImageApiCatalog.Model> selection)
            {
                var api = ImageApi();
                foreach (var model in selection)
                    if (entries.All(entry => entry.Id != model.Id))
                        entries.Add(new(model.Id, model.Name, ImageModelCapabilities.Defaults(api, model.Id, model.Parameters, manual: false)));
                Refresh();
            }

            async Task PickModels()
            {
                if (ImageScope() is not { } scope) return;
                var api = ImageApi();
                var selected = await ImageApiModelPicker.Show(wizard, api, apiName, discoveredImages.Values,
                    entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal));
                if (selected == null || ImageScope() != scope) return;
                AddSelected(selected);
                UpdateRecommendations();
            }

            void UpdateRecommendations()
            {
                choose.IsVisible = choose.IsEnabled = discoveredImages.Values.Any(model => model.ProducesImages != false &&
                    entries.All(entry => entry.Id != model.Id) && suggestions.All(item => item.Id != model.Id) &&
                    model.Parameters?.ContainsKey(ImageApiCatalog.MissingFromCatalog) != true);
                UpdateSections();
            }
            UpdateRecommendations();
            var loadedScope = ImageScope();
            string? ImageScope()
            {
                try { return ImageApi().CredentialEndpoint.AbsoluteUri + "|" + ImageApi().CatalogProvider; }
                catch (FormatException) { return null; }
            }
            async Task Discover(bool debounce)
            {
                pendingCheck?.Cancel();
                using var checkLifetime = new CancellationTokenSource();
                pendingCheck = checkLifetime;
                var token = checkLifetime.Token;
                try
                {
                    var secret = apiKey.Trim();
                    if (secret.Length == 0 && ReusingApi)
                        secret = imageConnection!.ReadKey(ImageApi().CredentialEndpoint) ?? "";
                    var currentScope = ImageScope();
                    information.Foreground = Palette.Secondary;
                    check.IsVisible = retry.IsVisible = false;
                    check.IsEnabled = currentScope != null && (ImageApi().UsesExamples || ImageApi().HasAccess(secret));
                    if (!check.IsEnabled)
                    {
                        information.Text = currentScope == null && secret.Length > 0
                            ? T("Проверьте адрес сервиса.", "Check the service URL.") : "";
                        UpdateSections();
                        return;
                    }
                    UpdateSections();
                    var api = ImageApi();
                    if (!api.UsesExamples)
                    {
                        information.Text = T("Проверяем подключение…", "Checking connection…");
                        if (debounce) await Task.Delay(450, token);
                        information.Text = T("Читаем каталог моделей…", "Reading model catalog…");
                    }
                    var result = await ImageApiCatalog.DiscoverAsync(api, secret, token);
                    var found = result.Models;
                    token.ThrowIfCancellationRequested();
                    if (ImageScope() != currentScope) return;
                    foreach (var previous in discoveredImages.Where(pair => result.FromCatalog && entries.Any(entry => entry.Id == pair.Key) &&
                        found.All(model => model.Id != pair.Key)).ToArray())
                    {
                        var fields = new Dictionary<string, string[]>(previous.Value.Parameters ?? new(), StringComparer.Ordinal)
                            { [ImageApiCatalog.MissingFromCatalog] = ["true"] };
                        discoveredImages[previous.Key] = previous.Value with { Parameters = fields };
                    }
                    var seen = found.Select(model => model.Id).ToHashSet(StringComparer.Ordinal);
                    var registered = entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
                    foreach (var stale in discoveredImages.Keys.Where(id => !seen.Contains(id) && !registered.Contains(id)).ToArray())
                        discoveredImages.Remove(stale);
                    foreach (var model in found)
                        if (result.FromCatalog || !discoveredImages.ContainsKey(model.Id)) discoveredImages[model.Id] = model;
                    suggestions = ImageApiModelPicker.Recommend(found, api, service.Engines);
                    if (string.IsNullOrWhiteSpace(apiName)) nameInput.Text = apiName = api.CredentialEndpoint.IdnHost;
                    information.Text = ImageApiModelPicker.DiscoveryStatus(api, result);
                    check.IsVisible = !api.UsesExamples;
                    check.Content = T("Обновить", "Refresh");
                    UpdateRecommendations();
                    Refresh();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (error is InvalidOperationException or FormatException or HttpRequestException or
                    IOException or InvalidDataException or System.Text.Json.JsonException or OperationCanceledException or
                    UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                {
                    if (token.IsCancellationRequested) return;
                    retry.IsVisible = true;
                    information.Foreground = Palette.SettingsWarningText;
                    information.Text = error switch
                    {
                        InvalidOperationException or FormatException => Locale.Message(error.Message),
                        OperationCanceledException => T("Каталог не ответил вовремя. Повторите проверку.", "The catalog timed out. Try again."),
                        _ => T("Каталог недоступен. Проверьте адрес или добавьте модель по ID.",
                            "The catalog is unavailable. Check the URL or add a model by ID.")
                    };
                }
                finally { if (pendingCheck == checkLifetime) { pendingCheck = null; UpdateSections(); } }
            }
            void Invalidate()
            {
                var scope = ImageScope();
                if (scope != loadedScope)
                {
                    loadedScope = scope;
                    keyInput.Text = apiKey = "";
                    editing = null;
                    add.IsVisible = false;
                    entries.Clear();
                    discoveredImages.Clear();
                    suggestions = [];
                    paused.Clear();
                    UpdateRecommendations();
                    Refresh();
                }
                _ = Discover(true);
            }
            urlInput.PropertyChanged += (_, e) =>
            {
                if (e.Property != TextBox.TextProperty || syncingService) return;
                endpoint = urlInput.Text ?? "";
                (providerOverride, protocolPreference) = ImageApiProviders.ForAddressEdit(e.OldValue as string, endpoint,
                    providerOverride ?? imageConnection?.Provider ?? ImageApiProvider.Automatic, protocolPreference);
                RefreshProtocol();
                Invalidate();
            };
            void RefreshProtocol()
            {
                var current = providerOverride ?? (ReusingApi ? imageConnection!.Provider : ImageApiProvider.Automatic);
                syncingService = true;
                provider.SelectedIndex = ImageProtocolPicker.ServiceIndex(presets, endpoint, current);
                syncingService = false;
                format.IsVisible = picker.Refresh(endpoint, current, protocolPreference);
                if (Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.IsLoopback)
                    keyInput.PlaceholderText = T("Необязательно для локального API", "Optional for a local API");
                else keyInput.PlaceholderText = ReusingApi ? T("Сохранённый ключ можно оставить", "Keep the saved key or enter a new one")
                    : T("Вставьте ключ сервиса", "Paste your service key");
            }
            provider.SelectionChanged += (_, _) =>
            {
                if (syncingService || provider.SelectedIndex < 0) return;
                ChooseService(provider.SelectedIndex);
                Invalidate();
            };
            picker.Changed += selected =>
            {
                providerOverride = ImageApiProviders.ForProtocol(endpoint,
                    providerOverride ?? imageConnection?.Provider ?? ImageApiProvider.Automatic, selected);
                protocolPreference = selected;
                RefreshProtocol();
                Invalidate();
            };
            RefreshProtocol();
            keyInput.PropertyChanged += (_, e) =>
            {
                if (e.Property != TextBox.TextProperty) return;
                apiKey = keyInput.Text ?? "";
                _ = Discover(true);
            };
            var serviceField = Field(T("Сервис", "Service"), provider);
            var serviceLine = SetupColumns(serviceField, url);
            void ResizeService() => Grid.SetColumnSpan(serviceField, url.IsVisible ? 1 : 2);
            url.PropertyChanged += (_, e) => { if (e.Property == Control.IsVisibleProperty) ResizeService(); };
            ResizeService();
            var form = Ui.Column(26, Ui.Column(16, serviceLine, Ui.Column(8, keyField, checkRow), extra), modelSection);
            models.IsVisible = entries.Count > 0 || suggestions.Length > 0;
            form.AttachedToVisualTree += (_, _) =>
            {
                provider.Focus();
                _ = Discover(true);
            };
            form.DetachedFromVisualTree += (_, _) => pendingCheck?.Cancel();
            extraToggle.Name = "ImageServiceAdvanced";
            if (add.IsVisible) extraToggle.IsChecked = true;
            return form;
        }
        var connection = Ui.Column(16, SetupColumns(name, format), SetupColumns(url, keyField));
        if (inSettings) return Ui.Column(36, connection,
            Ui.Column(10, Heading(T("Модели для изображений", "Image models"), 15), models, open, add), textService);
        var advice = Note(T("Для создания и правки рекомендуем Nano Banana 3. Доступные операции зависят от поставщика API.",
            "We recommend Nano Banana 3 for creation and editing. Supported operations depend on your API provider."));
        var modelHeader = Ui.Column(7, Heading(T("Модели для изображений", "Image models"), 17), advice);
        var editor = new Border { Background = Palette.Panel, CornerRadius = Palette.SettingsCardRadius,
            Padding = new Thickness(20, 18), Child = add, IsVisible = add.IsVisible };
        var section = Ui.Column(22, modelHeader, models, open, editor);
        void ShowEditor()
        {
            editor.IsVisible = add.IsVisible;
            models.IsVisible = !add.IsVisible && entries.Count > 0;
            textService.IsVisible = !add.IsVisible;
            actions.IsEnabled = !add.IsVisible;
        }
        add.PropertyChanged += (_, e) => { if (e.Property == Control.IsVisibleProperty) ShowEditor(); };
        models.Children.CollectionChanged += (_, _) => models.IsVisible = !add.IsVisible && entries.Count > 0;
        ShowEditor();
        return Ui.Column(36, connection, section, textService);
    }
    private string DownloadLabel()
    {
        if (!demo && comfy != "install" || comfy == "cloud") return "";
        if (!demo) return Size(DownloadBytes(SelectedProfiles.Where(p => !p.PaidApi).SelectMany(p => Plan(p))));
        double bytes = 0;
        foreach (var p in SelectedProfiles.Where(p => !p.PaidApi && !(comfy == "address" && p.Id == "ideogram-4.6-dev")))
        {
            var size = Describe(p.Id).Size;
            if (!double.TryParse(size.Split(' ')[0], System.Globalization.NumberStyles.AllowDecimalPoint,
                    System.Globalization.CultureInfo.InvariantCulture, out var gb)) return T("Уточняется", "Pending");
            bytes += gb * 1e9;
        }
        return bytes > 0 ? "≈ " + Size((long)bytes) : T("Без загрузки", "No download");
    }
    private Control Review()
    {
        var list = Ui.Column(11, Note(T("Скачаются только недостающие файлы. Размеры загрузок указаны приблизительно.",
            "Only missing files are downloaded. Download sizes are estimates.")));
        void Row(string key, string title, string description, string size = "")
        {
            var edit = SetupLink(T("Изменить", "Edit"), () => { reviewing = true; Go(key); }, 13);
            edit.Name = "Edit_" + key;
            var row = Columns("*,Auto,Auto", Ui.Column(5, Heading(title, 15), Note(description)), Note(size), edit);
            row.ColumnSpacing = 20;
            list.Children.Add(new Border { Child = row, Padding = new Thickness(0, 10, 0, 16),
                BorderBrush = Palette.SettingsLine, BorderThickness = new Thickness(0, 0, 0, 1) });
        }
        if (source == "comfy")
        {
            Row("comfy", comfy == "cloud" ? "Comfy Cloud" : "ComfyUI", comfy switch
            {
                "cloud" => T("Оплата кредитами Comfy", "Comfy credits"), "install" => DeviceName + " · " + folder, _ => address
            }, comfy == "install" && Package(Device) is { } build ? Size(build.Size) : "");
            var models = SelectedProfiles.Select(p => p.ModelName).ToArray();
            Row("models", T("Создание и редактирование", "Create and edit"),
                models.Length > 0 ? string.Join(" · ", models) : T("Модели не выбраны", "No models selected"), DownloadLabel());
            if (!demo && HasTools) Row("tools", T("Дополнительные инструменты", "Additional tools"),
                selectedTools.Count + extra.Count > 0 ? string.Join(" · ", selectedTools.Values.Select(c => c.Name)
                    .Concat(Additional.Select(t => t.Title))) : T("Не выбраны", "None selected"), comfy == "install" && extra.Count > 0 ? ExtraSize() : "");
            if (demo && comfy != "cloud") Row("tools", T("Дополнительные инструменты", "Additional tools"),
                extra.Count > 0 ? string.Join(" · ", Additional.Select(t => t.Title)) : T("Не выбраны", "None selected"),
                extra.Count == 0 ? "" : ExtraSize());
        }
        if (source == "api") Row("api", apiName, string.Join(" · ", entries.Select(e => e.Name)) +
            (TextConfigured ? T(" · Промпты — ", " · Prompts — ") + textModel : ""));
        if (source == "cli") Row("cli", "Codex CLI", T("На этом компьютере", "On this computer"));
        var selected = new List<string> { T("Выделение объектов и удаление фона", "Object selection and background removal") };
        if (tools.Contains("4x NMKD Siax 200k")) selected.Add(T("Апскейл", "Upscale"));
        if (tools.Contains("Depth Anything V2 Small") || tools.Contains(Light)) selected.Add(T("Туман и размытие", "Fog and blur"));
        if (tools.Contains(Light)) selected.Add(T("Изменение освещения", "Change lighting"));
        if (tools.Contains(Geometry)) selected.Add(T("Смарт-мокап и ракурс", "Mockup and viewpoint"));
        Row("local", T("Инструменты Layka", "Layka tools") + " · " + PackageName(geometryChoice == 1), string.Join(" · ", selected), Size(MissingBytes(Selection.Concat(tools))));
        list.Children.Add(LocalDetails());
        if (!demo && source == "comfy" && comfy == "install")
            list.Children.Add(Note(T("С учётом распаковки ≈ ", "Including extraction ≈ ") + Size(RequiredBytes) +
                T("  ·  Свободно ", "  ·  Available ") + Size(FreeBytes)));

        if (!demo)
        {
            var download = MissingBytes(Selection.Concat(tools)) + (source == "comfy" && comfy == "install" ? ServerBytes : 0);
            if (download > 0 || MayNeedExtraRuntime)
                list.Children.Add(Note(InstallProgress.Summary(download, MayNeedExtraRuntime)));
        }
        if (removals.Count > 0) list.Children.Add(Note(T("Будут удалены · ", "To remove · ") + string.Join(", ", removals), Palette.Accent));
        if (source == "comfy" && comfy == "install") list.Children.Add(Note(T("Сначала установятся инструменты Layka. Редактором можно пользоваться, пока остальные файлы загружаются в фоне.",
            "Layka tools install first. You can use the editor while the remaining files download in the background.")));
        return list;
    }
    private IEnumerable<EngineProfile> SelectedProfiles => Generators.Where(p => chosen.Contains(p.Id) && (!demo || comfy != "cloud" || p.PaidApi));
#if DEBUG
    private async void OpenSettings(int page = 6)
    {
        hasComfy |= source == "comfy" && comfy != "cloud";
        hasCloud |= source == "comfy" && comfy == "cloud";
        hasApi |= source == "api";
        hasCli |= source == "cli";
        library = source switch { "comfy" => hasComfy ? "ComfyUI" : "Cloud", "api" => "API", "cli" => "CLI", _ => "Layka" };
        if (!TextConfigured && draft.EnhancerProvider == "direct")
        {
            draft.EnhancerProvider = null;
            draft.EnhancerUseCompatibleApi = false;
            draft.EnhancerApiModel = draft.EnhancerApiUrl = draft.EnhancerApiDisplayName = "";
        }
        if (source == "api" && TextConfigured)
        {
            draft.EnhancerProvider = "direct";
            draft.EnhancerUseCompatibleApi = true;
            draft.EnhancerApiUrl = TextEndpoint;
            draft.EnhancerApiModel = textModel;
            draft.EnhancerApiDisplayName = useImageService ? apiName : T("API для текста", "Text API");
        }
        draft.Language = Locale.Language;
        draft.ComfyServerUrl = Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? address : "http://127.0.0.1:8188";
        draft.Theme = ((App)Application.Current!).CurrentTheme;
        inSettings = true;
        try { await AiDialogs.SettingsDialog(wizard, draft, service, page); }
        finally { inSettings = false; Render(); }
    }
    internal void ConfigureSettings(DialogWindow settings)
    {
        settings.Title += T(" · Предпросмотр", " · Preview");
        settings.FooterButtons.Children.Clear();
        ShowProgress(settings);
        settings.FooterButtons.Children.Add(ActionButton("ClosePreview", T("Закрыть", "Close"), () => settings.Close(false)));
        settings.CanAccept = false;
    }
    internal bool ShowSettings(StudioSettingsPages pages, TextBlock scope, Action<int> navigate, Action modelsPage, Func<Control> cliEditor, Action<string, string, string> setText, Action<string, AiTaskKind?> files)
    {
        openFiles = (id, task) =>
        {
            regionsOnly = id == "cli" || id.StartsWith("api:") || service.Engines.Find(id)?.PaidApi == true;
            files(id, task);
        };
        related = navigate;
        applyText = setText;
        returnToLibrary = modelsPage;
        if (pages.SelectedIndex != 0) EditingFromLibrary = false;
        refreshInventory = null;
        var index = pages.SelectedIndex;
        if (index == 7)
            foreach (var button in pages.GetLogicalDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("Install") == true))
                button.IsEnabled = false;
        if (index == 8)
        {
            scope.Text = regionsOnly ? T("Способ передачи областей задаётся для этой модели.", "Region delivery is set for this model.") : T("Варианты файлов показаны на примере. Реальный список предоставляет ComfyUI.", "Sample files. ComfyUI supplies the actual list.");
            return true;
        }
        if (index is not (0 or 1 or 5 or 6)) return false;
        scope.Text = T("Предпросмотр · настройки не сохраняются в профиль", "Preview · changes are not saved to your profile");
        var body = Ui.Column(index == 6 ? 24 : 16);
        body.Margin = new Thickness(34, index is 1 or 6 ? 32 : 25, 34, 20);
        pages.Content = Scroll(body);
        void Refresh()
        {
            body.Children.Clear();
            body.Children.Add(Heading(index == 1 ? "Models" : index == 6 ? "Operations" : "Connections", 25));
            body.Children.Add(index switch
            {
                1 => Library(Refresh),
                6 => Operations(() => pages.SelectedIndex = 1),
                _ => Connections(Refresh, cliEditor)
            });
        }
        if (index is 1 or 6) refreshInventory = Refresh;
        Refresh();
        return true;
    }

    private Control Connections(Action render, Func<Control> cliEditor)
    {
        var list = Ui.Column(10);
        void Connection(string id, string label, string description, bool connected, Func<Control> form, Action save)
        {
            var expanded = activeConnection == id;
            var button = ActionButton("Connect_" + id, expanded ? T("Свернуть", "Collapse") :
                connected ? T("Настроить", "Configure") : T("Подключить", "Connect"), () =>
            {
                if (id == "Comfy" && comfy == "cloud") comfy = "address";
                activeConnection = expanded ? null : id;
                render();
            });
            button.Width = 120;
            var col = Ui.Column(13, Columns("*,Auto", Ui.Column(5, Heading(label, 15),
                Note(description, connected ? Palette.SettingsSuccessText : Palette.Secondary)), button));
            if (expanded)
            {
                col.Children.Add(form());
                var apply = ActionButton("Apply_" + id, T("Готово", "Done"), () =>
                {
                    save();
                    activeConnection = null;
                    if (id is "API" or "CLI" && EditingFromLibrary)
                    {
                        returnToLibrary();
                        return;
                    }
                    render();
                }, true);
                apply.HorizontalAlignment = HorizontalAlignment.Right;
                col.Children.Add(apply);
            }
            var card = Card(col, 16);
            if (expanded && id == "CLI") card.Loaded += (_, _) => card.BringIntoView();
            list.Children.Add(card);
        }
        Connection("Comfy", "ComfyUI", hasComfy ? address : T("Сервер по адресу или установка на этот компьютер", "Connect by URL or install here"),
            hasComfy, () => ComfyForm(render, true), () => hasComfy = true);
        Connection("Cloud", "Comfy Cloud", hasCloud ? T("Подключено", "Connected") : T("Облачный аккаунт Comfy", "Comfy cloud account"),
            hasCloud, () => Field(T("Ключ Comfy Cloud", "Comfy Cloud key"), Input(cloudKey, "comfy-…", v => cloudKey = v, true)), () => hasCloud = true);
        Connection("API", hasApi ? apiName + " · API" : "API", T("Модели для работы с изображениями и улучшения промптов", "Models for image tasks and prompt enhancement") + (hasApi ? " · " + endpoint : ""),
            hasApi, ApiForm, () =>
            {
                hasApi = true;
                if (TextConfigured) applyText?.Invoke(TextEndpoint, textModel, useImageService ? apiName : T("API для текста", "Text API"));
                else if (!enhancePrompts) applyText?.Invoke("", "", "");
            });
        Connection("CLI", "Codex CLI", hasCli ? T("Подключено", "Connected") : T("Через подписку Codex", "Use your Codex subscription"),
            hasCli, cliEditor, () => hasCli = true);
        return list;
    }
    private Control Library(Action render)
    {
        var tabs = Tabs(library, id => { library = id; render(); }, ("Layka", "Layka", true), ("ComfyUI", "ComfyUI", hasComfy),
            ("Cloud", "Comfy Cloud", hasCloud), ("API", "API", hasApi), ("CLI", "Codex CLI", hasCli));
        tabs.Margin = new Thickness(0, 0, 0, 14);
        var list = Ui.Column(13, tabs);
        if (library == "Layka") list.Children.Add(BuiltInLibrary(render));
        else if (library == "CLI")
        {
            list.Children.Add(Card(Columns("*,Auto,Auto", Ui.Column(4, Heading(CodexLabel), Note("gpt-image-2")),
                SetupLink(T("Области", "Regions"), () => openFiles("cli", null), 13),
                ActionButton("CliSettings", T("Настроить", "Configure"), () => { activeConnection = "CLI"; EditingFromLibrary = true; related(0); }))));
        }
        else if (library == "API")
        {
            void Manage(Entry? entry)
            {
                activeConnection = "API";
                EditingFromLibrary = true;
                requestedAdd = entry == null;
                requestedEdit = entry;
                related(0);
            }
            list.Children.Add(Columns("*,Auto", Heading(apiName, 16), ActionButton("ApiAdd", T("Добавить модели", "Add models"), () => Manage(null))));
            foreach (var entry in entries)
            {
                var areas = SetupLink(T("Области", "Regions"), () => openFiles("api:" + entry.Id, null), 13);
                areas.Name = "ApiRegions_" + entries.IndexOf(entry);
                areas.IsVisible = entry.Edits;
                list.Children.Add(Card(Columns("*,Auto,Auto", Ui.Column(4, Heading(entry.Name), Note(entry.Id)), areas,
                    SetupLink(T("Изменить", "Edit"), () => Manage(entry), 13))));
            }
        }
        else list.Children.Add(ComfyLibrary(render));
        return list;
    }

    private Control Operations(Action libraryPage)
    {
        var advanced = Ui.Column(12);
        Control Row(AiTaskKind task, string title)
        {
            var options = Options(task).ToArray();
            var selected = assignments.GetValueOrDefault(task) ?? (task == AiTaskKind.GenerateImage ? null : assignments.GetValueOrDefault(AiTaskKind.ImageEdit));
            var waiting = Generators.FirstOrDefault(p => Pending(p.Id) && Tasks(p).Contains(task));
            if (waiting != null && selected == null && !options.Any(o => o.Group == "ComfyUI"))
                return Columns("2*,3*", Note(title, Palette.Foreground), Note(waiting.ModelName + T(" · установка…", " · installing…"), size: 12));
            Control choice = options.Length > 0 ? GroupedPicker(task, options, selected, key =>
            {
                assignments[task] = key;
                if (task == AiTaskKind.ImageEdit) Populate();
            }) : SetupLink(T("Открыть библиотеку моделей", "Open model library"), libraryPage, 12);
            return Columns("2*,3*", Note(title, Palette.Foreground), choice);
        }
        void Populate()
        {
            advanced.Children.Clear();
            foreach (var task in EditTasks)
                advanced.Children.Add(Row(task, Locale.T(task.DisplayName())));
        }
        Populate();
        return OperationLayout(Row, advanced, () => related(2));
    }
#endif
}
