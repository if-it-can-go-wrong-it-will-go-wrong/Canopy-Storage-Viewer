<a href="https://ko-fi.com/dancem3456"><img src="docs/images/buy-me-a-coffee-on-ko-fi.png" alt="Buy me a coffee on Ko-fi" width="50%"></a>

# Canopy Storage Viewer

[Українською](README.uk.md)

Canopy shows where your disk space goes on Windows. The area of each tile shows how much space an item occupies. Tiles in the same folder share a shaded surface, so a folder with thousands of small files still stands out. Colors identify file types. Canopy works with SSDs, hard drives, USB drives and Windows network shares.

[![Download for Windows](https://img.shields.io/badge/Download_for_Windows-x64-267A64?style=for-the-badge)](https://github.com/if-it-can-go-wrong-it-will-go-wrong/Canopy-Storage-Viewer/releases/latest)

Extract the ZIP and run `Canopy.exe`.

![Full Canopy window with the map controls above the drive list, shaded disk map and selected folder details](docs/images/canopy-storage-viewer.jpg)

*Canopy 1.4.24 showing the Studio Archive demo. The highlighted Field Recordings folder contains 72 audio files.*

## Why I built it

I used SequoiaView for years. What I liked most was being able to spot a whole folder at a glance, even when none of its files was particularly large. More recently it became unreliable on my PC and stopped scanning my system SSD, drive C:. I built Canopy so I could keep exploring my disks that way on modern Windows.

## Quick start

1. **Scan.** Extract the Windows x64 ZIP and run `Canopy.exe`. Select a drive or paste a folder path in the address bar and press **Enter**. The map appears as Canopy reads. Press **Esc** to stop.
2. **Select.** Click a group on the map to see its folder details. Further clicks in that group select individual files. **Ctrl + click** does the same. In the file tables, one click selects the exact row. Right-click a tile for available actions.
3. **Explore.** **Double-click** a group to open one folder level. **Ctrl + double-click** a file tile to jump to the folder that contains it. **Alt + ↑** goes up one level.
4. **Clean up.** In the details pane, check the selected path, choose **Delete** and review the confirmation. The deleted tile stays marked on the map. Press **F5** to refresh the open folder.

**File size** is the logical length. **Allocated on disk** uses storage reported by the file system, counting known hard links once. An allocation total marked **≥** is a lower bound. Open the selected item's details to see its path before renaming it or asking Windows to delete it.

Interrupted scans can resume when you return to the same location. After restarting Canopy, you can choose whether to continue a saved scan or start fresh. Saved progress expires after 24 hours. Canopy removes expired records on startup and while it is running.

## Privacy

Scanning reads file metadata with your Windows account's permissions. Canopy keeps scan results on your computer. The optional **Ask AI about this** button opens ChatGPT with a filename, extension and path. Canopy masks recognizable personal details. Review the displayed path before clicking, especially if a filename contains private information. File contents are never included in the question. Saved snapshots, exports and screenshots can contain names and paths.

## Build from source

Use a .NET 10 SDK on Windows x64. From PowerShell in the repository root, run one of these commands.

| Build | Command | Output |
| --- | --- | --- |
| CPU | `.\Build.ps1 -RunTests` | `publish\Canopy.exe` |
| GPU with CPU fallback | `.\Build-Gpu.ps1 -RunTests` | `publish-gpu\Canopy.exe` and `CanopyGpuNative.dll` |

The GPU build also requires Visual Studio C++ x64 build tools and a Windows SDK. The first restore needs access to the .NET runtime packs. Both scripts include the licenses and notices alongside the executable. You can switch GPU/CPU in **Colors and appearance → Map rendering**.

## Feedback

I'd love to hear what you find. Open an issue in this repository with your Canopy and Windows versions, the type of drive, what you did and what happened. Please remove private paths from anything you share. Enjoy exploring your disks!

If Canopy helped you find where your disk space went, you can [buy me a coffee on Ko-fi](https://ko-fi.com/dancem3456).

## License and credits

Canopy's own code and icon use the [MIT license](LICENSE). The Windows binary includes Microsoft components with their own terms. See [Third-party notices and credits](THIRD-PARTY.md).
