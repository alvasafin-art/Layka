using Layka.AI;
using Layka.Editing;
using Layka.Model;
using Layka.IO;
using Layka.Rendering;
using Layka.Selections;
using SkiaSharp;

namespace Layka.App.AI;

internal sealed record DirectImageRecovery(IReadOnlyList<SKBitmap> Images, int Applicable, string Reason, bool Upscale = false);

public sealed partial class AiTaskService
{
    internal Task<bool> RunDirectImageAsync(IEditorCommandService editor, DirectImageGenerator generator, AiTaskRequest request,
        Func<bool> targetAvailable, CancellationToken cancellationToken = default, Func<bool>? expansionFrameUnchanged = null,
        bool allowTransaction = false, Func<DirectImageRecovery, CancellationToken, Task<bool>>? offerRecovery = null) => RunQueuedAsync(editor.Session, request, targetAvailable,
            (captured, token) => RunDirectImageCoreAsync(editor, generator, captured, targetAvailable, token, expansionFrameUnchanged,
                allowTransaction, offerRecovery),
            cancellationToken);

    // Replay substitutes only the model response. The queue, document checks, framing,
    // alignment, masks, variants and undo use the same path as an ordinary editor run.
    internal Task<bool> RunLessonEdit(EditorSession target, string example, SKBitmap? fabric, Func<bool> available)
    {
        if (example is not ("02а" or "02б" or "02в" or "08" or "expand" or "09" or "10"))
            throw new InvalidOperationException(Onboarding.LessonSession.Unavailable);
        var request = Onboarding.LessonEdits.Request(example, target, fabric);
        return RunQueuedAsync(target, request, available,
            (captured, token) => RunDirectImageCoreAsync(new EditorCommandService(target), Onboarding.LessonEdits.Profile(example),
                captured, available, token, null, false, null, example), CancellationToken.None, localExample: true);
    }

    private async Task<bool> RunDirectImageCoreAsync(IEditorCommandService editor, DirectImageGenerator generator, AiTaskRequest request,
        Func<bool> targetAvailable, CancellationToken cancellationToken, Func<bool>? expansionFrameUnchanged, bool allowTransaction,
        Func<DirectImageRecovery, CancellationToken, Task<bool>>? offerRecovery, string? example = null)
    {
        if (request.Task == AiTaskKind.MatchToScene && request.Scene.MatchMode == SceneMatchMode.ToneAndColor)
        {
            return await RunWorkflowAsync(editor, request, targetAvailable, cancellationToken, expansionFrameUnchanged, allowTransaction);
        }
        var selectionTask = request.Task is AiTaskKind.ObjectSelection or AiTaskKind.SelectSubject;
        var upscale = request.Task == AiTaskKind.Upscale;
        var decompose = request.Task == AiTaskKind.DecomposeImage;
        var svg = request.Task == AiTaskKind.GenerateSvg;
        var utility = selectionTask || upscale;
        if (utility)
        {
            if (editor.Session.Selection is { } empty && SelectionMask.IsEmpty(empty) && request.SelectionRegion == null)
                throw new InvalidOperationException("The selection is empty.");
            generator = generator with { Task = upscale ? AiTaskKind.Upscale : AiTaskKind.ObjectSelection };
            request = request with { Task = generator.Task, ReferenceImages = [], ReferenceImage = null,
                Settings = request.Settings with { Variants = 1 } };
        }
        generator = generator with { Task = request.Task };
        if (example != null && (generator.IsGeminiInteractions || request.Task is not
            (AiTaskKind.ImageEdit or AiTaskKind.GenerativeFill or AiTaskKind.RemoveObject or AiTaskKind.GenerativeExpand or AiTaskKind.Harmonize)))
            throw new InvalidOperationException(Onboarding.LessonSession.Unavailable);
        var unavailable = example != null ? null : generator.Availability(request.Task, request.ReferenceImages.Count + (request.ReferenceImage == null ? 0 : 1),
            request.Task == AiTaskKind.GenerativeExpand ? request.ExpansionMode == AiExpansionMode.MaskedRegion : null);
        if (unavailable != null) throw new InvalidOperationException(unavailable);
        if (request.Settings.Variants is < 1 or > 3) throw new ArgumentException("Choose one, two or three variants.");
        var target = editor.Session;
        var artboard = target.ActiveArtboard?.Id;
        if (target.IsInteracting) throw new InvalidOperationException("Finish the current interaction before running AI.");
        request = PrepareRequest(target, request);
        var pixelPerfect = PixelPerfect.Enabled(request);
        if (!pixelPerfect) request = PrepareGenericCoordinates(target, request);
        var initialRevision = target.Revision;
        var initialSelection = target.Selection;
        var initialState = target.History.CurrentId;
        var initialLayer = target.Document.ActiveLayerId;
        var bounds = target.Document.Bounds;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        running = linked;
        LastDirectImageCharge = null;
        var charges = new List<ImageApiRate>();
        var receipts = new List<ImageApiRate?>();
        var trackSeries = generator.Route == ImageGenerationRoute.DirectApi && !utility && !decompose && !svg;
        var recover = trackSeries && offerRecovery != null;
        var received = 0;
        void ReportCharge(ImageApiRate charge)
        {
            charges.Add(charge);
            if (receipts.Count > 0) receipts[^1] = charge;
            LastDirectImageCharge = (generator, charge);
        }
        var remaining = new List<SKBitmap>();
        var rawResults = new List<SKBitmap>();
        var alignedOutputs = new List<AiOutput>();
        var recoveryResolved = false;
        byte[]? svgSource = null;
        SKRectI decompositionContent = default;
        SKSizeI decompositionFrame = default;
        DirectCapabilityRoute? nanoRoute = null;
        try
        {
            if (request.Task is AiTaskKind.MatchToScene or AiTaskKind.Harmonize or AiTaskKind.Relight or AiTaskKind.ChangeBackground)
            {
                await RunDirectSceneAsync(editor, generator, request, () => targetAvailable() && DocumentUnchanged(),
                    initialState, initialLayer, linked, ReportCharge, example);
                return false;
            }
            if (generator.IsGeminiInteractions && generator.IsNanoBanana3 && generator.Api.Host == GeminiImageProfile.Host &&
                GeminiImageProfile.IsSpecialOperation(request.Task))
            {
                nanoRoute = DirectCapabilityConnection(generator)
                    ?? throw new AiOperationUnavailableException(Locale.T("Add the image API key in AI Settings → Image generation."));
                var verification = VerifyNanoBananaDirect(nanoRoute, request.Task, linked.Token);
                if (!verification.IsCompleted)
                {
                    Operation = new() { Status = AiOperationStatus.Queued, Stage = "Checking provider support…" };
                    StateChanged?.Invoke();
                }
                await verification;
                EnsureTargetAvailable(targetAvailable, linked.Token);
            }
            var expand = request.Task == AiTaskKind.GenerativeExpand;
            var remove = request.Task == AiTaskKind.RemoveObject;
            var fill = request.Task == AiTaskKind.GenerativeFill;
            var directFill = fill && generator.Route == ImageGenerationRoute.DirectApi;
            var ordinaryFill = directFill && !request.BlackEditRegion;
            if (ordinaryFill && request.UseDefaultAdditionalPrompt && string.IsNullOrWhiteSpace(request.AdditionalPrompt))
                request = request with { AdditionalPrompt = AdditionalPromptForPack?.Invoke(generator.Id) ?? AdditionalPrompt() };
            var edit = request.Task == AiTaskKind.ImageEdit || fill || remove || expand;
            if (fill && (target.Selection == null || SelectionMask.IsEmpty(target.Selection)))
                throw new InvalidOperationException("Make a selection first.");
            using var selection = fill ? Pixels.Clone(target.Selection!) : null;
            var hasReferences = request.ReferenceImages.Count > 0 || request.ReferenceImage != null;
            Operation = new() { Status = AiOperationStatus.Queued, Stage = "Preparing inputs" };
            StateChanged?.Invoke();
            var inputRequest = decompose || svg ? request with { Task = AiTaskKind.ImageEdit } : request;
            using var prepared = edit || utility || hasReferences || decompose || svg
                ? await PrepareInputsAsync(target, inputRequest, generator.ReferenceLimit(request.Task, expand ? request.ExpansionMode == AiExpansionMode.MaskedRegion : null), linked.Token, composite: svg || decompose) : null;
            if (expand && request.ExpansionMode == AiExpansionMode.MaskedRegion && SelectionMask.IsEmpty(prepared!.PreprocessedMask!))
                throw new InvalidOperationException("No empty canvas in the target area. Extend Crop, expose transparent space, or choose Whole image.");
            var modelMask = expand && request.ExpansionMode == AiExpansionMode.MaskedRegion ? prepared!.PreprocessedMask
                : remove ? prepared!.PreprocessedMask : selection;
            var nativeMask = modelMask != null && generator.Contract(request.Task, hasReferences, masked: true)?.Mask == true;
            if (modelMask != null && generator.Route == ImageGenerationRoute.DirectApi &&
                generator.Contract(request.Task, hasReferences || !nativeMask, masked: true) == null)
                throw new AiOperationUnavailableException("This image API model cannot accept a mask for the selected operation.");
            using var editInputs = edit ? await Task.Run(() => new DirectImageEdit(prepared!, request, generator, nativeMask), linked.Token) : null;
            using var layerMask = expand ? editInputs!.OutputMask()
                : ordinaryFill ? await Task.Run(() => editInputs!.FillOutputMask(selection!), linked.Token) : null;
            var outputMask = remove ? prepared!.OutputMask : layerMask ?? selection;
            DirectImageFiles? files = null;
            var prompt = prepared?.Prompt ?? request.Prompt;
            if (editInputs != null)
            {
                files = await Task.Run(() => editInputs.Encode(prepared!, modelMask, nativeMask, linked.Token), linked.Token);
                var maskInstruction = nativeMask ? "Limit the change to the area indicated by the mask."
                    : "The last image is the edit mask. Limit the change to its white region in the first image.";
                if (directFill)
                    prompt = editInputs.RegionPromptFor(GenerativeFillPrompt.Compose(request, maskInstruction, hasReferences), request);
                else
                    prompt = "Edit the first image. Preserve its framing, proportions and unchanged details. "
                        + (hasReferences ? "Use the following reference images as guidance. " : "")
                        + (modelMask != null ? nativeMask ? "Edit the area indicated by the mask. "
                            : "The last image is the edit mask. Edit only its white region in the first image. " : "")
                        + editInputs.RegionPromptFor(prompt, request);
            }
            else if (prepared != null)
            {
                files = await Task.Run(() => new DirectImageFiles(prepared.ReferenceImages.Select(image =>
                {
                    linked.Token.ThrowIfCancellationRequested();
                    return DirectImageEdit.EncodePng(image);
                }).ToArray()), linked.Token);
                prompt = "Use the attached images as visual references for the new image. " + prompt;
            }
            if (decompose)
            {
                files = new([await Task.Run(() =>
                {
                    if (!generator.IsGemini)
                    {
                        decompositionFrame = prepared!.SourceImage.Info.Size;
                        return DirectImageEdit.EncodePng(prepared.SourceImage);
                    }
                    using var padded = NanoBanana.Pad(prepared!.SourceImage, out decompositionContent);
                    decompositionFrame = new(padded.Width, padded.Height);
                    return DirectImageEdit.EncodePng(padded);
                }, linked.Token)]);
                prompt = GeminiImageProfile.DecompositionPrompt(request.Prompt);
            }
            if (svg)
            {
                var images = files?.Images.ToList() ?? [];
                if (generator.Contract(request.Task, true)?.Edit == true && Pixels.HasVisiblePixel(prepared!.SourceImage))
                    images.Insert(0, await Task.Run(() => DirectImageEdit.EncodePng(prepared.SourceImage), linked.Token));
                files = new(images);
                prompt = request.Prompt;
            }
            var generationSettings = editInputs?.ResolutionSettings(generator, request.Settings.Values, files?.Mask != null)
                ?? request.Settings.Values;
            if (upscale && generator.IsGemini &&
                NanoBanana.IsAutoResolution(generationSettings.GetValueOrDefault("apiQuality") as string))
                generationSettings = new Dictionary<string, object?>(generationSettings)
                {
                    ["apiQuality"] = request.Settings.UpscaleFactor == 4 ? "4K" : "2K"
                };
            var variants = decompose || svg || utility ? 1 : request.Settings.Variants;
            var stage = utility ? generator.Label : generator.Route switch
            {
                ImageGenerationRoute.LocalCodex => "Generating through Codex CLI…",
                ImageGenerationRoute.RemoteCodex => "Generating through Codex CLI on the ComfyUI server…",
                _ => "Generating through the image API…"
            };
            if (modelMask != null && files?.Mask == null)
                stage = "Editing with a reference mask and local clipping…";
            else if (nativeMask && generator.Contract(request.Task, hasReferences, masked: true)?.Protocol == DirectImageProtocol.GeminiContent &&
                generationSettings.GetValueOrDefault("apiQuality") is string maskTier)
                stage = string.Format(Locale.T("Editing with a native {0} mask…"), maskTier);
            var outputPixels = 0L;
            var rawPixels = 0L;
            var maskPixels = outputMask == null ? 0L : (long)outputMask.Width * outputMask.Height;
            var depthScale = target.Document.Depth == ColorDepth.Sixteen ? 4 : 1;
            var collectVariants = variants > 1 || request.CollectVariants;
            Exception? partialFailure = null;
            try
            {
                for (var i = 0; i < variants; i++)
                {
                    EnsureCurrentDocument();
                    Operation = new() { Status = AiOperationStatus.Running, Stage = variants == 1 ? stage : $"{i + 1}/{variants} · {stage}" };
                    StateChanged?.Invoke();
                    if (trackSeries) receipts.Add(null);
                    if (decompose || svg || generator.IsGemini && upscale)
                    {
                        if (upscale) files = new([await Task.Run(() => DirectImageEdit.EncodePng(prepared!.SourceImage), linked.Token)]);
                        var width = upscale ? prepared!.SourceImage.Width :
                            editInputs?.Width ?? (decompose ? decompositionFrame.Width : svg && files?.Images.Count > 0 ? prepared!.SourceImage.Width : request.Settings.Width);
                        var height = upscale ? prepared!.SourceImage.Height :
                            editInputs?.Height ?? (decompose ? decompositionFrame.Height : svg && files?.Images.Count > 0 ? prepared!.SourceImage.Height : request.Settings.Height);
                        using var output = await TrackTransfer(linked, progress => upscale
                            ? generator.RunGeminiAsync(request.Task, prompt, width, height, files, generationSettings,
                                linked.Token, progress, nanoRoute?.Credential, nanoRoute?.Transport ?? NanoBananaTransport, ReportCharge)
                            : generator.RunArtworkAsync(request.Task, prompt, width, height, files, generationSettings,
                                linked.Token, progress, nanoRoute?.Credential, nanoRoute?.Transport ?? NanoBananaTransport, ReportCharge));
                        svgSource = output.Svg;
                        if (svg) continue; // The transport disposes any optional bitmap preview.
                        while (output.Images.Count != 0)
                        {
                            var generated = output.TakeFirst();
                            if (decompose && !decompositionContent.IsEmpty) generated = NanoBanana.Unpad(generated, decompositionContent, decompositionFrame);
                            if (editInputs != null) generated = await Task.Run(() => editInputs.Finish(generated, linked.Token));
                            if (remove && prepared!.SelectionMask is { } geminiRemoval)
                            {
                                using var unmatched = generated;
                                generated = await Task.Run(() => AiResultPostprocessor.MatchRemoval(unmatched, prepared.ContextImage, geminiRemoval, prepared.Seed));
                            }
                            remaining.Add(generated);
                            outputPixels += (long)generated.Width * generated.Height;
                        }
                        if (!utility && outputPixels + maskPixels * remaining.Count > DocumentLimits.DocumentPixelBudget)
                            throw new InvalidOperationException("These variants exceed the document's raster budget.");
                        continue;
                    }
                    SKBitmap image;
                    if (upscale)
                    {
                        var result = await TrackTransfer(linked, progress => Task.Run(() =>
                            DirectImageUtilities.UpscaleForReviewAsync(generator, prepared!.SourceImage, request.Settings.UpscaleFactor,
                                linked.Token, ReportCharge, progress, generationSettings, NanoBananaTransport), linked.Token));
                        image = result.Image;
                        if (result.UnappliedReason is { } reason)
                        {
                            using (image)
                            {
                                linked.Token.ThrowIfCancellationRequested();
                                if (offerRecovery != null)
                                {
                                    var detail = charges.Count == 1
                                        ? reason + " " + string.Format(Locale.T("Reported cost for this result is {0}."), charges[0].Label)
                                        : reason;
                                    await offerRecovery(new([image], 0, detail, Upscale: true), linked.Token);
                                    linked.Token.ThrowIfCancellationRequested();
                                }
                            }
                            throw new InvalidDataException(reason);
                        }
                    }
                    else if (selectionTask)
                    {
                        image = await TrackTransfer(linked, progress => Task.Run(() =>
                            DirectImageUtilities.SelectAsync(generator, prepared!.SourceImage, linked.Token,
                                progress, ReportCharge, generationSettings, NanoBananaTransport), linked.Token));
                    }
                    else
                    {
                        image = example != null
                            ? await Task.Run(() => ImageFiles.Load(Onboarding.TutorialCatalog.PathOf($"{example}-{i + 1}.jpg")), linked.Token)
                            : await TrackTransfer(linked, progress => generator.GenerateAsync(prompt, editInputs?.Width ?? request.Settings.Width,
                            editInputs?.Height ?? request.Settings.Height, linked.Token, files: files, onCharge: ReportCharge, edit: edit,
                            progress: progress, settings: generationSettings, transport: NanoBananaTransport));
                        received++;
                        if (recover)
                        {
                            rawResults.Add(image);
                            rawPixels += PixelUnits(image);
                            var fittedFrame = prepared?.PreprocessedImage ?? prepared?.ContextImage;
                            var editPixels = editInputs == null ? 0 : outputPixels + PixelUnits(fittedFrame!);
                            if (rawPixels + editPixels > DocumentLimits.DocumentPixelBudget)
                                throw new InvalidOperationException("These variants exceed the document's raster budget.");
                        }
                        if (editInputs != null)
                        {
                            image = await Task.Run(() => editInputs.Finish(image, linked.Token, retainInput: recover));
                        }
                        else if (recover)
                        {
                            var output = new SKBitmap();
                            if (!image.ExtractSubset(output, image.Info.Rect))
                            {
                                output.Dispose();
                                throw new InvalidOperationException("Unable to retain the generated image.");
                            }
                            image = output;
                        }
                        if (remove && prepared!.SelectionMask is { } removal)
                        {
                            using var unmatched = image;
                            image = await Task.Run(() => AiResultPostprocessor.MatchRemoval(unmatched, prepared.ContextImage, removal, prepared.Seed));
                        }
                    }
                    if (recover && pixelPerfect)
                    {
                        using (image)
                        {
                            var name = variants == 1 ? "AI " + request.Task.DisplayName() : $"AI {request.Task.DisplayName()} {i + 1}";
                            var aligned = await Task.Run(() => PixelPerfect.CreateLayer(name, image, prepared!.ContextImage, outputMask, linked.Token));
                            if (aligned == null)
                                throw new InvalidDataException("The model returned no applicable change in the selection.");
                            var addedPixels = (long)aligned.Pixels.Width * aligned.Pixels.Height * depthScale +
                                (aligned.Mask == null ? 0 : (long)aligned.Mask.Width * aligned.Mask.Height);
                            if (target.Document.RasterPixels() + outputPixels + addedPixels > DocumentLimits.DocumentPixelBudget)
                            {
                                aligned.Pixels.Dispose();
                                aligned.Mask?.Dispose();
                                throw new InvalidOperationException("These variants exceed the document's raster budget.");
                            }
                            alignedOutputs.Add(aligned);
                            outputPixels += addedPixels;
                        }
                        continue;
                    }
                    var nextPixels = outputPixels + (long)image.Width * image.Height;
                    if (recover && target.Document.RasterPixels() + nextPixels * depthScale + maskPixels * (remaining.Count + 1) >
                        DocumentLimits.DocumentPixelBudget)
                    {
                        image.Dispose();
                        throw new InvalidOperationException("These variants exceed the document's raster budget.");
                    }
                    remaining.Add(image);
                    outputPixels = nextPixels;
                    if (!recover && !utility && outputPixels + maskPixels * remaining.Count > DocumentLimits.DocumentPixelBudget)
                        throw new InvalidOperationException("These variants exceed the document's raster budget.");
                }
            }
            catch (Exception error) when (recover && !linked.IsCancellationRequested)
            {
                partialFailure = error;
            }
            var mode = selectionTask ? AiOutputMode.Selection : outputMask != null ? AiOutputMode.NewLayerWithMask : AiOutputMode.NewLayer;
            Operation = Operation! with { Stage = "Applying result", Value = null, Maximum = null, TransferBytes = null };
            StateChanged?.Invoke();
            var applicable = pixelPerfect && recover ? alignedOutputs.Count : remaining.Count;
            if (recover && partialFailure == null && targetAvailable() && DocumentUnchanged())
            {
                try { await WaitForResultTargetAsync(target, targetAvailable, linked.Token, artboard, allowTransaction); }
                catch (OperationCanceledException error) when (!linked.IsCancellationRequested) { partialFailure = error; }
            }
            if (recover && partialFailure == null && !CanApply())
                partialFailure = new InvalidOperationException("The document changed while the image request was in progress.");
            if (recover && partialFailure != null)
            {
                if (rawResults.Count == 0 || !await Offer(rawResults, CanApply() ? applicable : 0, partialFailure))
                    throw partialFailure;
                if (!CanApply())
                {
                    partialFailure = new InvalidOperationException("The document changed while the image request was in progress.");
                    await Offer(rawResults, 0, partialFailure);
                    throw partialFailure;
                }
            }
            var unapplied = partialFailure != null ? rawResults.Skip(applicable).ToArray() : [];
            var placement = svg || decompose ? bounds : upscale ? prepared!.TargetBounds : edit || selectionTask ? bounds : Fit(remaining[0], bounds);
            if (!recover && !pixelPerfect) await WaitForResultTargetAsync(target, targetAvailable, linked.Token, artboard, allowTransaction);
            EnsureCurrentDocument();

            if (!utility && !pixelPerfect && target.Document.RasterPixels() + outputPixels * depthScale + maskPixels * remaining.Count > DocumentLimits.DocumentPixelBudget)
                throw new InvalidOperationException("These variants exceed the document's raster budget.");
            var layerOnly = ResultNeedsSeparateLayer(target, initialState, initialLayer, mode);
            var hasExpansionFrame = expand && prepared?.ExpansionBounds != null;
            layerOnly |= hasExpansionFrame && expansionFrameUnchanged?.Invoke() == false;
            if (svg || decompose)
                await ApplyArtworkAsync(target, request.Task, svgSource, remaining, prepared!.TargetBounds,
                    () => targetAvailable() && DocumentUnchanged(), artboard, linked.Token, allowTransaction);
            else if (pixelPerfect)
            {
                if (recover)
                {
                    var append = !layerOnly && request.AppendToVariants is { } groupId && target.AiVariantGroup?.Id == groupId;
                    target.InsertAiOutput(request.Task, alignedOutputs, variants: collectVariants, atTop: layerOnly,
                        appendTo: append ? request.AppendToVariants : null, generation: request.Generation);
                    alignedOutputs.Clear();
                }
                else
                {
                    await ApplyPixelPerfectLayersAsync(target, request.Task, mode, remaining, prepared!, outputIsComposited: false,
                        variants: collectVariants, appendTo: layerOnly ? null : request.AppendToVariants,
                        localOutputMask: outputMask, targetAvailable, artboard, linked.Token, initialState, initialLayer, request.Generation, compareUnaligned: example is "02б" or "02в");
                    remaining.Clear();
                }
            }
            else
            {
                Insert(editor, request.Task, mode, remaining, placement, inputs: prepared, variants: recover ? collectVariants : remaining.Count > 1 || request.CollectVariants,
                    appendTo: request.AppendToVariants, localOutputMask: outputMask, upscaleLayerOnly: request.Settings.UpscaleLayerOnly, layerOnly: layerOnly, preserveUpscalePixels: upscale && generator.IsGemini, generation: request.Generation);
                remaining.Clear();
            }
            recoveryResolved = true;
            if (partialFailure != null && unapplied.Length > 0)
                await Offer(unapplied, 0, partialFailure);
            var total = trackSeries ? SeriesCharge() : charges.Count == variants && charges.All(rate => rate.Currency == charges[0].Currency)
                ? new ImageApiRate(charges.Sum(rate => rate.Minimum), charges.Sum(rate => rate.Maximum), charges[0].Currency).Label : null;
            Operation = partialFailure == null
                ? new() { Status = AiOperationStatus.Completed, Stage = "Completed", DirectCharge = total }
                : new() { Status = AiOperationStatus.Failed, Stage = "Failed", Error = Describe(partialFailure), DirectCharge = total };
            StateChanged?.Invoke();
            return hasExpansionFrame && !layerOnly;
        }
        catch (OperationCanceledException error)
        {
            Operation = new() { Status = AiOperationStatus.Cancelled, Stage = "Cancelled", DirectCharge = SeriesCharge(),
                Error = receipts.Count > 0 ? Describe(error) : null };
            StateChanged?.Invoke();
            throw;
        }
        catch (AiProviderRejectedException error) when (nanoRoute != null)
        {
            if (error.CapabilityUnavailable)
                _ = ObserveNanoBananaCheck(() => NanoBananaCache.RefreshAfterRejectionAsync(nanoRoute.Key, request.Task, nanoRoute.Probe));
            Operation = new() { Status = AiOperationStatus.Failed, Stage = "Failed", Error = Describe(error), DirectCharge = SeriesCharge() };
            StateChanged?.Invoke();
            throw new AiOperationUnavailableException(error.Message);
        }
        catch (Exception error)
        {
            if (recover && !recoveryResolved && rawResults.Count > 0 && !linked.IsCancellationRequested)
                await Offer(rawResults, 0, error);
            Operation = new() { Status = AiOperationStatus.Failed, Stage = "Failed", Error = Describe(error), DirectCharge = SeriesCharge() };
            StateChanged?.Invoke();
            throw;
        }
        finally
        {
            foreach (var image in remaining) image.Dispose();
            foreach (var image in rawResults) image.Dispose();
            foreach (var output in alignedOutputs)
            {
                output.Pixels.Dispose();
                output.Mask?.Dispose();
            }
            if (ReferenceEquals(running, linked)) running = null;
        }

        bool DocumentUnchanged() => target.Revision == initialRevision && target.History.CurrentId == initialState &&
            target.Document.ActiveLayerId == initialLayer && target.Selection == initialSelection && target.ActiveArtboard?.Id == artboard;

        bool CanApply() => targetAvailable() && DocumentUnchanged() && (!target.IsInteracting || allowTransaction && target.IsInTransaction);

        async Task<bool> Offer(IReadOnlyList<SKBitmap> images, int applicable, Exception error)
        {
            linked.Token.ThrowIfCancellationRequested();
            recoveryResolved = true;
            var apply = await offerRecovery!(new(images, applicable, Describe(error)), linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            recoveryResolved = !apply || applicable == 0;
            return !recoveryResolved;
        }

        string Describe(Exception error)
        {
            var message = Locale.Message(error.Message);
            if (receipts.Count == 0) return message;
            return string.Join("\n", message,
                string.Format(Locale.T("Images received: {0} of {1} requested."), received, request.Settings.Variants), SeriesCharge(withLabel: true));
        }

        string? SeriesCharge(bool withLabel = false)
        {
            if (receipts.Count == 0 && charges.Count == 0) return null;
            var totals = charges.GroupBy(rate => rate.Currency)
                .Select(rates => new ImageApiRate(rates.Sum(rate => rate.Minimum), rates.Sum(rate => rate.Maximum), rates.Key).Label);
            var known = string.Join(" + ", totals);
            var unknown = receipts.Count(rate => rate == null);
            if (known.Length > 0 && (withLabel || unknown > 0))
                known = string.Format(Locale.T("Confirmed charge: {0}."), known);
            if (unknown == 0) return known;
            var unreported = string.Format(Locale.T("Charge unreported for {0} request(s)."), unknown);
            return known.Length == 0 ? unreported : known + " " + unreported;
        }

        void EnsureCurrentDocument()
        {
            EnsureTargetAvailable(targetAvailable, linked.Token);
            if (!DocumentUnchanged())
                throw new InvalidOperationException("The document changed while the image request was in progress.");
        }
    }

    private static long PixelUnits(SKBitmap bitmap) => ((long)bitmap.RowBytes * bitmap.Height + 3) / 4;

    private static SKRectI Fit(SKBitmap image, SKRectI bounds)
    {
        var scale = Math.Min((double)bounds.Width / image.Width, (double)bounds.Height / image.Height);
        var width = Math.Max(1, (int)Math.Round(image.Width * scale));
        var height = Math.Max(1, (int)Math.Round(image.Height * scale));
        return SKRectI.Create(bounds.Left + (bounds.Width - width) / 2, bounds.Top + (bounds.Height - height) / 2, width, height);
    }
}
