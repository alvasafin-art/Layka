# Editable SVG samples

Open these files in Layka, select a path with the Pen tool and move a node. Undo the edit, save a Layka project and reopen it. Export as SVG with a transparent background and check that the geometry remains editable.

| File | What to check |
| --- | --- |
| [Lines and gradients](01-lines-and-gradients.svg) | A white vertical axis, a horizontal gradient stroke and two yellow peaks. One peak has an open stroke. |
| [Masks and symbols](02-mask-and-symbol.svg) | A crescent with a circular cutout, two instances of a star and a pink planet cropped by an alpha mask. |
| [Blur and type](03-blur-and-type.svg) | The two lights share a Gaussian Blur adjustment. The label and underline remain sharp. |
| [Pattern](04-pattern.svg) | Orange dots and teal diamonds form two compound paths clipped to a rounded panel. |
| [Card shadow](05-card-shadow.svg) | A filter chain becomes a drop shadow on the white ticket. |
| [Markers](06-markers.svg) | The two arrows point away from each other. Both bends have a gold dot. The markers are separate editable paths. |
| [Soft masks](07-soft-masks.svg) | Left, a black alpha gradient with an overlapping half-opacity circle. Right, a luminosity mask with a translucent ring. Edit a mask child to change the coverage. |
| [Filter chain](08-filter-chain.svg) | A violet switch with a light inner edge and soft lower shadow. Both shapes share the same filter. |
| [Noise and displacement](09-noise-displacement.svg) | A rippled circle with three wavy lines and a tiled texture. Pan at high zoom to check that the noise stays attached to the artwork. |
| [Lighting](10-lighting.svg) | A diffuse distant light and a specular point light shape two gold objects against a blue spotlight. |
| [Type and curves](11-type-and-curves.svg) | Curved outlines, bold Cyrillic and an italic serif line exercise fallback families and baseline alignment. |

The samples are original test files. The application logo in [packaging](../../packaging/layka.svg) is an example of Illustrator output.

## Comparing previews

Use **View → Canvas preview**. Automatic preview draws vector artwork at display resolution when zoomed in and keeps document pixels visible in raster-only files. Vector preview requests display resolution even for mixed or raster documents. Pixel preview enlarges the document grid. Switching previews leaves the layer data unchanged.

To run the optional comparison test, set `LAYKA_SVG_COMPARISON` to a dedicated folder containing the SVG inputs. The test writes PNGs, an export folder and a CSV there. Set `LAYKA_SVG_VIEWS=1` for fractional zoom, grouping, undo and resize checks. Set `LAYKA_SVG_EXACT=1` to require pixel equality after SVG reimport and between 200% zoom and a doubled document. Run `dotnet test tests/Layka.Core.Tests --filter FullyQualifiedName~SvgReferenceTests`.

## Compatibility

Layka imports static artwork. It expands symbols, simple repeating fills and markers to paths. Editing one copy does not update the others. Complex text may become glyph outlines. Embedded PNGs and JPEGs keep their original pixel content.

Alpha and luminance masks can use editable child groups. Named filter inputs, offsets, Gaussian blur, morphology, flood, color matrices, compositing, blending, merges, turbulence, fractal noise, displacement maps, diffuse and specular lighting are supported in bounded chains. Filter steps can switch between sRGB and linearRGB. Lighting supports distant, point and spot sources. Filter parameters are retained on the group. There is no filter graph editor. A simple textPath label is imported as glyph outlines.

At high zoom the canvas draws SVG paths, glyphs and vector masks at display resolution. A preview of a live layer may also be cached for editing. Raster-only documents retain their pixel zoom. Small differences in edge coverage and glyph placement between renderers are expected.

Unsupported primitives such as feConvolveMatrix, per-primitive subregions, custom lighting kernelUnitLength, non-uniform transforms, HTML, animation, external resources and missing fonts can change the appearance or leave out details. Noise is limited to 12 octaves. The editable file importer never uses an automatic bitmap conversion to compensate. Files with no importable content or beyond the document limits may fail to open.

Save as a Layka project to keep the imported layers and original SVG together. To retrieve the original, select a top-level imported layer and choose **Layer → Smart Objects → Save Original SVG**. Exporting an edited SVG writes the current layer contents.
