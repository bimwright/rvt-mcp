#Requires -Version 5.1
<#
.SYNOPSIS
  Build the Windows Setup (.exe) from the staged files of the client setup ZIP.

.DESCRIPTION
  Run scripts/package-client-setup.ps1 first. This script compiles
  scripts/windows-setup/RvtMcp.Setup.iss over that same stage folder, so the
  .exe and the ZIP of one release carry identical files. It needs Inno Setup
  6.5.2 or a later 6.x (https://jrsoftware.org/isinfo.php) and does not install it.

  Output: RvtMcp.Setup-v<version>-win-x64.exe and its .sha256.

.EXAMPLE
  pwsh scripts/package-client-setup.ps1
  pwsh scripts/package-windows-setup.ps1
#>
[CmdletBinding()]
param(
    [string]$Stage,      # default: build\client-setup\stage
    [string]$OutputDir,  # default: the folder that holds $Stage
    [string]$Compiler,   # ISCC.exe; default: the installed Inno Setup 6
    # Identity in Installed apps. Tests pass their own, so they never touch a real installation.
    [string]$AppId = 'Bimwright.rvt-mcp'
)

$ErrorActionPreference = 'Stop'
if (-not $Stage) { $Stage = Join-Path (Split-Path -Parent $PSScriptRoot) 'build\client-setup\stage' }
if (-not (Test-Path -LiteralPath (Join-Path $Stage 'manifest.json') -PathType Leaf)) {
    throw "No staged setup files at $Stage. Run scripts/package-client-setup.ps1 first."
}
$Stage = (Resolve-Path -LiteralPath $Stage).ProviderPath
if (-not $OutputDir) { $OutputDir = Split-Path -Parent $Stage }
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
$OutputDir = (Resolve-Path -LiteralPath $OutputDir).ProviderPath

if (-not $Compiler) {
    $Compiler = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (-not $Compiler -or -not (Test-Path -LiteralPath $Compiler -PathType Leaf)) {
    throw 'Inno Setup 6 was not found. Install 6.5.2 or a later 6.x from https://jrsoftware.org/isinfo.php or pass -Compiler <path to ISCC.exe>.'
}

function Get-Sha256Lower([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose(); $stream.Dispose() }
}

# The stage must still be what the manifest describes: install.ps1 refuses any other file set.
$manifest = [IO.File]::ReadAllText((Join-Path $Stage 'manifest.json')) | ConvertFrom-Json
$listed = @($manifest.files | ForEach-Object { $_.path }) + 'manifest.json'
$present = @(Get-ChildItem -LiteralPath $Stage -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($Stage.Length + 1).Replace('\', '/') })
$difference = @(Compare-Object $listed $present)
if ($difference.Count) { throw "The stage folder does not match its manifest: $(($difference | ForEach-Object { $_.InputObject }) -join ', ')" }
foreach ($file in $manifest.files) {
    if ((Get-Sha256Lower (Join-Path $Stage $file.path)) -ne $file.sha256) { throw "The stage folder does not match its manifest: $($file.path)" }
}

$version = ([string]$manifest.version).TrimStart('v')
if ($version -notmatch '^(\d+\.\d+\.\d+)(?:[-+][A-Za-z0-9.-]+)?$') { throw "Invalid version in manifest.json: $version" }
$numericVersion = $Matches[1] + '.0'
$name = "RvtMcp.Setup-v$version-win-x64"

Write-Host '=== package-windows-setup.ps1 ==='
Write-Host ("Stage    : {0}" -f $Stage)
Write-Host ("Version  : {0}" -f $version)
Write-Host ("Compiler : {0}" -f $Compiler)
& $Compiler /Qp "/DStage=$Stage" "/DVersion=$version" "/DNumericVersion=$numericVersion" "/DAppId=$AppId" "/DOutputDir=$OutputDir" "/DOutputName=$name" (Join-Path $PSScriptRoot 'windows-setup\RvtMcp.Setup.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE" }

$exe = Join-Path $OutputDir "$name.exe"
$hash = Get-Sha256Lower $exe
Set-Content -LiteralPath "$exe.sha256" -Value ("{0}  {1}" -f $hash, (Split-Path -Leaf $exe)) -Encoding ascii -NoNewline
Write-Host ("Output   : {0}" -f $exe)
Write-Host ("SHA-256  : {0}" -f $hash)
