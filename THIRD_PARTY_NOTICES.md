# Third-Party Notices

PICVIUM itself is proprietary freeware ([License.md](License.md)). The components below remain under their own licenses.
Versions and license identifiers were read from the restored NuGet packages (`.nuspec`) on 2026-10-13.

> **Release gate (STAGE 9):** MIT, BSD and Apache-2.0 require the copyright notice and full license text to ship
> with the binaries, and Apache-2.0 additionally requires any `NOTICE` file contents. Before the first release, the full
> license texts (including upstream native libraries bundled inside the packages) must be collected into the release package.

## Shipped with the app (`src/Picvium.App`)

Windows x64 PDF rendering uses `bblanchon.PDFium.Win32` **157.0.8100** (NuGet metadata: Apache-2.0),
verified on [nuget.org](https://www.nuget.org/packages/bblanchon.PDFium.Win32/157.0.8100) on 2026-10-14.
The matching [PDFium binary release](https://github.com/bblanchon/pdfium-binaries/releases/tag/chromium/8100)
has MIT packaging and BSD-3-Clause PDFium code, plus permissive third-party components (including the FreeType
license option and AGG 2.3 permissive license). Full texts, source location and build options ship in `licenses/pdfium/`.
The binary has V8 and XFA disabled. PDFtoImage and its SkiaSharp 4 dependency are not included.
`lib/pdfium.dll` remains a separate native file. PDFium and all native component copyrights remain with their authors.

Windows x64 X3F decoder (`lib/Picvium.Raw.dll`, T1-FMT-C3b) is a separately replaceable LibRaw **0.22.2** build
with `USE_X3FTOOLS` and allocation guards. It uses the LGPL-2.1 option; its X3F decoder and DCB/FBDD code are BSD-style,
and the included Adobe DNG pieces are MIT. Picvium's ABI bridge in this library is also LGPL-2.1-only; other Picvium
source remains proprietary. License texts and rebuild instructions ship under `licenses/raw/` and are maintained in the
GitHub repository's [`licenses/`](https://github.com/deuxdoom/PICVIUM/tree/main/licenses) directory, together with the
bridge source `licenses/raw/source/RawBridge.cpp` (upstream LibRaw sources are unchanged). The DLL must
stay outside the single-file bundle. Source: [LibRaw 0.22.2](https://github.com/LibRaw/LibRaw/tree/0.22.2),
[upstream COPYRIGHT](https://github.com/LibRaw/LibRaw/blob/0.22.2/COPYRIGHT). No new NuGet PackageReference was added.
The development compiler is Zig 0.15.2 (MIT); linked libc++/libc++abi/libunwind carry Apache-2.0 WITH LLVM-exception,
and MinGW-w64 runtime carries ZPL-2.1 with individually marked public-domain/BSD/LGPL portions. Their notices ship once
in `licenses/zig-runtime/` for both native files. This build has no GPL/AGPL demosaic pack or GPR/DNG SDK integration.

Windows x64 GPR converter (`lib/Picvium.Gpr.exe`, T1-FMT-C3c, D-064) is a separate worker process built from the
[GoPro GPR SDK](https://github.com/gopro/gpr) commit `446c736a38fb14f51343605c0780d347dc602f89` (used under its MIT
option; Apache-2.0 text included), with the Adobe DNG SDK 1.4 and XMP core sources distributed in that repository
(BSD-3-Clause, Adobe Systems Incorporated) and the public-domain MD5 code. The bundled Expat 2.1.0 is not linked.
The same Zig 0.15.2 runtime notices apply (`licenses/zig-runtime/`). License texts ship under `licenses/gpr/`. No new NuGet PackageReference.

Windows x64 AI upscale (`lib/realesrgan/`, T5A-02, D-075/D-076) runs the official, unmodified
[Real-ESRGAN ncnn Vulkan](https://github.com/xinntao/Real-ESRGAN-ncnn-vulkan/tree/v0.2.0) v0.2.0 executable (MIT; Xintao Wang,
based on realsr-ncnn-vulkan by nihui) as a separate process, with the realesrgan-x4plus and realesrgan-x4plus-anime NCNN models
from [Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN) v0.2.5.0 (BSD-3-Clause). The executable contains ncnn (BSD-3-Clause
with its dependency notices), glslang (BSD/MIT/Apache-2.0 parts), libwebp (BSD-3-Clause plus patent grant) and dirent (MIT).
`vcomp140.dll` is the Microsoft Visual C++ OpenMP runtime 14.51.36247.0, taken unmodified from the official Visual C++
Redistributable and redistributed as Distributable Code under the Microsoft Visual Studio license terms. Archive and file
SHA-256 values, submodule commits and license texts ship under `licenses/realesrgan/`. No new NuGet PackageReference.

Windows x64 packages include a private copy of the Microsoft .NET runtime (`lib/dotnet/`: Microsoft.NETCore.App 10.0.13 and
hostfxr 10.0.12, D-099), copied unmodified and Microsoft-signed from Microsoft's official Windows x64 .NET distribution so that
users need no separate installation. Its license terms (`LICENSE.txt`) and third-party notices (`ThirdPartyNotices.txt`) ship
under `licenses/dotnet/`. No new NuGet PackageReference.

| Package | Version | License | Notes |
|---|---|---|---|
| Avalonia | 12.1.4 | MIT | direct |
| Avalonia.Desktop | 12.1.4 | MIT | direct |
| Avalonia.Themes.Fluent | 12.1.4 | MIT | direct |
| Avalonia.Skia | 12.1.4 | MIT | transitive |
| Avalonia.HarfBuzz | 12.1.4 | MIT | transitive |
| Avalonia.Win32 | 12.1.4 | MIT | transitive (Windows) |
| Avalonia.Native | 12.1.4 | MIT | transitive (macOS) |
| Avalonia.X11 | 12.1.4 | MIT | transitive (Linux) |
| Avalonia.FreeDesktop | 12.1.4 | MIT | transitive (Linux) |
| Avalonia.FreeDesktop.AtSpi | 12.1.4 | MIT | transitive (Linux accessibility) |
| Avalonia.Remote.Protocol | 12.1.4 | MIT | transitive |
| Avalonia.Angle.Windows.Natives | 2.1.27548.20260419 | BSD-3-Clause style (ANGLE Project, package `LICENSE` file) | transitive, native (Windows) |
| SkiaSharp (+ NativeAssets.Win32/macOS/Linux/WebAssembly) | 3.119.4 | MIT | transitive; bundles native Skia — upstream license text to verify before release |
| HarfBuzzSharp (+ NativeAssets.Win32/macOS/Linux/WebAssembly) | 8.3.1.3 | MIT | transitive; bundles native HarfBuzz — upstream license text to verify before release |
| MicroCom.Runtime | 0.11.6 | MIT | transitive |
| Tmds.DBus.Protocol | 0.94.1 | MIT | transitive (Linux) |
| Magick.NET-Q16-AnyCPU (+ Magick.NET.Core) | 15.0.0 | Apache-2.0 managed package; bundled native licenses differ (see below) | via `src/Picvium.Imaging` since T1-01 (D-027) |

### Bundled UI and annotation fonts (`fonts/` beside the executable, SIL Open Font License 1.1)

Added 2026-10-13 (D-057). Static OTF files copied unmodified from the official releases; the OFL text of each family ships
next to the fonts (`fonts/OFL-*.txt`). OFL-1.1 allows bundling with software; the fonts are not sold on their own.

| Font | Version | Files | License | Source (SHA-256 recorded in devdocs/DECISIONS.md D-057) |
|---|---|---|---|---|
| Pretendard | 1.3.9 (font version 1.309) | Regular, SemiBold | OFL-1.1, Reserved Font Name "Pretendard" | github.com/orioncactus/pretendard releases v1.3.9 |
| Pretendard Std | 1.3.9 (1.309) | Regular, SemiBold | OFL-1.1, Reserved Font Name "Pretendard Std" | same release |
| Pretendard JP | 1.3.9 (1.309) | Regular, SemiBold | OFL-1.1, Reserved Font Name "Pretendard JP" | same release |
| Noto Sans SC / Noto Sans TC (Noto Sans CJK subset OTF) | 2.004 | Regular, Bold | OFL-1.1 (Google LLC / Adobe) | github.com/notofonts/noto-cjk release Sans2.004 |

Build-time only (not shipped): Avalonia.BuildServices 11.3.2 (MIT) — Avalonia build telemetry; opt-out documented in [devdocs/ENVIRONMENT.md](devdocs/ENVIRONMENT.md).

## Development and tests only (not shipped)

| Package | Version | License |
|---|---|---|
| Avalonia.Headless (+ Avalonia.Fonts.Inter) | 12.1.4 | MIT packages; development UI tests only, not shipped (D-036). Inter font itself is SIL Open Font License 1.1 |
| xunit.v3.mtp-v2 (+ xunit.v3.* 4.0.2, xunit.analyzers 2.2.0) | 4.0.2 | Apache-2.0 |
| Microsoft.Testing.Platform (+ .MSBuild, Extensions.Telemetry, Extensions.TrxReport.Abstractions) | 2.5.1 | MIT |
| Microsoft.ApplicationInsights | 2.23.0 | MIT |
| Microsoft.Bcl.AsyncInterfaces | 6.0.0 | MIT |
| Microsoft.Win32.Registry | 5.0.0 | MIT |
| System.Security.AccessControl | 6.0.1 | MIT |
| Magick.NET-Q8-x64 | 15.0.0 | Apache-2.0 managed package; development comparison probe only |

### Magick.NET native notices (referenced by the app since T1-01)

The app (through `src/Picvium.Imaging`), the imaging tests and `tools/Picvium.CodecProbe` use Magick.NET 15.0.0.
Versions and managed licenses were verified against the official NuGet feed and restored nuspec files on 2026-10-13.
The package's `Notice.txt` identifies ImageMagick 7.1.2-33 and 37 native dependencies; the complete version/license table,
notice hash, source references, and binary layout evidence are in [devdocs/MAGICK_NATIVE_AUDIT.md](devdocs/MAGICK_NATIVE_AUDIT.md).

Native notices include LGPL-2.0, LGPL-2.1, LGPL-3.0, and MPL-1.1 in addition to permissive licenses.
The Windows output contains a combined `Magick.Native-Q16-x64.dll`, not separate libheif/libde265 DLLs.
The original upstream notice is preserved.
No Ghostscript or FFmpeg package was added; a reported delegate name does not establish their inclusion.

## Dev tool only: `tools/Picvium.BrandAssets` (not shipped)

| Package | Version | License |
|---|---|---|
| Svg.Skia, Svg.Model, Svg.SceneGraph, Svg.Animation, ShimSkiaSharp | 5.2.3 | MIT |
| Svg.Custom | 5.2.3 | MS-PL |
| ExCSS | 4.3.1 | MIT |
| SkiaSharp (+ NativeAssets.Win32/macOS) | 4.148.0 | MIT |
| HarfBuzzSharp (+ NativeAssets.Win32/macOS/Linux) | 14.2.0 | MIT |

## PhotoCraft color adjustment adaptation

The HSL adjustment math in `ColorAdjustmentTransform` is adapted to C# from PhotoCraft's
`crates/compose/src/adjust.rs` (`hue_saturation`, `rgb_to_hsl`, `hsl_to_rgb`; colorize and per-color ranges excluded),
commit `54f4baf6f96fd42a5ad0873fc162b862cc7b7a4f` (2026-10-16 review).
Copyright (c) 2026 ArtCraft Team and the PhotoCraft contributors. Used under the MIT option of its MIT OR Apache-2.0 license.
The complete notice is in `licenses/photocraft/LICENSE-MIT.txt`.
Source: https://github.com/storytold/photocraft/blob/54f4baf6f96fd42a5ad0873fc162b862cc7b7a4f/crates/compose/src/adjust.rs
No PhotoCraft binary, brand asset, icon, font, or other third-party component is included.

## Not yet referenced (candidates, see devdocs/DECISIONS.md)
- MetadataExtractor 2.9.3 — Apache-2.0.
