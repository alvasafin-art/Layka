# Brush studio

Select Brush or Eraser and open **Presets → Brush studio**. A stroke in the pad replaces the previous gesture. Change a setting to replay that gesture with the same pressure, tilt, timing and random sequence. The pad fits diameters above 120 px to 120 px. **Apply** changes the active tool. **Presets → Save preset** creates a named copy. Right-click a personal preset to rename it or remove it.

## Making a brush

- **Brush tip** accepts a PNG, JPEG, WebP or BMP, or the visible composite within a selection. The darkest marks give the strongest coverage. With **Use alpha on load**, opaque pixels give full coverage regardless of color. **Invert** reverses the loaded mask. Size, angle, roundness and spacing affect both image and geometric tips.
- **Pen input** sets minimum size, size and flow response, pressure smoothing and tilt enlargement. Response above 100% gives more effect at light pressure. Pen sensitivity is stored for the application independently of the preset. Mouse input uses full pressure.
- **Motion** controls the stabilizer, tip orientation, scatter and jitter. Adaptive smoothing filters small deviations while limiting lag during fast motion. Pulled string keeps the old screen-space leash. At zero smoothing the pointer path is used directly. Pressure smoothing is independent.
- **Grain** accepts another image or selection. Paper is fixed to document coordinates unless **Move with tip** is on.

For tablet testing, draw on the pad while watching pressure, tilt and rotation. The readings reflect what the platform and driver expose through Avalonia. An inverted pen erases while the brush is active. Test lift-off, fast hooks, slow diagonals, moving across the canvas edge and losing focus mid-stroke. Compare offline and live use on a physical device before drawing conclusions about latency.

On Windows, enable **Settings → Performance → Low latency canvas** and restart to request a DXGI swap chain with the normal composition backends as fallbacks. Window transparency may change. Set LAYKA_DISABLE_LOW_LATENCY=1 before launching to bypass the option if a driver misbehaves.

## Interchange

**Import** in Presets accepts .lkbrush, .lkbrushset and .abr. Existing names are kept and duplicates get numbered names. Studio exports the current brush or the personal library of the active tool.

The native container starts with LKBR, little-endian int32 version 1, resource count, then width, height and row-major 8-bit samples for each resource. A byte length and UTF-8 JSON array of named settings follow. The resource ID is SHA-256 of the little-endian dimensions and samples. Resources are resolved only inside the file. Preferences keep IDs with separate files under Library/Brushes.

Photoshop import accepts legacy v1/v2 and tagged v6/v7/v9/v10 subversions 1 and 2. Supported fields include basic geometry, spacing, sampled tips, and a subset of pressure and jitter controls. A shared tip can be referenced by several presets. Unmatched samples appear as tips only. Unsupported descriptor shapes are counted separately. Pattern textures, group hierarchy, dual tips, color dynamics, physics and precise Photoshop rendering are outside this conversion. Modern layout references include [AbrKit format notes](https://github.com/focale-editor/abrkit/blob/main/docs/ABR.md) and [ABR format notes](https://github.com/darkly-art/darkly/blob/dev/docs/brush/abr-format.md).

## Validation

Run BrushDynamicsTests, BrushImportTests, BrushSnapshotTests, BrushStudioTests and BrushPresetUiTests. For an optional interoperability run, set LAYKA_ABR_FIXTURES to a writable directory containing simple.abr, tilt.abr, sample-and-pattern.abr and special.abr from [ag-psd test/abr-read](https://github.com/Agamnentzar/ag-psd/tree/master/test/abr-read). The test appends counts to abr.log. No third-party brushes ship with Layka.

Set LAYKA_BRUSH_TIMING to a log file and run BrushReplayTimingTests on an idle machine in Release. This measures warm CPU rasterization of individual segments. Use the [desktop replay](../scripts/performance/BrushLatency/README.md) for presentation latency. End-to-end pen testing also requires a physical tablet and screen.
