<#
Builds LiveSubs and its installer:
  1. tools\fetch-native.ps1 fills third_party\
  2. the app, with .NET included, goes to publish\
  3. the installer goes to dist\

Needs the .NET 10 SDK, the newest Microsoft C++ runtime (https://aka.ms/vc14/vc_redist.x64.exe) and, unless -NoInstaller is given,
Inno Setup 6.
#>
param(
    [string]$Dotnet = 'dotnet',
    [string]$Iscc,
    [switch]$NoInstaller,
    # Another name and identity, to try installing and updating next to the LiveSubs that is really used on this PC.
    [switch]$TryOut,
    # Instead of the version in Directory.Build.props, for the same purpose.
    [string]$Version
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$publish = Join-Path $repo 'publish'

function Invoke-Checked($exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe failed with exit code $LASTEXITCODE." }
}

function Find-Iscc {
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    $folders = ${env:ProgramFiles(x86)}, $env:ProgramFiles, "$env:LOCALAPPDATA\Programs"
    $found = $folders | ForEach-Object { "$_\Inno Setup 6\ISCC.exe" } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $found) { throw 'Inno Setup 6 was not found. Install it, or pass -Iscc <path to ISCC.exe>, or use -NoInstaller.' }
    $found
}

# llama.cpp and whisper.cpp need Microsoft's C++ runtime. Installing that for the whole PC needs admin rights, so it goes next to
# the DLLs that use it, as Microsoft allows. The newest copy on this machine is taken. It must not be older than the compiler that
# made the DLLs (llama.cpp b13368: 14.52, see the linker version in ggml-vulkan.dll), or they can crash.
$oldestCppRuntime = [version]'14.52'
function Copy-CppRuntime {
    $sources = @(Get-ChildItem "${env:ProgramFiles(x86)}\Microsoft Visual Studio\*\*\VC\Redist\MSVC\*\x64\Microsoft.VC*",
                               "$env:ProgramFiles\Microsoft Visual Studio\*\*\VC\Redist\MSVC\*\x64\Microsoft.VC*" -Directory -ErrorAction SilentlyContinue |
                 ForEach-Object FullName) + "$env:SystemRoot\System32"
    $versionOf = { $v = $_.VersionInfo; [version]::new($v.FileMajorPart, $v.FileMinorPart, $v.FileBuildPart, $v.FilePrivatePart) }
    $users = @('llama', 'runtimes\win-x64', 'runtimes\vulkan\win-x64' | ForEach-Object { Join-Path $publish $_ })
    foreach ($name in 'msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll', 'vcomp140.dll') {
        $newest = $sources | ForEach-Object { Join-Path $_ $name } | Where-Object { Test-Path $_ } | Get-Item |
            Sort-Object $versionOf |
            Select-Object -Last 1
        if (-not $newest -or ($newest | ForEach-Object $versionOf) -lt $oldestCppRuntime) {
            throw "$name $oldestCppRuntime or newer was not found. Install https://aka.ms/vc14/vc_redist.x64.exe on this machine."
        }
        Write-Host "  $name $($newest.VersionInfo.FileVersion) from $($newest.DirectoryName)"
        foreach ($folder in $users) { Copy-Item -LiteralPath $newest.FullName -Destination $folder -Force }
    }
}

[xml]$props = Get-Content (Join-Path $repo 'Directory.Build.props')
if (-not $Version) { $Version = "$($props.Project.PropertyGroup.Version)".Trim() }
if (-not $NoInstaller -and -not $Iscc) { $Iscc = Find-Iscc }

Write-Host "LiveSubs $version"
& (Join-Path $repo 'tools\fetch-native.ps1')

if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
Invoke-Checked $Dotnet @('publish', (Join-Path $repo 'src\LiveSubs.App'), '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-p:PublishReadyToRun=true', '-p:DebugType=none', "-p:Version=$version", '-o', $publish, '-m:2', '-nodeReuse:false', '-nologo')

# Whisper.net copies its files for every system; only the ones for 64-bit Windows are of use here.
Get-ChildItem (Join-Path $publish 'runtimes') -Recurse -Directory |
    Where-Object { $_.Name -match '^(linux|osx|macos|win)-' -and $_.Name -ne 'win-x64' } | Remove-Item -Recurse -Force

foreach ($folder in 'llama', 'assets') {
    $target = Join-Path $publish $folder
    New-Item -ItemType Directory -Force $target | Out-Null
    Copy-Item (Join-Path $repo "third_party\$folder\*") $target -Recurse -Force
}
Copy-CppRuntime
Copy-Item (Join-Path $repo 'LICENSE'), (Join-Path $repo 'THIRD-PARTY-NOTICES.md') $publish
Copy-Item (Join-Path $repo 'licenses') $publish -Recurse

# A missing native file would only show up on someone else's PC, so check here.
$needed = 'LiveSubs.exe', 'coreclr.dll', 'wpfgfx_cor3.dll', 'onnxruntime.dll', 'sherpa-onnx-c-api.dll', 'bergamot.dll', 'e_sqlite3.dll',
    'runtimes\win-x64\whisper.dll', 'runtimes\vulkan\win-x64\whisper.dll', 'runtimes\vulkan\win-x64\ggml-vulkan-whisper.dll',
    'assets\silero_vad.onnx', 'assets\voice-prints.onnx', 'llama\llama-server.exe', 'llama\ggml-vulkan.dll', 'llama\LICENSE-LLVM-OpenMP', 'LICENSE',
    'THIRD-PARTY-NOTICES.md'
$needed += Get-ChildItem (Join-Path $repo 'licenses') | ForEach-Object { "licenses\$($_.Name)" }
$missing = @($needed | Where-Object { -not (Test-Path (Join-Path $publish $_)) })
if ($missing.Count -gt 0) { throw "Missing in publish\: $($missing -join ', ')" }

if (-not $NoInstaller) {
    $dist = Join-Path $repo $(if ($TryOut) { "dist\tryout" } else { "dist" })
    $more = @("/O$dist")
    if ($TryOut) { $more += "/DTryOut" }
    Invoke-Checked $Iscc (@('/Qp', "/DAppVersion=$version") + $more + (Join-Path $PSScriptRoot 'LiveSubs.iss'))
    Get-ChildItem (Join-Path $dist "LiveSubs-Setup-$version.exe") |
        ForEach-Object { Write-Host ("{0}  {1:n0} MB" -f $_.FullName, ($_.Length / 1MB)) }
}
