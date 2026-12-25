using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Layka.App.AI;
using static Layka.App.Dialogs.StudioSettingsLayout;

namespace Layka.App.Dialogs;

/// <summary>Connection-scoped model names and IDs are staged until the settings window is saved.</summary>
internal sealed class ConnectionModelCatalog
{
    private sealed class Entry(string id, string name, ImageModelRoles roles = ImageModelRoles.Generate | ImageModelRoles.Edit)
    {
        internal string Id = id;
        internal string Name = name;
        internal ImageModelRoles Roles = roles;
        internal bool Upscale => Roles.HasFlag(ImageModelRoles.Upscale);
        internal bool Cutout => Roles.HasFlag(ImageModelRoles.Cutout);
    }

    private readonly Dictionary<string, Dictionary<string, string>> saved;
    private readonly Dictionary<string, List<Entry>> drafts = new(StringComparer.Ordinal);
    private readonly Func<(Uri Credential, Uri Models)> address;
    private readonly Func<Uri, string?> credential;
    private readonly Func<DirectImageApi>? imageApi;
    private readonly Func<Uri, string>? catalogScope;
    private readonly EngineCatalog? engines;
    private readonly Dictionary<string, ImageApiCatalog.Discovery> discovery = new(StringComparer.Ordinal);
    private readonly Button? recommend, choose;
    private readonly Dictionary<(string Scope, string Id), Entry> paused = [];
    private string? focusModel;
    private readonly TextBlock modelHeading = Heading("Models", 17);
    private readonly TextBlock hint = Caption("");
    private Entry? expanded;
    internal Action? OpenOperations { get; set; }
    private readonly Button? assign;
    private CancellationTokenSource? activeFetch;
    private readonly bool images;
    private readonly bool compactSetup;
    private readonly CancellationToken lifetime;
    private readonly string legacyModel;
    private readonly string? legacyScope;
    private readonly StackPanel rows = Ui.Column(6);
    private readonly TextBlock status = Caption("");
    private readonly Button fetch;
    private readonly Button add;
    private readonly Button reset;
    private bool checkedConnection;
    private bool failed;
    private string? current;
    private int revision;
    private readonly Dictionary<string, string[]> efforts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> generationOnly;
    private readonly Dictionary<string, HashSet<string>> savedCutouts, savedUpscalers;
    private readonly Dictionary<string, Dictionary<string, ImageApiRate>> rates;
    private readonly Dictionary<string, Dictionary<string, Dictionary<string, string[]>>> imageParameters;
    private readonly Func<string, string, ImageModelRoles>? assignedRoles;
    internal IReadOnlySet<string>? GenerationOnly => current == null ? null : generationOnly.GetValueOrDefault(current);
    internal IReadOnlySet<string> Cutouts => current == null ? new HashSet<string>() :
        Entries().Where(row => row.Cutout && !string.IsNullOrWhiteSpace(row.Id)).Select(row => row.Id.Trim()).ToHashSet(StringComparer.Ordinal);

    internal IReadOnlySet<string> Upscalers => current == null ? new HashSet<string>() :
        Entries().Where(row => row.Upscale && !string.IsNullOrWhiteSpace(row.Id)).Select(row => row.Id.Trim()).ToHashSet(StringComparer.Ordinal);
    internal Dictionary<string, HashSet<string>> SaveImageCapabilities() => new(generationOnly, StringComparer.Ordinal);
    internal Control View { get; }
    internal SettingsStatus? CheckStatus => checkedConnection || failed
        ? Status(status.Text ?? "", checkedConnection, failed) : null;
    internal event Action? CheckChanged;
    internal bool? Connected => failed ? false : checkedConnection ? true : null;
    internal string CheckMessage => string.IsNullOrEmpty(status.Text) ? "Connection has not been checked" : status.Text;
    internal string[]? ReasoningFor(string id) => efforts.GetValueOrDefault(id);

    internal static string CheckError(Exception error) => Locale.Message(error switch
    {
        HttpRequestException { InnerException: System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused } }
            => "The API server refused the connection.",
        HttpRequestException or IOException => "Could not connect to the API.",
        OperationCanceledException => "The API catalog request timed out.",
        JsonException or InvalidDataException => "The API returned an invalid model catalog.",
        _ => error.Message
    });

    internal ConnectionModelCatalog(Dictionary<string, Dictionary<string, string>> saved,
        TextBox endpoint, TextBox key, TextBox selectedModel, Func<(Uri Credential, Uri Models)> address,
        Func<Uri, string?> credential, CancellationToken lifetime, bool images = false, bool compactSetup = false,
        Dictionary<string, HashSet<string>>? savedGenerationOnly = null,
        Dictionary<string, HashSet<string>>? savedCutouts = null,
        Dictionary<string, HashSet<string>>? savedUpscalers = null,
        Dictionary<string, Dictionary<string, ImageApiRate>>? savedRates = null,
        Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>? savedImageParameters = null,
        Func<DirectImageApi>? imageApi = null, Func<Uri, string>? catalogScope = null, EngineCatalog? engines = null,
        Func<string, string, ImageModelRoles>? assignedRoles = null)
    {
        this.saved = saved;
        this.imageApi = imageApi;
        this.catalogScope = catalogScope;
        this.engines = engines;
        this.assignedRoles = assignedRoles;
        this.address = address;
        this.credential = credential;
        this.images = images;
        this.compactSetup = compactSetup;
        this.lifetime = lifetime;
        generationOnly = savedGenerationOnly == null ? new(StringComparer.Ordinal) : new(savedGenerationOnly, StringComparer.Ordinal);
        this.savedUpscalers = savedUpscalers ?? [];
        this.savedCutouts = savedCutouts ?? [];
        rates = savedRates == null ? new(StringComparer.Ordinal) : new(savedRates, StringComparer.Ordinal);
        imageParameters = savedImageParameters == null ? new(StringComparer.Ordinal) : new(savedImageParameters, StringComparer.Ordinal);
        legacyModel = selectedModel.Text?.Trim() ?? "";
        try
        {
            var endpointScope = address().Credential;
            legacyScope = catalogScope?.Invoke(endpointScope) ?? endpointScope.AbsoluteUri;
        }
        catch (FormatException) { }
        fetch = compactSetup ? SetupLink("Get available models", () => { }) : Ui.TextButton("Get available models", () => { });
        status.IsVisible = false;
        fetch.Name = images ? "FetchImageApiModels" : "FetchTextApiModels";
        void AddEntry()
        {
            if (current == null) return;
            expanded = new("", "");
            Entries().Add(expanded);
            Render();
        }
        add = compactSetup ? Ui.TextButton("Add model", AddEntry) : AddModelById(AddEntry);
        add.Name = images ? "AddImageApiModel" : "AddTextApiModel";
        reset = SetupLink("Reset catalog", () =>
        {
            if (current == null) return;
            drafts.Remove(current);
            Render();
        });
        reset.Padding = new Thickness(5, 2);
        fetch.Click += async (_, _) =>
        {
            var requestedRevision = revision;
            try { await FetchAsync(lifetime); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) when (error is InvalidOperationException or FormatException or HttpRequestException or OperationCanceledException or
                JsonException or IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                if (requestedRevision == revision) SetCheckStatus(CheckError(error), failed: true);
            }
        };
        fetch.Classes.Add("flat");
        if (compactSetup) add.HorizontalAlignment = HorizontalAlignment.Stretch;
        var toolbar = new WrapPanel { ItemSpacing = 5, LineSpacing = 4 };
        if (!images) toolbar.Children.Add(reset);
        toolbar.Children.Add(fetch);
        if (images)
        {
            choose = Ui.TextButton("Choose models", () => _ = ChooseModels());
            choose.Name = "ChooseImageModels";
            toolbar.Children.Add(choose);
            if (compactSetup)
            {
                recommend = Ui.TextButton("Add recommendations", AddRecommendations);
                recommend.Name = "UseRecommendedModels";
            }
        }
        if (compactSetup)
        {
            toolbar.Children.Clear();
            if (choose != null) toolbar.Children.Add(choose);
            if (recommend != null) toolbar.Children.Add(recommend);
            Locale.Tip(fetch, "Check connection");
            add.Classes.Add("flat");
            add.Height = 32;
            add.Padding = new Thickness(0);
            add.Content = Ui.Row(6, Icons.Create(Icons.Plus, 13), Ui.Label(Locale.T("Add model"), Palette.Secondary, 11));
            var border = new Avalonia.Controls.Shapes.Rectangle
            {
                RadiusX = 5, RadiusY = 5, Stroke = Palette.SettingsFieldLine, StrokeThickness = 1,
                StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 3, 2 }, IsHitTestVisible = false
            };
            var addFrame = new Grid { Margin = new Thickness(0, 2, 0, 0), Children = { add, border } };
            View = new Border
            {
                BorderBrush = Palette.SettingsLine, BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 9, 0, 0),
                Child = Ui.Column(7, Columns("*,Auto", Heading("Models", 11), fetch), status, toolbar, rows, addFrame)
            };
        }
        else if (images)
        {
            fetch.Content = Locale.Language == "ru" ? "Загрузить каталог" : "Load catalog";
            choose!.Content = Locale.Language == "ru" ? "Все модели" : "All models";
            choose.Classes.Add("flat");
            assign = SetupLink(Locale.Language == "ru" ? "Назначить для операций" : "Assign to operations", () => OpenOperations?.Invoke());
            assign.Name = "AssignImageModels";
            modelHeading.VerticalAlignment = VerticalAlignment.Center;
            rows.Spacing = 12;
            var list = new ScrollViewer { MaxHeight = 320, Content = rows };
            rows.PropertyChanged += (_, e) => { if (e.Property == Control.IsVisibleProperty) list.IsVisible = rows.IsVisible; };
            add.Content = Locale.Language == "ru" ? "Ввести ID" : "Enter ID";
            add.Background = Avalonia.Media.Brushes.Transparent;
            add.Classes.Add("flat");
            add.Padding = new Thickness(8, 0);
            add.FontWeight = Avalonia.Media.FontWeight.Normal;
            ToolTip.SetTip(add, Locale.Language == "ru" ? "Добавить модель вручную" : "Add a model manually");
            toolbar.Children.Add(add);
            View = Ui.Column(12, Columns("*,Auto", modelHeading, toolbar), status, list, hint, assign);
        }
        else
        {
            View = new Border
            {
                Margin = new Thickness(0, 10, 0, 0),
                Child = Ui.Column(7, Columns("*,Auto", Heading(images
                    ? Locale.Language == "ru" ? "Модели для изображений" : "Image models"
                    : Locale.Language == "ru" ? "Языковые модели" : "Language models", 15), toolbar), status, new ScrollViewer { MaxHeight = 240, Content = rows }, add)
            };
        }
        endpoint.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty) SelectEndpoint();
        };
        key.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty) InvalidateCheck();
        };
        SelectEndpoint();
    }

    internal IReadOnlyList<(string Id, string Label)> Models => current == null ? [] :
        Entries().Where(row => !string.IsNullOrWhiteSpace(row.Id)).DistinctBy(row => row.Id.Trim())
            .Select(row => (row.Id.Trim(), string.IsNullOrWhiteSpace(row.Name) ? row.Id.Trim() : row.Name.Trim())).ToArray();

    internal event Action? Changed;
    internal bool CanFetch => current != null;
    internal string LegacySelection => current != null && current == legacyScope && Models.Any(row => row.Id == legacyModel) ? legacyModel : "";

    internal async Task<int> FetchAsync(CancellationToken token, bool import = true)
    {
        if (current == null) throw new FormatException("Enter a complete API base URL.");
        var version = revision;
        fetch.IsEnabled = false;
        SetCheckStatus(Locale.T("Reading model catalog…"));
        activeFetch?.Cancel();
        using var requestLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        activeFetch = requestLifetime;
        token = requestLifetime.Token;
        try
        {
            var (endpoint, list) = address();
            if (imageApi != null)
            {
                var result = await ImageApiCatalog.DiscoverAsync(imageApi(), credential(endpoint), token);
                token.ThrowIfCancellationRequested();
                if (version != revision || activeFetch != requestLifetime) return 0;
                discovery[current!] = result;
                ImportImages(current!);
                return result.Models.Length;
            }
            using var client = new HttpClient(new HttpClientHandler { UseProxy = !list.IsLoopback, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 4 * 1024 * 1024
            };
            using var request = new HttpRequestMessage(HttpMethod.Get, list);
            if (credential(endpoint) is { Length: > 0 } key)
                request.Headers.Authorization = new("Bearer", key);
            using var response = await client.SendAsync(request, token);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new InvalidOperationException("The API refused authorization. Check the key.");
            if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Catalog request failed (HTTP {(int)response.StatusCode}).");
            using var payload = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: token);
            token.ThrowIfCancellationRequested();
            if (version != revision) return 0;
            if (payload == null || !payload.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The API returned an invalid model catalog.");
            var entries = Entries();
            var known = entries.Select(model => model.Id).ToHashSet(StringComparer.Ordinal);
            efforts.Clear();
            var found = 0;
            foreach (var model in data.EnumerateArray())
            {
                if (model.ValueKind != JsonValueKind.Object || !model.TryGetProperty("id", out var idValue) ||
                    idValue.ValueKind != JsonValueKind.String || idValue.GetString() is not { Length: > 0 } id) continue;
                found++;
                if ((model.TryGetProperty("supported_reasoning_efforts", out var levels) ||
                    model.TryGetProperty("supportedReasoningEfforts", out levels)) && levels.ValueKind == JsonValueKind.Array)
                    efforts[id] = levels.EnumerateArray().Select(level => level.ValueKind == JsonValueKind.String ? level.GetString()
                        : level.ValueKind == JsonValueKind.Object && level.TryGetProperty("reasoningEffort", out var value) &&
                          value.ValueKind == JsonValueKind.String ? value.GetString() : null).OfType<string>().Distinct().ToArray();
                if (import && known.Add(id) && entries.Count < 500)
                    entries.Add(new(id, model.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() ?? id : id));
            }
            SetCheckStatus(Locale.T(found > 0 ? import ? "The API responded. Models are available below." : "Connected"
                : "The API reported no models."),
                checkedConnection: true, hide: found > 0);
            Render();
            return found;
        }
        catch (OperationCanceledException) when (activeFetch != requestLifetime || version != revision) { return 0; }
        finally
        {
            if (activeFetch == requestLifetime)
            {
                activeFetch = null;
                fetch.IsEnabled = current != null;
            }
        }
    }

    internal Dictionary<string, Dictionary<string, Dictionary<string, string[]>>> DraftParameters() => SaveImageParameters();

    internal IReadOnlyList<ImageApiCatalog.Model> Detected => current == null ? [] : discovery.GetValueOrDefault(current)?.Models ?? [];

    private ImageApiCatalog.Model[] Recommendations()
    {
        if (imageApi == null || engines == null || current == null) return [];
        var assigned = Models.Select(model => model.Id).ToHashSet(StringComparer.Ordinal);
        return ImageApiModelPicker.Recommend(Detected, imageApi(), engines)
            .Where(item => !assigned.Contains(item.Id)).ToArray();
    }

    private void AddRecommendations() => AddDetected(Recommendations());

    private async Task ChooseModels()
    {
        if (imageApi == null || current == null || TopLevel.GetTopLevel(View) is not Window owner) return;
        var scope = current;
        var api = imageApi();
        var choices = await ImageApiModelPicker.Show(owner, api, api.CredentialEndpoint.IdnHost,
            Detected, Models.Select(model => model.Id).ToHashSet(StringComparer.Ordinal));
        if (choices != null && current == scope) AddDetected(choices);
    }

    private void AddDetected(IEnumerable<ImageApiCatalog.Model> choices)
    {
        if (imageApi == null || current == null) return;
        var api = imageApi();
        var entries = Entries();
        foreach (var item in choices)
            if (entries.All(row => row.Id != item.Id))
                entries.Add(new(item.Id, item.Name, ImageModelCapabilities.Defaults(api, item.Id, item.Parameters, manual: false)));
        ImportImages(current);
    }

    private void ImportImages(string scope)
    {
        var entries = Entries();
        var api = imageApi!();
        var result = discovery[scope];
        var models = result.Models;
        var seen = models.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var key in paused.Keys.Where(key => key.Scope == scope && !seen.Contains(key.Id)).ToArray())
            paused.Remove(key);
        var generation = new HashSet<string>(generationOnly.GetValueOrDefault(scope) ?? [], StringComparer.Ordinal);
        var prices = new Dictionary<string, ImageApiRate>(rates.GetValueOrDefault(scope) ?? [], StringComparer.Ordinal);
        var parameters = new Dictionary<string, Dictionary<string, string[]>>(imageParameters.GetValueOrDefault(scope) ?? [], StringComparer.Ordinal);
        var registered = entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var model in models.Where(model => registered.Contains(model.Id)))
        {
            if (!result.FromCatalog && parameters.ContainsKey(model.Id)) continue;
            if (model.AcceptsImages == false) generation.Add(model.Id);
            else if (model.AcceptsImages == true) generation.Remove(model.Id);
            if (model.Parameters != null)
            {
                var refreshed = new Dictionary<string, string[]>(model.Parameters, StringComparer.Ordinal);
                if (parameters.GetValueOrDefault(model.Id)?.GetValueOrDefault(ImageApiCatalog.ConfiguredRoles) is { } roles)
                    refreshed[ImageApiCatalog.ConfiguredRoles] = roles;
                parameters[model.Id] = refreshed;
            }
            if (model.Rate is { } rate) prices[model.Id] = rate;

        }
        foreach (var entry in entries.Where(entry => result.FromCatalog && !seen.Contains(entry.Id)))
        {
            if (!parameters.TryGetValue(entry.Id, out var previous) || !previous.ContainsKey(ImageApiCatalog.Discovered)) continue;
            parameters[entry.Id] = new Dictionary<string, string[]>(previous, StringComparer.Ordinal) { [ImageApiCatalog.MissingFromCatalog] = ["true"] };
        }
        generationOnly[scope] = generation;
        rates[scope] = prices;
        imageParameters[scope] = parameters;
        SetCheckStatus(ImageApiModelPicker.DiscoveryStatus(api, result));
        Render();
    }

    internal Dictionary<string, Dictionary<string, string>> Save()
    {
        var result = new Dictionary<string, Dictionary<string, string>>(saved, StringComparer.Ordinal);
        foreach (var (scope, entries) in drafts)
        {
            var models = entries.Where(row => !string.IsNullOrWhiteSpace(row.Id)).DistinctBy(row => row.Id.Trim())
                .ToDictionary(row => row.Id.Trim(), row => row.Name.Trim(), StringComparer.Ordinal);
            if (models.Count > 0) result[scope] = models;
            else result.Remove(scope);
        }
        return result;
    }

    internal Dictionary<string, HashSet<string>> SaveCutouts()
    {
        var result = new Dictionary<string, HashSet<string>>(savedCutouts, StringComparer.Ordinal);
        foreach (var (scope, entries) in drafts)
            result[scope] = entries.Where(entry => entry.Cutout && !string.IsNullOrWhiteSpace(entry.Id))
                .Select(entry => entry.Id.Trim()).ToHashSet(StringComparer.Ordinal);
        return result;
    }
    internal Dictionary<string, HashSet<string>> SaveUpscalers()
    {
        var result = new Dictionary<string, HashSet<string>>(savedUpscalers, StringComparer.Ordinal);
        foreach (var (scope, entries) in drafts)
            result[scope] = entries.Where(entry => entry.Upscale && !string.IsNullOrWhiteSpace(entry.Id))
                .Select(entry => entry.Id.Trim()).ToHashSet(StringComparer.Ordinal);
        return result;
    }

    internal Dictionary<string, Dictionary<string, ImageApiRate>> SaveRates() => new(rates, StringComparer.Ordinal);
    internal Dictionary<string, Dictionary<string, Dictionary<string, string[]>>> SaveImageParameters()
    {
        var result = new Dictionary<string, Dictionary<string, Dictionary<string, string[]>>>(imageParameters, StringComparer.Ordinal);
        foreach (var (scope, rows) in drafts)
        {
            var values = new Dictionary<string, Dictionary<string, string[]>>(result.GetValueOrDefault(scope) ?? [], StringComparer.Ordinal);
            foreach (var row in rows.Where(row => !string.IsNullOrWhiteSpace(row.Id)))
            {
                if (!images) continue;
                var id = row.Id.Trim();
                values[id] = new Dictionary<string, string[]>(values.GetValueOrDefault(id) ?? [], StringComparer.Ordinal)
                    { [ImageApiCatalog.ConfiguredRoles] = ImageModelCapabilities.WriteRoles(row.Roles) };
            }
            result[scope] = values;
        }
        return result;
    }

    internal void SelectEndpoint()
    {
        string? next = null;
        try
        {
            var endpoint = address().Credential;
            next = catalogScope?.Invoke(endpoint) ?? endpoint.AbsoluteUri;
        }
        catch (FormatException) { }
        if (current != next)
        {
            current = next;
            InvalidateCheck();
        }
        fetch.IsEnabled = add.IsEnabled = reset.IsEnabled = current != null;
        if (current != null && imageApi?.Invoke() is { UsesExamples: true } api)
        {
            var examples = ImageApiCatalog.Discovery.Examples(api);
            discovery[current] = examples;
            SetCheckStatus(ImageApiModelPicker.DiscoveryStatus(api, examples));
        }
        Render();
    }

    internal void InvalidateCheck()
    {
        revision++;
        activeFetch?.Cancel();
        efforts.Clear();
        SetCheckStatus(current != null && discovery.TryGetValue(current, out var result) && !result.FromCatalog &&
            imageApi?.Invoke() is { UsesExamples: true } api ? ImageApiModelPicker.DiscoveryStatus(api, result) : "");
    }

    private void SetCheckStatus(string message, bool checkedConnection = false, bool failed = false, bool hide = false)
    {
        this.checkedConnection = checkedConnection;
        this.failed = failed;
        status.Text = message;
        status.Foreground = failed ? Palette.SettingsWarningText : Palette.Secondary;
        status.IsVisible = !hide && message.Length > 0;
        if (images && !compactSetup) hint.IsVisible = !rows.IsVisible && !status.IsVisible && Models.Count == 0 && Detected.Count == 0;
        CheckChanged?.Invoke();
    }

    private List<Entry> Entries()
    {
        if (!drafts.TryGetValue(current!, out var entries))
        {
            var upscalers = savedUpscalers.GetValueOrDefault(current!);
            drafts[current!] = entries = saved.GetValueOrDefault(current!)?
                .Select(pair =>
                {
                    var configured = imageParameters.GetValueOrDefault(current!)?.GetValueOrDefault(pair.Key)?
                        .GetValueOrDefault(ImageApiCatalog.ConfiguredRoles);
                    var roles = ImageModelCapabilities.SavedRoles(configured, generationOnly.GetValueOrDefault(current!)?.Contains(pair.Key) == true,
                        upscalers?.Contains(pair.Key) == true, savedCutouts.GetValueOrDefault(current!)?.Contains(pair.Key) == true);
                    if (configured == null && assignedRoles != null) roles |= assignedRoles(current!, pair.Key);
                    return new Entry(pair.Key, pair.Value, roles);
                }).ToList() ?? [];
            if (current == legacyScope && legacyModel.Length > 0 && !entries.Any(entry => entry.Id == legacyModel))
                entries.Add(new(legacyModel, ""));
        }
        return entries;
    }

    private void Render()
    {
        rows.Children.Clear();
        var suggestions = !compactSetup && current != null && imageApi != null && engines != null
            ? ImageApiModelPicker.Recommend(Detected, imageApi(), engines) : [];
        var suggestedIds = suggestions.Select(model => model.Id).ToHashSet(StringComparer.Ordinal);
        if (choose != null)
        {
            var ids = Models.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            if (!compactSetup)
            {
                rows.IsVisible = current != null && (Entries().Count > 0 || suggestions.Length > 0 ||
                    paused.Keys.Any(key => key.Scope == current));
                add.IsVisible = current != null;
            }
            choose.IsVisible = choose.IsEnabled = Detected.Any(model => model.ProducesImages != false &&
                !ids.Contains(model.Id) && !suggestedIds.Contains(model.Id) &&
                (current == null || !paused.ContainsKey((current, model.Id))));
            if (recommend != null) recommend.IsVisible = Recommendations().Length > 0;
            modelHeading.Text = Locale.T("Models");
            hint.Text = current == null ? (Locale.Language == "ru" ? "Выберите сервис или укажите адрес API." : "Choose a service or enter an API URL.") :
                Locale.Language == "ru" ? "Загрузите каталог или укажите ID модели." : "Load the catalog or enter a model ID.";
            hint.IsVisible = !rows.IsVisible && ids.Count == 0 && Detected.Count == 0 && !status.IsVisible;
            if (assign != null) assign.IsVisible = ids.Count > 0;
            fetch.IsVisible = current != null && imageApi?.Invoke().UsesExamples != true;
            if (!compactSetup) fetch.Content = ids.Count == 0 && Detected.Count == 0
                ? Locale.Language == "ru" ? "Загрузить каталог" : "Load catalog"
                : Locale.Language == "ru" ? "Обновить" : "Refresh";
        }
        if (current == null) return;
        var entries = Entries();
        var showRoles = images && !compactSetup;
        Grid CatalogRow(Control id, Control name, Control? remove = null)
        {
            if (!compactSetup)
                return Columns("*,*", id, remove == null ? name : Columns("*,35", name, remove));
            var grid = Columns("*,*,26", remove == null ? [id, name] : [id, name, remove]);
            grid.ColumnSpacing = 8;
            return grid;
        }
        if (!showRoles) rows.Children.Add(compactSetup ? CatalogRow(SetupLabel("Model ID", translate: false), SetupLabel("Display name"))
            : CatalogRow(Caption("Model ID"), Caption("Display name")));
        var visible = entries;
        if (showRoles && imageApi != null)
        {
            var scope = current;
            var order = new List<Entry>();
            foreach (var model in suggestions)
            {
                var item = entries.FirstOrDefault(row => row.Id == model.Id) ?? paused.GetValueOrDefault((scope, model.Id)) ??
                    new Entry(model.Id, model.Name, ImageModelCapabilities.Confirmed(imageApi(), model));
                order.Add(item);
            }
            order.AddRange(visible.Where(item => !suggestedIds.Contains(item.Id)));
            order.AddRange(paused.Where(pair => pair.Key.Scope == scope && !suggestedIds.Contains(pair.Key.Id) &&
                entries.All(item => item.Id != pair.Key.Id)).Select(pair => pair.Value));
            visible = order;
        }
        foreach (var row in visible)
        {
            if (showRoles && expanded != row)
            {
                var assigned = (assignedRoles?.Invoke(current, row.Id) ?? ImageModelRoles.None) & row.Roles;
                var metadata = imageParameters.GetValueOrDefault(current)?.GetValueOrDefault(row.Id) ??
                    Detected.FirstOrDefault(item => item.Id == row.Id)?.Parameters;
                var missing = metadata?.ContainsKey(ImageApiCatalog.MissingFromCatalog) == true;
                var capabilities = ImageApiModelPicker.Capabilities(imageApi!(), row.Id, metadata, row.Roles);
                var edit = SettingsAction(Locale.Language == "ru" ? "Изменить" : "Edit", () =>
                {
                    expanded = row;
                    Render();
                });
                edit.Name = "EditCatalogModel";
                var scope = current;
                var key = (scope, row.Id);
                // A switch controls catalog membership. An assigned model is managed from Operations.
                var active = entries.Contains(row);
                if ((!active || assigned == ImageModelRoles.None) && (suggestedIds.Contains(row.Id) || paused.ContainsKey(key) ||
                    !missing && imageParameters.GetValueOrDefault(scope)?.GetValueOrDefault(row.Id)?.ContainsKey(ImageApiCatalog.Discovered) == true))
                {
                    rows.Children.Add(ImageApiModelPicker.SuggestedRow(row.Id, row.Name, capabilities, active,
                        edit, enabled =>
                        {
                            if (scope != current) return;
                            focusModel = row.Id;
                            if (enabled)
                            {
                                paused.Remove(key);
                                entries.Add(row);
                                if (Detected.Any(model => model.Id == row.Id))
                                {
                                    ImportImages(scope);
                                    return;
                                }
                            }
                            else
                            {
                                entries.Remove(row);
                                paused[key] = row;
                            }
                            Render();
                        }, focusModel == row.Id, suggestedIds.Contains(row.Id)));
                    continue;
                }
                var title = Heading(string.IsNullOrWhiteSpace(row.Name) ? row.Id : row.Name, 14);
                title.TextWrapping = Avalonia.Media.TextWrapping.NoWrap;
                title.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(title, row.Name + "\n" + row.Id);
                var summary = Caption(missing ? Locale.T("Model no longer listed. Choose another model.") :
                    capabilities);
                if (missing) summary.Foreground = Palette.SettingsWarningText;
                var state = Caption(assigned == ImageModelRoles.None || missing ? "" :
                    Locale.Language == "ru" ? "Назначена" : "Assigned");
                if (assigned != ImageModelRoles.None) ToolTip.SetTip(state, ImageApiModelPicker.RoleSummary(assigned));
                state.VerticalAlignment = VerticalAlignment.Center;
                state.IsVisible = state.Text?.Length > 0;
                state.Foreground = Palette.SettingsSuccessText;
                var identity = Columns("*,Auto", title, state);
                identity.ColumnSpacing = 12;
                identity.HorizontalAlignment = HorizontalAlignment.Left;
                var line = Columns("*,Auto", Ui.Column(6, identity, summary), edit);
                line.ColumnSpacing = 16;
                rows.Children.Add(SettingsGroup(line, 16));
                continue;
            }
            var id = new TextBox { Text = row.Id };
            var name = new TextBox { Text = row.Name };
            Avalonia.Automation.AutomationProperties.SetName(id, Locale.T("Model ID"));
            Avalonia.Automation.AutomationProperties.SetName(name, Locale.T("Display name"));
            id.TextChanged += (_, _) => { row.Id = id.Text ?? ""; Changed?.Invoke(); };
            name.TextChanged += (_, _) => { row.Name = name.Text ?? ""; Changed?.Invoke(); };
            var remove = Ui.IconButton(Icons.Trash, "Remove model", () => { entries.Remove(row); expanded = null; Render(); }, 14);
            remove.MinWidth = compactSetup ? 0 : 30;
            SetupInput(id);
            SetupInput(name);
            if (compactSetup)
            {
                remove.Padding = new Thickness(0);
                remove.Height = 30;
                remove.Width = 26;
                remove.HorizontalContentAlignment = HorizontalAlignment.Center;
                remove.VerticalContentAlignment = VerticalAlignment.Center;
                remove.VerticalAlignment = VerticalAlignment.Center;
            }
            Control? roleFields = null;
            if (showRoles)
            {
                var roleHost = new ContentControl();
                var scope = current;
                void UpdateRoles(bool changedId = false)
                {
                    if (scope != current || imageApi == null) return;
                    var api = imageApi();
                    var model = id.Text?.Trim() ?? "";
                    var metadata = Detected.FirstOrDefault(item => item.Id == model)?.Parameters ??
                        imageParameters.GetValueOrDefault(scope)?.GetValueOrDefault(model);
                    if (changedId && model.Length > 0)
                        row.Roles = ImageModelCapabilities.Defaults(api, model, metadata);
                    var roles = ImageApiModelPicker.RolePicker("CatalogRole", row.Roles,
                        role => model.Length == 0 ? null : ImageModelCapabilities.Supports(api, model, metadata, role),
                        selected => { row.Roles = selected; Changed?.Invoke(); });
                    roleHost.Content = metadata?.ContainsKey(ImageApiCatalog.MissingFromCatalog) == true
                        ? Ui.Column(3, roles, Caption(Locale.T("Model no longer listed. Choose another model.")))
                        : roles.Children.OfType<CheckBox>().Any(box => !box.IsEnabled)
                            ? Ui.Column(3, roles, Caption(Locale.Language == "ru" ? "Серым отмечены операции, которые модель не поддерживает."
                                : "This model does not support the dimmed operations.")) : roles;
                }
                id.PropertyChanged += (_, change) =>
                {
                    if (change.Property == TextBox.TextProperty) UpdateRoles(changedId: true);
                };
                UpdateRoles();
                roleFields = roleHost;
            }
            var fields = CatalogRow(id, name, remove);
            if (roleFields == null) rows.Children.Add(fields);
            else
            {
                var done = Ui.TextButton(Locale.Language == "ru" ? "Готово" : "Done", () =>
                {
                    if (string.IsNullOrWhiteSpace(id.Text) || entries.Any(item => item != row && item.Id.Trim() == id.Text.Trim()))
                    {
                        SetCheckStatus(Locale.Language == "ru" ? "Укажите уникальный ID модели." : "Enter a unique model ID.", failed: true);
                        id.Focus();
                        return;
                    }
                    var model = id.Text.Trim();
                    var metadata = Detected.FirstOrDefault(item => item.Id == model)?.Parameters ??
                        imageParameters.GetValueOrDefault(current!)?.GetValueOrDefault(model);
                    if (ImageModelCapabilities.Available(imageApi!(), model, metadata, row.Roles) == ImageModelRoles.None)
                    {
                        SetCheckStatus(Locale.Language == "ru" ? "Проверьте ID модели и выберите доступную операцию."
                            : "Check the model ID and select an available operation.", failed: true);
                        id.Focus();
                        return;
                    }
                    row.Id = model;
                    row.Name = name.Text?.Trim() ?? "";
                    expanded = null;
                    if (Detected.Any(item => item.Id == row.Id)) ImportImages(current!);
                    else Render();
                });
                done.Name = "SaveCatalogModel";
                var editor = SettingsGroup(Ui.Column(12,
                    Ui.Column(5, CatalogRow(Caption("Model ID"), Caption("Display name")), fields), roleFields, done), 16);
                rows.Children.Add(editor);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!id.IsEffectivelyVisible) return;
                    id.Focus();
                    editor.BringIntoView();
                });
            }
        }
        focusModel = null;
        Changed?.Invoke();
    }
}
