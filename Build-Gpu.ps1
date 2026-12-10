param(
    [string]$DotNet = 'dotnet',
    [string]$Destination = (Join-Path $PSScriptRoot 'publish-gpu'),
    [switch]$RunTests
)
$ErrorActionPreference = 'Stop'
$locator = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$visualStudio = & $locator -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$visualStudio) { throw 'Visual Studio C++ x64 tools and the Windows SDK are required.' }
Import-Module (Join-Path $visualStudio 'Common7\Tools\Microsoft.VisualStudio.DevShell.dll')
Enter-VsDevShell -VsInstallPath $visualStudio -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64' | Out-Null
$native = Join-Path $PSScriptRoot 'work\gpu-native'
New-Item -ItemType Directory -Path $native -Force | Out-Null
Push-Location -LiteralPath $native
try {
    & cl.exe /nologo /std:c++17 /O2 /W4 /WX /EHsc /MT /LD (Join-Path $PSScriptRoot 'src\Canopy.App\Gpu\Native\MapRenderer.cpp') /link d3d11.lib dxgi.lib d3dcompiler.lib /OUT:CanopyGpuNative.dll
    if ($LASTEXITCODE) { throw 'Direct3D 11 module build failed.' }
}
finally { Pop-Location }
& (Join-Path $PSScriptRoot 'Build.ps1') -DotNet $DotNet -Destination $Destination -RunTests:$RunTests
Copy-Item -LiteralPath (Join-Path $native 'CanopyGpuNative.dll') -Destination $Destination
