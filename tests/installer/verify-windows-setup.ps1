#Requires -Version 5.1
<#
.SYNOPSIS
  Install and remove a built Windows Setup (.exe) in a throwaway profile and
  compare what it installs with the manifest of its stage folder.

.DESCRIPTION
  Registers under the .exe's own Installed apps name for a moment, and refuses
  to run on an account that already has that entry. On a machine you use, build
  the .exe with a test -AppId and pass the same one here. Revit must be closed;
  it is not started.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Setup,
    [string]$Stage, # default: the stage folder beside the .exe
    [string]$AppId = 'Bimwright.rvt-mcp'
)
$ErrorActionPreference = 'Stop'
$Setup = (Resolve-Path -LiteralPath $Setup).ProviderPath
if (-not $Stage) { $Stage = Join-Path (Split-Path -Parent $Setup) 'stage' }
$Stage = (Resolve-Path -LiteralPath $Stage).ProviderPath
$manifest = [IO.File]::ReadAllText((Join-Path $Stage 'manifest.json')) | ConvertFrom-Json
$entry = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\${AppId}_is1"
if (Test-Path -LiteralPath $entry) { throw 'rvt-mcp is installed with the Windows Setup on this account. Run this check on another account or machine.' }
if (@(Get-Process -Name Revit -ErrorAction SilentlyContinue).Count) { throw 'Close Revit first.' }

function Assert($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Invoke-Silent([string]$Path, [string[]]$Arguments) {
    $process = Start-Process -FilePath $Path -ArgumentList (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$log`"") + $Arguments) -PassThru
    if (-not $process.WaitForExit(300000)) { $process.Kill(); throw "$Path did not finish" }
    if ($process.ExitCode -ne 0) { throw "$Path exited with $($process.ExitCode):`n$((Get-Content -LiteralPath $log -Tail 40) -join "`n")" }
}

$root = Join-Path ([IO.Path]::GetTempPath()) ('rvt-windows-setup-' + [guid]::NewGuid().ToString('N'))
$log = Join-Path $root 'run.log'
$saved = @{}
foreach ($name in 'USERPROFILE', 'APPDATA', 'LOCALAPPDATA', 'TEMP', 'TMP', 'CODEX_HOME') { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    foreach ($pair in @(('USERPROFILE', 'user'), ('APPDATA', 'roaming'), ('LOCALAPPDATA', 'local'), ('TEMP', 'temp'), ('TMP', 'temp'), ('CODEX_HOME', 'user\.codex'))) {
        $folder = Join-Path $root $pair[1]
        New-Item -ItemType Directory -Path $folder -Force | Out-Null
        [Environment]::SetEnvironmentVariable($pair[0], $folder)
    }
    # Windows PowerShell finds LocalApplicationData under USERPROFILE. Without this folder it gets an empty path and
    # writes its module cache (Microsoft\Windows\PowerShell\) into the current folder, which is the repository.
    New-Item -ItemType Directory -Path "$env:USERPROFILE\AppData\Local" -Force | Out-Null
    $product = Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp'
    $years = @($manifest.packedYears)

    $sidecar = [IO.File]::ReadAllText("$Setup.sha256")
    Assert ($sidecar -ceq ((Get-FileHash -LiteralPath $Setup).Hash.ToLowerInvariant() + '  ' + (Split-Path -Leaf $Setup))) 'The .sha256 file does not match the .exe'

    # install.ps1 checks the package, starts the server once and compares every add-in file with the package.
    $watch = [Diagnostics.Stopwatch]::StartNew()
    Invoke-Silent $Setup @("/YEARS=$($years -join ',')")
    $seconds = [int]$watch.Elapsed.TotalSeconds
    $server = $manifest.files | Where-Object { $_.path -eq 'server/rvt-mcp.exe' }
    Assert ((Get-FileHash -LiteralPath (Join-Path $product 'server\current\rvt-mcp.exe')).Hash -eq $server.sha256) 'The installed server is not the packaged one'
    $receipt = [IO.File]::ReadAllText((Join-Path $product 'server\current\manifest.json')) | ConvertFrom-Json
    Assert ($receipt.version -eq $manifest.version -and $receipt.commit -eq $manifest.commit) "Installed $($receipt.version) $($receipt.commit)"
    foreach ($year in $years) { Assert (Test-Path -LiteralPath (Join-Path $env:APPDATA "Autodesk\Revit\Addins\$year\RvtMcp\RvtMcp.Plugin.dll")) "No add-in for Revit $year" }
    Assert ((Get-ItemProperty -LiteralPath $entry).DisplayVersion -eq ([string]$manifest.version).TrimStart('v')) 'Wrong version in Installed apps'

    Invoke-Silent (Join-Path $product 'setup\unins000.exe') @('/PURGE')
    for ($i = 0; $i -lt 100 -and (Test-Path -LiteralPath $product); $i++) { Start-Sleep -Milliseconds 100 }
    Assert (-not (Test-Path -LiteralPath $product) -and -not (Test-Path -LiteralPath $entry)) 'The uninstaller left something behind'
    foreach ($year in $years) { Assert (-not (Test-Path -LiteralPath (Join-Path $env:APPDATA "Autodesk\Revit\Addins\$year\RvtMcp"))) "Add-in for Revit $year left behind" }
    Write-Host ("Windows Setup {0} verified: installed in {1} s for Revit {2}, then removed." -f $manifest.version, $seconds, ($years -join ', '))
} finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    Remove-Item -LiteralPath $entry -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
