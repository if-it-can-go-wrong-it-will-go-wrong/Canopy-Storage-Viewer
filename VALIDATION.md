# Checking a Windows build

The 1.4.22 GPU preview passed 316 core checks in each build script. The WPF interaction suite passed with CPU rendering and with hardware rendering on an NVIDIA GeForce RTX 4080 SUPER. Both portable builds were produced from this source on Windows x64.

Run `.\Build-Gpu.ps1 -RunTests` on Windows x64 with .NET 10, the Visual C++ x64 tools and a Windows SDK. For a CPU build, run `.\Build.ps1 -RunTests`. The scanner tests create isolated fixtures under `work`. Use an NTFS volume for the sparse-file and hard-link checks. The symbolic-link case depends on the account's Windows permissions.

The test suite covers logical and allocated sizes, hard links, failed reads, interrupted scans, folder grouping and shading. A passing run prints its check count. It measures correctness on the fixtures. Network performance depends on the server, connection and directory contents.

For the WPF interaction checks, set `CANOPY_DATA_DIR` to an empty scratch directory and run the following command using a readable test folder with several files and subfolders. The output directory must already exist.

```powershell
.\publish-gpu\Canopy.exe --render-check "C:\TestData" "C:\Temp\canopy.png"
```

The check writes screenshots and a text report beside the requested image. Repeat with `--cpu-map` before `--render-check` and a different output filename to exercise the CPU path. The GPU report identifies the adapter or CPU fallback. The generated images and reports can contain paths from the test computer.
