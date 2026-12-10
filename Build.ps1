param(
    [string]$DotNet = 'dotnet',
    [string]$Destination = (Join-Path $PSScriptRoot 'publish'),
    [switch]$RunTests
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$taskArtifacts = Join-Path $PSScriptRoot '.artifacts'
if ($RunTests) {
    $testRun = Join-Path $PSScriptRoot ('work\tests\' + [Guid]::NewGuid().ToString('N'))
    & $DotNet run --project (Join-Path $PSScriptRoot 'tests\Canopy.Tests\Canopy.Tests.csproj') --artifacts-path $taskArtifacts -c Release -- $testRun
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
}
& $DotNet publish (Join-Path $PSScriptRoot 'src\Canopy.App\Canopy.App.csproj') --artifacts-path $taskArtifacts -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o $Destination --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
Write-Output (Join-Path $Destination 'Canopy.exe')
