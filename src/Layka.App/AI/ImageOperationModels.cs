using Layka.AI;

namespace Layka.App.AI;

/// <summary>Builds the route-aware model list used both by settings and by the editor.</summary>
internal static class ImageOperationModels
{
    internal static AiTaskKind ModelTask(AiTaskKind task) =>
        task == AiTaskKind.SelectSubject ? AiTaskKind.ObjectSelection : task;

    internal static bool Supports(EngineProfile engine, AiTaskKind task) => engine.Binding(task) != null ||
        task == AiTaskKind.MatchToScene && engine.PaidApi && engine.Binding(AiTaskKind.Harmonize) != null;

    internal const int UnrankedDefault = 4;

    internal static int DefaultPriority(string engineId, string? model, bool paid)
    {
        if (paid && (engineId == "nano-banana-3" || model == "nano-banana-3" || GeminiImageProfile.IsNanoBanana3Model(model))) return 0;
        if (paid && (engineId == "chatgpt-image-2.5" ||
            model?.Split('/').Last().StartsWith("gpt-image-2.5", StringComparison.OrdinalIgnoreCase) == true)) return 1;
        if (!paid && engineId == IdeogramWorkflow.EngineId) return 2;
        if (!paid && engineId == QwenImageWorkflow.EngineId) return 3;
        return UnrankedDefault;
    }

    internal static int DefaultPriority(ImageModelChoice choice) =>
        DefaultPriority(choice.Engine.Id, choice.Engine.ApiModel, choice.Engine.PaidApi || choice.Route == ImageGenerationRoute.DirectApi);

    internal static ImageModelChoice? PreferredChoice(AiTaskKind task, IReadOnlyList<ImageModelChoice> options,
        ImageModelChoice? current, bool explicitChoice)
    {
        var saved = options.FirstOrDefault(choice => choice.SelectionKey == current?.SelectionKey);
        if (current is { Route: ImageGenerationRoute.DirectApi } && explicitChoice) return saved ?? current;
        if ((explicitChoice && saved != null) || IsUtility(task)) return saved ?? options.FirstOrDefault();
        return options.OrderBy(DefaultPriority)
            .ThenByDescending(choice => choice.SelectionKey == saved?.SelectionKey).FirstOrDefault();
    }

    internal static bool IsUtility(AiTaskKind task) => task is AiTaskKind.Upscale or AiTaskKind.ObjectSelection;

    internal static IEnumerable<ImageModelChoice> InstalledUtilityModels(EngineCatalog catalog, EngineProfile engine,
        AiTaskKind task, ComfyServerCapabilities capabilities, IReadOnlyDictionary<string, string>? selections = null)
    {
        if (!IsUtility(task) || engine.PaidApi || engine.Binding(task) == null) yield break;
        var primary = catalog.ModelFor(engine, task, selections ?? new Dictionary<string, string>());
        if (primary.FileSlot is not { } slot || !capabilities.NodeTypes.Contains(slot.NodeType)) yield break;
        IEnumerable<string> files = capabilities.ModelChoices.GetValueOrDefault(slot.LoaderKey) ?? [];
        // A shared diffusion loader lists weights for unrelated workflows too. Use the configured
        // weight for this workflow; the Models page lets the user pick any advertised file.
        if (slot.Kind == EngineAssetKind.DiffusionModel)
            files = WorkflowModels.Resolve(primary.Identifier, files) is { } selected ? [selected] : [];
        foreach (var file in files.Order(StringComparer.OrdinalIgnoreCase))
        {
            var filename = file.Replace('\\', '/').Split('/').Last();
            var title = Path.GetFileNameWithoutExtension(filename);
            if (engine.Id.StartsWith("seedvr2", StringComparison.Ordinal)) title = $"{engine.ModelName ?? engine.DisplayName} · {title}";
            yield return primary with { Name = title, Identifier = file };
        }
    }

    internal static ImageModelChoice DirectChoice(DirectImageGenerator direct, string name = "", string? apiName = null)
    {
        var utility = direct.Task is AiTaskKind.Upscale or AiTaskKind.ObjectSelection;
        var local = direct.Route == ImageGenerationRoute.LocalCodex;
        var remote = direct.Route == ImageGenerationRoute.RemoteCodex;
        if (string.IsNullOrWhiteSpace(name))
            name = direct.Task switch
            {
                AiTaskKind.Upscale => local ? "Real-ESRGAN" : direct.UsesConfiguredUpscaler ? direct.Model : "Topaz Upscale",
                AiTaskKind.ObjectSelection => local ? (string.IsNullOrWhiteSpace(direct.UtilityModel) ? "rembg" : direct.UtilityModel) : direct.UsesConfiguredCutout ? direct.Model : "BiRefNet",
                _ => local || remote ? direct.Label : direct.Model
            };
        if (name.Length == 0) name = "Choose a model";
        var connection = remote || local ? DirectImageGenerator.RouteLabel(direct.Route) : utility && !direct.UsesConfiguredUpscaler && !direct.UsesConfiguredCutout
            ? (direct.Task == AiTaskKind.Upscale ? "Polza AI · API" : "fal API")
            : string.IsNullOrWhiteSpace(apiName) ? "API directly" : apiName;
        return new(name, utility && !direct.UsesConfiguredUpscaler && !direct.UsesConfiguredCutout ? direct.Label : direct.Model, direct.PromptProfile(), direct, connection);
    }

    internal static ImageModelChoice LocalSelection(Settings settings)
    {
        var name = settings.ObjectSelectionModel switch
        {
            ObjectSelectionSource.MobileSam => "MobileSAM",
            ObjectSelectionSource.Person => "Person",
            ObjectSelectionSource.PlainBackdrop => "Plain backdrop",
            _ => "MagicTouch V2 INT8"
        };
        return new(name, name, new EngineProfile { Id = "built-in-selection", DisplayName = name }, Connection: "Built-in", BuiltIn: true);
    }

    internal static Dictionary<string, string> ApiCatalog(Settings settings, DirectImageGenerator? generator = null)
        => ApiScope(settings, generator) is { } scope ? settings.ImageApiCatalogs.GetValueOrDefault(scope) ?? [] : [];

    internal static IReadOnlySet<string>? GenerationOnly(Settings settings, DirectImageGenerator? generator = null) =>
        ApiScope(settings, generator) is { } scope ? settings.ImageApiGenerationOnly.GetValueOrDefault(scope) : null;

    internal static IReadOnlySet<string>? ApiCutouts(Settings settings, DirectImageGenerator? generator = null) =>
        ApiScope(settings, generator) is { } scope ? settings.ImageApiCutouts.GetValueOrDefault(scope) : null;

    internal static IReadOnlySet<string>? ApiUpscalers(Settings settings, DirectImageGenerator? generator = null) =>
        ApiScope(settings, generator) is { } scope ? settings.ImageApiUpscalers.GetValueOrDefault(scope) : null;

    internal static ImageApiRate? ApiRate(Settings settings, DirectImageGenerator generator) =>
        ApiScope(settings, generator) is { } scope ? settings.ImageApiRates.GetValueOrDefault(scope)?.GetValueOrDefault(generator.Model) : null;

    private static string? ApiScope(Settings settings, DirectImageGenerator? generator)
    {
        try { return (generator ?? DirectImageGenerator.For(settings, AiTaskKind.GenerateImage)).CatalogScope; }
        catch (FormatException) { return null; }
    }

    internal static IEnumerable<ImageModelChoice> ConfiguredDirectChoices(Settings settings, DirectImageGenerator draft,
        bool localConfigured, bool remoteReady)
    {
        // Legacy standalone utilities still have their individual key slots.
        foreach (var choice in DirectChoices(draft with { Connection = null, MissingConnection = false, ApiModel = "" },
            [], null, false, localConfigured: localConfigured, remoteReady: remoteReady))
            yield return choice;
        foreach (var connection in ImageApiConnection.All(settings).Where(connection => connection.Enabled))
        {
            var generator = (draft.OnConnection(connection) with
            {
                Route = ImageGenerationRoute.DirectApi,
                ApiModel = draft.Connection?.Id == connection.Id ? draft.ApiModel : ""
            });
            bool ready;
            try { ready = !string.IsNullOrWhiteSpace(generator.ConnectionKey(generator.Api.CredentialEndpoint)); }
            catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            { ready = false; }
            if (!ready) continue;
            foreach (var choice in DirectChoices(generator, ApiCatalog(settings, generator).Select(pair => (pair.Key, pair.Value)),
                connection.Name, true, GenerationOnly(settings, generator), ApiUpscalers(settings, generator),
                cutouts: ApiCutouts(settings, generator)))
                yield return choice;
        }
    }

    internal static IEnumerable<ImageModelChoice> DirectChoices(DirectImageGenerator draft,
        IEnumerable<(string Id, string Label)> apiModels, string? apiName, bool apiEnabled, IReadOnlySet<string>? generationOnly = null,
        IReadOnlySet<string>? upscalers = null, bool localConfigured = false, bool remoteReady = false, IReadOnlySet<string>? cutouts = null)
    {
        var local = draft with { Route = ImageGenerationRoute.LocalCodex };
        if (localConfigured && local.Availability(draft.Task) == null) yield return DirectChoice(local);
        var remote = draft with { Route = ImageGenerationRoute.RemoteCodex };
        if (remoteReady && remote.Availability(draft.Task) == null) yield return DirectChoice(remote);
        var api = draft with { Route = ImageGenerationRoute.DirectApi };
        if (api.ConnectionDisabled) yield break;
        if (apiEnabled && api.Connection is null or { Legacy: true } && api.UsesGeminiProtocol && api.ModelFamily != ImageModelFamily.Basic)
            apiModels = apiModels.Prepend((NanoBanana.Model3, "Nano Banana 3"));
        var availableApiModels = apiModels.Append((Id: api.Model, Label: "")).Where(item => item.Id.Length > 0)
            .DistinctBy(item => item.Id).ToArray();
        if (GeminiImageProfile.IsLayered(draft.Task))
        {
            if (apiEnabled)
                foreach (var (id, label) in availableApiModels)
                {
                    var candidate = api with { ApiModel = id };
                    if (candidate.HasGeminiProfile && ImageModelCapabilities.IsAvailable(candidate, draft.Task))
                        yield return DirectChoice(candidate, label, apiName);
                }
            yield break;
        }
        if (IsUtility(draft.Task))
        {
            var legacy = api with { ApiModel = "" };
            if (draft.Connection == null && legacy.Availability(draft.Task) == null) yield return DirectChoice(legacy);
            if (apiEnabled && draft.Task == AiTaskKind.ObjectSelection)
                foreach (var (id, label) in availableApiModels)
                {
                    var candidate = api with { ApiModel = id };
                    if ((cutouts?.Contains(id) == true || candidate.HasGeminiProfile) && ImageModelCapabilities.IsAvailable(candidate, draft.Task))
                        yield return DirectChoice(candidate, label, apiName);
                }
            if (apiEnabled && draft.Task == AiTaskKind.Upscale)
                foreach (var (id, label) in availableApiModels)
                {
                    var candidate = api with { ApiModel = id };
                    if ((candidate.HasGeminiProfile || !candidate.IsGemini && candidate.GatewayProfileId == null && upscalers?.Contains(id) == true) &&
                        ImageModelCapabilities.IsAvailable(candidate, draft.Task))
                        yield return DirectChoice(candidate, label, apiName);
                }
            yield break;
        }
        if (!apiEnabled) yield break;
        foreach (var (id, label) in availableApiModels)
        {
            var candidate = api with { ApiModel = id };
            var configuredRoles = candidate.AdvertisedParameters?.GetValueOrDefault(ImageApiCatalog.ConfiguredRoles);
            var legacyUtilityOnly = configuredRoles == null && candidate.Connection is null or { Legacy: true } &&
                !candidate.IsNanoBanana3 && (cutouts?.Contains(id) == true || upscalers?.Contains(id) == true);
            if (!ImageModelCapabilities.IsAvailable(candidate, draft.Task) ||
                legacyUtilityOnly || candidate.UsesGeminiProtocol && !candidate.HasGeminiImageOutput ||
                draft.Task != AiTaskKind.GenerateImage && generationOnly?.Contains(id) == true)
                continue;
            yield return DirectChoice(candidate, label, apiName);
        }
    }

    internal static bool RemoteReady(DirectImageGenerator draft, RemoteCodexImage.Catalog? catalog) =>
        catalog?.Models.Any(model => (string.IsNullOrWhiteSpace(draft.RemoteLanguageModel)
            ? model.IsDefault : model.Id == draft.RemoteLanguageModel) &&
            (draft.RemoteReasoningEffort == "default" || model.Reasoning.Contains(draft.RemoteReasoningEffort))) == true;

    internal static ImageModelChoice? ComfyDefault(EngineCatalog catalog, AiTaskKind task, EngineProfile? engine,
        IReadOnlyDictionary<string, string> files, WorkflowPreferences workflows, ComfyServerCapabilities? server = null)
    {
        var id = workflows.ActiveId(task, engine?.Id);
        if (id != null && id == workflows.Assignments.GetValueOrDefault(task) && workflows.Workflows.TryGetValue(id, out var assigned))
            return Assigned(catalog, task, workflows.AssignedEngine(catalog, task, engine) ?? CustomEngine(assigned), files, assigned);
        if (engine == null || !Supports(engine, task)) return null;
        return ResolveModelPath(catalog.ModelFor(engine, task, files), server);
    }

    private static ImageModelChoice ResolveModelPath(ImageModelChoice model, ComfyServerCapabilities? server) =>
        model.FileSlot is { } slot && server?.ModelChoices.GetValueOrDefault(slot.LoaderKey) is { } choices &&
            WorkflowModels.ResolveSlot(slot, model.Identifier, choices) is { } path ? model with { Identifier = path } : model;

    internal static string VisibilityKey(string address, string key) => address + "\n" + key;

    internal static ImageModelChoice[] Choices(AiTaskService service, AiTaskKind task, EngineProfile? preferred,
        IReadOnlyDictionary<string, string> files, WorkflowPreferences workflows, Settings settings, bool connected,
        bool hasCredits, IEnumerable<ImageModelChoice> direct, ImageModelChoice? current, bool onlyCurrent = false, IReadOnlySet<string>? hidden = null)
    {
        if (onlyCurrent && current == null) return [];
        var result = new List<ImageModelChoice>();
        if (task == AiTaskKind.ObjectSelection) result.Add(LocalSelection(settings));
        result.AddRange(direct.Where(choice => choice.Available));
        if (connected && service.ServerCapabilities is { } capabilities)
        {
            foreach (var engine in service.Engines.Profiles)
            {
                if (onlyCurrent && (current!.Route != ImageGenerationRoute.ComfyWorkflow ||
                    current.AssignedWorkflow || current.Engine.Id != engine.Id)) continue;
                if (!Supports(engine, task) || engine.PaidApi && !hasCredits) continue;
                if (IsUtility(task) && !engine.PaidApi)
                {
                    var variants = InstalledUtilityModels(service.Engines, engine, task, capabilities, files).ToArray();
                    if (variants.Length > 0)
                    {
                        foreach (var variant in variants)
                            AddFactory(variant, new Dictionary<string, string>(files) { [variant.FileSlot!.Key] = variant.Identifier });
                        continue;
                    }
                }
                AddFactory(ResolveModelPath(service.Engines.ModelFor(engine, task, files), capabilities));
            }
            if ((!onlyCurrent || current is { Route: ImageGenerationRoute.ComfyWorkflow, AssignedWorkflow: true }) &&
                workflows.Assignments.TryGetValue(task, out var id) && workflows.Workflows.TryGetValue(id, out var assigned))
            {
                var engine = workflows.AssignedEngine(service.Engines, task, preferred) ?? CustomEngine(assigned);
                if ((!ComfyClient.UsesApiCredits(assigned.Graph) || hasCredits) && Compatible(engine, true, files, capabilities))
                    result.Add(Assigned(service.Engines, task, engine, files, assigned));
            }

            void AddFactory(ImageModelChoice model, IReadOnlyDictionary<string, string>? overrides = null)
            {
                if (onlyCurrent && model.SelectionKey != current!.SelectionKey) return;
                if (Compatible(model.Engine, false, overrides ?? files, capabilities)) result.Add(model);
            }
        }
        // Different packs can expose the same model on the same connection. Keep the currently preferred route for it.
        return result.Where(choice => !onlyCurrent || choice.SelectionKey == current!.SelectionKey)
            .Where(choice => choice.BuiltIn || choice.AssignedWorkflow || !(hidden ?? settings.HiddenImageModels).Contains(
                VisibilityKey(choice.Direct == null ? service.ConnectedServerUrl ?? settings.ComfyServerUrl : "", choice.SelectionKey)))
            .GroupBy(choice => (choice.Route, choice.ModelKey, choice.ConnectionLabel, choice.AssignedWorkflow, choice.Direct?.Connection?.Id))
            .Select(group => group.FirstOrDefault(choice => choice.SelectionKey == current?.SelectionKey)
                ?? group.FirstOrDefault(choice => choice.Engine.Id == preferred?.Id) ?? group.First()).ToArray();

        bool Compatible(EngineProfile engine, bool useAssigned, IReadOnlyDictionary<string, string> selectedFiles,
            ComfyServerCapabilities capabilities)
        {
            if (engine.PaidApi && !PartnerNodes.IsTool(engine.ApiModel) &&
                !PartnerNodes.IsNanoBananaUtility(engine, task) && !useAssigned)
                return engine.ApiModel is { } apiModel && PartnerPricing.SupportsModel(capabilities, apiModel);
            try
            {
                return service.OperationCompatibility(engine, task, selectedFiles,
                    settings.OperationFor(engine.Id, task, engine.PaidApi) with { AlignPixels = settings.AiAlignMaskedEdits }, useAssigned).IsCompatible;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                or ArgumentException or KeyNotFoundException or System.Text.Json.JsonException)
            {
                return false;
            }
        }
    }

    private static ImageModelChoice Assigned(EngineCatalog catalog, AiTaskKind task, EngineProfile engine,
        IReadOnlyDictionary<string, string> files, SavedWorkflow saved)
    {
        var graph = (System.Text.Json.Nodes.JsonObject)saved.Graph.DeepClone();
        WorkflowModels.ApplyChoices(graph, engine.Id, files, savedGraph: true);
        var slot = WorkflowModels.Slots(graph, engine.Id).FirstOrDefault(item =>
            item.Kind is EngineAssetKind.DiffusionModel or EngineAssetKind.Upscaler or EngineAssetKind.BackgroundRemoval);
        var model = catalog.ModelFor(engine, task, files);
        var credits = ComfyClient.UsesApiCredits(graph);
        return model with { Name = slot == null ? saved.Name : $"{model.Name} · {saved.Name}", Identifier = slot?.Default ?? model.Identifier,
            Connection = credits ? "Comfy credits" : "ComfyUI server", AssignedWorkflow = true, FileSlot = null };
    }

    private static EngineProfile CustomEngine(SavedWorkflow workflow) =>
        new() { Id = "custom-workflow", DisplayName = workflow.Name };
}
