# Layka

Created and maintained by [Alexander Safin](https://github.com/alvasafin-art).

Layka is a layer-based image editor for compositing and retouching. It keeps projects editable with layers, masks, artboards, nondestructive adjustments, and PSD interchange.

[Download Layka](https://github.com/alvasafin-art/Layka/releases/latest)

Open legacy .cmps projects in Layka and use Save to create an editable .lk copy. AI weights are available on demand in Settings → Models, where source and license details are shown. Third-party API usage is billed by the connected provider.

Open or place an SVG to edit its paths, groups and text. Select an imported top-level layer and choose **Layer → Smart Objects → Save Original SVG** to recover the source, including details the editor could not reproduce. [Try the SVG examples](examples/svg/README.md).

Windows Setup and Portable ZIP include ImageMagick for HEIC/HEIF, AVIF, TIFF and camera RAW through LibRaw. These formats open offline after installation or extraction. On Linux, install [ImageMagick](https://imagemagick.org/download/) with the delegates your formats require. [Windows decoder licenses and source](docs/imagemagick-distribution.md)

![Layka with the AI editing panel open and a region labelled lamb in an alpine meadow](docs/layka-1-2.png)

## Download

The [latest release](https://github.com/alvasafin-art/Layka/releases/latest) lists four x64 downloads.

| System | Install | Portable |
| --- | --- | --- |
| Windows | [Setup](https://github.com/alvasafin-art/Layka/releases/latest/download/Layka-win-x64-Setup.exe) | [ZIP](https://github.com/alvasafin-art/Layka/releases/latest/download/Layka-win-x64-Portable.zip) |
| Linux | DEB for Debian and Ubuntu | AppImage |

The installer and portable archive work on their own. The update service uses the separate `.nupkg` and `.json` files.

## Working with layers

Open a photograph with **Ctrl+O** or create a canvas with **Ctrl+N**. Drag another image from your file manager onto the canvas to place it on a new layer. Save your working document as a **.lk** project to keep its layers, text, and masks editable.

- **Arrange a composition.** Group related layers, adjust opacity, and choose a blend mode. Press **Ctrl+T** and drag anywhere inside the transform frame to move a layer, even through a transparent gap between letters. Use guides and numeric fields for precise placement.
- **Edit type and vector shapes.** Preview fonts on the canvas, format individual characters, and adjust tracking and line spacing. Use the Pen tool to edit points and curves. A shape's fill and stroke can each have their own gradient.
- **Retouch and adjust color.** Use the Brush, Clone Stamp, or Spot Healing tool on the active layer. An active selection limits the edit to that area. Adjustment layers and smart filters let you revisit an edit later. Documents support 8-bit and 16-bit RGB and ICC color profiles.
- **Export or continue in Photoshop.** Export the finished composition as PNG or JPEG. For layered work, export a PSD and review the conversion report to see which elements need rasterizing. On Windows, you can also send an open document directly between the two applications. [Photoshop exchange scripts](https://github.com/alvasafin-art/Layka/blob/main/docs/photoshop-exchange.md)

## Cutting out subjects and lettering

1. Choose **Object Selection** with the **Normal** profile. Click a subject or drag a box around it. To select a single letter, click one of its strokes. To select a word, include every letter in the box. If several objects fit inside, a tighter box helps identify the one you want.
2. Press **Ctrl+J** to copy the selection to a new layer. Hide the original layer and place a contrasting color beneath the cutout to inspect openings in lettering and gaps between strands of hair.
3. Open **Select and Mask** for finer control. Use the preview to adjust edge softness and reduce color picked up from the original background.

MobileSAM INT8 selects the highest-scoring mask from a click or box. ViTMatte Small D646 refines its edges. The local tool offers **Normal**, **Hair and fur**, and **Fine details and text**. **Remove Background** combines BiRefNet V1 Lite Matting with ViTMatte and foreground colour recovery. **Refine openings** uses BiRefNet V2 Lite DIS5K FP16. Install the weights in **Settings → Models** or choose a model pack on first launch. [Object selection guide](https://github.com/alvasafin-art/Layka/blob/main/docs/object-selection-models.md)

**Calligraphy.** Both cutouts below started with the same click on a white stroke of the Cyrillic letter *Б*. The burgundy background shows where Studio 17.3 preserved the openings inside its loops.


**Fine hair.** In the horse's mane, more of the new background shows through the gaps between strands in Studio 17.3. Some translucent hairs still carry a tint from the sky or foliage.


## Generative tools and the assistant

Choose an executor for each operation in **Settings → Operations**. ComfyUI uses the model and workflow assigned to that operation. A direct image connection can use a locally signed-in Codex CLI with access to image generation, an OpenAI Images-compatible endpoint, OpenRouter, or Polza AI, depending on the model and operation. Enter your own API URL, model ID, and key when using a direct API. Real-ESRGAN and Polza Topaz are available for ×2 or ×4 upscaling. Object Selection and Select Subject can also use rembg or the fal BiRefNet API.

In **Settings → Prompt enhancer**, choose the text connection separately. A local Codex CLI or compatible Chat Completions API can rewrite the prompt while ComfyUI generates the image. Server-based options use Comfy credits or AVS Prompt Helper, depending on the route.

To replace part of a photograph, select the area, open **AI** in the toolbar, choose **Fill**, describe the change and start the operation. For Generative Expand, extend the crop beyond the canvas. Masked expansion keeps the original outside the blend margin. When assigning an imported expansion workflow, bind the prepared canvas and grayscale expansion mask, and return a frame that matches the prepared canvas. You can compare variants and undo the expansion in one step. ComfyUI workflows require their server nodes and model files. Cloud routes may incur charges. [Image models and connections](https://github.com/alvasafin-art/Layka/blob/main/docs/ai-models.md)


## Batch cards

Use `--batch-cards` to produce editable `.lk` projects and PNGs from one template and a list of variants. The same command resumes an interrupted run. [Setup, recipe and examples](docs/headless-card-batch.md)

## Interface design

For UI changes and mockups, start with the [Layka style guide](docs/design/ui-style/README.md) and the [screen and component references](docs/design/ui-style/surfaces.md). Both guides are in Russian.

## Building from source

Install the .NET 10 SDK and run the following commands from the repository root. The first command downloads the selection models and verifies their checksums. It requires Bash, available on Windows through Git Bash.

```sh
bash scripts/models/fetch.sh
dotnet run --project src/Layka.App
```

Run the test suite with `dotnet test Layka.slnx`. [Packaging and release instructions](https://github.com/alvasafin-art/Layka/blob/main/RELEASING.md)

[User guide](https://github.com/alvasafin-art/Layka/tree/main/docs) · [Keyboard shortcuts](https://github.com/alvasafin-art/Layka/blob/main/docs/shortcuts.md) · [Changelog](https://github.com/alvasafin-art/Layka/blob/main/CHANGELOG.md) · [License](https://github.com/alvasafin-art/Layka/blob/main/LICENSE)

## Credits and licenses

Layka was originally based on [Composa](https://github.com/dvdstelt/Composa). It also draws on the macOS editor [Compositor](https://github.com/robbietilton/Compositor).

See the [MIT license and upstream copyright notices](https://github.com/alvasafin-art/Layka/blob/main/LICENSE) and [third-party software notices](https://github.com/alvasafin-art/Layka/blob/main/packaging/THIRD-PARTY-NOTICES.txt).

Built with Codex.
