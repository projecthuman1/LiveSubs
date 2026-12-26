<#
Puts the installer that build.ps1 made on the GitHub page, where everybody can download it and LiveSubs finds it as an update.

  .\installer\release.ps1 -Notes "What is new, in a few plain lines."
#>
param(
    [Parameter(Mandatory)][string]$Notes
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$page = 'projecthuman1/LiveSubs'     # the same as in GitHubUpdates.cs

function Read-Checked($exe, [string[]]$arguments) {
    $output = & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe $($arguments[0]) failed with exit code $LASTEXITCODE." }
    "$output".Trim()
}

[xml]$props = Get-Content (Join-Path $repo 'Directory.Build.props')
$version = "$($props.Project.PropertyGroup.Version)".Trim()
$setup = Join-Path $repo "dist\LiveSubs-Setup-$version.exe"
if (-not (Test-Path $setup)) { throw "$setup is not there. Run installer\build.ps1 first." }

if (Read-Checked git @('-C', $repo, 'status', '--porcelain')) { throw 'There are changes that are not committed.' }
$commit = Read-Checked git @('-C', $repo, 'rev-parse', 'HEAD')
$onPage = Read-Checked gh @('api', "repos/$page/commits/main", '--jq', '.sha')
if ($commit -ne $onPage) { throw 'This is not what is on main on GitHub. Push first.' }
# .NET writes the commit into the program, so an installer built before the last change is noticed.
$built = (Get-Item (Join-Path $repo 'publish\LiveSubs.exe')).VersionInfo.ProductVersion
if ($built -ne "$version+$commit") { throw "The installer was built from $built, not from $version+$commit. Run installer\build.ps1 again." }
if ((Get-Item $setup).LastWriteTime -lt (Get-Item (Join-Path $repo 'publish\LiveSubs.exe')).LastWriteTime) { throw 'The installer is older than publish\. Run installer\build.ps1 again.' }

$file = New-TemporaryFile
try {
    [IO.File]::WriteAllText($file, $Notes)
    Read-Checked gh @('release', 'create', "v$version", $setup, '-R', $page, '--target', $commit, '--title', "LiveSubs $version", '--notes-file', "$file")
}
finally { Remove-Item $file }
