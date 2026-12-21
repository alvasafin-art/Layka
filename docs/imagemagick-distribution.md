# Windows decoder notices and source

Layka Setup and Portable ZIP for Windows x64 and arm64 distribute Magick.NET Q16 14.17.1 by Dirk Lemstra (Apache-2.0), ImageMagick 7.1.2-31 by ImageMagick Studio LLC, and Magick.Native Q16 2026.904.721. The managed wrapper and the native Q16 DLL are separate files. ImageMagick and its delegates are linked into the native DLL.

The package root contains **ImageMagick-NOTICE.txt** from the exact NuGet package, including the full ImageMagick license and the applicable delegate license texts, copyright notices and attribution. **model-licenses/Apache-2.0.txt** gives the license for the wrapper and native binding code. The notice covers the statically linked libraries, including libheif 1.23.2, libde265 1.1.1, LibRaw 0.22.2, GLib 2.64.3, GdkPixbuf 2.44.8, FriBidi 1.0.16, Pango 1.45.3 and librsvg 2.40.20. The distribution uses the LGPL option for LibRaw and other dual-licensed GNU Lesser GPL components where applicable. Codec patent licensing is separate from these copyright licenses.

## Corresponding source and replacement

Download **Layka-ImageMagick-14.17.1-Sources.zip** from the same [Layka release](https://github.com/alvasafin-art/Layka/releases) as the installer or portable archive. It contains the pinned source archives, the library build recipes and the dependency checkout script used to assemble them. The [Layka source](https://github.com/alvasafin-art/Layka/tags) is available under the release tag. A direct package distributor should make the corresponding source available alongside its binaries.

Extract the source archive, then unpack the component ZIPs. Use the Magick.Native Windows build instructions and .github/workflows/main.yml at the included revision. The Windows native DLL uses the Q16 / no-HDRI / no-OpenMP build for x64 or arm64. The pinned ImageMagick build uses static delegate objects. Build modified delegates with the pinned ImageMagick Dependencies configure recipe, substitute the resulting compatible static libraries when building Magick.Native, and build the final native binding DLL against those objects. The source includes the native binding and ImageMagick build code so the library can be recompiled and relinked from source. For the Windows dependency build use the linked-runtime variant with OpenMP disabled. The Configure source is included so the project generation step can also be rebuilt.

Close Layka and make a copy of the portable directory. Replace its **current/Magick.Native-Q16-x64.dll** or **current/Magick.Native-Q16-arm64.dll** with the rebuilt, ABI-compatible DLL of that architecture. Relaunch from that copy. There is no Layka integrity check or signing requirement on this DLL. Installed copies use the same file in **current/**. Updating an installed copy normally replaces it with the upstream binary again. The applicable licenses allow modifying the LGPL components and reverse engineering for debugging those modifications.

- [Magick.NET build and version](https://github.com/dlemstra/Magick.NET/tree/298053457c16f413a9df6edaca668b12289bea2d)
- [Magick.Native build recipe](https://github.com/dlemstra/Magick.Native/tree/77c935e38d379b22d981770a91c466c16cba148b)
- [ImageMagick Dependencies checkout and build](https://github.com/ImageMagick/Dependencies/tree/16eafcbcc657f1f70102df24f8a0fbaf3edfa2a2)
