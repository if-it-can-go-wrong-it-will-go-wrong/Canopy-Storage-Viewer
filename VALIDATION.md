# Checking a Windows build

For the 1.4.24 release, verify all 344 core checks and run the WPF interaction suite with both CPU and GPU rendering. The interaction checks cover folder-first selection, Ctrl + click, one-level and direct-folder navigation, and the English and Ukrainian map guide.

Run `.\Build-Gpu.ps1 -RunTests` on Windows x64 with .NET 10, the Visual C++ x64 tools and a Windows SDK. For a CPU build, run `.\Build.ps1 -RunTests`. The scanner tests create isolated fixtures under `work`. Use an NTFS volume for the sparse-file and hard-link checks. The symbolic-link case depends on the account's Windows permissions.

The suite also checks replacement files and directories on NTFS, including replacements with identical sizes and timestamps. It verifies that a hidden volume root keeps its visible children and that relative folder masks exclude the intended subtree. A simulated unresponsive drive ignores cancellation while 100 requests arrive before the timeout and another 100 arrive after it. The test verifies a single physical read, independent progress on another drive and recovery when the provider responds.

Other checks cover logical and allocated sizes, hard links, failed reads, interrupted scans, folder grouping and shading. A passing run prints its check count. It measures correctness on the fixtures. Network performance depends on the server, connection and directory contents.

For the WPF interaction checks, set `CANOPY_DATA_DIR` to an empty scratch directory and run the following command using a readable test folder with several files and subfolders. The output directory must already exist.

```powershell
.\publish-gpu\Canopy.exe --render-check "C:\TestData" "C:\Temp\canopy.png"
```

The check writes screenshots and a text report beside the requested image. Repeat with `--cpu-map` before `--render-check` and a different output filename to exercise the CPU path. The GPU report identifies the adapter or CPU fallback. The generated images and reports can contain paths from the test computer.
