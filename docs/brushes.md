# Brush studio

Select Brush or Eraser and open **Presets → Brush studio**. A stroke in the pad replaces the previous gesture. Change a setting to replay that gesture with the same pressure, tilt, timing and random sequence. The pad fits diameters above 120 px to 120 px. **Apply** changes the active tool. Use the disk icon next to **Import** to save a named copy. Each row shows a miniature stroke and the preset diameter. Right-click a brush to mark it as a favorite. Right-click a personal preset to replace its settings with the current brush, rename it or remove it. The library filter includes favorites, the last 16 brushes used, personal presets and imported sets by file name. Brush and eraser keep separate libraries.

## Making a brush

- **Brush tip** accepts a PNG, JPEG, WebP or BMP, or the visible composite within a selection. The darkest marks give the strongest coverage. With **Use alpha on load**, opaque pixels give full coverage regardless of color. **Invert** reverses the loaded mask. Size, angle, roundness and spacing affect both image and geometric tips.
- **Pen input** has separate pressure curves for size and flow. Select a curve and enable its pressure switch. Drag the handles at 25%, 50% and 75% pressure vertically. Left and right select a handle, up and down move it by 1% or 10% with Shift. Double-click to restore linear response. Older presets keep their power law until the curve is edited. Minimum size, pressure smoothing and tilt enlargement are per brush. Pen sensitivity below the pad is stored for the application. Mouse input uses full pressure.
- **Motion** controls the stabilizer, tip orientation, scatter and jitter. Adaptive smoothing filters small deviations while limiting lag during fast motion. Pulled string keeps the old screen-space leash. At zero smoothing the pointer path is used directly. Pressure smoothing is independent. Speed can reduce size or flow based on elapsed sample time and travel in document pixels.
- **Grain** accepts another image or selection. Paper is fixed to document coordinates unless **Move with tip** is on.
- **Dual tip** combines the primary footprint with a second image. Multiply, cut out or take the lower of the two coverage values. Scale and angle are relative to the primary tip. Strength blends this result with the original footprint.
- **Mixing** samples color from the active RGB layer into the brush as it moves. Try Gouache across two bands of color. Pickup controls color transfer, dilution reduces deposit per dab and depletion reduces the remaining load with distance. The pad adds two color swatches for comparison. Erasing and painting into masks use coverage alone. This is a color reservoir model and does not simulate fluid flow or individual hairs.

For tablet testing, draw on the pad while watching pressure, tilt and rotation. The readings reflect what the platform and driver expose through Avalonia. An inverted pen erases while the brush is active. Test lift-off, fast hooks, slow diagonals, moving across the canvas edge and losing focus mid-stroke. Compare offline and live use on a physical device before drawing conclusions about latency.

On Windows, enable **Settings → Performance → Low latency canvas** and restart. Local sessions request a DXGI swap chain with the normal fallbacks. When Windows reports a remote session, this option uses the redirection surface to reduce waiting for the next remote frame. Window transparency may change. Set LAYKA_DISABLE_LOW_LATENCY=1 before launching to bypass the option if a driver misbehaves.

## Interchange

**Import** in Presets accepts .lkbrush, .lkbrushset and .abr. Existing names are kept and duplicates get numbered names. Studio exports the current brush or the personal library of the active tool.

The native container starts with LKBR, little-endian int32 version 1, resource count, then width, height and row-major 8-bit samples for each resource. A byte length and UTF-8 JSON array of named settings follow. The resource ID is SHA-256 of the little-endian dimensions and samples. Resources are resolved only inside the file. Preferences keep IDs with separate files under Library/Brushes.

Photoshop import accepts legacy v1/v2 and tagged v6/v7/v9/v10 subversions 1 and 2. Supported fields include basic geometry, spacing, sampled tips, and a subset of pressure and jitter controls. A shared tip can be referenced by several presets. Unmatched samples appear as tips only. Unsupported descriptor shapes are counted separately. Embedded grayscale and RGB patterns become monochrome grain by ID. A linked sampled secondary tip uses the Layka dual mask with relative size and rotation. Pressure-driven Photoshop opacity and flow both map to the flow response. Pattern blend modes, some dynamics, secondary tip spacing, group hierarchy, bristle physics and exact rendering remain outside this conversion. The review lists counts for transferred textures, dual masks, static approximations and skipped shapes. Static tips use the initial height map of an erodible tip, a sampled approximation of the shape and density of the bristles, or a soft airbrush footprint. They do not wear down as you draw. Modern layout references include [AbrKit format notes](https://github.com/focale-editor/abrkit/blob/main/docs/ABR.md) and [ABR format notes](https://github.com/darkly-art/darkly/blob/dev/docs/brush/abr-format.md).

## Live preview

The cursor and the newly composed stroke are scheduled together. If a frame takes longer, a 6 ms timer releases the cursor independently. The timer never delays submission of a ready frame. For eligible views, the compositor renders only damaged regions into the same display profile as the full canvas. The overlay contains copies of finished display pixels. It never replaces the underlying layer or its history. Masks, selections, unsupported transforms and large changes retain the existing full viewport path when required.

## Validation

Run BrushDynamicsTests, BrushImportTests, BrushSnapshotTests, BrushStudioTests and BrushPresetUiTests. For an optional interoperability run, set LAYKA_ABR_FIXTURES to a writable directory containing simple.abr, tilt.abr, sample-and-pattern.abr and special.abr from [ag-psd test/abr-read](https://github.com/Agamnentzar/ag-psd/tree/master/test/abr-read). The test appends counts to abr.log. No third-party brushes ship with Layka.

Set LAYKA_BRUSH_TIMING to a log file and run BrushReplayTimingTests on an idle machine in Release. This measures warm CPU rasterization of individual segments. Use the [desktop replay](../scripts/performance/BrushLatency/README.md) for presentation latency. End-to-end pen testing also requires a physical tablet and screen.
