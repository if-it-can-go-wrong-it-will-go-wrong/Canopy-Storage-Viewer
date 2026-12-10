[![Buy me a coffee on Ko-fi](docs/images/buy-me-a-coffee-on-ko-fi.png)](https://ko-fi.com/dancem3456)

# Canopy Storage Viewer

[Українською](README.uk.md)

Canopy shows where your disk space goes on Windows. The area of each tile shows how much space an item occupies. Tiles in the same folder share a shaded surface, so a folder with thousands of small files still stands out. Colors identify file types. Canopy works with SSDs, hard drives, USB drives and Windows network shares.

![Full Canopy window with the shaded disk map, drive list, selected folder details and largest files](docs/images/canopy-storage-viewer-1.4.23.jpg)

*Canopy 1.4.23 showing the Studio Archive demo. The highlighted Field Recordings folder contains 72 audio files.*

## Why I built it

I used SequoiaView for years. What I liked most was being able to spot a whole folder at a glance, even when none of its files was particularly large. More recently it became unreliable on my PC and stopped scanning my system SSD, drive C:. I built Canopy so I could keep exploring my disks that way on modern Windows.

## Quick start

1. On 64-bit Windows 10 or 11, extract the entire Canopy ZIP and run `Canopy.exe`. The portable build includes .NET. Keep `CanopyGpuNative.dll` next to the executable to use the GPU renderer.
2. Select a drive on the left, or enter a folder or network path such as `\\server\share` in the address bar. The map fills in as Canopy reads. The **Free** bar shows capacity for the whole drive.
3. Click a group to inspect its folder. Click again within that group to inspect a file. Double-click to go one level deeper. **Ctrl + double-click** jumps to the folder containing the file under the pointer. **Alt + ↑** goes back up.
4. Click a row in **Largest 100** to locate that file. **Errors** lists paths Canopy could not read and the reason. **F5** refreshes the open folder. **Esc** stops scanning.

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
