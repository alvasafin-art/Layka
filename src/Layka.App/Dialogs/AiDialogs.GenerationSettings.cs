using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Layka.AI;
using Layka.App.AI;
using static Layka.App.Dialogs.StudioSettingsLayout;

namespace Layka.App.Dialogs;

public static partial class AiDialogs
{
    private static readonly Thickness GenerationCapsulePadding = Palette.CapsuleTextPadding;

    internal static async Task<bool> Advanced(Window owner, Settings settings, AiTaskService? service = null, AiTaskKind task = AiTaskKind.GenerativeFill,
        AiOperationSettings? initialProfile = null, Action<AiOperationSettings>? acceptDraft = null, bool deferSave = false,
        bool? useAssigned = null, bool showImageSize = true, EngineProfile? directEngine = null,
        DirectImageGenerator? direct = null)
    {
        var engine = directEngine ?? service?.SelectedEngine;
        var workflow = service?.ActiveWorkflow(task, engine, useAssigned);
        var paid = engine?.PaidApi == true && workflow == null;
        var profile = initialProfile ?? settings.OperationFor(engine?.Id, task, paid);
        profile = profile with { AlignPixels = initialProfile?.AlignPixels ?? settings.AiAlignMaskedEdits };
        var api = direct is { Route: ImageGenerationRoute.DirectApi, IsGemini: false } && !ImageOperationModels.IsUtility(task)
            ? direct.OptionsForTask : null;
        var options = direct?.NativeGeminiOptions(task, profile.ExpansionMode) ?? api;
        var fields = GenerationFields(profile, service, engine, workflow, task, paid, showImageSize, out var read, options, direct);
        var height = owner.Owner?.Bounds.Height ?? owner.Bounds.Height;
        var width = owner.Owner?.Bounds.Width ?? owner.Bounds.Width;
        var title = Locale.T(task.DisplayName());
        var model = workflow?.Name ?? engine?.DisplayName;
        var heading = Ui.Label(title, weight: FontWeight.SemiBold);
        heading.FontSize = 22;
        var content = Ui.Column(16, model == null ? heading : Ui.Column(4, heading, GenerationHelp(model)), fields);
        if (direct is { Route: ImageGenerationRoute.DirectApi })
        {
            var label = ImageOperationModels.ApiCatalog(settings, direct).GetValueOrDefault(direct.Model);
            var name = string.IsNullOrWhiteSpace(label) ? direct.Model : label;
            var source = direct.Connection?.Name;
            heading.Text = name;
            heading.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(heading, direct.Model);
            heading.FontSize = 17;
            if (content.Children[0] is StackPanel summary && summary.Children[1] is TextBlock detail)
                detail.Text = string.IsNullOrWhiteSpace(source) ? "API" : source;
        }
        var body = new ScrollViewer
        {
            Content = content, Width = Math.Clamp(width - 64, 370, 586), MaxHeight = Math.Clamp(height - 160, 300, 650),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        if (!await new DialogWindow(title, body).Ask(owner)) return false;
        var updated = read();
        if (acceptDraft != null) acceptDraft(updated);
        else
        {
            settings.SetOperation(engine?.Id, task, updated);
            if (updated.AlignPixels is { } align) settings.AiAlignMaskedEdits = align;
            if (!deferSave) settings.Save();
        }
        return true;
    }

    private static IReadOnlyList<string> ResolutionTiers(EngineProfile? engine, AiTaskKind task, AiTaskService? service)
    {
        if (task == AiTaskKind.GenerateSvg && engine?.ApiModel == NanoBanana.Model3) return GeminiImageProfile.MaskSizes;
        if (engine?.Id == GeminiImageProfile.EngineId && task == AiTaskKind.Upscale) return GeminiImageProfile.UpscaleSizes;
        if (engine?.Id == GeminiImageProfile.EngineId && task == AiTaskKind.GenerativeFill) return GeminiImageProfile.MaskSizes;
        if (GeminiImageProfile.IsGatewayEngine(engine?.Id)) return NanoBanana.Resolutions(NanoBanana.Model3);
        if (!NanoBanana.IsModel(engine?.ApiModel)) return [];
        var model = engine!.ApiModel!;
        var advertised = engine.PaidApi ? PartnerPricing.Choices(service?.ServerCapabilities, model, "resolution") : [];
        return advertised.Count > 0 ? advertised : NanoBanana.Resolutions(model);
    }

    private static Control GenerationFields(AiOperationSettings profile, AiTaskService? service, EngineProfile? engine, SavedWorkflow? workflow,
        AiTaskKind task, bool paid, bool showImageSize, out Func<AiOperationSettings> read, ImageApiOptions? api, DirectImageGenerator? direct)
    {
        var mp = ClosestMegapixels(profile.Megapixels);
        var original = profile.OriginalSize;
        var quality = profile.ApiQuality;
        var thinking = profile.NanoBananaThinkingLevel;
        var apiResolution = profile.ApiResolution;
        var apiQuality = profile.ApiImageQuality;
        var apiReasoning = profile.ApiReasoning;
        var apiAspect = profile.ApiAspect;
        var apiFormat = profile.ApiOutputFormat;
        var providerFields = new Dictionary<string, string>(profile.ApiProviderFields ?? [], StringComparer.Ordinal);
        var maskMode = profile.NanoBananaMaskMode;
        var magicPrompt = profile.IdeogramMagicPrompt;
        var webSearch = profile.GeminiWebSearch;
        var imageSearch = profile.GeminiImageSearch;
        var scene = profile.Scene.Normalized();
        var model = engine?.ApiModel;
        var gemini = engine?.Id == GeminiImageProfile.EngineId;
        var protocol = direct?.Contract(task)?.Protocol;
        var interactions = gemini && protocol is null or DirectImageProtocol.GeminiInteractions;
        var gateway = GeminiImageProfile.IsGatewayEngine(engine?.Id);
        var nano = NanoBanana.IsModel(model) || gateway;
        var background = api != null || GeminiImageProfile.Backgrounds.Contains(profile.NanoBananaBackground) ? profile.NanoBananaBackground :
            gateway || task == AiTaskKind.GenerateImage ? "auto" : "opaque";
        var rows = new List<(string, Control)>();
        var creativity = Math.Clamp(profile.KandinskyCreativity, 0, 8);
        if (engine?.Id == KandinskySr.Id && task == AiTaskKind.Upscale)
            rows.Add(("Creativity", Ui.Combo(Enumerable.Range(0, 9), creativity, i => i.ToString(), i => creativity = i, double.NaN)));
        var sections = Ui.Column(0);
        var extraRows = new List<(string, Control)>();

        if (showImageSize && !nano && (api == null || api.ResolutionField == "size" && api.ResolutionChoices.Length == 0)
            && (workflow == null || workflow.Bindings.ContainsKey("width") || workflow.Bindings.ContainsKey("height")))
        {
            rows.Add(("Image size", Ui.Combo(GenerationSizes, original ? null : (double?)mp, GenerationSizeLabel, value =>
            {
                original = value == null;
                if (value is { } size) mp = size;
            }, double.NaN)));
        }
        if (api != null)
        {
            if (api.ResolutionField != null && api.ResolutionChoices.Length > 0)
            {
                if (gateway && api.ResolutionField != "size")
                    AddApiOptions("Resolution", api.ResolutionChoices, quality, value => quality =
                        value == "auto" ? NanoBanana.AutoResolution : value);
                else
                    AddApiOptions("Resolution", api.ResolutionChoices, apiResolution, value => apiResolution = value);
            }
            AddApiOptions("Quality", api.Choices("quality"), apiQuality, value => apiQuality = value);
            if (api.ResolutionField != "size")
                AddApiOptions("Aspect ratio", api.Choices("aspect_ratio"), apiAspect, value => apiAspect = value);
            // Vector output is routed to Generate SVG and decoded as editable artwork.
            if (task != AiTaskKind.GenerateSvg) AddApiOptions("Output format", api.Choices("output_format").Where(value => value != "svg").ToArray(), apiFormat, value => apiFormat = value);
            AddApiOptions("Background", api.Choices("background"), background, value => background = value);
            if (protocol is { } selectedProtocol && direct != null)
            {
                var multipart = selectedProtocol == DirectImageProtocol.Images &&
                    task is not (AiTaskKind.GenerateImage or AiTaskKind.GenerateSvg) && direct.Api.UsesMultipartEdits;
                // Existing technical overrides (including seed) round-trip without adding controls.
                foreach (var field in api.ProviderFields)
                    if (ImageApiFields.ShowInEditor(field.Name) && DirectImageRequestOptions.Target(field, selectedProtocol, task, multipart) != null)
                        AddProviderField(field);
            }
            if (api.ReasoningField is { } reason)
            {
                if (gateway && reason == "thinking_level")
                    AddApiOptions("Thinking level", api.Choices(reason), thinking, value => thinking = value);
                else
                    AddApiOptions("Reasoning effort", api.Choices(reason), apiReasoning, value => apiReasoning = value);
            }
        }
        if (api == null && (paid || gemini || gateway) && model != PartnerNodes.Seedream)
        {
            IReadOnlyList<string> options = nano ? [NanoBanana.AutoResolution, ..ResolutionTiers(engine, task, service)] :
                PartnerPricing.Choices(service?.ServerCapabilities, model ?? "gpt-image-2.5-sunburst", "quality");
            if (options.Count == 0) options = ["low", "medium", "high", "xhigh", "max"];
            if (!options.Contains(quality)) quality = options[0];
            rows.Add((nano ? "Resolution" : "GPT quality", Ui.Combo(options, quality, Locale.T, value => quality = value, double.NaN)));
        }
        if ((paid && !gemini || interactions) && GeminiImageProfile.IsNanoBanana3Model(model) && task != AiTaskKind.Upscale)
        {
            var levels = PartnerPricing.Choices(service?.ServerCapabilities, NanoBanana.Model3, "thinking_level");
            if (levels.Count == 0) levels = NanoBanana.ThinkingLevels;
            if (!levels.Contains(thinking)) thinking = levels[0];
            rows.Add(("Thinking level", Ui.Combo(levels, thinking, value => value, value => thinking = value, double.NaN)));
        }
        if ((paid || gemini || gateway) && GeminiImageProfile.IsNanoBanana3Model(model) && NanoBanana.HasMaskMode(task))
        {
            rows.Add(("Mask input", MaskModePicker(maskMode, value => maskMode = value)));
        }
        if (api == null && (gateway || (paid || gemini) && GeminiImageProfile.IsNanoBanana3Model(model)) &&
            task is not (AiTaskKind.DecomposeImage or AiTaskKind.GenerateSvg or AiTaskKind.Upscale))
            rows.Add(("Background", Ui.Combo(GeminiImageProfile.Backgrounds, background,
                value => Locale.T(value switch { "transparent" => "Transparent", "opaque" => "Opaque", _ => "Auto" }),
                value => background = value, double.NaN)));
        if (interactions && task is AiTaskKind.GenerateImage or AiTaskKind.ImageEdit)
        {
            rows.Add(("Google web search", Ui.Switch("", webSearch, value => webSearch = value)));
            rows.Add(("Google image search", Ui.Switch("", imageSearch, value => imageSearch = value)));
        }
        if (workflow == null && engine?.Id == IdeogramWorkflow.EngineId)
        {
            var toggle = Ui.Switch("", magicPrompt, value => magicPrompt = value);
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            Avalonia.Automation.AutomationProperties.SetName(toggle, Locale.T("Magic Prompt"));
            Locale.Tip(toggle, "Rewrite the prompt locally in ComfyUI. Layout captions with region coordinates are used directly.");
            rows.Add(("Magic Prompt", toggle));
        }
        if (extraRows.Count <= 2) rows.AddRange(extraRows);
        if (rows.Count > 0) sections.Children.Add(GenerationForm(rows));
        if (extraRows.Count > 2)
        {
            var extra = Disclosure(Locale.Language == "ru" ? "Параметры сервиса" : "Service options", GenerationForm(extraRows), out _);
            extra.Margin = new Thickness(0, 12, 0, 0);
            sections.Children.Add(extra);
        }
        if (workflow == null && (task is AiTaskKind.MatchToScene or AiTaskKind.Harmonize or AiTaskKind.Relight || task == AiTaskKind.ChangeBackground && !paid))
        {
            var sceneFields = SceneAdvanced(task, scene, paid, value => scene = value, engine?.Id == QwenImageWorkflow.EngineId);
            if (sections.Children.Count > 0) sceneFields.Margin = new Thickness(0, 16, 0, 0);
            sections.Children.Add(sceneFields);
        }
        var enabled = profile.LorasEnabled;
        var loras = profile.Loras.Take(3).Concat(Enumerable.Repeat(new AiLoraSetting(Enabled: false), 3)).Take(3).ToArray();
        var supportsLoras = engine?.Lora.Supported == true && (workflow == null || WorkflowExecution.LoraTarget(workflow.Graph) != null);
        if (supportsLoras && service != null && engine != null && (profile.Loras.Count != 0 ||
            service.ServerCapabilities?.ModelChoices.GetValueOrDefault("LoraLoaderModelOnly.lora_name") is { Count: > 0 }))
        {
            var loraPanel = GenerationLoras(service, engine, loras, enabled, value => enabled = value);
            if (sections.Children.Count > 0) loraPanel.Margin = new Thickness(0, 30, 0, 0);
            sections.Children.Add(loraPanel);
        }
        if (workflow == null && engine?.Id == QwenImageWorkflow.EngineId)
        {
            var note = GenerationHelp("Qwen 2.1 Turbo uses a fixed 8-step schedule at full denoise.");
            if (sections.Children.Count > 0) note.Margin = new Thickness(0, 16, 0, 0);
            sections.Children.Add(note);
        }
        if (sections.Children.Count == 0) sections.Children.Add(GenerationHelp("This model has no additional generation settings."));

        read = () => profile with
        {
            KandinskyCreativity = creativity, Scene = scene.Normalized(), Megapixels = mp, OriginalSize = original, ApiQuality = quality,
            NanoBananaThinkingLevel = thinking, NanoBananaMaskMode = maskMode, LorasEnabled = enabled,
            IdeogramMagicPrompt = magicPrompt,
            NanoBananaBackground = background, GeminiWebSearch = webSearch, GeminiImageSearch = imageSearch,
            ApiResolution = apiResolution, ApiImageQuality = apiQuality, ApiReasoning = apiReasoning,
            ApiAspect = apiAspect, ApiOutputFormat = apiFormat, ApiProviderFields = providerFields,
            Loras = supportsLoras ? loras.Where(lora => lora.Name.Length > 0).ToList() : profile.Loras
        };
        return sections;

        void AddProviderField(ImageApiField field)
        {
            var current = providerFields.GetValueOrDefault(field.Name) ?? "";
            if (field.Value(current) == null) current = "";
            void Update(string value)
            {
                if (field.Value(value) == null) providerFields.Remove(field.Name);
                else providerFields[field.Name] = value;
            }

            Control input;
            if (field.Values.Length > 0 || field.Type == "boolean")
            {
                var values = field.Values.Length > 0 ? field.Values : ["true", "false"];
                input = Ui.Combo(values.Prepend(""), current, value => value switch
                {
                    "" => Locale.T("Auto"), "true" => Locale.T("On"), "false" => Locale.T("Off"), _ => value
                }, Update, double.NaN);
            }
            else if (field.Type is "integer" or "number")
            {
                var number = new NumericUpDown
                {
                    Minimum = field.Minimum ?? decimal.MinValue, Maximum = field.Maximum ?? decimal.MaxValue,
                    Increment = field.Step is > 0 ? field.Step.Value : field.Type == "integer" ? 1 : 0.05m,
                    Value = decimal.TryParse(current, System.Globalization.NumberStyles.Number,
                        System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
                    PlaceholderText = field.Default ?? Locale.T("Auto"), FormatString = field.Type == "integer" ? "0" : "0.####"
                };
                number.ValueChanged += (_, _) => Update(number.Value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "");
                input = number;
            }
            else
            {
                var text = new TextBox { Text = current, MaxLength = 4096, PlaceholderText = field.Default ?? Locale.T("Auto") };
                text.TextChanged += (_, _) => Update(text.Text ?? "");
                input = text;
            }
            input.Name = "ImageApiParameter_" + field.Name;
            Avalonia.Automation.AutomationProperties.SetName(input, Locale.T(field.Label));
            if (input is NumericUpDown numberInput) SetupInput(numberInput);
            if (input is TextBox textInput) SetupInput(textInput);
            extraRows.Add((field.Label, input));
        }

        void AddApiOptions(string label, IReadOnlyList<string> advertised, string current, Action<string> change)
        {
            if (advertised.Count == 0) return;
            var options = new[] { "auto" }.Concat(advertised).Distinct(StringComparer.Ordinal).ToArray();
            var selection = options.FirstOrDefault(value => value.Equals(current, StringComparison.OrdinalIgnoreCase)) ?? "auto";
            rows.Add((label, Ui.Combo(options, selection, value => Locale.T(value switch
            {
                "auto" => "Auto", "opaque" => "Opaque", "transparent" => "Transparent", _ => value
            }), change, double.NaN)));
        }
    }

    private static readonly double?[] GenerationSizes = [null, .. AiDimensions.MegapixelOptions.Select(value => (double?)value)];

    private static string GenerationSizeLabel(double? value) => value is { } size ? AiDimensions.Label(size) : Locale.T("Original size");

    private static TextBlock GenerationHelp(string text) => new()
    {
        Text = Locale.T(text), Foreground = Palette.Secondary, TextWrapping = TextWrapping.Wrap, FontSize = 12
    };

    private static Grid GenerationForm(IReadOnlyList<(string Label, Control Field)> rows)
    {
        var form = new Grid { ColumnDefinitions = new ColumnDefinitions("176,*"), ColumnSpacing = 14, RowSpacing = 10 };
        for (var index = 0; index < rows.Count; index++)
        {
            var (text, field) = rows[index];
            var label = Ui.Label(Locale.T(text));
            label.TextWrapping = TextWrapping.Wrap;
            label.Margin = new Thickness(0, 7, 0, 0);
            label.VerticalAlignment = VerticalAlignment.Top;
            if (field is ComboBox combo)
            {
                StyleGenerationPicker(combo, text);
                combo.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            form.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(label, index);
            Grid.SetRow(field, index);
            Grid.SetColumn(field, 1);
            form.Children.Add(label);
            form.Children.Add(field);
        }
        return form;
    }

    private static Control MaskModePicker(string maskMode, Action<string> changed)
    {
        var selected = maskMode == NanoBanana.FullImage ? NanoBanana.FullImage : NanoBanana.ContextCrop;
        var help = GenerationHelp(Description(selected));
        help.Margin = GenerationCapsulePadding;
        help.MinHeight = 32;
        var picker = Ui.Combo(new[] { NanoBanana.ContextCrop, NanoBanana.FullImage }, selected,
            value => Locale.T(value == NanoBanana.FullImage ? "Full image" : "Context crop"), value =>
        {
            help.Text = Locale.T(Description(value));
            changed(value);
        }, double.NaN);
        StyleGenerationPicker(picker, "Mask input");
        picker.HorizontalAlignment = HorizontalAlignment.Stretch;
        return Ui.Column(6, picker, help);

        static string Description(string value) => value == NanoBanana.FullImage
            ? "Uses the full scene. Resolution applies to the whole image."
            : "More detail in the selection. Resolution applies to the crop.";
    }

    private static Control GenerationLoras(AiTaskService service, EngineProfile engine, AiLoraSetting[] loras, bool enabled, Action<bool> changed)
    {
        var names = service.ServerCapabilities?.ModelChoices.GetValueOrDefault("LoraLoaderModelOnly.lora_name") ?? [];
        var rows = new Grid { ColumnDefinitions = new ColumnDefinitions("66,30,*,92"), ColumnSpacing = 8, RowSpacing = 10, IsEnabled = enabled };
        int limit = Math.Clamp(engine.Lora.Maximum, 1, loras.Length);
        int visible = Math.Clamp(Array.FindLastIndex(loras, lora => lora.Name.Length > 0) + 1, 1, limit);
        Button add = null!;
        add = Ui.TextButton("Add LoRA", ShowNext);
        void ShowNext()
        {
            visible = Math.Min(visible + 1, limit);
            RefreshRows();
        }
        add.Name = "AddLora";
        add.HorizontalAlignment = HorizontalAlignment.Left;
        var master = new ToggleSwitch { IsChecked = enabled, OnContent = Locale.T("On"), OffContent = Locale.T("Off") };
        master.IsCheckedChanged += (_, _) =>
        {
            rows.IsEnabled = master.IsChecked == true;
            changed(rows.IsEnabled);
            RefreshRows();
        };
        Avalonia.Automation.AutomationProperties.SetName(master, Locale.T("Enable LoRAs"));
        rows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Add(GenerationHelp("Model"), 2, 0);
        Add(GenerationHelp("Weight"), 3, 0);
        for (var index = 0; index < limit; index++)
        {
            var slot = index;
            var name = $"LoRA {index + 1}";
            var draft = loras[slot];
            var selected = WorkflowModels.Resolve(draft.Name, names) ?? draft.Name;
            var options = new[] { "" }.Concat(names.Order(StringComparer.OrdinalIgnoreCase))
                .Concat(selected.Length > 0 && !names.Contains(selected) ? [selected] : []).ToArray();
            var toggle = Ui.Switch("", draft.Enabled, value => loras[slot] = loras[slot] with { Enabled = value });
            var combo = Ui.Combo(options, selected, value => value.Length == 0 ? Locale.T("None") :
                names.Count > 0 && !names.Contains(value) ? $"{value} · {Locale.T("Unavailable")}" : value, value =>
            {
                if (loras[slot].Name.Length == 0 && value.Length > 0) toggle.IsChecked = true;
                loras[slot] = loras[slot] with { Name = value, Enabled = value.Length > 0 && toggle.IsChecked == true };
                if (value.Length == 0) toggle.IsChecked = false;
                RefreshRows();
            }, double.NaN);
            combo.IsEnabled = service.ConnectionState == ComfyConnectionState.Connected && names.Count > 0;
            StyleGenerationPicker(combo, name);
            combo.HorizontalAlignment = HorizontalAlignment.Stretch;
            Avalonia.Automation.AutomationProperties.SetName(toggle, name);
            var strength = Ui.Number(draft.Strength, 0, 3, value => loras[slot] = loras[slot] with { Strength = value },
                step: 0.01, format: "0.00", width: double.NaN);
            strength.Name = $"LoraWeight{index + 1}";
            strength.AllowSpin = false;
            strength.Height = combo.Height;
            strength.CornerRadius = combo.CornerRadius;
            strength.Padding = GenerationCapsulePadding;
            strength.TextAlignment = TextAlignment.Right;
            strength.VerticalContentAlignment = VerticalAlignment.Center;
            Avalonia.Automation.AutomationProperties.SetName(strength, $"{name} · {Locale.T("Weight")}");
            loras[slot] = loras[slot] with { Strength = Math.Clamp(draft.Strength, 0, 3) };
            rows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Add(Ui.Label(name), 0, index + 1);
            Add(toggle, 1, index + 1);
            Add(combo, 2, index + 1);
            Add(strength, 3, index + 1);
        }
        var title = Heading("LoRA", 15);
        title.VerticalAlignment = VerticalAlignment.Center;
        var panel = Ui.Column(13, Columns("*,Auto", title, master), rows, add);
        if (names.Count == 0) panel.Children.Add(GenerationHelp("Connect / refresh models to read the server's LoRA list."));
        RefreshRows();
        return panel;

        void RefreshRows()
        {
            rows.IsVisible = rows.IsEnabled;
            foreach (var control in rows.Children)
                control.IsVisible = Grid.GetRow(control) <= visible;
            add.IsVisible = rows.IsEnabled && visible < limit && names.Count > 0;
            add.IsEnabled = loras.Take(visible).All(lora => lora.Name.Length != 0);
        }

        void Add(Control control, int column, int row)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, column);
            Grid.SetRow(control, row);
            rows.Children.Add(control);
        }
    }

    private static void StyleGenerationPicker(ComboBox picker, string label)
    {
        AiGenerationControls.StyleModelField(picker, Locale.T(label));
        picker.Height = 33;
        picker.Padding = GenerationCapsulePadding;
    }
}
