using System.Text.Json;
using Layka.AI;
using Layka.Editing;
using Layka.Painting;
using Layka.Vision;

namespace Layka.App;

public enum CanvasPreviewMode { Automatic, Vector, Pixel }

public enum EditorTheme { Classic, DarkNeutral, LightNeutral }
public enum AiContextDisplay { Preparing, Always, Never }

// Keep the numeric IDs used by existing settings files. Other old values migrate to Local.
public enum ObjectSelectionSource { ComfyUI = 3, Local = 7 }

/// <summary>Preferences remembered between launches, stored in the platform's config directory (<see cref="AppPaths.Config"/>).</summary>
public sealed class Settings : System.Text.Json.Serialization.IJsonOnDeserializing
{
    void System.Text.Json.Serialization.IJsonOnDeserializing.OnDeserializing() => ImageConnectionSchema = 1;
    public Dictionary<string, Layka.AI.RegionDelivery> RegionModes { get; set; } = [];
    public Layka.AI.RegionDelivery RegionMode(string engineId) => RegionModes.GetValueOrDefault(engineId,
        engineId is "flux3-image-klein" or AI.IdeogramWorkflow.EngineId ? Layka.AI.RegionDelivery.Coordinates : Layka.AI.RegionDelivery.Overlay);

    internal const int RecentFileLimit = 12;
    public List<string> RecentFiles { get; set; } = [];
    public List<Dialogs.CanvasPreset> RecentCanvasPresets { get; set; } = [];
    public List<Dialogs.CanvasPreset> UserCanvasPresets { get; set; } = [];
    public AI.WorkflowPreferences Workflows { get; set; } = new();
    public string? SceneCameraRepairModelKey { get; set; }
    public MoGeVersion DepthModel { get; set; }
    public SceneLightNormalModel SceneLightModel { get; set; }
    public GeometryBackend? OnnxGeometryBackend { get; set; }
    public GeometryBackend? MoGe3Backend { get; set; }
    public GeometryBackend? MarigoldBackend { get; set; }
    public string? MoGe3VulkanRunner { get; set; }
    public bool AcceptedMarigoldTerms { get; set; }
    public string? PanoramaPythonPath { get; set; }
    public string? PanoramaComfyRoot { get; set; }
    public string? AiStorageDirectory { get; set; }
    public bool StartManagedComfy { get; set; } = true;
    public Dictionary<string, string> ComfyLocalInstallations { get; set; } = [];
    public Dictionary<string, string> ComfyLocalLibraries { get; set; } = [];
    public bool RememberAiPrompts { get; set; } = true;
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 820;
    public bool Maximized { get; set; }
    public string Language { get; set; } = "en";
    public string InterfaceAccent { get; set; } = "neutral";
    public EditorTheme Theme { get; set; } = EditorTheme.Classic;
    public IconStyle IconStyle { get; set; }
    public bool EditorWelcomeSeen { get; set; }
    public int EditorWelcomeRevision { get; set; }
    public bool ShowToolTipsOnFirstUse { get; set; } = true;
    public bool AnimateToolTips { get; set; } = true;
    public HashSet<string> LearnedTips { get; set; } = [];
    public int TutorialRevision { get; set; } = 2;
    public Dictionary<string, int> TutorialProgress { get; set; } = new();
    public bool CanvasOnly { get; set; }
    public Dictionary<string, WorkspaceLayout> Workspaces { get; set; } = [];
    public int JpegQuality { get; set; } = 90;
    public CanvasPreviewMode PreviewMode { get; set; }
    public bool ShowPixelGrid { get; set; } = true;
    /// <summary>Toggles that belong to the person rather than to a document, kept the way Photoshop keeps its tool options.</summary>
    public bool ShowTransformControls { get; set; } = true;
    public bool AutoSelect { get; set; } = true;
    public bool PickIndividualLayers { get; set; }
    public bool AutoUpdateLinkedSources { get; set; } = true;
    public DisplayColorMode DisplayColorMode { get; set; } = DisplayColorMode.Automatic;
    public string? DisplayProfilePath { get; set; }
    public ObjectSelectionSource ObjectSelectionModel { get; set; } = ObjectSelectionSource.Local;
    public bool ObjectSelectionQuickOutline { get; set; }
    public ObjectSelectionProfile LocalSelectionProfile { get; set; }
    public string ToolsPosition { get; set; } = "Left";
    public ToolPaletteSettings? ToolPalette { get; set; }
    public string? ObjectSelectionComfyModel { get; set; }
    public Layka.Editing.ViewOptions View { get; set; } = new();
    public double TabletPressure { get; set; } = 1;
    public BrushSettings Brush { get; set; } = BrushSettings.PaintDefaults;
    public bool BrushSpacingDefaultsUpdated { get; init; } = true;
    public bool SelectionSampleAllLayers { get; set; }
    public bool RetouchSampleAllLayers { get; set; }
    public Layka.Painting.BrushSettings? EraserBrush { get; set; }
    public double HealingBrushHardness { get; set; } = 1;
    public Dictionary<string, Layka.Painting.BrushSettings> ToolBrushes { get; set; } = [];
    public Dictionary<Layka.Editing.Tool, bool> RetouchSampleAllLayersByTool { get; set; } = [];
    public Dictionary<Layka.Editing.Tool, bool> CloneAlignedByTool { get; set; } = [];
    public Dictionary<Layka.Editing.Tool, double> FeatherByTool { get; set; } = [];
    public BrushLibraryIndex BrushIndex { get; set; } = new();
    public BrushLibraryIndex EraserIndex { get; set; } = new();
    public Dictionary<string, Layka.Painting.BrushSettings> EraserPresets { get; set; } = [];
    public Dictionary<string, Layka.Painting.BrushSettings> BrushPresets { get; set; } = [];
    /// <summary>The panels under the Layers panel by title: whether each is shown, collapsed to its header, and how tall it is.</summary>
    public bool TabbedPanels { get; set; }
    public Dictionary<string, DockPanelState> Dock { get; set; } = [];
    /// <summary>Rebound shortcuts by command id: a gesture string, or empty for none. Missing entries keep the default.</summary>
    public Dictionary<string, string> Shortcuts { get; set; } = [];
    public List<string> DisabledScriptPlugins { get; set; } = [];

    /// <summary>ComfyUI is always addressed as a server URL, whether it runs on this computer or another one.</summary>
    public string RegularComfyUrl { get; set; } = "http://127.0.0.1:8188";
    public string ComfyServerUrl { get; set; } = "http://127.0.0.1:8188";
    public int ComfyConnectionTimeoutSeconds { get; set; } = 5;
    /// <summary>Only the environment variable NAME is persisted, never the API credential.</summary>
    public string ComfyApiKeyEnvironment { get; set; } = "LAYKA_COMFY_API_KEY";
    public string AiApiQuality { get; set; } = "low";
    public string AiApiSize { get; set; } = "auto";
    public bool AiLorasEnabled { get; set; }
    public bool UseSelectionGpu { get; set; } = true;
    public bool UseRasterFilterGpu { get; set; } = Layka.Rendering.GpuAcceleration.CanEnable;
    public bool LowLatencyCanvas { get; set; }
    public bool UseEditorGpu { get; set; } = Layka.Rendering.GpuAcceleration.CanEnable;
    public AiContextDisplay AiContextMode { get; set; }
    public bool AiCollapseOnEdit { get; set; } = true;
    public int AiSelectionContextPercent { get; set; } = Layka.AI.AutomaticAiMask.DefaultContextPercent;
    public bool AiFloatingCollapsed { get; set; }
    // Placement isn't a user preference anymore. Never restore a stale false value from a profile.
    internal bool AiToolbar { get; set; } = true;
    public bool AiToolbarLabels { get; set; }
    public bool AiResultsBelow { get; set; }
    public bool AiKeepPrompt { get; set; } = true;
    public bool AiShiftCanvas { get; set; } = true;
    public int AiDefaultsRevision { get; set; } = 1;
    /// <summary>Server-side loader identifiers per normalized endpoint; never filesystem paths on the client.</summary>
    public HashSet<string> HiddenImageModels { get; set; } = [];
    public Dictionary<string, Dictionary<string, string>> ComfyModelSelections { get; set; } = [];

    public IReadOnlyDictionary<string, string> ComfyModelsFor(string serverUrl)
    {
        try
        {
            if (ComfyModelSelections.TryGetValue(AI.ComfyServerAddress.Parse(serverUrl).ToString(), out var choices)) return choices;
        }
        catch (FormatException) { /* An invalid saved address can be corrected in Connection settings. */ }
        return new Dictionary<string, string>();
    }

    public void SetComfyModels(string serverUrl, IReadOnlyDictionary<string, string> choices) =>
        ComfyModelSelections[AI.ComfyServerAddress.Parse(serverUrl).ToString()] = new(choices, StringComparer.Ordinal);

    public void MigrateComfyUpscaler(string serverUrl, IEnumerable<AI.WorkflowModelSlot> slots)
    {
        var address = AI.ComfyServerAddress.Parse(serverUrl).ToString();
        if (ComfyModelSelections.ContainsKey(address) || string.IsNullOrWhiteSpace(AiUpscalerModel) || AiUpscalerModel == DefaultUpscalerModel) return;
        var choices = slots.Where(slot => slot.Kind == Layka.AI.EngineAssetKind.Upscaler)
            .ToDictionary(slot => slot.Key, _ => AiUpscalerModel, StringComparer.Ordinal);
        if (choices.Count > 0) SetComfyModels(address, choices);
    }
    public string? AiEngineId { get; set; }
    /// <summary>Generation pixel budget; the actual dimensions follow the selection/document aspect ratio.</summary>
    public double AiMegapixels { get; set; } = 1;
    public bool AiOriginalSize { get; set; } = true;
    public Layka.AI.AiExpansionMode AiExpansionMode { get; set; } = Layka.AI.AiExpansionMode.MaskedRegion;
    public int AiExpansionMinimumSide { get; set; } = 1024;
    public int AiWholeExpansionMinimumSide { get; set; }
    /// <summary>Pixel budget for each AI reference image; null keeps the original dimensions.</summary>
    public double? AiReferenceMegapixels { get; set; } = 1;
    // Legacy edge controls roundtrip for older builds; TEST generation ignores them.
    public int AiMaskGrow { get; set; } = 16;
    public int AiMaskBlend { get; set; } = 48;
    public int AiMaskBlur { get; set; } = 16;
    /// <summary>FLUX Fill keeps its smaller context and soft edge independently of other operations.</summary>
    public int AiFluxFillMaskGrow { get; set; } = 4;
    public int AiFluxFillMaskBlend { get; set; } = 8;
    public int AiFluxFillMaskBlur { get; set; } = 4;
    public double AiFluxFillMaskContext { get; set; } = 1.2;
    public string AiColorMatch { get; set; } = "off";
    public int AiGptMaskGrow { get; set; } = 4;
    public int AiGptMaskBlend { get; set; } = 8;
    public bool ComfyAdditionalPromptEnabled { get; set; } = true;
    public string ComfyAdditionalPrompt { get; set; } = Layka.AI.AiPromptDefaults.PreserveAppearance;
    public bool AiAlignMaskedEdits { get; set; } = true;
    public bool ExternalModelsEnabled { get; set; } = true;
    public string? EnhancerProvider { get; set; }
    public string EnhancerRemoteCli { get; set; } = "codex";
    public string EnhancerCodexPath { get; set; } = "";
    public string EnhancerCodexModel { get; set; } = "";
    public AI.ImageGenerationRoute ImageGenerationRoute { get; set; }
    public string ImageRemoteCodexModel { get; set; } = "";
    public string ImageRemoteCodexEffort { get; set; } = "default";
    public Dictionary<Layka.AI.AiTaskKind, AI.ImageGenerationRoute> ImageOperationRoutes { get; set; } = [];
    public string UpscaleCliPath { get; set; } = "";
    public string SegmentationCliPath { get; set; } = "";
    public string SegmentationCliModel { get; set; } = "";

    internal AI.ImageGenerationRoute ImageRouteFor(Layka.AI.AiTaskKind task)
    {
        if (task == Layka.AI.AiTaskKind.SelectSubject) task = Layka.AI.AiTaskKind.ObjectSelection;
        if (ImageOperationRoutes.TryGetValue(task, out var route) &&
            (route is AI.ImageGenerationRoute.ComfyWorkflow or AI.ImageGenerationRoute.LocalCodex or AI.ImageGenerationRoute.DirectApi
                || route == AI.ImageGenerationRoute.BuiltIn && task == Layka.AI.AiTaskKind.ObjectSelection
                || route == AI.ImageGenerationRoute.RemoteCodex && !AI.ImageOperationModels.IsUtility(task))) return route;
        if (task == Layka.AI.AiTaskKind.ObjectSelection)
            return ObjectSelectionModel == ObjectSelectionSource.ComfyUI ? AI.ImageGenerationRoute.ComfyWorkflow : AI.ImageGenerationRoute.BuiltIn;
        if (AI.GeminiImageProfile.IsSpecialOperation(task) &&
            ImageRouteFor(Layka.AI.AiTaskKind.ImageEdit) == AI.ImageGenerationRoute.DirectApi &&
            (ImageOperationApiModels.GetValueOrDefault(Layka.AI.AiTaskKind.ImageEdit) ?? ImageGenerationApiModel)
                is AI.NanoBanana.Model3 or AI.GeminiImageProfile.GatewayModel)
            return AI.ImageGenerationRoute.DirectApi;
        return task is Layka.AI.AiTaskKind.GenerateImage or Layka.AI.AiTaskKind.ImageEdit or Layka.AI.AiTaskKind.GenerativeFill
            ? ImageGenerationRoute : AI.ImageGenerationRoute.ComfyWorkflow;
    }
    public string ImageGenerationCodexPath { get; set; } = "";
    public string ImageGenerationApiUrl { get; set; } = "";
    public string ImageGenerationApiModel { get; set; } = "";
    public int ImageConnectionSchema { get; set; } = 2;
    public AI.ImageApiProvider ImageApiProvider { get; set; }
    public AI.ImageModelFamily ImageModelFamily { get; set; }
    public string ImageApiDisplayName { get; set; } = "";
    public string ImageCodexDisplayName { get; set; } = "";
    public string ImageCodexLanguageModel { get; set; } = "";
    public string ImageCodexReasoningEffort { get; set; } = "default";
    public Dictionary<Layka.AI.AiTaskKind, string> ImageOperationApiModels { get; set; } = [];
    public Dictionary<Layka.AI.AiTaskKind, string> ImageOperationApiConnections { get; set; } = [];
    public List<AI.ImageApiConnection> ImageApiConnections { get; set; } = [];
    public bool ImageApiConnectionsConfigured { get; set; }
    public Dictionary<string, Dictionary<string, string>> ImageApiCatalogs { get; set; } = [];
    public Dictionary<string, HashSet<string>> ImageApiGenerationOnly { get; set; } = [];
    public Dictionary<string, HashSet<string>> ImageApiCutouts { get; set; } = [];
    public Dictionary<string, HashSet<string>> ImageApiUpscalers { get; set; } = [];
    public Dictionary<string, Dictionary<string, AI.ImageApiRate>> ImageApiRates { get; set; } = [];
    public Dictionary<string, Dictionary<string, Dictionary<string, string[]>>> ImageApiParameters { get; set; } = [];
    public Dictionary<string, string> EnhancerServerModels { get; set; } = [];
    public string EnhancerServerApiUrl { get; set; } = "";
    public string EnhancerServerApiMode { get; set; } = "auto";
    internal bool HasEnhancerModel() => !string.IsNullOrWhiteSpace(EffectiveEnhancerProvider() switch
    {
        "direct" => EnhancerApiModel,
        "local-codex" => EnhancerCodexModel,
        "comfy" => EnhancerModel,
        var provider => EnhancerServerModels.GetValueOrDefault(provider)
    });
    public string EffectiveEnhancerProvider() => EnhancerProvider ?? (EnhancerUseCompatibleApi ? "direct" : "comfy");
    public bool EnhancerUseCompatibleApi { get; set; }
    public string EnhancerApiUrl { get; set; } = "http://127.0.0.1:1234/v1";
    public string? EnhancerImageConnectionId { get; set; }
    public string? EnhancerImageCredentialScope { get; set; }
    public string? EnhancerSharedEndpoint { get; set; }
    public string EnhancerApiModel { get; set; } = "";
    public string EnhancerApiDisplayName { get; set; } = "";
    public Dictionary<string, Dictionary<string, string>> EnhancerApiCatalogs { get; set; } = [];
    public string EnhancerModel { get; set; } = "gpt-6-luna";
    public int EnhancerMaxTokens { get; set; } = 4096;
    public string EnhancerEffort { get; set; } = "default";
    public Dictionary<string, string> EnhancerInstructions { get; set; } = [];
    public Dictionary<string, AiPromptSetting> AiPackPrompts { get; set; } = [];
    public AiPromptSetting PromptFor(string engineId) => AiPackPrompts.GetValueOrDefault(engineId)
        ?? new(ComfyAdditionalPromptEnabled, ComfyAdditionalPrompt);
    public double AiMaskContext { get; set; } = 2;
    /// <summary>GPT crop context in source pixels, independent of FLUX context and final mask feathering.</summary>
    public int AiGptContextPadding { get; set; } = AI.PartnerImageInputs.DefaultContextPadding;
    public Dictionary<string, Dictionary<string, AiOperationSettings>> GenerationPresets { get; set; } = [];
    // The model key identifies an API model or a checkpoint. Engine ids remain routing hints for installed workflows.
    public Dictionary<string, string> AiModelRoutes { get; set; } = [];
    public Dictionary<string, string> AiTaskModelKeys { get; set; } = [];
    public Dictionary<string, string> AiTaskEngineIds { get; set; } = [];
    internal bool HasExplicitImageModel(Layka.AI.AiTaskKind task) =>
        Workflows.Assignments.ContainsKey(task) ||
        (ImageRouteFor(task) switch
        {
            AI.ImageGenerationRoute.DirectApi => ImageOperationApiModels.ContainsKey(task),
            AI.ImageGenerationRoute.LocalCodex or AI.ImageGenerationRoute.RemoteCodex => true,
            _ => AiTaskEngineIds.TryGetValue(task.ToString(), out var engineId) &&
                (engineId is not ("chatgpt-image-2.5" or "flux2-klein-intel-xpu") || AiTaskModelKeys.ContainsKey(task.ToString()))
        });

    public string? EngineForTask(Layka.AI.AiTaskKind task)
    {
        if (AiTaskEngineIds.TryGetValue((task == Layka.AI.AiTaskKind.SelectSubject ? Layka.AI.AiTaskKind.ObjectSelection : task).ToString(), out var id))
            return string.IsNullOrEmpty(id) ? null : id;
        return task switch
        {
            Layka.AI.AiTaskKind.GenerateImage => "chatgpt-image-2.5",
            Layka.AI.AiTaskKind.GenerateSvg or Layka.AI.AiTaskKind.DecomposeImage => "nano-banana-3",
            Layka.AI.AiTaskKind.Upscale => "layka-upscale",
            Layka.AI.AiTaskKind.ObjectSelection or Layka.AI.AiTaskKind.SelectSubject => "layka-selection",
            _ => "flux2-klein-intel-xpu"
        };
    }
    private const string DefaultUpscalerModel = "4x-UltraSharpV2.safetensors";
    public string AiUpscalerModel { get; set; } = DefaultUpscalerModel;
    public long AiSeed { get; set; } = -1;
    public int AiVariants { get; set; } = 1;
    public Layka.AI.AiVariantMode AiVariantMode { get; set; } = Layka.AI.AiVariantMode.List;
    public int AiUpscaleFactor { get; set; } = 2;
    public List<AiLoraSetting> AiLoras { get; set; } = [];
    /// <summary>Advanced/generation preferences are independent for every workflow and editor task.</summary>
    public Dictionary<string, AiOperationSettings> AiOperations { get; set; } = [];

    // Model files belong to a Comfy server. Keep the operation's other preferences shared.
    public Dictionary<string, Dictionary<string, AiLoraProfile>> ComfyLoras { get; set; } = [];
    public string? LegacyLoraServer { get; set; }

    private string? ComfyScope()
    {
        try { return AI.ComfyServerAddress.Parse(ComfyServerUrl ?? "").ToString(); }
        catch (FormatException) { return null; }
    }

    private AiOperationSettings WithServerLoras(string key, AiOperationSettings profile)
    {
        var scope = ComfyScope();
        if (scope != null && ComfyLoras.GetValueOrDefault(scope)?.GetValueOrDefault(key) is { } saved)
            return profile with { LorasEnabled = saved.Enabled, Loras = [..saved.Loras] };
        if (LegacyLoraServer != null && LegacyLoraServer != scope)
            return profile with { LorasEnabled = false, Loras = [] };
        return profile with { Loras = [..profile.Loras] };
    }

    private static string OperationKey(string? engineId, Layka.AI.AiTaskKind task) =>
        (engineId ?? "default") + "/" + (task == Layka.AI.AiTaskKind.SelectSubject ? Layka.AI.AiTaskKind.ObjectSelection : task);

    public AiOperationSettings OperationFor(string? engineId, Layka.AI.AiTaskKind task, bool paid = false, string? fallbackEngine = null)
    {
        var key = OperationKey(engineId, task);
        if (AiOperations.TryGetValue(key, out var saved)) return WithServerLoras(key, saved);
        if (fallbackEngine != null && AiOperations.TryGetValue(OperationKey(fallbackEngine, task), out saved))
            return WithServerLoras(OperationKey(fallbackEngine, task), saved);
        // Legacy fields are a read-only migration seed. Editing one profile never changes another seed.
        var fill = engineId == "flux2-klein-intel-xpu" && task == Layka.AI.AiTaskKind.GenerativeFill;
        var resolutionTiers = engineId is "nano-banana-2" or "nano-banana-3" or AI.GeminiImageProfile.EngineId
            || AI.GeminiImageProfile.IsGatewayEngine(engineId);
        var profile = new AiOperationSettings
        {
            Scene = task==Layka.AI.AiTaskKind.ChangeBackground ? new() {Denoise=.95} : new(),
            OriginalSize = AiOriginalSize, Megapixels = AiMegapixels, ReferenceMegapixels = AiReferenceMegapixels,
            MaskGrow = paid ? AiGptMaskGrow : fill ? AiFluxFillMaskGrow : AiMaskGrow,
            MaskBlend = paid ? AiGptMaskBlend : fill ? AiFluxFillMaskBlend : AiMaskBlend,
            MaskBlur = fill ? AiFluxFillMaskBlur : AiMaskBlur, MaskContext = fill ? AiFluxFillMaskContext : AiMaskContext,
            ColorMatch = AiColorMatch, GptContextPadding = AiGptContextPadding,
            Seed = AiSeed, Variants = AiVariants, VariantMode = AiVariantMode,
            LorasEnabled = AiLorasEnabled, Loras = [..AiLoras],
            ApiQuality = resolutionTiers ? AI.NanoBanana.AutoResolution : AiApiQuality, UpscaleFactor = AiUpscaleFactor,
            ExpansionMode = AiExpansionMode, ExpansionMinimumSide = AiExpansionMinimumSide, WholeExpansionMinimumSide = AiWholeExpansionMinimumSide
        };
        profile = WithServerLoras(key, profile);
        return engineId == "flux2-klein-intel-xpu" && task == Layka.AI.AiTaskKind.GenerativeExpand
            ? profile with { OriginalSize = true, ReferenceMegapixels = 1, VariantMode = Layka.AI.AiVariantMode.List,
                MaskGrow = 16, MaskBlend = 48, MaskBlur = 16, MaskContext = 2, ColorMatch = "subtle", Seed = -1 }
            : profile;
    }

    public void SetOperation(string? engineId, Layka.AI.AiTaskKind task, AiOperationSettings profile)
    {
        var key = OperationKey(engineId, task);
        var scope = ComfyScope();
        LegacyLoraServer ??= scope;
        // Preserve the inline legacy assignment for its original endpoint, including on downgrade.
        if (scope != null && scope != LegacyLoraServer)
        {
            if (profile.Loras.Count > 0 || profile.LorasEnabled || ComfyLoras.GetValueOrDefault(scope)?.ContainsKey(key) == true)
            {
                if (!ComfyLoras.TryGetValue(scope, out var selections)) ComfyLoras[scope] = selections = [];
                selections[key] = new(profile.LorasEnabled, [..profile.Loras]);
            }
            var original = AiOperations.GetValueOrDefault(key);
            profile = profile with { LorasEnabled = original?.LorasEnabled ?? AiLorasEnabled, Loras = original?.Loras ?? AiLoras };
        }
        AiOperations[key] = profile with { Loras = [..profile.Loras] };
    }
    public List<string> CustomLayerTags { get; set; } = [];

    public string AssistantServerUrl { get; set; } = "http://127.0.0.1:8080";
    public string AssistantServerExecutable { get; set; } = Environment.GetEnvironmentVariable("LAYKA_LLAMA_SERVER") ?? "";
    public string AssistantModelPath { get; set; } = Environment.GetEnvironmentVariable("LAYKA_LLAMA_MODEL") ?? "";
    public int AssistantContextSize { get; set; } = 16384;
    public int AssistantMaxTokens { get; set; } = 4096;
    public string AssistantReasoning { get; set; } = "medium";
    public double AssistantTemperature { get; set; } = 0.15;
    public int AssistantGpuLayers { get; set; } = -1;
    public string AssistantProjectorPath { get; set; } = "";
    public List<string> AssistantReadFolders { get; set; } = [];
    public string AssistantMode { get; set; } = "auto";
    public bool AssistantAutoStart { get; set; } = true;
    public string AssistantProvider { get; set; } = "local";
    public string AssistantApiUrl { get; set; } = "";
    public string AssistantApiModel { get; set; } = "";
    public string AssistantApiKeyEnvironment { get; set; } = "LAYKA_ASSISTANT_API_KEY";
    public bool AssistantVision { get; set; }
    public bool AssistantJsonResponse { get; set; }
    public bool AssistantApplyEdits { get; set; } = true;
    [System.Text.Json.Serialization.JsonIgnore]
    public string AssistantApiKey { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    internal Uri? AssistantApiKeyEndpoint { get; set; }

    /// <summary>Whether the MCP server runs, so an AI agent can drive the editor. Off until someone switches it on.</summary>
    public bool AllowAiControl { get; set; }

    /// <summary>Whether to look for a newer version at launch. The manual check in the Help menu ignores this.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>When the release lookup last failed, so rapid relaunches don't repeat a failing request.</summary>
    public DateTime? LastFailedUpdateCheck { get; set; }
    public DateTimeOffset? UpdateRateLimitedUntil { get; set; }
    /// <summary>A version the user dismissed. Only that one stays quiet; the next is announced.</summary>
    public string? SkippedVersion { get; set; }

    private static string FilePath => Path.Combine(AppPaths.Config, "settings.json");

    /// <summary>Tests and other hosts switch persistence off so they never touch the user's files.</summary>
    public static bool Persist { get; set; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    public string? StorageNotice { get; private set; }

    public static Settings Load() => Persist ? LoadFrom(FilePath) : new Settings();

    internal static Settings LoadFrom(string path)
    {
        try
        {
            Settings settings;
            try { settings = File.Exists(path) || File.Exists(path + ".bak") ? FromJson(File.ReadAllText(path)) : new Settings(); }
            catch (Exception) when (File.Exists(path + ".bak"))
            {
                settings = FromJson(File.ReadAllText(path + ".bak"));
                settings.StorageNotice = "Preferences restored from the last backup.";
                settings.recoveredPreferences = true;
            }
            // Explicit launch overrides must win over paths remembered on another computer.
            if (Environment.GetEnvironmentVariable("LAYKA_LLAMA_SERVER") is { Length: > 0 } server) settings.AssistantServerExecutable = server;
            if (Environment.GetEnvironmentVariable("LAYKA_LLAMA_MODEL") is { Length: > 0 } model) settings.AssistantModelPath = model;
            if (Environment.GetEnvironmentVariable("LAYKA_LLAMA_URL") is { Length: > 0 } url) settings.AssistantServerUrl = url;
            return settings;
        }
        catch { return new Settings { StorageNotice = "Preferences could not be read. Using defaults.", recoveredPreferences = true }; }
    }

    private static readonly JsonSerializerOptions PreferencesJson = new()
    {
        MaxDepth = 128, WriteIndented = true,
        Converters = { new Layka.IO.BrushFile.MaskReference(BrushResources.Resolve) }
    };

    internal Settings CopyPreferences() => FromJson(JsonSerializer.Serialize(this, PreferencesJson));

    internal static Settings FromJson(string json)
    {
        var value = JsonSerializer.Deserialize<Settings>(json, PreferencesJson) ?? new Settings();
        if (value.Language is not ("en" or "ru")) value.Language = "en";
        if (value.OnnxGeometryBackend is { } onnx && !Enum.IsDefined(onnx)) value.OnnxGeometryBackend = null;
        if (value.MoGe3Backend is { } moge && !Enum.IsDefined(moge)) value.MoGe3Backend = null;
        if (value.MarigoldBackend is { } marigold && !Enum.IsDefined(marigold)) value.MarigoldBackend = null;
        // Older preferences stored the retired MoGe-3 Wide INT8 choice as 2.
        if ((int)value.DepthModel == 2) value.DepthModel = MoGeVersion.MoGe3;
        else if (!Enum.IsDefined(value.DepthModel)) value.DepthModel = MoGeVersion.MoGe2;
        if (!Enum.IsDefined(value.SceneLightModel)) value.SceneLightModel = SceneLightNormalModel.Metric3D;
        value.ImageOperationApiModels ??= [];
        value.ImageOperationApiConnections ??= [];
        value.ImageApiConnections ??= [];
        if (value.ImageConnectionSchema < 2)
        {
            var providerBeforeMigration = value.ImageApiProvider;
            value.ImageApiProvider = AI.ImageApiConnection.LegacyProvider(value.ImageGenerationApiUrl, providerBeforeMigration);
            if (value.ImageApiProvider != providerBeforeMigration && value.ImageApiConnections.Count == 0 &&
                !value.ImageApiConnectionsConfigured)
                value.ImageApiConnections.Add(new(AI.ImageApiConnection.LegacyId, value.ImageApiDisplayName,
                    value.ImageGenerationApiUrl, value.ImageApiProvider, value.ImageModelFamily, Legacy: true)
                    { OriginalFormat = providerBeforeMigration });
            value.ImageApiConnections = value.ImageApiConnections.Select(connection =>
            {
                var provider = AI.ImageApiConnection.LegacyProvider(connection.Address, connection.Provider);
                return provider == connection.Provider ? connection : connection with
                {
                    Provider = provider, OriginalFormat = connection.OriginalFormat ?? connection.Provider
                };
            }).ToList();
            value.ImageConnectionSchema = 2;
        }
        value.ComfyLoras ??= [];
        value.LegacyLoraServer ??= value.ComfyScope();
        value.ImageApiCatalogs ??= [];
        value.ImageApiParameters ??= [];
        value.ImageApiGenerationOnly ??= [];
        value.ImageApiUpscalers ??= [];
        value.ImageApiCutouts ??= [];
        value.ImageApiRates ??= [];
        value.EnhancerApiCatalogs ??= [];
        if (value.BrushIndex is not { Favorites: not null, Recent: not null, Collections: not null }) value.BrushIndex = new();
        if (value.EraserIndex is not { Favorites: not null, Recent: not null, Collections: not null }) value.EraserIndex = new();
        value.BrushIndex.UsePresetSize ??= [];
        value.EraserIndex.UsePresetSize ??= [];
        value.EraserPresets ??= [];
        value.BrushPresets ??= [];
        value.RecentCanvasPresets ??= [];
        value.UserCanvasPresets ??= [];
        value.DisabledScriptPlugins ??= [];
        value.HiddenImageModels ??= [];
        if (!EditorSetup.Themes.Contains(value.Theme)) value.Theme = EditorTheme.Classic;
        value.Dock ??= [];
        value.TutorialProgress ??= [];
        value.LearnedTips ??= [];
        if (value.Dock.TryGetValue("AI Generation", out var retired) && retired != null)
            value.Dock["AI Generation"] = retired with { Visible = false };

        // Slot keys include the factory filename. Keep selections scoped to their original server.
        foreach (var choices in value.ComfyModelSelections.Values)
        foreach (var (engine, node, type, input, oldDefault, newDefault) in new[]
        {
            ("seedvr2-native", "model", "UNETLoader", "unet_name", "seedvr2_3b_fp16.safetensors", "seedvr2_7b_int8_convrot.safetensors"),
            ("seedvr2-native", "vae", "VAELoader", "vae_name", "ema_vae_fp16.safetensors", "seedvr2_ema_vae_fp16.safetensors"),
            ("layka-upscale", "model", "UpscaleModelLoader", "model_name", "4x-UltraSharpV2.safetensors", "4x_NMKD-Siax_200k.pth"),
            ("layka-selection", "model", "LoadBackgroundRemovalModel", "bg_removal_name", "birefnet.safetensors", "birefnet_v2_lite_dis5k_bf16.safetensors")
        })
        {
            var oldKey = JsonSerializer.Serialize(new[] { engine, type, node, input, oldDefault });
            if (choices.Remove(oldKey, out var selected))
                choices.TryAdd(JsonSerializer.Serialize(new[] { engine, type, node, input, newDefault }), selected);
        }
        MigrateFactoryModelKey("Upscale", "4x-UltraSharpV2.safetensors",
            new AI.WorkflowModelSlot("layka-upscale", "model", "UpscaleModelLoader", "model_name",
                "4x_NMKD-Siax_200k.pth", Layka.AI.EngineAssetKind.Upscaler));
        MigrateFactoryModelKey("ObjectSelection", "birefnet.safetensors",
            new AI.WorkflowModelSlot("layka-selection", "model", "LoadBackgroundRemovalModel", "bg_removal_name",
                "birefnet_v2_lite_dis5k_bf16.safetensors", Layka.AI.EngineAssetKind.BackgroundRemoval));
        void MigrateFactoryModelKey(string task, string oldFile, AI.WorkflowModelSlot slot)
        {
            var engineId = value.AiTaskEngineIds.GetValueOrDefault(task);
            if (value.AiTaskModelKeys.GetValueOrDefault(task) != "server:" + oldFile ||
                engineId != null && engineId != slot.EngineId) return;
            var selectedFile = value.ComfyModelsFor(value.ComfyServerUrl).GetValueOrDefault(slot.Key) ?? slot.Default;
            value.AiTaskModelKeys[task] = "server:" + selectedFile.Replace('\\', '/');
        }
        // Keep the saved ComfyUI choice and migrate older local routes.
        if (value.ObjectSelectionModel is not (ObjectSelectionSource.Local or ObjectSelectionSource.ComfyUI)
            || value.ObjectSelectionModel == ObjectSelectionSource.ComfyUI && value.ObjectSelectionComfyModel is { } model
                && !model.Contains("birefnet", StringComparison.OrdinalIgnoreCase))
            value.ObjectSelectionModel = ObjectSelectionSource.Local;
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = PreferencesJson.MaxDepth });
        void MigrateBrushes(string key, Dictionary<string, BrushSettings> saved)
        {
            if (!document.RootElement.TryGetProperty(key, out var presets) || presets.ValueKind != JsonValueKind.Object) return;
            foreach (var entry in presets.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.Object &&
                    entry.Value.TryGetProperty(nameof(BrushSettings.Spacing), out _) &&
                    !entry.Value.TryGetProperty(nameof(BrushSettings.StampMode), out _) &&
                    saved.TryGetValue(entry.Name, out var brush))
                    saved[entry.Name] = brush with { StampMode = true };
        }
        MigrateBrushes(nameof(BrushPresets), value.BrushPresets);
        MigrateBrushes(nameof(EraserPresets), value.EraserPresets);
        // The old checkbox defaulted to on. Preserve explicit opt-outs.
        if (!Enum.IsDefined(value.AiContextMode)) value.AiContextMode = AiContextDisplay.Preparing;
        if (!document.RootElement.TryGetProperty(nameof(AiContextMode), out _) &&
            document.RootElement.TryGetProperty("AiShowContextBounds", out var showContext) && showContext.ValueKind == JsonValueKind.False)
            value.AiContextMode = AiContextDisplay.Never;
        if (!document.RootElement.TryGetProperty(nameof(BrushSpacingDefaultsUpdated), out _))
        {
            // The old settings writer stored the factory spacing alongside the customized tip values.
            static BrushSettings UpdateSpacing(BrushSettings brush) => brush.Spacing == BrushSettings.DefaultStampSpacing
                ? brush with { Spacing = BrushSettings.DefaultPaintSpacing } : brush;

            value.Brush = UpdateSpacing(value.Brush);
            if (value.EraserBrush is { } eraser) value.EraserBrush = UpdateSpacing(eraser);
            foreach (var tool in new[] { nameof(Tool.Brush), nameof(Tool.Eraser) })
                if (value.ToolBrushes.TryGetValue(tool, out var brush))
                    value.ToolBrushes[tool] = UpdateSpacing(brush);
        }
        // Older releases recorded the build version when the welcome dialog closed.
        if (document.RootElement.TryGetProperty("SeenWelcomeVersions", out var seenVersions)
            && seenVersions.ValueKind == JsonValueKind.Array
            && seenVersions.EnumerateArray().Any(version => version.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(version.GetString())))
            value.EditorWelcomeSeen = true;
        // A migrated profile can have already seen Welcome but never saved a panel layout.
        if (value.EditorWelcomeSeen && value.Dock.Count == 0)
        {
            var layout = MainWindow.BuiltinLayout(MainWindow.DefaultPreset);
            value.Dock = layout.Panels;
            if (!document.RootElement.TryGetProperty(nameof(ToolsPosition), out _)) value.ToolsPosition = layout.ToolsPosition;
        }
        if (!document.RootElement.TryGetProperty(nameof(TutorialRevision), out _) || value.TutorialRevision < 2)
        {
            // Keep completed courses. Partial v1 projects have different layers and step boundaries.
            var progress = value.TutorialProgress;
            foreach (var topic in Onboarding.TutorialCatalog.All)
            {
                if (!progress.TryGetValue(topic.Id, out int saved)) continue;
                int oldLength = topic.Id switch { "05" => 5, "02в" => 4, _ => topic.Steps.Length };
                progress[topic.Id] = saved >= oldLength ? topic.Steps.Length : 0;
            }
            value.TutorialRevision = 2;
        }
        if (!document.RootElement.TryGetProperty(nameof(AiDefaultsRevision), out _))
        {
            // One-time adoption of the requested preview defaults. Afterwards keep all custom values.
            value.AiOriginalSize = true; value.AiLorasEnabled = false;
            value.AiMaskGrow = 16; value.AiMaskBlend = 48; value.AiMaskBlur = 16; value.AiColorMatch = "off"; value.AiMaskContext = 2;
            value.AiGptMaskGrow = 4; value.AiGptMaskBlend = 8; value.AiGptContextPadding = 0;
            foreach (var task in new[] { Layka.AI.AiTaskKind.GenerativeFill, Layka.AI.AiTaskKind.GenerativeExpand, Layka.AI.AiTaskKind.GenerateImage })
                if (!value.AiTaskEngineIds.TryGetValue(task.ToString(), out var id) || id is "" or "chatgpt-image-2.5" or "flux2-klein-intel-xpu")
                    value.AiTaskEngineIds[task.ToString()] = task == Layka.AI.AiTaskKind.GenerateImage ? "chatgpt-image-2.5" : "flux2-klein-intel-xpu";
            value.AiDefaultsRevision = 1;
        }
        // Older releases stored the independent utility graphs in the FLUX 2 pack.
        foreach (var (loader, engine, task) in new[]
        {
            ("UpscaleModelLoader", "layka-upscale", "Upscale"),
            ("LoadBackgroundRemovalModel", "layka-selection", "ObjectSelection")
        })
        {
            if (value.AiTaskEngineIds.GetValueOrDefault(task) == "flux2-klein-intel-xpu")
                value.AiTaskEngineIds[task] = engine;
            var prefix = $"[\"flux2-klein-intel-xpu\",\"{loader}\",";
            foreach (var files in value.ComfyModelSelections.Values)
            foreach (var key in files.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            {
                files.TryAdd($"[\"{engine}\",\"{loader}\"," + key[prefix.Length..], files[key]);
                files.Remove(key);
            }
        }
        return value;
    }

    private bool recoveredPreferences;
    private readonly object saveGate = new();
    private long saveVersion;

    public void Save()
    {
        if (Persist) SaveTo(FilePath);
    }

    internal void SaveInBackground()
    {
        if (Persist) _ = SaveInBackgroundTo(FilePath);
    }

    internal Task SaveInBackgroundTo(string path)
    {
        // Capture mutable preferences on the calling thread. Skip any queued snapshot
        // superseded by a newer request, including the synchronous save on window close.
        var json = JsonSerializer.Serialize(this, PreferencesJson);
        var version = Interlocked.Increment(ref saveVersion);
        return Task.Run(() =>
        {
            lock (saveGate)
                if (version == Volatile.Read(ref saveVersion)) WritePreferences(path, json);
        });
    }

    internal void SaveWithWorkflows(AI.WorkflowPreferences workflows)
    {
        var previous = Workflows;
        Workflows = workflows;
        if (!Persist || SaveTo(FilePath)) return;
        Workflows = previous;
        throw new IOException(StorageNotice);
    }

    internal bool SaveTo(string path)
    {
        var json = JsonSerializer.Serialize(this, PreferencesJson);
        Interlocked.Increment(ref saveVersion);
        lock (saveGate) return WritePreferences(path, json);
    }

    private bool WritePreferences(string path, string json)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, json);
            if (File.Exists(path) && !recoveredPreferences) File.Replace(temp, path, path + ".bak");
            else File.Move(temp, path, true);
            recoveredPreferences = false;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StorageNotice = "Preferences could not be saved: " + error.Message;
            return false;
        }
        finally { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    public void AddRecent(string path)
    {
        RecentFiles.Remove(path);
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > RecentFileLimit) RecentFiles.RemoveRange(RecentFileLimit, RecentFiles.Count - RecentFileLimit);
        Save();
    }
}

/// <summary>How one panel of the side dock was left: shown or not, collapsed to its header or not, and its height when open.</summary>
public sealed record DockPanelState(bool Visible = true, bool Collapsed = false, double Height = 220, bool Left = false,
    int Order = 0, int Column = 0, double ColumnWeight = 1, Guid? TabGroup = null, bool ActiveTab = false, bool Standalone = false,
    bool IconOnly = false, bool Compact = false, bool AutoHeight = false);

/// <summary>View chrome only. Documents, pixels, tool options and shortcuts never belong to a workspace.</summary>
public sealed record WorkspaceLayout(Dictionary<string, DockPanelState> Panels, bool CanvasOnly, bool TabbedPanels = false, string ToolsPosition = "Left");

public sealed record AiLoraProfile(bool Enabled, List<AiLoraSetting> Loras);

public sealed record AiLoraSetting(string Name = "", double Strength = 1, bool Enabled = true);
public sealed record AiPromptSetting(bool Enabled, string Text);

public sealed record AiOperationSettings
{
    public bool? AlignPixels { get; init; }
    public Layka.AI.SceneEditSettings Scene { get; init; } = new();
    public bool OriginalSize { get; init; } = true;
    public double Megapixels { get; init; } = 1;
    public double? ReferenceMegapixels { get; init; } = 1;
    public int MaskGrow { get; init; } = 16;
    public int MaskBlend { get; init; } = 48;
    public int MaskBlur { get; init; } = 16;
    public double MaskContext { get; init; } = 2;
    public string ColorMatch { get; init; } = "off";
    public int GptContextPadding { get; init; }
    public long Seed { get; init; } = -1;
    public int? WorkflowSteps { get; init; }
    public string? WorkflowSampler { get; init; }
    public int Variants { get; init; } = 1;
    public Layka.AI.AiVariantMode VariantMode { get; init; } = Layka.AI.AiVariantMode.List;
    internal IReadOnlyList<Layka.AI.AiLora> ActiveLoras(Layka.AI.EngineProfile? engine) =>
        engine?.Lora.Supported == true && LorasEnabled
            ? Loras.Take(3).Select(lora => new Layka.AI.AiLora(lora.Name, lora.Strength, lora.Enabled)).ToArray() : [];
    public bool LorasEnabled { get; init; }
    public bool? IdeogramMagicPrompt { get; init; }
    public List<AiLoraSetting> Loras { get; init; } = [];
    public string ApiQuality { get; init; } = "low";
    public string NanoBananaBackground { get; init; } = "";
    public string ApiResolution { get; init; } = "auto";
    public string ApiImageQuality { get; init; } = "auto";
    public string ApiReasoning { get; init; } = "auto";
    public string ApiAspect { get; init; } = "auto";
    public string ApiOutputFormat { get; init; } = "auto";
    public Dictionary<string, string> ApiProviderFields { get; init; } = [];
    public bool GeminiWebSearch { get; init; }
    public bool GeminiImageSearch { get; init; }
    public string NanoBananaThinkingLevel { get; init; } = "MINIMAL";
    public string NanoBananaMaskMode { get; init; } = AI.NanoBanana.FullImage;
    public int KandinskyCreativity { get; init; } = 4;
    public bool UpscaleLayerOnly { get; init; }
    public int UpscaleFactor { get; init; } = 2;
    public Layka.AI.AiExpansionMode ExpansionMode { get; init; } = Layka.AI.AiExpansionMode.MaskedRegion;
    public int ExpansionMinimumSide { get; init; } = 1024;
    public int WholeExpansionMinimumSide { get; init; }
}
