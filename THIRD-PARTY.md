# Licenses and credits

The repository's [MIT license](LICENSE) covers Canopy's original C#, XAML, C++ and shader code, its artwork and its documentation. Keep the copyright and permission notice when redistributing this material. The projects use .NET framework references and the Windows SDK. There are no explicit third-party NuGet library dependencies.

## Portable Windows build

The self-contained executable embeds .NET and Windows Desktop (WPF). Microsoft identifies the single-file runtime and certain native WPF components as subject to the .NET Library License. WPF's bundled `D3DCompiler_47_cor3.dll` is subject to the Windows SDK license. Other .NET materials carry MIT and applicable third-party notices. Distributors and end users must observe the applicable Microsoft terms for those components. Keep the license and notice files with the portable application. [Microsoft’s component-by-component explanation](https://github.com/dotnet/core/blob/main/license-information-windows.md) · [.NET Library License](https://dotnet.microsoft.com/en-us/dotnet_library_license.htm) · [Windows SDK license](https://learn.microsoft.com/en-us/legal/windows-sdk/license)

| File in the portable distribution | Applies to |
| --- | --- |
| `LICENSE` | Canopy |
| `licenses/DOTNET-LIBRARY.txt` | Microsoft's .NET distribution terms supplied with the build SDK |
| `licenses/DOTNET-MIT.txt`, `licenses/DESKTOP-MIT.txt` | The runtime packs' MIT notices |
| `licenses/RUNTIME-NOTICES.txt` | Third-party materials in the .NET runtime pack |
| `licenses/WPF-NOTICES.txt`, `licenses/WINFORMS-NOTICES.txt` | Notices for Windows Desktop components |

The build copies the runtime notices from the packs selected by the SDK. The Windows Desktop notices included here are from Microsoft's WPF and Windows Forms sources for runtime 10.0.14. Recheck these notices when updating the runtime. [WPF notices](https://github.com/dotnet/dotnet/blob/0427b9abbead3fa64c6655eb4290c537397131fa/src/wpf/THIRD-PARTY-NOTICES.TXT) · [Windows Forms notices](https://github.com/dotnet/dotnet/blob/0427b9abbead3fa64c6655eb4290c537397131fa/src/winforms/THIRD-PARTY-NOTICES.TXT)

The optional GPU module, `CanopyGpuNative.dll`, contains Canopy's Direct3D renderer and shader. It uses Windows graphics APIs and is compiled with the static Visual C++ runtime (`/MT`). Redistribution of Microsoft runtime code is subject to the applicable Visual Studio toolchain terms. [Microsoft’s Visual C++ redistribution guidance](https://learn.microsoft.com/en-us/cpp/windows/redistributing-visual-cpp-files)

## Treemap research

SequoiaView inspired this independent project. Canopy implements its own scanner, renderer and interface. The shaded folder surfaces draw on Jarke J. van Wijk and Huub van de Wetering's *Cushion Treemaps*. The layout also draws on work by Mark Bruls, Kees Huizing and Jarke J. van Wijk. [Cushion Treemaps](https://vanwijk.win.tue.nl/ctm.pdf) · [Squarified Treemaps](https://vanwijk.win.tue.nl/stm.pdf)

## Ko-fi banner

The support banner uses the Ko-fi cup from the [official Ko-fi creator kit](https://more.ko-fi.com/brand-assets). The Ko-fi name and logo belong to Ko-fi.
