# Changelog

## [Unreleased]

## [1.2.5] - 2026-12-25

- Use a trash can for object removal and a wider Expand button with an AI sparkle. Reopen a collapsed draft through its operation, without a separate back button.
- Enable Magic Prompt by default on compatible Ideogram 4.6 servers, simplify Qwen settings and use Auto for new Nano Banana 3 background settings.

## [1.2.4] - 2026-12-25

- Shift-select artboards to move them together or Alt-drag to duplicate the selection. Pan with Space during edits and preview rounded corners accurately while resizing shapes.
- Fill AI variant thumbnails with the edited region for easier comparison.
- Paint and erase with continuous round or oval tips, a broader soft edge and immediate cursor tracking. Soft and Hard keep your current diameter. Right-click a brush to toggle Use preset size, or enable Separate stamps in Advanced settings for spaced marks.
- Keep a consistent brush tip when switching pressure, speed, tilt or stamp spacing. Brush Studio and Advanced settings share the same stroke mode. Brush libraries retain the preset size option on export and import.
- Show short strokes and their cursor together, and reuse native raster pixels when finishing a stroke.
- Collapse the AI prompt when switching to manual editing while keeping drafts and references available. An open edit can seed an empty fill prompt when you make a selection.
- Show the AI context frame during local generation setup, with a brief caption. Choose when to show it in Editor settings or preview it from the AI menu.
- Open and place SVG artwork as editable vector layers. Keep paths, text, masks and supported filters through project saves and SVG export. Recover the original SVG from a top-level imported layer.
- Choose automatic, vector or pixel previews from the View menu. Choose the RGB profile in New Canvas and the interpolation method in Image Size.
- Choose an image API service and let Layka select the protocol for each model and operation. Override the protocol in Advanced, add models by ID, or connect to a local server without an API key. Existing connections and model assignments carry over.
- Discover image models in OpenRouter, Polza AI, AI/ML API and DeepInfra catalogs, including separate editing entries for the same model. Connect to fal.ai, Replicate, Stability AI, Black Forest Labs, Ideogram and Fireworks AI through their image APIs. Settings distinguish documented examples from models returned by a service.
- Match the output frame to the canvas on supported image APIs. Keep LoRA selections separate for each ComfyUI server and Comfy Cloud.

## [1.2.3] - 2026-12-24

- Choose the configured Direct API for Nano Banana 3 instead of a hidden or disconnected ComfyUI route. Keep explicit model choices when providers share a name.
- Request, receive and parse editable SVG from Nano Banana 3 through Gemini content, Interactions and ComfyUI, including function-call and text responses and SaveSVGNode outputs.
- Make soft brush edges smoother and free of light gaps, normalize flow by spacing, keep the end of a full-flow hard stroke opaque, and refresh finished strokes without viewport flicker or a full cache reset at reduced zoom.
- Place the Smart Object content actions on the right of the options bar, with Back to parent beside the accent Save button, and keep Cancel and Apply in front during modal edits.
- Open complex Figma, Illustrator and SVGRepo artwork as editable vectors, with broader CSS, gradient, clip, text and unit support and isolated raster fallback only for unsupported branches.

## [1.2.2] - 2026-12-24

- Open, place and generate editable SVG layers with CSS styling, embedded fonts, reusable symbols and clipping paths. Export edited paths, text and images together, or save the original generated SVG separately.
- Use compatible ComfyUI workflows and image APIs for SVG and layer separation. Preserve bottom-to-top order and reject missing sources, flattened previews and invalid foreground layers.

## [1.2.1] - 2026-12-24

- Combine transformations in one Ctrl+T session, move the pivot and repeat a transform. Check dimensions and move offsets in Properties.
- Preview artboard copies while dragging, snap to edges, centers and equal gaps, and hide other artboards to focus on one.
- Select objects locally with MobileSAM INT8 and refine edges with ViTMatte. Remove Background uses BiRefNet and ViTMatte to preserve fine detail. Install the new models on demand.
- Compare AI variants without changing the visibility of ordinary layers or results from other operations. Layka saves variant membership in the project.
- Keep the Windows taskbar icon sharp at different display scales.
- Explore the workspace and AI controls with tips that stay open until dismissed. Flatten an image from the Layers panel.
- Keep soft brush edges smooth at full flow and present brush strokes as a single viewport in Windows remote sessions.
- Open Illustrator SVG paths with rectangular clipping and linked gradients. Paste supported Illustrator artwork as editable layers.
- Run edits directly after describing regions. The current prompt is saved on launch. Canvas boxes and their Properties section appear only while the Regions tool is active.
- Name the objects to separate into layers with Nano Banana 3, or leave the prompt empty for automatic separation.
- Use optional Kandinsky Image SR 2.0 upscaling in ComfyUI with adjustable creativity. Improve BetterToken model selection and layered Gemini SVG responses.

## [1.2.0] - 2026-12-23

- Explore 12 interactive lessons with offline examples, including Scene Light, Smart Mockup and regional AI edits. First-use tips follow the active tool and can be disabled.
- Adjust upscale and expansion settings above the toolbar. Compare edits by holding the comparison button. Read release notes directly from the update bar.
- Improve light placement, depth-based mist, object selection and mockup alignment. Import ABR brushes and preview recent projects.
- Open SVG artwork with percentage dimensions and letter spacing. Export SVG and PDF with paths for supported vector artwork and a flattened image for complex compositions.
- Use File → Print, include bleed in CMYK exports and select a press ICC profile for CMYK TIFF. Editing and previews remain RGB.
- Improve image delivery and recovery for direct API connections, including downloads through a system proxy.

## [1.1.0] - 2026-12-21

- Simplify AI setup with provider presets, recommended models and manual connections. Assign multiple operations to a model and use image editing with masks where supported.
- Restore built-in upscaling, improve canvas positioning with the AI toolbar and make the editor header more compact.
- Adjust directional lighting on the canvas. Scene Light layers calculate independent contributions. Existing depth masks still render, and removing prompt boxes no longer interrupts fog editing.
- Fit Smart Mockup artwork by visible pixels and preview the destination of an Alt-dragged copy with a solid outline.
- Bundle ImageMagick codecs with both Windows downloads.

## [1.0.2] - 2026-12-19

- Show initial setup once for older Layka profiles and add a Help command to open it again.
- Use Layka's own settings and model storage. Existing .cmps files continue to open.

## [1.0.1] - 2026-12-19

- Show Layka's first-run setup and connection wizard when importing preferences from Composa.
- Use one background for the title bar, menu and tabs. Move the small Layka wordmark to the left and show document names in their tabs.

## [1.0.0] - 2026-12-18

- Introduced Layka with its own installer and updates, editable .lk files, and legacy .cmps support.
- Integrated native interactive selection, FP16 ONNX BiRefNet, artboard export and document close fixes, viewpoint input ordering and provider-aware image model choices.
- Moved model downloads to on-demand installation, with licensing information in Settings.
