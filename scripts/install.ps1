#Requires -Version 5.1
<#
.SYNOPSIS
  Install, update or uninstall the RvtMcp Revit add-ins and MCP server.

.DESCRIPTION
  In a client setup ZIP, this script installs:
    - the matching per-Revit add-in from plugins/ for every installed Revit
      2022-2027 (a year counts when its Revit.exe exists)
    - the self-contained MCP server from server/ at the fixed path
      %LOCALAPPDATA%\Bimwright\rvt-mcp\server\current\rvt-mcp.exe
    - a default %LOCALAPPDATA%\Bimwright\rvt-mcp\rvtmcp.config.json with
      toolsets=["all"] (skipped when the file already sets toolsets)

  An existing %LOCALAPPDATA%\RvtMcp\ data folder is moved whole to
  %LOCALAPPDATA%\Bimwright\rvt-mcp\ before anything else is written (Revit and
  MCP clients using rvt-mcp must be closed); when both folders exist the
  install stops so nothing is merged silently.

  It changes MCP client configs only for the clients named with -Client
  (BW-INSTALL-001): without -Client it reports the detected clients and the
  server path to configure. Config edits are minimal text edits (JSONC comments
  survive) with a <config>.bak backup first; custom launchers and legacy
  bimwright-rvt* entries are reported but never replaced. Updating keeps the
  server path, so configured clients only need a restart.

  -Inspect reports the machine state and the install plan without changing
  anything. -ResultPath writes a JSON result (schema bimwright.install/v1);
  the exit code says what happened: 0 ok, 1 error, 2 invalid arguments,
  10 Revit running, 11 blocked, 20 package invalid, 30 no compatible Revit
  year, 40 partial, 50 failed and rolled back, 60 needs repair.

  Every replacement is recorded and rolled back on error. Other add-in
  manifests carrying RvtMcp's AddInId (Bimwright-era copies) are removed; a
  machine-wide copy blocks the install. With -Years only those Revit years
  change: another year that already has rvt-mcp keeps its add-in, with a warning
  when it does not match the new server. Without -Years every year that has
  rvt-mcp is updated, or dropped with a warning when the package lacks it. The installed
  add-ins are verified against the package and the server is started once with
  --help.

  It also remains compatible with the older plugin-only release layout where
  per-Revit plugin ZIPs sit beside this script.

.PARAMETER SourceDir
  Setup root or plugin ZIP source directory. Defaults to the current setup root
  when server/ or plugins/ exists beside this script; otherwise defaults to
  build/plugin-zip/ relative to the repo root.

.PARAMETER Years
  Revit years to install or update, as a comma list (2022-2027). Other years are
  left as they are. Omitted: every detected Revit and every year that already
  has rvt-mcp.

.PARAMETER Uninstall
  Remove the RvtMcp add-ins for every Revit year 2022-2027 (or -Years),
  including other manifests carrying RvtMcp's AddInId. The server and user data
  stay; use uninstall-all.ps1 for a full removal.

.PARAMETER Client
  MCP clients to configure after installing: a comma list of client names
  (claude, codex, grok, cursor, vscode, ...), or 'all' (alias 'auto') for
  every detected client. Omitted or 'none': no client config is changed.
  Claude Desktop uses the .mcpb extension instead. Every edit is previewed
  under -WhatIf and backed up to <config>.bak first. With -Uninstall, removes
  the rvt-mcp entry from the named clients.

.PARAMETER WireClient
  Deprecated alias of -Client; merged into the client list if passed.

.PARAMETER PruneOldServers
  Remove legacy version-named server copies (for example 0.6.2\) beside
  current\ after a successful install. Copies that are running or still
  referenced by a client are kept.

.PARAMETER Inspect
  Report the machine state and the install plan; change nothing.

.PARAMETER ResultPath
  Write the result as JSON (schema bimwright.install/v1) to this file, outside
  the setup folder.

.EXAMPLE
  pwsh .\install.ps1 -Inspect -ResultPath $env:TEMP\rvt-mcp-plan.json
  pwsh .\install.ps1 -WhatIf
  pwsh .\install.ps1                        # add-ins and server; no client config change
  pwsh .\install.ps1 -Client cursor,claude  # also configure specific clients
  pwsh .\install.ps1 -Client all            # configure every detected client
  pwsh .\install.ps1 -Years 2024,2025
  pwsh .\install.ps1 -Uninstall -Client cursor
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$SourceDir,
    [switch]$Uninstall,
    [string[]]$Years,          # 2022-2027; validated by Resolve-YearsArgument
    [string[]]$Client = @(),   # validated by Resolve-ClientArgument
    [string]$WireClient,
    [string]$ServerInstallRoot,
    [switch]$PruneOldServers,
    [switch]$Inspect,
    [string]$ResultPath
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'install-contract.ps1')
$script:bwResult = New-BwInstallResult 'rvt-mcp' $(if ($Inspect) { 'inspect' } elseif ($Uninstall) { 'uninstall' } else { 'install' })
# Every terminating error ends here: record it, write -ResultPath, exit with its code.
trap { Complete-BwInstallFailure $_ $ResultPath }
Assert-BwResultPathOutside $PSScriptRoot
if ($Inspect -and $Uninstall) { throw (New-BwInstallError 'invalid_arguments' 'INVALID_ARGUMENT' 'Use -Inspect without -Uninstall.') }

if (-not $SourceDir) {
    $hasSetupLayout = (Test-Path (Join-Path $PSScriptRoot 'server')) -or (Test-Path (Join-Path $PSScriptRoot 'plugins'))
    if ($hasSetupLayout) {
        $SourceDir = $PSScriptRoot
    } else {
        $repoRoot = Split-Path -Parent $PSScriptRoot
        $SourceDir = Join-Path $repoRoot 'build\plugin-zip'
    }
}

if (Test-Path $SourceDir) {
    $SourceDir = (Resolve-Path $SourceDir).Path
    Assert-BwResultPathOutside $SourceDir
}

$pluginSourceDir = if (Test-Path (Join-Path $SourceDir 'plugins')) {
    Join-Path $SourceDir 'plugins'
} else {
    $SourceDir
}

$serverSourceDir = if (Test-Path (Join-Path $SourceDir 'server')) {
    Join-Path $SourceDir 'server'
} else {
    $null
}

$manifestPath = Join-Path $SourceDir 'manifest.json'
$manifest = $null
$setupVersion = 'dev'
if (Test-Path $manifestPath) {
    try {
        $manifest = Get-Content -Raw -Path $manifestPath | ConvertFrom-Json
        if ($manifest.version) { $setupVersion = [string]$manifest.version }
    } catch {
        throw (New-BwInstallError 'package_invalid' 'PACKAGE_INVALID' ("[setup] could not parse manifest.json: {0}" -f $_.Exception.Message))
    }
}
if ($setupVersion -notmatch '^v?\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$' -and $setupVersion -ne 'dev') {
    throw (New-BwInstallError 'package_invalid' 'PACKAGE_INVALID' '[setup] Invalid version in manifest.json.')
}

# Fixed path for every version: MCP clients are configured once and an update
# only replaces the files behind it.
if (-not $ServerInstallRoot) {
    $ServerInstallRoot = Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp\server\current'
}

# A year counts only when Revit.exe exists: registry keys survive uninstalls.
function Get-InstalledRevitYears([string]$RegistryRoot = 'HKLM:\SOFTWARE\Autodesk\Revit', [string]$ProgramFilesRoot = $env:ProgramFiles) {
    $detected = @()
    foreach ($year in 2022..2027) {
        $candidates = @()
        $yearKey = Join-Path $RegistryRoot "$year"
        if (Test-Path -LiteralPath $yearKey) {
            foreach ($sub in Get-ChildItem -LiteralPath $yearKey -ErrorAction SilentlyContinue) {
                $location = (Get-ItemProperty -LiteralPath $sub.PSPath -ErrorAction SilentlyContinue).InstallationLocation
                if ($location) { $candidates += (Join-Path $location 'Revit.exe') }
            }
        }
        if ($ProgramFilesRoot) { $candidates += (Join-Path $ProgramFilesRoot "Autodesk\Revit $year\Revit.exe") }
        if (@($candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf }).Count) { $detected += $year }
    }
    return $detected
}

function Get-AddinsRoot([int]$year) {
    return Join-Path $env:APPDATA ("Autodesk\Revit\Addins\{0}" -f $year)
}

function Get-MachineAddinsRoot([int]$year) {
    return Join-Path $env:ProgramData ("Autodesk\Revit\Addins\{0}" -f $year)
}

# Unreadable or malformed manifests belong to someone else: return $null, never throw.
function Read-AddinManifest([string]$Path) {
    try { [xml]$xml = [IO.File]::ReadAllText($Path) } catch { return $null }
    $ids = @(); $assemblies = @()
    try {
        foreach ($node in @($xml.SelectNodes('//AddIn'))) {
            foreach ($name in 'AddInId', 'ClientId') {
                $value = $node.SelectSingleNode($name)
                if ($value -and $value.InnerText) { $ids += $value.InnerText.Trim().Trim('{', '}').ToLowerInvariant() }
            }
            $assembly = $node.SelectSingleNode('Assembly')
            if ($assembly -and $assembly.InnerText) {
                $asm = $assembly.InnerText.Trim()
                if (-not [IO.Path]::IsPathRooted($asm)) { $asm = Join-Path (Split-Path -Parent $Path) $asm }
                $assemblies += [IO.Path]::GetFullPath($asm)
            }
        }
    } catch { return $null }
    return [pscustomobject]@{ Ids = $ids; Assemblies = $assemblies }
}

function Find-RvtMcpManifests([string]$Folder, [int]$Year) {
    if (-not $Folder -or -not (Test-Path -LiteralPath $Folder -PathType Container)) { return @() }
    $id = Get-RvtMcpAddinId $Year
    $found = @()
    foreach ($file in Get-ChildItem -LiteralPath $Folder -Filter '*.addin' -File -ErrorAction SilentlyContinue) {
        $manifest = Read-AddinManifest $file.FullName
        if ($manifest -and ($manifest.Ids -contains $id)) { $found += $file.FullName }
    }
    return $found
}

# Other manifests in the year folder that carry RvtMcp's AddInId (Bimwright-era
# copies, stray duplicates), plus assembly folders directly under the year
# folder that only those manifests use. Revit loads one manifest per AddInId,
# so a leftover could silently shadow the add-in being installed.
function Get-DuplicateAddinItems([int]$Year, [string]$AddinsRoot, [string]$KeepManifest) {
    if (-not (Test-Path -LiteralPath $AddinsRoot -PathType Container)) { return @() }
    $keep = [IO.Path]::GetFullPath($KeepManifest)
    $dupes = @(Find-RvtMcpManifests -Folder $AddinsRoot -Year $Year | Where-Object { $_ -ne $keep })
    if ($dupes.Count -eq 0) { return @() }
    $root = [IO.Path]::GetFullPath($AddinsRoot).TrimEnd('\')
    $stillUsed = @()
    foreach ($file in Get-ChildItem -LiteralPath $AddinsRoot -Filter '*.addin' -File) {
        if ($dupes -contains $file.FullName) { continue }
        $manifest = Read-AddinManifest $file.FullName
        if ($manifest) { $stillUsed += $manifest.Assemblies }
    }
    $items = @()
    foreach ($dupe in $dupes) {
        $items += $dupe
        foreach ($asm in (Read-AddinManifest $dupe).Assemblies) {
            $dir = Split-Path -Parent $asm
            if ((Split-Path -Parent $dir) -ne $root -or (Split-Path -Leaf $dir) -eq 'RvtMcp') { continue }
            if (@($stillUsed | Where-Object { $_.StartsWith($dir + '\', [StringComparison]::OrdinalIgnoreCase) }).Count) { continue }
            if ((Test-Path -LiteralPath $dir -PathType Container) -and $items -notcontains $dir) { $items += $dir }
        }
    }
    return $items
}

function Find-ServerSourceExe {
    param([string]$ServerDir)
    if (-not $ServerDir) { return $null }
    $preferred = Join-Path $ServerDir 'rvt-mcp.exe'
    if (Test-Path $preferred) { return $preferred }
    $fallback = Join-Path $ServerDir 'RvtMcp.Server.exe'
    if (Test-Path $fallback) { return $fallback }
    return $null
}

function Get-RvtMcpAddinId([int]$Year) {
    # Product identity, unchanged since v0.1.0: Bimwright-era manifests carry the same IDs.
    $ids = @{
        2022 = 'ee3a01ad-2e01-4a8d-825e-3b24d56075d5'
        2023 = '43bec7a5-3c7d-4547-9b4a-80b7914d6258'
        2024 = '460442af-5b1e-4bf8-9f50-f27047ace447'
        2025 = '5de5a098-6d35-41cd-9280-91380d4f5d46'
        2026 = '5e077288-82fd-4b2f-9f4e-a1849c38bb00'
        2027 = 'd50b0e16-5a4e-47e6-87ea-fa2890c758e3'
    }
    if (-not $ids.ContainsKey($Year)) { throw "No RvtMcp AddInId for Revit $Year." }
    return $ids[$Year]
}

function Get-AgentsGuidePath([string]$ScriptRoot) {
    if ($ScriptRoot) {
        foreach ($candidate in @((Join-Path $ScriptRoot 'AGENTS.md'), (Join-Path (Split-Path -Parent $ScriptRoot) 'AGENTS.md'))) {
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { return $candidate }
        }
    }
    return 'https://github.com/bimwright/rvt-mcp/blob/master/AGENTS.md'
}

# Refuse linked paths (junctions/symlinks) when mutating install targets or configs.
function Assert-SetupPlainPath([string]$Path) {
    for ($at = [IO.Path]::GetFullPath($Path); $at; $at = [IO.Path]::GetDirectoryName($at)) {
        if ((Test-Path -LiteralPath $at) -and (([IO.File]::GetAttributes($at) -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
            throw "Setup refuses linked paths: $at"
        }
    }
}

# Every backup is beside its target. Never delete a caller-supplied directory
# unless it is a recorded target of this transaction or our unique staging area.
function Remove-InstallPath([string]$Path) {
    $full = [IO.Path]::GetFullPath($Path)
    Assert-SetupPlainPath $full
    $allowed = @($script:installStage)
    foreach ($change in $script:installChanges) { $allowed += $change.Path; $allowed += $change.Backup }
    if ($full -notin $allowed -or $full.TrimEnd('\') -eq [IO.Path]::GetPathRoot($full).TrimEnd('\')) {
        throw "Refusing cleanup outside this install transaction: $full"
    }
    if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full -Recurse -Force }
}

# Create a missing parent chain and record each directory it creates: a failed
# first install removes them again once empty (IC-LAY-02).
function New-InstallParent([string]$Directory) {
    $created = @()
    $dir = $Directory
    while ($dir -and -not (Test-Path -LiteralPath $dir)) { $created += $dir; $dir = Split-Path -Parent $dir }
    New-Item -ItemType Directory -Path $Directory -Force | Out-Null
    if ($null -eq $script:installChanges) { return }
    for ($i = $created.Count - 1; $i -ge 0; $i--) {
        $script:installChanges.Add([pscustomobject]@{Kind='CreatedDir'; Path=$created[$i]; Backup=$null})
    }
}

# Moves every entry of $From into $To one by one; a running server exe can be
# renamed even when its folder cannot. On failure the entries already moved go
# back, a $To created here is removed again, and the error is rethrown.
function Move-DirectoryContents([string]$From, [string]$To) {
    Assert-SetupPlainPath $From
    Assert-SetupPlainPath $To
    $created = -not (Test-Path -LiteralPath $To)
    New-Item -ItemType Directory -Path $To -Force | Out-Null
    $moved = @()
    try {
        foreach ($entry in @([IO.Directory]::GetFileSystemEntries($From))) {
            Assert-SetupPlainPath $entry
            $target = Join-Path $To ([IO.Path]::GetFileName($entry))
            Move-Item -LiteralPath $entry -Destination $target -ErrorAction Stop
            $moved += ,@($entry, $target)
        }
    } catch {
        for ($i = $moved.Count - 1; $i -ge 0; $i--) {
            try { Move-Item -LiteralPath $moved[$i][1] -Destination $moved[$i][0] -ErrorAction Stop } catch { Write-Warning "Could not move $($moved[$i][1]) back: $_" }
        }
        if ($created -and -not @([IO.Directory]::GetFileSystemEntries($To)).Count) { [IO.Directory]::Delete($To) }
        throw
    }
}

function Set-InstallPath([string]$Source, [string]$Destination) {
    $full = [IO.Path]::GetFullPath($Destination)
    Assert-SetupPlainPath $Source
    Assert-SetupPlainPath $full
    if ($full.TrimEnd('\') -eq [IO.Path]::GetPathRoot($full).TrimEnd('\')) { throw 'Cannot install into a drive root.' }
    New-InstallParent (Split-Path -Parent $full)
    $backup = $null
    $inPlace = $false
    if (Test-Path -LiteralPath $full) {
        $backup = $full + '.rvtmcp-rollback-' + [guid]::NewGuid().ToString('N')
        try { Move-Item -LiteralPath $full -Destination $backup -ErrorAction Stop }
        catch {
            # A client that starts the server with server\current as its working
            # directory (Claude Desktop) holds that folder: it cannot be renamed or
            # deleted while the server runs, but the files in it can move
            # (IC-HST-03). Keep the folder and swap its content instead.
            if (-not [IO.Directory]::Exists($full) -or (Test-Path -LiteralPath $backup)) { throw }
            Move-DirectoryContents $full $backup
            $inPlace = $true
        }
    }
    $script:installChanges.Add([pscustomobject]@{Path=$full;Backup=$backup;InPlace=$inPlace})
    if ($inPlace) {
        Move-DirectoryContents $Source $full
        [IO.Directory]::Delete($Source)
    } else {
        Move-Item -LiteralPath $Source -Destination $full
    }
}

# Uninstall has no transaction: a locked file must not stop the run half way.
# Record it; the result reports the year as failed and the run as partial.
function Remove-UninstallPath([string]$Path) {
    try { Remove-Item -LiteralPath $Path -Recurse -Force }
    catch { Add-BwResultItem 'errors' ([ordered]@{ code = 'REMOVE_FAILED'; message = "Could not fully remove ${Path}: $($_.Exception.Message)" }) }
}

# File snapshots do not move an active config out of place. Preserve bytes and
# attributes, and keep unique recovery copies until the whole install succeeds.
function Register-InstallFile([string]$Path) {
    if ($null -eq $script:installChanges) { return }
    $full = [IO.Path]::GetFullPath($Path)
    Assert-SetupPlainPath $full
    if (@($script:installChanges | Where-Object { $_.PSObject.Properties['Kind'] -and $_.Kind -eq 'File' -and $_.Path -eq $full }).Count) { return }
    $backup = $null; $hash = $null; $attributes = $null
    if (Test-Path -LiteralPath $full) {
        if (-not [IO.File]::Exists($full)) { throw "Expected a config file: $full" }
        $backup = $full + '.rvtmcp-rollback-' + [guid]::NewGuid().ToString('N')
        Copy-Item -LiteralPath $full -Destination $backup
        $hash = Get-FileSha256 $backup
        $attributes = [IO.File]::GetAttributes($full)
    }
    $script:installChanges.Add([pscustomobject]@{Kind='File';Path=$full;Backup=$backup;Hash=$hash;Attributes=$attributes})
}

function Write-InstallText([string]$Path, [string]$Text) {
    $full = [IO.Path]::GetFullPath($Path)
    Assert-SetupPlainPath $full
    New-InstallParent (Split-Path -Parent $full)
    Register-InstallFile $full
    $temporary = $full + '.tmp-' + [guid]::NewGuid().ToString('N')
    try {
        [IO.File]::WriteAllText($temporary, $Text, (New-Object Text.UTF8Encoding($false)))
        if ([IO.File]::Exists($full)) {
            if (([IO.File]::GetAttributes($full) -band [IO.FileAttributes]::ReadOnly) -ne 0) {
                throw (New-Object System.UnauthorizedAccessException "File is read-only: $full")
            }
            $replaced = $false
            for ($attempt = 0; $attempt -lt 6 -and -not $replaced; $attempt++) {
                try {
                    [IO.File]::Replace($temporary, $full, [System.Management.Automation.Language.NullString]::Value)
                    $replaced = $true
                } catch [System.IO.IOException] {
                    if ($attempt -ge 5) { throw }
                    Start-Sleep -Milliseconds (50 * ($attempt + 1))
                }
            }
        } else { [IO.File]::Move($temporary, $full) }
    } finally { if ([IO.File]::Exists($temporary)) { Remove-Item -LiteralPath $temporary -Force } }
}

function Move-ToRollback([string]$Path) {
    $full = [IO.Path]::GetFullPath($Path)
    Assert-SetupPlainPath $full
    $backup = $full + '.rvtmcp-rollback-' + [guid]::NewGuid().ToString('N')
    Move-Item -LiteralPath $full -Destination $backup
    $script:installChanges.Add([pscustomobject]@{Path=$full;Backup=$backup;InPlace=$false})
}

# Live image path of a running process: a running server exe that was moved
# into a rollback folder still reports its old launch path in Process.Path.
# The lookup lives in install-contract.ps1 (Get-BwProcessImagePath).
function Get-RvtProcessImagePath($Process) {
    Get-BwProcessImagePath $Process
}

function Test-RvtExecutableRunning([string]$Path) {
    if (-not $Path) { return $false }
    $name = [IO.Path]::GetFileNameWithoutExtension($Path)
    $full = [IO.Path]::GetFullPath($Path)
    foreach ($process in @(Get-Process -Name $name -ErrorAction SilentlyContinue)) {
        $processPath = Get-RvtProcessImagePath $process
        if ($processPath -and [string]::Equals([IO.Path]::GetFullPath($processPath), $full, [StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    return $false
}

# Executables of rvt-mcp servers running from a folder under $Root. Such a
# server keeps the folder from being moved, and would keep writing its data
# there while it moves (IC-HST-03).
function Get-ServerProcessPathsUnder([string]$Root) {
    $prefix = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    @(foreach ($process in @(Get-Process -Name 'rvt-mcp', 'RvtMcp.Server' -ErrorAction SilentlyContinue)) {
        $path = Get-RvtProcessImagePath $process
        if ($path -and ([IO.Path]::GetFullPath($path)).StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { $path }
    }) | Sort-Object -Unique
}

function Complete-LegacyMigration {
    if (-not $script:legacyRootRelocated) { return }
    $marker = Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp\.migrated-from-rvtmcp-v2'
    if (-not (Test-Path -LiteralPath $marker)) {
        Write-InstallText $marker ([DateTime]::UtcNow.ToString('o'))
    }
}

# Pre-rename installs kept every per-user file under %LOCALAPPDATA%\RvtMcp\,
# server copies nested as rvt\server\<name>. The product root is now
# %LOCALAPPDATA%\Bimwright\rvt-mcp\. The old tree is moved whole - a rename,
# never a copy - so data stays byte-identical, then the nested rvt\server is
# flattened to server\. Each rename is recorded as a Relocate entry so a failed
# install restores the old folder exactly; Remove-InstallPath never sees these
# entries, so neither root can be deleted by the transaction.
function Move-LegacyProductRoot {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([string]$LocalAppData = $env:LOCALAPPDATA)
    $oldRoot = Join-Path $LocalAppData 'RvtMcp'
    $newRoot = Join-Path $LocalAppData 'Bimwright\rvt-mcp'
    Assert-SetupPlainPath $oldRoot
    Assert-SetupPlainPath $newRoot
    if (-not (Test-Path -LiteralPath $oldRoot -PathType Container)) { return }
    if (Test-Path -LiteralPath $newRoot) {
        # Runtime migration copies user data and retains the source as recovery data.
        if (Test-Path -LiteralPath (Join-Path $newRoot '.migrated-from-rvtmcp-v2') -PathType Leaf) {
            Write-Host "[migrate] completed migration marker found; keeping current data and legacy recovery files."
            return
        }
        if ($WhatIfPreference) {
            Write-Warning "[migration] blocked: both $oldRoot and $newRoot exist without a completed migration marker. Actual installation will stop; continuing the client preview without changing data."
            Add-BwWarning 'LEGACY_ROOT_CONFLICT' "Both $oldRoot and $newRoot exist without a completed migration marker; an install would stop with exit code 11."
            return
        }
        throw (New-BwInstallError 'blocked' 'LEGACY_ROOT_CONFLICT' "Both $oldRoot and $newRoot exist. Move or remove one of them manually, then run the installer again - nothing was changed.")
    }
    $running = @(Get-ServerProcessPathsUnder $oldRoot)
    if ($running.Count) {
        Add-BwNextStep 'RESTART_CLIENT' "Close the MCP clients that run rvt-mcp from $oldRoot, then run the installer again."
        if ($WhatIfPreference) {
            Write-Warning "[migration] blocked: an rvt-mcp server is running from $oldRoot ($($running -join ', ')). Close MCP clients using rvt-mcp before running the real install."
            Add-BwWarning 'LEGACY_ROOT_IN_USE' ("An rvt-mcp server is running from {0}; an install would stop with exit code 11 until the MCP clients that use it are closed." -f $oldRoot)
            return
        }
        throw (New-BwInstallError 'blocked' 'LEGACY_ROOT_IN_USE' ("An rvt-mcp server is running from {0} ({1}), so that folder cannot be moved to {2}. Close the MCP clients that use rvt-mcp, then run the installer again - nothing was changed." -f $oldRoot, ($running -join ', '), $newRoot))
    }
    $nestedServer = Join-Path $newRoot 'rvt\server'
    $flatServer = Join-Path $newRoot 'server'
    $closeHint = 'Close Revit and any MCP clients using rvt-mcp, then run the installer again.'
    if (-not $PSCmdlet.ShouldProcess("$oldRoot -> $newRoot", 'Relocate legacy rvt-mcp data folder')) {
        Write-Host ("[migrate] preview move {0} -> {1}" -f $oldRoot, $newRoot)
        if ((Test-Path -LiteralPath (Join-Path $oldRoot 'rvt\server') -PathType Container)) {
            Write-Host ("[migrate] preview move {0} -> {1}" -f (Join-Path $oldRoot 'rvt\server'), $flatServer)
        }
        return
    }
    $familyParent = Split-Path -Parent $newRoot
    $createdFamilyParent = -not (Test-Path -LiteralPath $familyParent)
    New-Item -ItemType Directory -Path $familyParent -Force | Out-Null
    try {
        Move-Item -LiteralPath $oldRoot -Destination $newRoot
    } catch {
        throw ("Could not move {0} to {1}: {2} {3} Nothing was changed." -f $oldRoot, $newRoot, $_.Exception.Message, $closeHint)
    }
    $script:installChanges.Add([pscustomobject]@{Kind='Relocate'; From=$oldRoot; To=$newRoot; CreatedParent=$(if ($createdFamilyParent) { $familyParent } else { $null })})
    $script:legacyRootRelocated = $true
    Write-Host ("[migrate] moved {0} -> {1}" -f $oldRoot, $newRoot)
    if ((Test-Path -LiteralPath $nestedServer -PathType Container) -and -not (Test-Path -LiteralPath $flatServer)) {
        try {
            Move-Item -LiteralPath $nestedServer -Destination $flatServer
        } catch {
            throw ("Could not move {0} to {1}: {2} {3}" -f $nestedServer, $flatServer, $_.Exception.Message, $closeHint)
        }
        $script:installChanges.Add([pscustomobject]@{Kind='Relocate'; From=$nestedServer; To=$flatServer})
        Write-Host ("[migrate] flattened {0} -> {1}" -f $nestedServer, $flatServer)
    }
}

function Undo-InstallChanges {
    $failures = @()
    for ($i = $script:installChanges.Count - 1; $i -ge 0; $i--) {
        $change = $script:installChanges[$i]
        $kind = if ($change.PSObject.Properties['Kind']) { $change.Kind } else { $null }
        try {
            if ($kind -eq 'Relocate') {
                if (Test-Path -LiteralPath $change.To) { Move-Item -LiteralPath $change.To -Destination $change.From }
                # Roll back a family parent we created once it is empty again;
                # sibling products or pre-existing content keep it alive.
                if ($change.PSObject.Properties['CreatedParent'] -and $change.CreatedParent -and
                    (Test-Path -LiteralPath $change.CreatedParent -PathType Container) -and
                    @(Get-ChildItem -LiteralPath $change.CreatedParent -Force -ErrorAction SilentlyContinue).Count -eq 0) {
                    Remove-Item -LiteralPath $change.CreatedParent -Recurse -Force
                }
            } elseif ($kind -eq 'CreatedDir') {
                # Only an empty directory goes: anything left in it is someone's.
                if ((Test-Path -LiteralPath $change.Path -PathType Container) -and
                    @(Get-ChildItem -LiteralPath $change.Path -Force -ErrorAction SilentlyContinue).Count -eq 0) {
                    Remove-Item -LiteralPath $change.Path -Force
                }
            } elseif ($kind -eq 'File') {
                Assert-SetupPlainPath $change.Path
                if ($change.Backup) {
                    Assert-SetupPlainPath $change.Backup
                    if ((Get-FileSha256 $change.Backup) -ne $change.Hash) { throw 'Recovery backup checksum mismatch; target was not overwritten.' }
                    if (-not [IO.File]::Exists($change.Path) -or (Get-FileSha256 $change.Path) -ne $change.Hash) {
                        Copy-Item -LiteralPath $change.Backup -Destination $change.Path -Force
                    }
                    [IO.File]::SetAttributes($change.Path, $change.Attributes)
                    if ((Get-FileSha256 $change.Path) -ne $change.Hash) { throw 'Restored file hash mismatch.' }
                    Remove-InstallPath $change.Backup
                } else { Remove-InstallPath $change.Path }
            } elseif ($change.PSObject.Properties['InPlace'] -and $change.InPlace) {
                # The folder stays (a client may run the server from it): swap the content back.
                foreach ($entry in @([IO.Directory]::GetFileSystemEntries($change.Path))) {
                    Assert-SetupPlainPath $entry
                    Remove-Item -LiteralPath $entry -Recurse -Force
                }
                Move-DirectoryContents $change.Backup $change.Path
                [IO.Directory]::Delete($change.Backup)
            } else {
                Remove-InstallPath $change.Path
                if ($change.Backup) { Move-Item -LiteralPath $change.Backup -Destination $change.Path }
            }
        } catch {
            if ($kind -eq 'Relocate') {
                $failures += "$($change.To): $_ (restore to $($change.From))"
            } else {
                $failures += "$($change.Path): $_ (backup: $($change.Backup))"
            }
        }
    }
    if ($failures.Count) { throw ("Rollback incomplete; retain backup files and restore manually:`n" + ($failures -join "`n")) }
}

function Assert-RevitClosed {
    if (@(Get-Process -Name Revit -ErrorAction SilentlyContinue).Count) {
        Add-BwNextStep 'CLOSE_HOST' 'Close every Revit window, then run the installer again.'
        throw (New-BwInstallError 'host_running' 'HOST_RUNNING' 'Revit running. Close every Revit window before installing or uninstalling plugins; no files have been replaced.')
    }
}

function Assert-PluginArchive([string]$Zip, [string]$AddinFile, [int]$Year) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName -match '(^[\\/]|:|(^|[\\/])\.\.([\\/]|$))') { throw "Unsafe ZIP entry: $($entry.FullName)" }
        }
        if (@($archive.Entries | Where-Object { $_.FullName -eq $AddinFile }).Count -ne 1 -or
            @($archive.Entries | Where-Object { $_.FullName -eq 'RvtMcp.Plugin.dll' }).Count -ne 1) {
            throw "Invalid plugin ZIP $Zip : expected root $AddinFile and RvtMcp.Plugin.dll."
        }
        # The manifest must carry this year's RvtMcp AddInId and point at the
        # plugin folder the installer creates.
        $entry = @($archive.Entries | Where-Object { $_.FullName -eq $AddinFile })[0]
        $reader = New-Object IO.StreamReader($entry.Open())
        try { $text = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $valid = $false
        try {
            [xml]$xml = $text
            $nodes = @($xml.SelectNodes('//AddIn'))
            $valid = $nodes.Count -eq 1 -and
                $nodes[0].SelectSingleNode('AddInId').InnerText.Trim().Trim('{', '}').ToLowerInvariant() -eq (Get-RvtMcpAddinId $Year) -and
                $nodes[0].SelectSingleNode('Assembly').InnerText.Trim() -eq 'RvtMcp\RvtMcp.Plugin.dll'
        } catch { $valid = $false }
        if (-not $valid) { throw "Plugin ZIP for Revit $Year has an unexpected add-in manifest: $Zip" }
    } finally { $archive.Dispose() }
}

function Expand-PluginArchive([string]$Zip, [string]$Destination) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    # Use the 2-argument .NET Framework 4.8 / .NET 8+ overload directly instead
    # of Expand-Archive, which fails under Windows PowerShell 5.1 when a parent
    # process passes PowerShell 7's Microsoft.PowerShell.Archive on PSModulePath.
    [IO.Compression.ZipFile]::ExtractToDirectory([IO.Path]::GetFullPath($Zip), [IO.Path]::GetFullPath($Destination))
}

function Assert-SetupManifest([string]$Root, $Manifest) {
    if (-not $Manifest) { return } # Legacy plugin-only ZIP layout has no manifest.
    if (-not $Manifest.files) { throw 'Setup manifest has no file checksums.' }
    $prefix = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    foreach ($file in $Manifest.files) {
        $path = [IO.Path]::GetFullPath((Join-Path $Root $file.path))
        if (-not $path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw "Invalid manifest path: $($file.path)" }
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Setup file missing: $($file.path)" }
        # Get-FileHash's provider reads honor inherited WhatIf in Windows
        # PowerShell 5.1. Hash directly so previews still validate actual bytes.
        $stream = [IO.File]::OpenRead($path)
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
        finally { $sha.Dispose(); $stream.Dispose() }
        if ($hash -ne $file.sha256) {
            throw "Setup checksum failed: $($file.path). Download and extract the setup ZIP again."
        }
    }
    # A file the manifest does not list is not from this release (IC-PKG-04).
    $listed = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $Manifest.files) { [void]$listed.Add(([string]$file.path).Replace('\', '/')) }
    foreach ($file in @(Get-ChildItem -LiteralPath $Root -File -Recurse -Force)) {
        $relative = $file.FullName.Substring($prefix.Length).Replace('\', '/')
        if ($relative -ne 'manifest.json' -and -not $listed.Contains($relative)) {
            throw "Unlisted Setup file: $relative. Extract the setup ZIP into an empty folder."
        }
    }
}

function Get-StreamSha256($Stream) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Stream)).Replace('-', '') } finally { $sha.Dispose() }
}

function Get-FileSha256([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try { return Get-StreamSha256 $stream } finally { $stream.Dispose() }
}

# The installed add-in must be exactly what the package holds, and it must be
# the only manifest carrying RvtMcp's AddInId for that Revit year.
function Assert-InstalledPlugin([int]$Year, [string]$Zip, [string]$AddinPath, [string]$PluginDir) {
    $prefix = "Add-in verification failed for Revit ${Year}:"
    $addinFull = [IO.Path]::GetFullPath($AddinPath)
    $manifests = @(Find-RvtMcpManifests -Folder (Split-Path -Parent $addinFull) -Year $Year) + @(Find-RvtMcpManifests -Folder (Get-MachineAddinsRoot $Year) -Year $Year)
    if ($manifests.Count -ne 1 -or $manifests[0] -ne $addinFull) {
        throw "$prefix expected exactly one manifest with RvtMcp's AddInId at $addinFull, found: $($manifests -join ', ')"
    }
    foreach ($asm in (Read-AddinManifest $addinFull).Assemblies) {
        if (-not (Test-Path -LiteralPath $asm -PathType Leaf)) { throw "$prefix assembly not found: $asm" }
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        foreach ($entry in $archive.Entries) {
            if (-not $entry.Name) { continue } # directory entry
            $target = if ($entry.FullName -eq (Split-Path -Leaf $addinFull)) { $addinFull } else { Join-Path $PluginDir ($entry.FullName -replace '/', '\') }
            if (-not (Test-Path -LiteralPath $target -PathType Leaf)) { throw "$prefix missing file $target" }
            $expectedStream = $entry.Open()
            try { $expected = Get-StreamSha256 $expectedStream } finally { $expectedStream.Dispose() }
            $actualStream = [IO.File]::OpenRead($target)
            try { $actual = Get-StreamSha256 $actualStream } finally { $actualStream.Dispose() }
            if ($expected -ne $actual) { throw "$prefix $target differs from the package" }
        }
    } finally { $archive.Dispose() }
}

function Install-RvtMcpServer {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [string]$ServerDir,
        [string]$InstallRoot
    )
    $sourceExe = Find-ServerSourceExe -ServerDir $ServerDir
    if (-not $sourceExe) { return $null }

    $plannedExe = Join-Path $InstallRoot (Split-Path -Leaf $sourceExe)
    if ($PSCmdlet.ShouldProcess($InstallRoot, 'Install self-contained RvtMcp RVT server')) {
        Set-InstallPath -Source $ServerDir -Destination $InstallRoot
        Write-Host ("[server] installed -> {0}" -f $plannedExe)
    } else {
        Write-Host ("[server] preview install -> {0}" -f $plannedExe)
    }
    return $plannedExe
}

# --help returns before any side effect in src/server/Program.cs, so this only
# proves the installed executable can start (antivirus, policy, corruption).
function Test-ServerExecutable([string]$Path, [int]$TimeoutSeconds = 30, [string]$Arguments = '--help') {
    $hint = 'Antivirus or policy may have blocked it. Previous installation restored.'
    $psi = New-Object Diagnostics.ProcessStartInfo $Path
    $psi.Arguments = $Arguments
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    try { $process = [Diagnostics.Process]::Start($psi) }
    catch { throw ("Server executable could not start ({0}). {1}" -f $_.Exception.Message, $hint) }
    try {
        $null = $process.StandardOutput.ReadToEndAsync()
        $null = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            try { $process.Kill() } catch { }
            throw ("Server executable could not start (no exit after {0} s). {1}" -f $TimeoutSeconds, $hint)
        }
        if ($process.ExitCode -ne 0) { throw ("Server executable could not start (exit code {0}). {1}" -f $process.ExitCode, $hint) }
    } finally { $process.Dispose() }
}

function Get-OtherServerVersions([string]$InstallRoot) {
    $parent = Split-Path -Parent $InstallRoot
    if (-not $parent -or -not (Test-Path -LiteralPath $parent)) { return @() }
    $current = Split-Path -Leaf $InstallRoot
    return @(Get-ChildItem -LiteralPath $parent -Directory | Where-Object {
        $_.Name -ne $current -and $_.Name -match '^v?\d+\.\d+\.\d+([-+][A-Za-z0-9.-]+)?$'
    })
}

function Test-ServerCopy([string]$Dir) {
    return (Test-Path -LiteralPath (Join-Path $Dir 'rvt-mcp.exe')) -or (Test-Path -LiteralPath (Join-Path $Dir 'RvtMcp.Server.exe'))
}

# A running server's exe cannot be deleted. Probe it first so a copy that an
# MCP client still runs is kept whole instead of half-deleted.
function Remove-ServerCopy([string]$Dir) {
    foreach ($name in 'rvt-mcp.exe', 'RvtMcp.Server.exe') {
        $exe = Join-Path $Dir $name
        if (Test-Path -LiteralPath $exe) {
            try { Remove-Item -LiteralPath $exe -Force -ErrorAction Stop } catch { return $false }
        }
    }
    try { Remove-Item -LiteralPath $Dir -Recurse -Force -ErrorAction Stop; return $true }
    catch { Write-Warning ("Could not fully remove {0}: {1}" -f $Dir, $_.Exception.Message); return $false }
}

# Only names this installer creates: <name>.rvtmcp-rollback-<32 hex>.
function Get-LeftoverServerCopies([string]$ServerParent) {
    if (-not (Test-Path -LiteralPath $ServerParent -PathType Container)) { return @() }
    return @(Get-ChildItem -LiteralPath $ServerParent -Directory | Where-Object { $_.Name -match '^.+\.rvtmcp-rollback-[0-9a-f]{32}$' })
}

# Legacy version directories (from installers before server\current) are kept
# by default because clients may still point at them; -PruneOldServers opts
# into removal. Only version-shaped directories are touched (current\, dev\ and
# arbitrary names are preserved). Each move is recorded in the transaction:
# rollback restores them, and the post-install sweep deletes the backups with
# the exe-first rule. A locked directory is skipped, not fatal.
function Remove-StaleServerVersions {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([string]$InstallRoot)
    $dirs = @(Get-OtherServerVersions -InstallRoot $InstallRoot)
    if ($dirs.Count -eq 0) { return }
    $refsByCopy = Get-RvtOldServerReferences -InstallRoot $InstallRoot -CopyDirs @($dirs | ForEach-Object { $_.FullName })
    foreach ($dir in $dirs) {
        # IC-LAY-04: a copy a client still names, or one that runs, stays.
        $normDir = ConvertTo-RvtNormalizedPath $dir.FullName
        $refs = @()
        if ($normDir -and $refsByCopy.ContainsKey($normDir)) { $refs = @($refsByCopy[$normDir].ToArray()) }
        $isRunning = (Test-RvtExecutableRunning (Join-Path $dir.FullName 'rvt-mcp.exe')) -or
            (Test-RvtExecutableRunning (Join-Path $dir.FullName 'RvtMcp.Server.exe'))
        if ($refs.Count -or $isRunning) {
            Write-Warning ("[server] kept {0}: {1}" -f $dir.FullName, $(if ($refs.Count) { "still used by $($refs -join ', ')" } else { 'running' }))
            continue
        }
        if ($PSCmdlet.ShouldProcess($dir.FullName, 'Remove stale server version')) {
            $backup = "$($dir.FullName).rvtmcp-rollback-$([guid]::NewGuid().ToString('N'))"
            try {
                Move-Item -LiteralPath $dir.FullName -Destination $backup
                $script:installChanges.Add([pscustomobject]@{Path=$dir.FullName;Backup=$backup;InPlace=$false})
                Write-Host ("[server] removed stale version -> {0}" -f $dir.FullName)
            } catch {
                Write-Warning ("[server] could not remove stale version {0}: {1}" -f $dir.FullName, $_.Exception.Message)
            }
        } else {
            Write-Host ("[server] preview remove stale version -> {0}" -f $dir.FullName)
        }
    }
}

# ==== MCP client wiring (docs/mcp-client-wiring.md, scripted) ===========
# -Client wires the installed server into MCP clients after a successful
# install. File configs get a minimal text edit - never a JSON round-trip,
# so JSONC comments and key order survive - with a <path>.bak backup and a
# parse-check that restores the backup on failure. CLI clients go through
# their own `mcp add`. Nothing is touched unless -Client names it.
# The config entry key is always the literal 'rvt-mcp'.

# Per-client spec. Kind: cli (own `mcp` command), file (edit config),
# deeplink (no safe file path - hand the user a cherrystudio:// URL).
# RootKey/EntryKind describe the entry shape; DetectPaths/Paths use
# %USERPROFILE%/%APPDATA%/%LOCALAPPDATA% so tests can sandbox them.
function Get-McpClientSpecs {
    $up = $env:USERPROFILE; $la = $env:LOCALAPPDATA; $ra = $env:APPDATA
    $codexRoot = if ($env:CODEX_HOME) { $env:CODEX_HOME } else { Join-Path $up '.codex' }
    @(
        [pscustomobject]@{ Name='claude';    Kind='cli'; Cli='claude'; DetectPaths=@((Join-Path $up '.claude.json')); Paths=@((Join-Path $up '.claude.json')); RootKey='mcpServers'; EntryKind='standard' }
        [pscustomobject]@{ Name='codex';     Kind='cli'; Cli='codex';  Paths=@((Join-Path $codexRoot 'config.toml')); DetectPaths=@($codexRoot) }
        [pscustomobject]@{ Name='grok';      Kind='cli'; Cli='grok';   Paths=@((Join-Path $up '.grok\config.toml')); DetectPaths=@((Join-Path $up '.grok')) }
        # claude-desktop: MSIX keeps its virtualized Roaming under the package
        # LocalCache - the package family name varies by install channel, so
        # glob any name. Classic/native installers use %APPDATA%\Claude; the
        # AnthropicClaude installer still reads that same Roaming path.
        # Version 19 moved the MSIX data to Claude-Data\<package family> and no
        # longer reads the config it left behind (MovedPath).
        [pscustomobject]@{ Name='claude-desktop'; Kind='file'; EntryKind='standard'; RootKey='mcpServers'; ProcName='claude'; ProcPathLike='*WindowsApps*'; MovedPath=(Join-Path $la 'Claude-Data\*\claude_desktop_config.json'); Paths=@((Join-Path $la 'Packages\*\LocalCache\Roaming\Claude\claude_desktop_config.json'), (Join-Path $ra 'Claude\claude_desktop_config.json')); DetectPaths=@((Join-Path $la 'Packages\*\LocalCache\Roaming\Claude'), (Join-Path $ra 'Claude'), (Join-Path $la 'AnthropicClaude')) }
        [pscustomobject]@{ Name='cursor';    Kind='file'; EntryKind='standard'; RootKey='mcpServers'; Paths=@((Join-Path $up '.cursor\mcp.json'));            DetectPaths=@((Join-Path $up '.cursor')) }
        # Cline and Roo-style VS Code extensions keep their MCP settings under
        # globalStorage\<publisher>.<ext>\settings - first existing wins.
        [pscustomobject]@{ Name='cline';     Kind='file'; EntryKind='standard'; RootKey='mcpServers'; Paths=@((Join-Path $ra 'Code\User\globalStorage\saoudrizwan.claude-dev\settings\cline_mcp_settings.json'), (Join-Path $ra 'Code\User\globalStorage\rooveterinaryinc.roo-cline\settings\mcp_settings.json'), (Join-Path $ra 'Code\User\globalStorage\rooveterinaryinc.roo-cline\settings\cline_mcp_settings.json')); DetectPaths=@((Join-Path $ra 'Code\User\globalStorage\saoudrizwan.claude-dev'), (Join-Path $ra 'Code\User\globalStorage\rooveterinaryinc.roo-cline')) }
        [pscustomobject]@{ Name='gemini';    Kind='file'; EntryKind='standard'; RootKey='mcpServers'; Paths=@((Join-Path $up '.gemini\settings.json'));           DetectPaths=@((Join-Path $up '.gemini\settings.json')) }
        [pscustomobject]@{ Name='antigravity'; Kind='file'; EntryKind='standard'; RootKey='mcpServers'; Paths=@((Join-Path $up '.gemini\antigravity\mcp_config.json'), (Join-Path $up '.gemini\config\mcp_config.json')); DetectPaths=@((Join-Path $up '.gemini\antigravity'), (Join-Path $up '.gemini\config')) }
        [pscustomobject]@{ Name='devin';     Kind='file'; EntryKind='standard'; RootKey='mcpServers'; Paths=@((Join-Path $ra 'Devin\mcp_config.json'));              DetectPaths=@((Join-Path $ra 'Devin')) }
        [pscustomobject]@{ Name='lmstudio';  Kind='file'; EntryKind='standard'; RootKey='mcpServers'; Paths=@((Join-Path $up '.lmstudio\mcp.json'));                 DetectPaths=@((Join-Path $up '.lmstudio')) }
        [pscustomobject]@{ Name='kiro';      Kind='file'; EntryKind='standard'; RootKey='mcpServers'; Paths=@((Join-Path $up '.kiro\settings\mcp.json'));            DetectPaths=@((Join-Path $up '.kiro')) }
        [pscustomobject]@{ Name='qwen';      Kind='file'; EntryKind='standard'; RootKey='mcpServers'; Paths=@((Join-Path $up '.qwen\settings.json'));                DetectPaths=@((Join-Path $up '.qwen')) }
        [pscustomobject]@{ Name='windsurf';  Kind='file'; EntryKind='standard'; RootKey='mcpServers'; Paths=@((Join-Path $up '.codeium\windsurf\mcp_config.json'));  DetectPaths=@((Join-Path $up '.codeium\windsurf')) }
        [pscustomobject]@{ Name='opencode';  Kind='file'; EntryKind='opencode'; RootKey='mcp';        Paths=@((Join-Path $up '.config\opencode\opencode.json'));     DetectPaths=@((Join-Path $up '.config\opencode')) }
        [pscustomobject]@{ Name='kilo';      Kind='file'; EntryKind='opencode'; RootKey='mcp';        Paths=@((Join-Path $up '.config\kilo\kilo.jsonc'));            DetectPaths=@((Join-Path $up '.config\kilo')) }
        [pscustomobject]@{ Name='vscode';    Kind='file'; EntryKind='vscode';   RootKey='servers';    Paths=@((Join-Path $ra 'Code\User\mcp.json'));                 DetectPaths=@((Join-Path $ra 'Code\User')) }
        [pscustomobject]@{ Name='kun';       Kind='file'; EntryKind='kun';      RootKey='servers';    Paths=@((Join-Path $up '.kun\mcp.json'));                      DetectPaths=@((Join-Path $up '.kun')) }
        [pscustomobject]@{ Name='zed';       Kind='file'; EntryKind='zed';      RootKey='context_servers'; Paths=@((Join-Path $ra 'Zed\settings.json'));             DetectPaths=@((Join-Path $ra 'Zed')) }
        [pscustomobject]@{ Name='cherry-studio'; Kind='deeplink'; DetectPaths=@((Join-Path $ra 'Cherry Studio')) }
    )
}

# The rvt-mcp entry literal per client shape (path escaped for JSON).
function Get-McpEntryText([string]$EntryKind, [string]$Exe) {
    $e = $Exe.Replace('\', '\\')
    switch ($EntryKind) {
        'opencode' { return '{ "type": "local", "command": ["' + $e + '"], "enabled": true }' }
        'vscode'   { return '{ "type": "stdio", "command": "' + $e + '", "args": [] }' }
        'kun'      { return '{ "command": "' + $e + '", "args": [], "env": {}, "url": null }' }
        'zed'      { return '{ "command": { "path": "' + $e + '", "args": [] } }' }
        default    { return '{ "command": "' + $e + '", "args": [] }' }
    }
}

# Next index in $Text that is not whitespace or a // / /* */ comment.
# Never past $Text.Length, so callers can Substring the span they get.
function Skip-JsonSpace([string]$Text, [int]$i) {
    while ($i -lt $Text.Length) {
        $c = $Text[$i]
        if ($c -eq ' ' -or $c -eq "`t" -or $c -eq "`r" -or $c -eq "`n") { $i++; continue }
        if ($c -eq '/' -and $i + 1 -lt $Text.Length -and $Text[$i + 1] -eq '/') {
            while ($i -lt $Text.Length -and $Text[$i] -ne "`n") { $i++ }
            continue
        }
        if ($c -eq '/' -and $i + 1 -lt $Text.Length -and $Text[$i + 1] -eq '*') {
            $i += 2
            while ($i + 1 -lt $Text.Length -and -not ($Text[$i] -eq '*' -and $Text[$i + 1] -eq '/')) { $i++ }
            # An unterminated /* runs to the end of the text.
            $i = [Math]::Min($i + 2, $Text.Length)
            continue
        }
        break
    }
    return $i
}

# Index of the char that ends the JSON value starting at $i (string,
# object/array via bracket balance, or scalar until , } ] ). Strings and
# comments are skipped, so braces inside them cannot unbalance the count.
function Get-JsonValueEnd([string]$Text, [int]$i) {
    $i = Skip-JsonSpace $Text $i
    if ($i -ge $Text.Length) { return $i }
    if ($Text[$i] -eq '"') {
        $i++
        while ($i -lt $Text.Length) {
            if ($Text[$i] -eq '\') { $i += 2; continue }
            if ($Text[$i] -eq '"') { return $i + 1 }
            $i++
        }
        return [Math]::Min($i, $Text.Length)
    }
    if ($Text[$i] -eq '{' -or $Text[$i] -eq '[') {
        $open = $Text[$i]; $close = $(if ($open -eq '{') { '}' } else { ']' })
        $depth = 0
        while ($i -lt $Text.Length) {
            $c = $Text[$i]
            if ($c -eq '"') { $i = Get-JsonValueEnd $Text $i; continue }
            if ($c -eq '/' -and $i + 1 -lt $Text.Length -and ($Text[$i + 1] -eq '/' -or $Text[$i + 1] -eq '*')) {
                $i = Skip-JsonSpace $Text $i; continue
            }
            if ($c -eq $open) { $depth++ }
            elseif ($c -eq $close) { $depth--; if ($depth -eq 0) { return $i + 1 } }
            $i++
        }
        return $i
    }
    while ($i -lt $Text.Length -and $Text[$i] -notin @(',', '}', ']')) { $i++ }
    return $i
}

# Span of `"name": <value>` inside the object whose '{' is at $ObjOpen.
# Returns MemberStart..MemberEnd (value end, comma excluded) or $null.
function Get-JsonMemberSpan([string]$Text, [int]$ObjOpen, [string]$Name) {
    $i = Skip-JsonSpace $Text ($ObjOpen + 1)
    while ($i -lt $Text.Length -and $Text[$i] -ne '}') {
        if ($Text[$i] -eq '"') {
            $strStart = $i
            $i = Get-JsonValueEnd $Text $i
            if ($i -le $strStart + 1 -or $Text[$i - 1] -ne '"') { return $null }
            $member = $Text.Substring($strStart + 1, $i - $strStart - 2)
            $afterColon = Skip-JsonSpace $Text $i
            if ($member -eq $Name -and $afterColon -lt $Text.Length -and $Text[$afterColon] -eq ':') {
                $valueStart = Skip-JsonSpace $Text ($afterColon + 1)
                return [pscustomobject]@{ MemberStart = $strStart; ValueStart = $valueStart; MemberEnd = (Get-JsonValueEnd $Text $valueStart) }
            }
            if ($afterColon -lt $Text.Length -and $Text[$afterColon] -eq ':') {
                $i = Get-JsonValueEnd $Text (Skip-JsonSpace $Text ($afterColon + 1))
            }
            $i = Skip-JsonSpace $Text $i
            continue
        }
        if ($Text[$i] -eq ',') { $i = Skip-JsonSpace $Text ($i + 1); continue }
        $i++
    }
    return $null
}

# All member names of the JSON object whose '{' is at $ObjOpen.
function Get-JsonObjectMemberNames([string]$Text, [int]$ObjOpen) {
    $names = New-Object System.Collections.Generic.List[string]
    $i = Skip-JsonSpace $Text ($ObjOpen + 1)
    while ($i -lt $Text.Length -and $Text[$i] -ne '}') {
        if ($Text[$i] -eq '"') {
            $s = $i; $i = Get-JsonValueEnd $Text $i
            $names.Add($Text.Substring($s + 1, $i - $s - 2))
            $afterColon = Skip-JsonSpace $Text $i
            if ($afterColon -lt $Text.Length -and $Text[$afterColon] -eq ':') {
                $i = Get-JsonValueEnd $Text (Skip-JsonSpace $Text ($afterColon + 1))
            }
            $i = Skip-JsonSpace $Text $i
            continue
        }
        $i++
    }
    return $names
}

# Skip-JsonSpace backwards: whitespace and /* */ blocks; // line comments are
# left for the parse-check to catch (rare between a comma and a member).
function Skip-JsonSpaceBack([string]$Text, [int]$i) {
    while ($i -ge 0) {
        $c = $Text[$i]
        if ($c -eq ' ' -or $c -eq "`t" -or $c -eq "`r" -or $c -eq "`n") { $i--; continue }
        if ($i -ge 1 -and $Text[$i] -eq '/' -and $Text[$i - 1] -eq '*') {
            $i -= 2
            while ($i -ge 0 -and -not ($Text[$i] -eq '/' -and $i + 1 -lt $Text.Length -and $Text[$i + 1] -eq '*')) { $i-- }
            $i--
            continue
        }
        break
    }
    return $i
}

# Strips // and /* */ comments and valid trailing commas so ConvertFrom-Json
# can parse JSONC files on both Windows PowerShell 5.1 and PowerShell 7.
function ConvertFrom-JsoncText([string]$Text) {
    $out = New-Object Text.StringBuilder
    $lastSig = [char]0
    $i = 0
    while ($i -lt $Text.Length) {
        $c = $Text[$i]
        if ($c -eq '"') {
            $end = Get-JsonValueEnd $Text $i
            [void]$out.Append($Text.Substring($i, $end - $i)); $lastSig = '"'; $i = $end; continue
        }
        if ($c -eq '/' -and $i + 1 -lt $Text.Length -and $Text[$i + 1] -eq '/') {
            while ($i -lt $Text.Length -and $Text[$i] -ne "`n") { $i++ }
            [void]$out.Append(' '); continue
        }
        if ($c -eq '/' -and $i + 1 -lt $Text.Length -and $Text[$i + 1] -eq '*') {
            $close = $Text.IndexOf('*/', $i + 2)
            if ($close -lt 0) { throw 'Unterminated block comment in JSONC.' }
            $i = $close + 2
            [void]$out.Append(' '); continue
        }
        if ($c -eq ',') {
            $next = Skip-JsonSpace $Text ($i + 1)
            if ($next -lt $Text.Length -and ($Text[$next] -eq '}' -or $Text[$next] -eq ']') -and
                $lastSig -ne [char]0 -and $lastSig -ne ',' -and $lastSig -ne '{' -and $lastSig -ne '[') {
                $i++; continue
            }
        }
        if ($c -ne ' ' -and $c -ne "`t" -and $c -ne "`r" -and $c -ne "`n") { $lastSig = $c }
        [void]$out.Append($c); $i++
    }
    $json = $out.ToString()
    if ($json -notmatch '\S') { throw 'Empty JSON document.' }
    try { return ($json | ConvertFrom-Json) }
    catch {
        # Keys that differ only in case (Claude Code's per-project Windows
        # paths) are valid JSON that ConvertFrom-Json rejects; parse
        # case-sensitively before calling the file broken.
        if ($PSVersionTable.PSVersion.Major -ge 6) { return ($json | ConvertFrom-Json -AsHashtable) }
        Add-Type -AssemblyName System.Web.Extensions
        $serializer = New-Object System.Web.Script.Serialization.JavaScriptSerializer
        $serializer.MaxJsonLength = [int]::MaxValue
        return $serializer.DeserializeObject($json)
    }
}

# Back up, write, and parse-verify a config edit; a failed parse throws before
# touching disk, and Save-ClientConfigText writes through the install transaction.
function Save-McpConfigText([string]$Path, [string]$NewText, [string]$OldText) {
    $null = ConvertFrom-JsoncText $NewText
    Save-ClientConfigText $Path $NewText $OldText
}

# Any client config edit (JSON or TOML): refuse when the file changed since it
# was read, keep an existing <file>.bak, then write through the install transaction.
function Save-ClientConfigText([string]$Path, [string]$NewText, [string]$OldText) {
    Assert-SetupPlainPath $Path
    if ([IO.File]::ReadAllText($Path) -cne $OldText) { throw "Client config changed since it was read; no edit applied: $Path" }
    $bak = "$Path.bak"
    if (Test-Path -LiteralPath $bak) { $bak += '.' + [guid]::NewGuid().ToString('N') }
    Assert-SetupPlainPath $bak
    Register-InstallFile $Path
    Register-InstallFile $bak
    Copy-Item -LiteralPath $Path -Destination $bak
    Write-InstallText $Path $NewText
}

# True when the config's top-level <RootKey> object has an rvt-mcp member.
# Text scan only, so a file ConvertFrom-Json rejects is still inspected.
function Test-McpConfigHasEntry([string]$Path, [string]$RootKey) {
    $text = [IO.File]::ReadAllText($Path)
    $rootOpen = Skip-JsonSpace $text 0
    if ($rootOpen -ge $text.Length -or $text[$rootOpen] -ne '{') { return $false }
    $keySpan = Get-JsonMemberSpan $text $rootOpen $RootKey
    if ($null -eq $keySpan -or $text[$keySpan.ValueStart] -ne '{') { return $false }
    return $null -ne (Get-JsonMemberSpan $text $keySpan.ValueStart 'rvt-mcp')
}

# Minimal-edit add/remove of the rvt-mcp entry in a file config.
# Returns a status word: created|added|repointed|already|custom|removed|absent|previewed.
function Set-McpConfigEntry {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [string]$Path, [string]$RootKey, [string]$EntryKind,
        [string]$Exe, [switch]$Remove
    )
    $full = [IO.Path]::GetFullPath($Path)
    $escapedExe = if ($Exe) { $Exe.Replace('\', '\\') } else { $null }
    $entryText = if ($Exe) { Get-McpEntryText $EntryKind $Exe } else { $null }
    # Spans the whole JSON string value (quote to quote), so a repoint replaces
    # the full path rather than splicing the new one after the old prefix.
    # Repoint entries whose command is under the old %LOCALAPPDATA%\RvtMcp root
    # (any server folder, including its own current\) or at a versioned copy
    # under the new %LOCALAPPDATA%\Bimwright\rvt-mcp root (never its current\).
    $legacyRx = '(?i)(?<=")(?:[^"]*?rvtmcp(?:\\{2}|\\)+rvt(?:\\{2}|\\)+server(?:\\{2}|\\)+[^"\\]+(?:\\{2}|\\)+rvt-mcp\.exe|[^"]*?rvt-mcp(?:\\{2}|\\)+server(?:\\{2}|\\)+(?!current(?:\\{2}|\\)+)[^"\\]+(?:\\{2}|\\)+rvt-mcp\.exe)(?=")'

    if (-not (Test-Path -LiteralPath $full)) {
        if ($Remove) { return 'absent' }
        $body = '{ "' + $RootKey + '": { "rvt-mcp": ' + $entryText + ' } }'
        if ($PSCmdlet.ShouldProcess($full, 'Wire rvt-mcp into client config')) {
            Write-InstallText $full $body
            return 'created'
        }
        return 'previewed'
    }

    $text = [IO.File]::ReadAllText($full)
    if ($text -notmatch '\S') {
        # Empty file (windsurf ships one) - write the full skeleton.
        if ($Remove) { return 'absent' }
        $body = '{ "' + $RootKey + '": { "rvt-mcp": ' + $entryText + ' } }'
        if (-not $PSCmdlet.ShouldProcess($full, 'Wire rvt-mcp into client config')) { return 'previewed' }
        Save-McpConfigText $full $body $text
        return 'created'
    }
    $rootOpen = Skip-JsonSpace $text 0
    if ($rootOpen -ge $text.Length -or $text[$rootOpen] -ne '{') {
        Write-Warning "[client] $full is not a JSON object; left unchanged."
        return 'skipped'
    }
    # An unparseable existing file is reported and left alone - never
    # clobbered, never edited blind.
    try { $null = ConvertFrom-JsoncText $text } catch {
        Write-Warning "[client] $full is not valid JSON; left unchanged."
        return 'skipped'
    }
    $keySpan = Get-JsonMemberSpan $text $rootOpen $RootKey
    # Legacy pre-rename entries are reported, never removed silently.
    if ($null -ne $keySpan -and $text[$keySpan.ValueStart] -eq '{') {
        $legacy = @(Get-JsonObjectMemberNames $text $keySpan.ValueStart | Where-Object { $_ -like 'bimwright-rvt*' })
        if ($legacy.Count) {
            Write-Warning "[client] $full has legacy entries ($($legacy -join ', ')) - left in place; remove them in the client if unwanted."
        }
    }

    if ($Remove) {
        if ($null -eq $keySpan -or $text[$keySpan.ValueStart] -ne '{') { return 'absent' }
        $entrySpan = Get-JsonMemberSpan $text $keySpan.ValueStart 'rvt-mcp'
        if ($null -eq $entrySpan) { return 'absent' }
        # Cut the member plus one adjacent comma (trailing preferred).
        $after = Skip-JsonSpace $text $entrySpan.MemberEnd
        $from = $entrySpan.MemberStart; $to = $entrySpan.MemberEnd
        if ($after -lt $text.Length -and $text[$after] -eq ',') {
            $to = $after + 1
        } else {
            $before = Skip-JsonSpaceBack $text ($entrySpan.MemberStart - 1)
            if ($before -ge 0 -and $text[$before] -eq ',') { $from = $before }
        }
        if (-not $PSCmdlet.ShouldProcess($full, 'Remove rvt-mcp from client config')) { return 'previewed' }
        Save-McpConfigText $full ($text.Substring(0, $from) + $text.Substring($to)) $text
        return 'removed'
    }

    if ($null -eq $keySpan -or $text[$keySpan.ValueStart] -ne '{') {
        # Insert "<RootKey>": { "rvt-mcp": <entry> } as the first root member.
        $inner = '"' + $RootKey + '": { "rvt-mcp": ' + $entryText + ' }'
        $next = Skip-JsonSpace $text ($rootOpen + 1)
        if ($next -lt $text.Length -and $text[$next] -ne '}') { $inner += ',' }
        $newText = $text.Insert($rootOpen + 1, "`n    " + $inner + "`n")
        if (-not $PSCmdlet.ShouldProcess($full, 'Wire rvt-mcp into client config')) { return 'previewed' }
        Save-McpConfigText $full $newText $text
        return 'added'
    }

    $entrySpan = Get-JsonMemberSpan $text $keySpan.ValueStart 'rvt-mcp'
    if ($null -eq $entrySpan) {
        $next = Skip-JsonSpace $text ($keySpan.ValueStart + 1)
        $inner = '"rvt-mcp": ' + $entryText
        if ($next -lt $text.Length -and $text[$next] -ne '}') { $inner += ',' }
        $newText = $text.Insert($keySpan.ValueStart + 1, "`n        " + $inner + "`n    ")
        if (-not $PSCmdlet.ShouldProcess($full, 'Wire rvt-mcp into client config')) { return 'previewed' }
        Save-McpConfigText $full $newText $text
        return 'added'
    }

    # Entry exists: identical -> already; legacy versioned path -> repoint;
    # anything else is a custom launcher and is reported, never replaced.
    $memberText = $text.Substring($entrySpan.MemberStart, $entrySpan.MemberEnd - $entrySpan.MemberStart)
    $normalized = $memberText -replace '\\\\', '\'
    if ($normalized.Contains($Exe)) { return 'already' }
    if ($memberText -match $legacyRx) {
        # MatchEvaluator returns the escaped path literally - no regex
        # metachar reinterpretation of the replacement string.
        $newMember = [regex]::Replace($memberText, $legacyRx, { param($m) $escapedExe })
        $newText = $text.Substring(0, $entrySpan.MemberStart) + $newMember + $text.Substring($entrySpan.MemberEnd)
        if (-not $PSCmdlet.ShouldProcess($full, 'Repoint rvt-mcp to the current server')) { return 'previewed' }
        Save-McpConfigText $full $newText $text
        return 'repointed'
    }
    return 'custom'
}

# First existing candidate wins. When none exists: a globbed package dir that
# already contains the app's cache (MSIX) beats a stray literal dir - an MSIX
# app never reads the real %APPDATA%; else a literal path under a detected
# install dir; else the first literal path (create-if-absent).
function Resolve-McpConfigPath($spec) {
    # The folder decides, not the file: without a config in it the app has none.
    $moved = @(Get-McpMovedConfigPaths $spec)
    if ($moved.Count) { return $moved[0] }
    foreach ($p in $spec.Paths) {
        $hit = @(Resolve-Path $p -ErrorAction SilentlyContinue)
        if ($hit.Count) { return $hit[0].Path }
    }
    if ($spec.Paths[0] -match '\*') {
        # Rebuild inside any package dir that already holds the app's cache -
        # works regardless of the package family name (enterprise repackage).
        $tail = $spec.Paths[0].Substring($spec.Paths[0].IndexOf('*\') + 2)
        $innerDir = Split-Path -Parent $tail
        $baseDir = $spec.Paths[0].Substring(0, $spec.Paths[0].IndexOf('*\'))
        if (Test-Path -LiteralPath $baseDir) {
            $pkg = @(Get-ChildItem -LiteralPath $baseDir -Directory -ErrorAction SilentlyContinue |
                Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName $innerDir) } |
                Select-Object -First 1)
            if ($pkg.Count) { return Join-Path $pkg[0].FullName $tail }
        }
    }
    foreach ($p in $spec.Paths) {
        if ($p -match '\*') { continue }
        foreach ($d in @($spec.DetectPaths)) {
            if ($d -and $d -notmatch '\*' -and $p.StartsWith($d, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $d)) { return $p }
        }
    }
    return @($spec.Paths | Where-Object { $_ -notmatch '\*' } | Select-Object -First 1)
}

# codex `mcp add` replaces the whole entry - pull args forward from the
# existing [mcp_servers.rvt-mcp] table so a repoint doesn't drop them.
function Read-CodexEntryArgs([string]$TomlPath) {
    if (-not (Test-Path -LiteralPath $TomlPath)) { return @() }
    $text = [IO.File]::ReadAllText($TomlPath)
    $m = [regex]::Match($text, '(?ms)^\[mcp_servers\.rvt-mcp\]\s*$(.*?)(?=^\[|\z)')
    if (-not $m.Success) { return @() }
    $a = [regex]::Match($m.Groups[1].Value, 'args\s*=\s*\[(.*?)\]')
    if (-not $a.Success) { return @() }
    return @([regex]::Matches($a.Groups[1].Value, '"((?:[^"\\]|\\.)*)"') | ForEach-Object { $_.Groups[1].Value -replace '\\(.)', '$1' })
}

function Set-CodexConfigCommand {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([string]$Path, [string]$Exe)
    if (-not [IO.File]::Exists($Path)) { return $null }
    $text = [IO.File]::ReadAllText($Path)
    $table = [regex]::Match($text, '(?ms)^\[mcp_servers\.rvt-mcp\][ \t]*\r?$\r?\n(?<body>.*?)(?=^\[|\z)')
    if (-not $table.Success) {
        # Quoted/inline TOML tables need a parser; never replace a possible
        # existing entry via `mcp add` just because this minimal edit cannot read it.
        if ($text -match 'rvt-mcp') { return 'custom' }
        return $null
    }
    $commands = [regex]::Matches($table.Groups['body'].Value, '(?m)^[ \t]*command[ \t]*=[ \t]*(?<value>"(?:[^"\\]|\\.)*"|''[^'']*'')[ \t]*(?:#.*)?\r?$')
    if ($commands.Count -ne 1) { return 'custom' }
    $value = $commands[0].Groups['value']
    $command = try { if ($value.Value.StartsWith('"')) { $value.Value | ConvertFrom-Json } else { $value.Value.Substring(1, $value.Value.Length - 2) } } catch { return 'custom' }
    if (Test-SamePath $command $Exe) { return 'already' }
    if ($command -notmatch '(?i)(?:[\\/]RvtMcp[\\/]rvt|[\\/]Bimwright[\\/]rvt-mcp)[\\/]server[\\/][^\\/]+[\\/]rvt-mcp\.exe$') { return 'custom' }
    if (-not $PSCmdlet.ShouldProcess($Path, 'Repoint only the Codex rvt-mcp command; keep args/env/other tables')) { return 'previewed' }
    $offset = $table.Groups['body'].Index + $value.Index
    Save-ClientConfigText $Path ($text.Remove($offset, $value.Length).Insert($offset, ($Exe | ConvertTo-Json -Compress))) $text
    return 'repointed'
}

# Cut the [mcp_servers.rvt-mcp] table and its sub-tables out of a TOML config
# (codex, grok) when the client CLI cannot remove it (IC-CLI-07). Comment lines
# right before the next table stay with that table.
function Remove-TomlMcpTable {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([string]$Path)
    if (-not [IO.File]::Exists($Path)) { return 'absent' }
    $text = [IO.File]::ReadAllText($Path)
    $tables = [regex]::Matches($text, '(?ms)^[ \t]*\[mcp_servers\.(?:"rvt-mcp"|rvt-mcp)(?:\.[^\]\r\n]+)?\][ \t]*(?:\r?\n|\z).*?(?=^(?:[ \t]*#[^\r\n]*\r?\n)*[ \t]*\[|\z)')
    if ($tables.Count -eq 0) { return 'absent' }
    if (-not $PSCmdlet.ShouldProcess($Path, 'Remove the rvt-mcp table from the client config')) { return 'previewed' }
    $newText = $text
    for ($i = $tables.Count - 1; $i -ge 0; $i--) { $newText = $newText.Remove($tables[$i].Index, $tables[$i].Length) }
    Save-ClientConfigText $Path $newText $text
    return 'removed'
}

# A client named in -Client must be usable before anything changes (IC-CLI-02):
# exit 2 when it is not detected, its CLI is missing or its config is not a
# JSON object. 'all' skips such clients instead (Invoke-McpClientWiring).
function Assert-NamedClientsUsable([string[]]$Clients) {
    $names = @($Clients | Where-Object { $_ -and $_ -notin @('none', 'auto', 'all') })
    $problems = @()
    foreach ($spec in @(Get-McpClientSpecs | Where-Object { $names -contains $_.Name })) {
        $reason = Get-ClientUnusableReason $spec
        if ($reason) { $problems += "$($spec.Name): $reason" }
    }
    if ($problems.Count) {
        throw (New-BwInstallError 'invalid_arguments' 'CLIENT_UNAVAILABLE' ("Cannot configure {0}. Nothing was changed; install or open the client first, or leave it out of -Client." -f ($problems -join '; ')))
    }
}

function Get-ClientUnusableReason($Spec) {
    switch ($Spec.Kind) {
        'cli' {
            if (Get-Command $Spec.Cli -ErrorAction SilentlyContinue) { return $null }
            # claude without its CLI is edited through ~/.claude.json.
            if ($Spec.Name -eq 'claude' -and $Spec.Paths -and [IO.File]::Exists($Spec.Paths[0])) { return Get-JsonConfigProblem $Spec.Paths[0] }
            return "$($Spec.Cli) CLI not on PATH"
        }
        'file' {
            if (-not (Test-McpClientDetected $Spec)) { return 'not detected' }
            $path = Resolve-McpConfigPath $Spec
            if (-not $path) { return 'no config file found' }
            if ([IO.File]::Exists($path)) { return Get-JsonConfigProblem $path }
        }
        'deeplink' { if (-not (Test-McpClientDetected $Spec)) { return 'not detected' } }
    }
    return $null
}

function Get-JsonConfigProblem([string]$Path) {
    $text = [IO.File]::ReadAllText($Path)
    if ($text -notmatch '\S') { return $null }
    $open = Skip-JsonSpace $text 0
    if ($open -ge $text.Length -or $text[$open] -ne '{') { return "$Path is not a JSON object" }
    try { $null = ConvertFrom-JsoncText $text } catch { return "$Path is not valid JSON" }
    return $null
}

# Fresh installs default the server to the full tool surface: seed
# rvtmcp.config.json with toolsets=["all"]. An existing toolsets key is the
# user's explicit choice and is kept; --toolsets/--read-only args and
# BIMWRIGHT_* env vars still outrank the file. The write rides the install
# transaction, so a failed install restores the previous config.
function Set-DefaultToolsetsConfig {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([string]$ConfigPath)
    $full = [IO.Path]::GetFullPath($ConfigPath)
    $existed = Test-Path -LiteralPath $full
    $root = $null
    if ($existed) {
        try { $root = Get-Content -LiteralPath $full -Raw | ConvertFrom-Json }
        catch {
            Write-Warning ("[config] {0} is not valid JSON; left unchanged." -f $full)
            return 'skipped'
        }
        if ($null -ne $root -and $root.PSObject.Properties.Match('toolsets').Count) { return 'kept' }
    }
    if (-not $PSCmdlet.ShouldProcess($full, 'Seed default toolsets=all in rvtmcp.config.json')) {
        Write-Host ("[config] preview seed toolsets=all -> {0}" -f $full)
        return 'previewed'
    }
    New-InstallParent (Split-Path -Parent $full)
    if ($existed) { Move-ToRollback $full }
    else { $script:installChanges.Add([pscustomobject]@{Path=$full;Backup=$null;InPlace=$false}) }
    if ($null -eq $root) { $root = [pscustomobject]@{} }
    $root | Add-Member -NotePropertyName toolsets -NotePropertyValue @('all') -Force
    [IO.File]::WriteAllText($full, ($root | ConvertTo-Json -Depth 8))
    return $(if ($existed) { 'merged' } else { 'seeded' })
}

# The config path in each app folder under MovedPath, the one written last first.
# Only folders count: the app also keeps a README.txt next to them.
function Get-McpMovedConfigPaths($spec) {
    if (-not $spec.MovedPath) { return }
    Get-Item -Path (Split-Path -Parent $spec.MovedPath) -ErrorAction SilentlyContinue | Where-Object { $_.PSIsContainer } |
        ForEach-Object { Join-Path $_.FullName (Split-Path -Leaf $spec.MovedPath) } |
        Sort-Object @{ Expression = { [IO.File]::GetLastWriteTimeUtc($_) }; Descending = $true }, @{ Expression = { $_ } }
}

# A client counts as installed when its CLI is on PATH, its config file
# exists, or its config directory does.
function Test-McpClientDetected($spec) {
    if ($spec.Cli -and (Get-Command $spec.Cli -ErrorAction SilentlyContinue)) { return $true }
    if (@(Get-McpMovedConfigPaths $spec).Count) { return $true }
    foreach ($p in @($spec.Paths) + @($spec.DetectPaths)) {
        if ($p -and (Test-Path $p)) { return $true }
    }
    return $false
}

# Wire (Mode=Add) or unwire (Mode=Remove) the requested clients.
# $Clients entries: names, 'auto'/'all' (every detected client), 'none'.
# Client CLIs print notes such as "No MCP server named ..." to stderr. Under
# $ErrorActionPreference = 'Stop', Windows PowerShell 5.1 turns any native
# stderr line into a terminating error, so run them with Continue; lines come
# back as text.
function Invoke-ClientCli {
    param([string]$Cli, [string[]]$Arguments, [switch]$AllowFailure)
    $ErrorActionPreference = 'Continue'
    $global:LASTEXITCODE = 0
    & $Cli @Arguments 2>&1 | ForEach-Object { "$_" }
    if ($LASTEXITCODE -ne 0 -and -not $AllowFailure -and $null -ne $script:installChanges) { throw "Client CLI $Cli failed (exit $LASTEXITCODE)." }
}

# Remove the user-scope rvt-mcp entry of a CLI client (IC-CLI-07). The CLI goes
# first; the config file is then read back, because a missing CLI or a failed
# `mcp remove` must not read as removed. An entry still there is cut out of
# the file directly (JSON for claude, TOML for codex/grok); if it survives
# that too, the client is reported failed and the run ends partial.
function Remove-CliClientEntry {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param($Spec, $Cli, $Report)
    $before = Get-RvtClientEntry $Spec
    if ($before.HasEntry -eq $false) {
        $Report.Add("$($Spec.Name): no rvt-mcp entry")
        Add-BwClientResult $Spec.Name 'unchanged' $before.Path 'no rvt-mcp entry'
        return
    }
    $preview = -not $PSCmdlet.ShouldProcess($Spec.Name, 'remove rvt-mcp from the client')
    # A config that cannot be read fails the run below; a preview reports it the same way.
    if ($preview -and $null -ne $before.HasEntry) {
        $Report.Add("$($Spec.Name): previewed")
        Add-BwClientResult $Spec.Name 'skipped' $before.Path 'dry_run'
        return
    }
    if ($Cli -and -not $preview) {
        switch ($Spec.Name) {
            'claude' { $null = Invoke-ClientCli claude @('mcp', 'remove', 'rvt-mcp', '-s', 'user') -AllowFailure }
            'codex'  { $null = Invoke-ClientCli codex @('mcp', 'remove', 'rvt-mcp') -AllowFailure }
            'grok'   { $null = Invoke-ClientCli grok @('mcp', 'remove', '--scope', 'user', 'rvt-mcp') -AllowFailure }
        }
    }
    $after = Get-RvtClientEntry $Spec
    $fileStatus = $null
    if ($after.HasEntry -and $after.Path) {
        if ($after.Path -match '(?i)\.toml$') { $fileStatus = Remove-TomlMcpTable -Path $after.Path }
        else { $fileStatus = Set-McpConfigEntry -Path $after.Path -RootKey $Spec.RootKey -EntryKind $Spec.EntryKind -Remove }
        $after = Get-RvtClientEntry $Spec
    }
    if ($after.HasEntry -eq $false) {
        $Report.Add("$($Spec.Name): removed")
        Add-BwClientResult $Spec.Name 'removed' $after.Path $null
    } else {
        $reason = if ($null -eq $after.HasEntry -or $fileStatus -eq 'skipped') { 'config file could not be read; cannot confirm the rvt-mcp entry is removed' }
            elseif ($Cli) { "$($Spec.Cli) mcp remove left the rvt-mcp entry in place" } else { "$($Spec.Cli) CLI not on PATH and the entry could not be removed from the file" }
        $Report.Add("$($Spec.Name): failed - $reason")
        Add-BwClientResult $Spec.Name 'failed' $after.Path $reason
    }
}

# Caught client write/CLI errors participate in the same install recovery plan.
function Invoke-McpClientWiring {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([string[]]$Clients, [string]$Exe, [ValidateSet('Add', 'Remove')][string]$Mode)
    $report = New-Object System.Collections.Generic.List[string]
    $requested = @($Clients | Where-Object { $_ -and $_ -ne 'none' })
    if ($requested.Count -eq 0) { return $report }

    $specs = Get-McpClientSpecs
    if ($requested | Where-Object { $_ -in @('auto', 'all', 'Auto') }) {
        $requested = @($specs | Where-Object { Test-McpClientDetected $_ } | ForEach-Object { $_.Name })
        # Claude Desktop takes the .mcpb extension (IC-CLI-06).
        if ($Mode -eq 'Add') { $requested = @($requested | Where-Object { $_ -ne 'claude-desktop' }) }
        if ($requested.Count -eq 0) { $report.Add('auto: no MCP clients detected'); return $report }
    }

    foreach ($name in $requested) {
        $spec = $specs | Where-Object { $_.Name -eq $name } | Select-Object -First 1
        if (-not $spec) { $report.Add("${name}: unknown client"); continue }
        try {
            switch ($spec.Kind) {
                'cli' {
                    $cli = Get-Command $spec.Cli -ErrorAction SilentlyContinue
                    if ($Mode -eq 'Remove') {
                        Remove-CliClientEntry $spec $cli $report
                        continue
                    }
                    if ($spec.Name -eq 'claude' -and $spec.Paths -and (Test-Path $spec.Paths[0]) -and
                        (-not $cli -or ($Mode -eq 'Add' -and (Test-McpConfigHasEntry $spec.Paths[0] $spec.RootKey)))) {
                        # ~/.claude.json carries the user-scope mcpServers key -
                        # same shape as file clients. Used without the CLI on
                        # PATH, and for an existing entry: `claude mcp add`
                        # refuses to replace one, so it could never be repointed.
                        $st = Set-McpConfigEntry -Path (Resolve-McpConfigPath $spec) -RootKey $spec.RootKey -EntryKind $spec.EntryKind -Exe $Exe -Remove:($Mode -eq 'Remove')
                        $report.Add("claude: $st (~/.claude.json)")
                        Add-BwClientResult 'claude' (ConvertTo-BwClientAction $st) $spec.Paths[0] $(if ($st -eq 'custom') { 'custom entry left unchanged' } elseif ($st -eq 'skipped') { 'config is not valid JSON' } else { $null })
                        continue
                    }
                    if (-not $cli) {
                        $report.Add("$($spec.Name): $($spec.Cli) CLI not on PATH")
                        Add-BwClientResult $spec.Name 'skipped' $null "$($spec.Cli) CLI not on PATH"
                        continue
                    }
                    if ($Mode -eq 'Add') {
                        if ($spec.Name -eq 'codex') {
                            $status = Set-CodexConfigCommand -Path $spec.Paths[0] -Exe $Exe
                            if ($status) {
                                $report.Add("codex: $status -> $($spec.Paths[0])")
                                Add-BwClientResult 'codex' (ConvertTo-BwClientAction $status) $spec.Paths[0] $(if ($status -eq 'custom') { 'custom entry left unchanged' } else { $null })
                                continue
                            }
                        }
                        if (-not $PSCmdlet.ShouldProcess($spec.Name, 'wire rvt-mcp via client CLI')) {
                            $report.Add("$($spec.Name): previewed")
                            Add-BwClientResult $spec.Name 'skipped' $spec.Paths[0] 'dry_run'
                            continue
                        }
                        if (-not $spec.Paths) { throw 'CLI client has no verified recovery path.' }
                        foreach ($path in $spec.Paths) { Register-InstallFile $path }
                        switch ($spec.Name) {
                            'claude' {
                                # User scope only (IC-CLI-04). A project/local entry is the
                                # user's own and is reported below, never removed.
                                $out = Invoke-ClientCli claude @('mcp', 'add', '-s', 'user', 'rvt-mcp', '--', $Exe)
                                $verify = Invoke-ClientCli claude @('mcp', 'get', 'rvt-mcp')
                            }
                            'codex' {
                                $toml = Join-Path ($(if ($env:CODEX_HOME) { $env:CODEX_HOME } else { Join-Path $env:USERPROFILE '.codex' })) 'config.toml'
                                $oldArgs = Read-CodexEntryArgs $toml
                                $out = Invoke-ClientCli codex (@('mcp', 'add', 'rvt-mcp', '--', $Exe) + @($oldArgs))
                                $verify = Invoke-ClientCli codex @('mcp', 'get', 'rvt-mcp', '--json')
                            }
                            'grok' {
                                $out = Invoke-ClientCli grok @('mcp', 'add', '--scope', 'user', '--transport', 'stdio', 'rvt-mcp', $Exe)
                                $verify = Invoke-ClientCli grok @('mcp', 'list')
                            }
                        }
                        # A refused add leaves the old entry in place; `get`
                        # still finds rvt-mcp, so it must not read as wired.
                        if (($out | Out-String) -match 'already exists') {
                            $report.Add("$($spec.Name): existing rvt-mcp entry left unchanged - inspect it with $($spec.Cli) mcp list")
                            Add-BwClientResult $spec.Name 'unchanged' $spec.Paths[0] 'existing entry left unchanged'
                            continue
                        }
                        $verified = ($verify | Out-String) -match 'rvt-mcp'
                        $report.Add("$($spec.Name): " + $(if ($verified) { 'wired' } else { 'wired (verify inconclusive - check the client)' }))
                        Add-BwClientResult $spec.Name 'added' $spec.Paths[0] $(if ($verified) { $null } else { 'verify inconclusive' })
                        if (($spec.Name -eq 'grok' -and ($verify | Out-String) -match '\(project\)') -or
                            ($spec.Name -eq 'claude' -and ($verify | Out-String) -match '(?i)scope:\s*(local|project)')) {
                            $report.Add("$($spec.Name): a project-scope entry may shadow the user one - check $($spec.Cli) mcp list from the project folder")
                            Add-BwWarning 'PROJECT_ENTRY_SHADOWS' "$($spec.Name): a project or local rvt-mcp entry may shadow the user entry; it was left unchanged."
                        }
                    }
                }
                'file' {
                    if ($Mode -eq 'Add' -and -not (Test-McpClientDetected $spec)) {
                        $report.Add("$($spec.Name): not detected - skipping (checked: $($spec.DetectPaths -join '; '))")
                        Add-BwClientResult $spec.Name 'skipped' $null 'not detected'
                        continue
                    }
                    $path = Resolve-McpConfigPath $spec
                    if (-not $path) {
                        $report.Add("$($spec.Name): no config file found - wire it manually per docs/mcp-client-wiring.md")
                        Add-BwClientResult $spec.Name 'skipped' $null 'no config file found'
                        continue
                    }
                    $status = Set-McpConfigEntry -Path $path -RootKey $spec.RootKey -EntryKind $spec.EntryKind -Exe $Exe -Remove:($Mode -eq 'Remove')
                    $report.Add("$($spec.Name): $status -> $path")
                    if ($Mode -eq 'Remove' -and $status -eq 'skipped') {
                        # IC-CLI-07: an unreadable config cannot confirm the entry is gone; -WhatIf predicts the same.
                        Add-BwClientResult $spec.Name 'failed' $path 'config file could not be read; cannot confirm the rvt-mcp entry is removed'
                    } else {
                        Add-BwClientResult $spec.Name (ConvertTo-BwClientAction $status) $path $(if ($status -eq 'custom') { 'custom entry left unchanged' } elseif ($status -eq 'skipped') { 'config is not valid JSON' } else { $null })
                    }
                    # Some apps (Claude Desktop) persist their config from
                    # memory on quit - an edit made while the app runs can be
                    # overwritten. Surface it instead of silently losing the entry.
                    if ($spec.ProcName -and $status -in @('added', 'created', 'repointed', 'removed')) {
                        $running = @(Get-Process -Name $spec.ProcName -ErrorAction SilentlyContinue |
                            Where-Object { -not $spec.ProcPathLike -or $_.Path -like $spec.ProcPathLike })
                        if ($running.Count) {
                            $report.Add("$($spec.Name): app is running - fully quit it and verify the entry survives before trusting it")
                        }
                    }
                }
                'deeplink' {
                    if ($Mode -eq 'Remove') {
                        $report.Add('cherry-studio: remove rvt-mcp in Settings -> MCP Servers')
                        Add-BwClientResult 'cherry-studio' 'handoff' $null 'remove rvt-mcp in Settings -> MCP Servers'
                        continue
                    }
                    $json = '{"mcpServers":{"rvt-mcp":{"command":"' + $Exe.Replace('\', '\\') + '","args":[]}}}'
                    $url = 'cherrystudio://mcp/install?servers=' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($json))
                    $report.Add('cherry-studio: open this URL to install: ' + $url)
                    Add-BwClientResult 'cherry-studio' 'handoff' $null ('open this URL to install: ' + $url)
                }
            }
        } catch {
            if ($null -ne $script:installChanges) { throw (New-BwInstallError 'failed_rolled_back' 'CLIENT_FAILED' "Client $($spec.Name) failed: $($_.Exception.Message)") }
            $report.Add("$($spec.Name): failed - $($_.Exception.Message)")
            Add-BwClientResult $spec.Name 'failed' $null $_.Exception.Message
        }
    }
    return $report
}

# `powershell -File` passes "-Years 2024,2027" and "-Client cursor,claude" as one
# string, which [int[]] read as 20242027 and ValidateSet rejected. Split comma or
# space lists here so -File and in-session calls bind the same values (IC-PAR-01).
function Split-ListArgument([object[]]$Values) {
    return @($Values | ForEach-Object { "$_" -split '[,\s]+' } | Where-Object { $_ })
}

function Resolve-YearsArgument([object[]]$Values) {
    return @(foreach ($year in (Split-ListArgument $Values)) {
        if ($year -notmatch '^\d{4}$' -or [int]$year -lt 2022 -or [int]$year -gt 2027) {
            throw (New-BwInstallError 'invalid_arguments' 'INVALID_ARGUMENT' "-Years accepts Revit years 2022-2027; got '$year'.")
        }
        [int]$year
    })
}

function Resolve-ClientArgument([object[]]$Values) {
    $known = @('none', 'auto', 'all',
        'claude', 'claude-desktop', 'codex', 'grok',
        'cursor', 'cline', 'gemini', 'antigravity', 'devin', 'lmstudio',
        'kiro', 'qwen', 'windsurf', 'opencode', 'kilo', 'vscode', 'kun',
        'zed', 'cherry-studio')
    $names = @(Split-ListArgument $Values)
    $unknown = @($names | Where-Object { $known -notcontains $_ })
    if ($unknown.Count) { throw (New-BwInstallError 'invalid_arguments' 'INVALID_ARGUMENT' "Unknown -Client value(s): $($unknown -join ', '). Valid: $($known -join ', ').") }
    return $names
}

# --- installer contract (BW-INSTALL-001) ---------------------------------

# Every client record carries the full IC-OUT-05 shape: the state is read back
# after the change, so has_entry/points_to_current describe the result.
function Add-BwClientResult([string]$Id, [string]$Action, [string]$Path, [string]$Reason) {
    $spec = @(Get-McpClientSpecs | Where-Object { $_.Name -eq $Id }) | Select-Object -First 1
    $entry = if ($spec) { Get-RvtClientEntry $spec } else { $null }
    $root = if ($ServerInstallRoot) { $ServerInstallRoot } else { Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp\server\current' }
    $exe = Join-Path $root 'rvt-mcp.exe'
    $hasEntry = if ($entry) { $entry.HasEntry } else { $null }
    $command = if ($entry) { $entry.Command } else { $null }
    Add-BwResultItem 'clients' ([ordered]@{
        id = $Id
        detected = $(if ($spec) { [bool](Test-McpClientDetected $spec) } else { $false })
        has_entry = $hasEntry
        points_to_current = $(if ($hasEntry -and $command) { Test-SamePath $command $exe } elseif ($hasEntry) { $false } else { $null })
        command = $command
        action = $Action
        scope = 'user'
        path = $(if ($Path) { $Path } elseif ($entry) { $entry.Path } else { $null })
        reason = $Reason
    })
}

function ConvertTo-BwClientAction([string]$Status) {
    switch ($Status) {
        'created'   { return 'added' }
        'added'     { return 'added' }
        'repointed' { return 'repointed' }
        'already'   { return 'unchanged' }
        'removed'   { return 'removed' }
        'absent'    { return 'unchanged' }
        default     { return 'skipped' }
    }
}

# Revit years this package ships (plugins\RvtMcp.Plugin.R<YY>.zip).
function Get-PackageYears {
    if (-not $pluginSourceDir -or -not (Test-Path -LiteralPath $pluginSourceDir -PathType Container)) { return @() }
    $years = @()
    foreach ($zip in @(Get-ChildItem -LiteralPath $pluginSourceDir -Filter 'RvtMcp.Plugin.R*.zip' -File -ErrorAction SilentlyContinue)) {
        if ($zip.BaseName -match '^RvtMcp\.Plugin\.R(\d{2})$') {
            $y = 2000 + [int]$Matches[1]
            if ($y -ge 2022 -and $y -le 2027) { $years += $y }
        }
    }
    return @($years | Sort-Object -Unique)
}

# Revit years currently managed by rvt-mcp under per-user Addins\<year>\.
function Get-ManagedYears {
    $managed = @()
    foreach ($year in 2022..2027) {
        $root = Get-AddinsRoot $year
        if (-not (Test-Path -LiteralPath $root -PathType Container)) { continue }
        $yy = '{0:D2}' -f ($year - 2000)
        $hasManifest = (Test-Path -LiteralPath (Join-Path $root "RvtMcp.R$yy.addin") -PathType Leaf) -or
            (@(Find-RvtMcpManifests -Folder $root -Year $year).Count -gt 0)
        $hasPayload = Test-Path -LiteralPath (Join-Path $root 'RvtMcp') -PathType Container
        if ($hasManifest -or $hasPayload) { $managed += $year }
    }
    return $managed
}

# One path normalizer used for every path comparison: accept / or \, resolve
# via GetFullPath, strip trailing \ (except roots), and reject non-rooted or
# malformed strings without throwing.
function ConvertTo-RvtNormalizedPath([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) { return $null }
    $candidate = $Path.Trim()
    if ($candidate -notmatch '^(?:[A-Za-z]:[\\/]|[\\/]{2}[^\\/])') { return $null }
    try { $full = [IO.Path]::GetFullPath($candidate.Replace('/', '\')) } catch { return $null }
    $root = [IO.Path]::GetPathRoot($full)
    if ($root -and $full.Length -gt $root.Length) { $full = $full.TrimEnd('\') }
    return $full
}

function Test-SamePath([string]$A, [string]$B) {
    $na = ConvertTo-RvtNormalizedPath $A
    $nb = ConvertTo-RvtNormalizedPath $B
    if (-not $na -or -not $nb) { return $false }
    return [string]::Equals($na, $nb, [StringComparison]::OrdinalIgnoreCase)
}

# True when $Path is inside $Folder (by full path segment, case-insensitive).
# When -AllowEqual is set, $Path equal to $Folder also matches.
function Test-RvtPathInFolder([string]$Path, [string]$Folder, [switch]$AllowEqual) {
    $np = ConvertTo-RvtNormalizedPath $Path
    $nf = ConvertTo-RvtNormalizedPath $Folder
    if (-not $np -or -not $nf) { return $false }
    if ($AllowEqual -and [string]::Equals($np, $nf, [StringComparison]::OrdinalIgnoreCase)) { return $true }
    $prefix = $nf.TrimEnd('\') + '\'
    return $np.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)
}

function Test-RvtServerExeCommand([string]$Command) {
    if ([string]::IsNullOrWhiteSpace($Command)) { return $false }
    try { $leaf = [IO.Path]::GetFileName($Command.Trim().Replace('/', '\')) } catch { return $false }
    return ($leaf -in @('rvt-mcp.exe', 'RvtMcp.Server.exe'))
}

function Get-RvtCandidateArgPaths([string[]]$EntryArgs) {
    $paths = New-Object System.Collections.Generic.List[string]
    foreach ($arg in @($EntryArgs)) {
        if ([string]::IsNullOrWhiteSpace($arg)) { continue }
        $trimmed = $arg.Trim()
        $unquoted = $trimmed
        if ($unquoted.Length -ge 2 -and (($unquoted.StartsWith('"') -and $unquoted.EndsWith('"')) -or ($unquoted.StartsWith("'") -and $unquoted.EndsWith("'")))) {
            $unquoted = $unquoted.Substring(1, $unquoted.Length - 2)
        }
        $norm = ConvertTo-RvtNormalizedPath $unquoted
        if ($norm) { $paths.Add($norm); continue }
        $eq = $trimmed.IndexOf('=')
        if ($eq -gt 0 -and $eq + 1 -lt $trimmed.Length) {
            $rhs = $trimmed.Substring($eq + 1).Trim()
            if ($rhs.Length -ge 2 -and (($rhs.StartsWith('"') -and $rhs.EndsWith('"')) -or ($rhs.StartsWith("'") -and $rhs.EndsWith("'")))) {
                $rhs = $rhs.Substring(1, $rhs.Length - 2)
            }
            $norm = ConvertTo-RvtNormalizedPath $rhs
            if ($norm) { $paths.Add($norm) }
        }
    }
    return @($paths.ToArray())
}

function Test-JsonObject($Value) {
    if ($null -eq $Value) { return $false }
    if ($Value -is [System.Collections.IDictionary]) { return $true }
    if (($Value -is [string]) -or ($Value -is [ValueType]) -or ($Value -is [System.Collections.IEnumerable])) { return $false }
    return ($Value -is [psobject])
}

function Get-JsonProperty($Object, [string]$Name) {
    if ($null -eq $Object) { return [pscustomobject]@{ Found = $false; Value = $null } }
    if ($Object -is [System.Collections.IDictionary]) {
        foreach ($k in $Object.Keys) {
            if ($k -ceq $Name) { return [pscustomobject]@{ Found = $true; Value = $Object[$k] } }
        }
        return [pscustomobject]@{ Found = $false; Value = $null }
    }
    $prop = $Object.PSObject.Properties[$Name]
    if ($null -ne $prop -and $prop.Name -ceq $Name) { return [pscustomobject]@{ Found = $true; Value = $prop.Value } }
    return [pscustomobject]@{ Found = $false; Value = $null }
}

function ConvertTo-StringArray($Value) {
    if ($null -eq $Value) { return [pscustomobject]@{ Valid = $true; Items = @() } }
    if (($Value -is [string]) -or ($Value -is [System.Collections.IDictionary]) -or -not ($Value -is [System.Collections.IEnumerable])) {
        return [pscustomobject]@{ Valid = $false; Items = @() }
    }
    $items = New-Object System.Collections.Generic.List[string]
    foreach ($item in $Value) {
        if (-not ($item -is [string])) { return [pscustomobject]@{ Valid = $false; Items = @() } }
        $items.Add($item)
    }
    return [pscustomobject]@{ Valid = $true; Items = @($items.ToArray()) }
}

function Read-RvtJsonEntryObject($EntryObj, [string]$EntryKind) {
    if (-not (Test-JsonObject $EntryObj)) {
        return [pscustomobject]@{ Command = $null; Args = @(); UnreadableReason = 'rvt-mcp entry is not a JSON object' }
    }
    $cmdProp = Get-JsonProperty $EntryObj 'command'
    if (-not $cmdProp.Found) {
        return [pscustomobject]@{ Command = $null; Args = @(); UnreadableReason = 'rvt-mcp entry has no command' }
    }
    switch ($EntryKind) {
        'opencode' {
            $arr = ConvertTo-StringArray $cmdProp.Value
            if (-not $arr.Valid -or $arr.Items.Count -eq 0 -or [string]::IsNullOrWhiteSpace($arr.Items[0])) {
                return [pscustomobject]@{ Command = $null; Args = @(); UnreadableReason = 'rvt-mcp entry command is not a non-empty string array' }
            }
            $entryArgs = @()
            if ($arr.Items.Count -gt 1) { $entryArgs = @($arr.Items[1..($arr.Items.Count - 1)]) }
            return [pscustomobject]@{ Command = $arr.Items[0]; Args = $entryArgs; UnreadableReason = $null }
        }
        'zed' {
            if (Test-JsonObject $cmdProp.Value) {
                $pathProp = Get-JsonProperty $cmdProp.Value 'path'
                if (-not $pathProp.Found -or -not ($pathProp.Value -is [string]) -or [string]::IsNullOrWhiteSpace($pathProp.Value)) {
                    return [pscustomobject]@{ Command = $null; Args = @(); UnreadableReason = 'rvt-mcp entry command object has no string path' }
                }
                $argsProp = Get-JsonProperty $cmdProp.Value 'args'
                $entryArgs = @()
                if ($argsProp.Found -and $null -ne $argsProp.Value) {
                    $arr = ConvertTo-StringArray $argsProp.Value
                    if (-not $arr.Valid) {
                        return [pscustomobject]@{ Command = $null; Args = @(); UnreadableReason = 'rvt-mcp entry command.args is not a string array' }
                    }
                    $entryArgs = $arr.Items
                }
                return [pscustomobject]@{ Command = $pathProp.Value; Args = $entryArgs; UnreadableReason = $null }
            }
            if (($cmdProp.Value -is [string]) -and -not [string]::IsNullOrWhiteSpace($cmdProp.Value)) {
                $argsProp = Get-JsonProperty $EntryObj 'args'
                $entryArgs = @()
                if ($argsProp.Found -and $null -ne $argsProp.Value) {
                    $arr = ConvertTo-StringArray $argsProp.Value
                    if (-not $arr.Valid) {
                        return [pscustomobject]@{ Command = $null; Args = @(); UnreadableReason = 'rvt-mcp entry args is not a string array' }
                    }
                    $entryArgs = $arr.Items
                }
                return [pscustomobject]@{ Command = $cmdProp.Value; Args = $entryArgs; UnreadableReason = $null }
            }
            return [pscustomobject]@{ Command = $null; Args = @(); UnreadableReason = 'rvt-mcp entry command is not a string or path object' }
        }
        default {
            if (-not ($cmdProp.Value -is [string]) -or [string]::IsNullOrWhiteSpace($cmdProp.Value)) {
                return [pscustomobject]@{ Command = $null; Args = @(); UnreadableReason = 'rvt-mcp entry has no string command' }
            }
            $argsProp = Get-JsonProperty $EntryObj 'args'
            $entryArgs = @()
            if ($argsProp.Found -and $null -ne $argsProp.Value) {
                $arr = ConvertTo-StringArray $argsProp.Value
                if (-not $arr.Valid) {
                    return [pscustomobject]@{ Command = $null; Args = @(); UnreadableReason = 'rvt-mcp entry args is not a string array' }
                }
                $entryArgs = $arr.Items
            }
            return [pscustomobject]@{ Command = $cmdProp.Value; Args = $entryArgs; UnreadableReason = $null }
        }
    }
}

function Read-RvtJsonClientEntry([string]$Text, [string]$Path, $Spec) {
    $rootKey = if ($Spec.RootKey) { $Spec.RootKey } else { 'mcpServers' }
    $entryKind = if ($Spec.EntryKind) { $Spec.EntryKind } else { 'standard' }
    $rootOpen = Skip-JsonSpace $Text 0
    if ($rootOpen -ge $Text.Length) {
        try { $null = ConvertFrom-JsoncText $Text } catch {
            if ($_.Exception.Message -match 'Unterminated block comment') {
                return [pscustomobject]@{ Id = $Spec.Name; Path = $Path; HasEntry = $null; Command = $null; Args = @(); UnreadableReason = 'config file is not valid JSON' }
            }
        }
        return [pscustomobject]@{ Id = $Spec.Name; Path = $Path; HasEntry = $false; Command = $null; Args = @(); UnreadableReason = $null }
    }
    if ($Text[$rootOpen] -ne '{') {
        return [pscustomobject]@{ Id = $Spec.Name; Path = $Path; HasEntry = $null; Command = $null; Args = @(); UnreadableReason = 'config file is not a JSON object' }
    }
    # The whole file must be valid JSONC: syntax errors elsewhere could hide an
    # entry, and an entry read from a broken file is not known for sure.
    try { $doc = ConvertFrom-JsoncText $Text }
    catch {
        return [pscustomobject]@{ Id = $Spec.Name; Path = $Path; HasEntry = $null; Command = $null; Args = @(); UnreadableReason = 'config file is not valid JSON' }
    }
    $keySpan = Get-JsonMemberSpan $Text $rootOpen $rootKey
    if ($null -ne $keySpan -and $keySpan.ValueStart -lt $Text.Length -and $Text[$keySpan.ValueStart] -eq '{') {
        $entrySpan = Get-JsonMemberSpan $Text $keySpan.ValueStart 'rvt-mcp'
        if ($null -ne $entrySpan) {
            $member = $Text.Substring($entrySpan.ValueStart, $entrySpan.MemberEnd - $entrySpan.ValueStart)
            try { $parsed = ConvertFrom-JsoncText $member }
            catch {
                return [pscustomobject]@{ Id = $Spec.Name; Path = $Path; HasEntry = $true; Command = $null; Args = @(); UnreadableReason = 'could not parse rvt-mcp entry' }
            }
            $read = Read-RvtJsonEntryObject $parsed $entryKind
            return [pscustomobject]@{ Id = $Spec.Name; Path = $Path; HasEntry = $true; Command = $read.Command; Args = @($read.Args); UnreadableReason = $read.UnreadableReason }
        }
    }
    # Entry not found by span scan: still read escaped keys.
    if (-not (Test-JsonObject $doc)) {
        return [pscustomobject]@{ Id = $Spec.Name; Path = $Path; HasEntry = $null; Command = $null; Args = @(); UnreadableReason = 'config file is not a JSON object' }
    }
    $rootProp = Get-JsonProperty $doc $rootKey
    if ($rootProp.Found -and (Test-JsonObject $rootProp.Value)) {
        $entryProp = Get-JsonProperty $rootProp.Value 'rvt-mcp'
        if ($entryProp.Found) {
            $read = Read-RvtJsonEntryObject $entryProp.Value $entryKind
            return [pscustomobject]@{ Id = $Spec.Name; Path = $Path; HasEntry = $true; Command = $read.Command; Args = @($read.Args); UnreadableReason = $read.UnreadableReason }
        }
    }
    return [pscustomobject]@{ Id = $Spec.Name; Path = $Path; HasEntry = $false; Command = $null; Args = @(); UnreadableReason = $null }
}

function Read-TomlStringToken([string]$Text, [int]$Index) {
    if ($Index -lt 0 -or $Index -ge $Text.Length) { return $null }
    $quote = $Text[$Index]
    if ($quote -eq '"') {
        if ($Index + 2 -lt $Text.Length -and $Text.Substring($Index, 3) -eq '"""') { return $null }
        $i = $Index + 1
        while ($i -lt $Text.Length) {
            $c = $Text[$i]
            if ($c -eq "`r" -or $c -eq "`n") { return $null }
            if ($c -eq '\') { $i += 2; continue }
            if ($c -eq '"') {
                $raw = $Text.Substring($Index, $i - $Index + 1)
                try { $val = $raw | ConvertFrom-Json } catch { return $null }
                if (-not ($val -is [string])) { return $null }
                return [pscustomobject]@{ Value = $val; NextIndex = $i + 1 }
            }
            $i++
        }
        return $null
    }
    if ($quote -eq "'") {
        if ($Index + 2 -lt $Text.Length -and $Text.Substring($Index, 3) -eq "'''") { return $null }
        $i = $Index + 1
        while ($i -lt $Text.Length) {
            $c = $Text[$i]
            if ($c -eq "`r" -or $c -eq "`n") { return $null }
            if ($c -eq "'") {
                return [pscustomobject]@{ Value = $Text.Substring($Index + 1, $i - $Index - 1); NextIndex = $i + 1 }
            }
            $i++
        }
        return $null
    }
    return $null
}

function Skip-TomlArraySpace([string]$Text, [int]$Index) {
    while ($Index -lt $Text.Length) {
        $c = $Text[$Index]
        if ($c -eq ' ' -or $c -eq "`t" -or $c -eq "`r" -or $c -eq "`n") { $Index++; continue }
        if ($c -eq '#') {
            while ($Index -lt $Text.Length -and $Text[$Index] -ne "`n") { $Index++ }
            continue
        }
        break
    }
    return $Index
}

function Test-TomlLineEnd([string]$Text, [int]$Index) {
    while ($Index -lt $Text.Length) {
        $c = $Text[$Index]
        if ($c -eq ' ' -or $c -eq "`t") { $Index++; continue }
        if ($c -eq '#') { return $true }
        if ($c -eq "`r" -or $c -eq "`n") { return $true }
        return $false
    }
    return $true
}

function Read-RvtTomlClientEntry([string]$Text, [string]$Path, [string]$ClientId) {
    $tables = [regex]::Matches($Text, '(?ms)^[ \t]*\[mcp_servers\.(?:"rvt-mcp"|''rvt-mcp''|rvt-mcp)\][ \t]*(?:#[^\r\n]*)?\r?$(?<body>.*?)(?=^[ \t]*\[|\z)')
    if ($tables.Count -eq 0) {
        if ($Text -match '(?m)^[ \t]*(?:\[mcp_servers\.(?:"rvt-mcp"|''rvt-mcp''|rvt-mcp)(?![A-Za-z0-9_-])|(?:mcp_servers\.)?(?:"rvt-mcp"|''rvt-mcp''|rvt-mcp)(?:\.[A-Za-z0-9_-]+)*[ \t]*=)') {
            return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $true; Command = $null; Args = @(); UnreadableReason = 'could not parse TOML rvt-mcp entry' }
        }
        return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $false; Command = $null; Args = @(); UnreadableReason = $null }
    }
    if ($tables.Count -gt 1) {
        return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $true; Command = $null; Args = @(); UnreadableReason = 'multiple TOML rvt-mcp tables' }
    }
    $body = $tables[0].Groups['body'].Value
    $cmdMatches = [regex]::Matches($body, '(?m)^[ \t]*command[ \t]*=[ \t]*')
    if ($cmdMatches.Count -eq 0) {
        return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $true; Command = $null; Args = @(); UnreadableReason = 'TOML rvt-mcp entry has no command' }
    }
    if ($cmdMatches.Count -gt 1) {
        return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $true; Command = $null; Args = @(); UnreadableReason = 'TOML rvt-mcp entry has multiple command keys' }
    }
    $cmdTok = Read-TomlStringToken $body ($cmdMatches[0].Index + $cmdMatches[0].Length)
    if ($null -eq $cmdTok -or -not (Test-TomlLineEnd $body $cmdTok.NextIndex) -or [string]::IsNullOrWhiteSpace($cmdTok.Value)) {
        return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $true; Command = $null; Args = @(); UnreadableReason = 'TOML rvt-mcp entry has no valid string command' }
    }

    $entryArgs = New-Object System.Collections.Generic.List[string]
    $argsMatches = [regex]::Matches($body, '(?m)^[ \t]*args[ \t]*=[ \t]*')
    if ($argsMatches.Count -gt 1) {
        return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $true; Command = $null; Args = @(); UnreadableReason = 'TOML rvt-mcp entry has multiple args keys' }
    }
    if ($argsMatches.Count -eq 1) {
        $pos = $argsMatches[0].Index + $argsMatches[0].Length
        if ($pos -ge $body.Length -or $body[$pos] -ne '[') {
            return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $true; Command = $null; Args = @(); UnreadableReason = 'TOML rvt-mcp args is not an array' }
        }
        $pos++
        $closed = $false
        while ($pos -lt $body.Length) {
            $pos = Skip-TomlArraySpace $body $pos
            if ($pos -ge $body.Length) { break }
            if ($body[$pos] -eq ']') {
                $pos++
                if (-not (Test-TomlLineEnd $body $pos)) {
                    return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $true; Command = $null; Args = @(); UnreadableReason = 'TOML rvt-mcp args has unexpected trailing content' }
                }
                $closed = $true
                break
            }
            $argTok = Read-TomlStringToken $body $pos
            if ($null -eq $argTok) {
                return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $true; Command = $null; Args = @(); UnreadableReason = 'TOML rvt-mcp args contains an invalid element' }
            }
            $entryArgs.Add($argTok.Value)
            $pos = Skip-TomlArraySpace $body $argTok.NextIndex
            if ($pos -lt $body.Length -and $body[$pos] -eq ',') { $pos++; continue }
            if ($pos -lt $body.Length -and $body[$pos] -eq ']') { continue }
            return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $true; Command = $null; Args = @(); UnreadableReason = 'TOML rvt-mcp args array is malformed' }
        }
        if (-not $closed) {
            return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $true; Command = $null; Args = @(); UnreadableReason = 'TOML rvt-mcp args array is unterminated' }
        }
    }
    return [pscustomobject]@{ Id = $ClientId; Path = $Path; HasEntry = $true; Command = $cmdTok.Value; Args = @($entryArgs.ToArray()); UnreadableReason = $null }
}

# The rvt-mcp entry a client has now: config path, whether it exists, command
# and args read by the client's shape (never env or other members), and any
# reason the entry could not be read.
function Get-RvtClientEntry($Spec) {
    $path = $null
    if ($Spec.Kind -eq 'file') { $path = Resolve-McpConfigPath $Spec }
    elseif ($Spec.Kind -eq 'cli' -and $Spec.Paths) { $path = $Spec.Paths[0] }
    if ($Spec.Kind -eq 'deeplink') { return [pscustomobject]@{ Id = $Spec.Name; Path = $null; HasEntry = $null; Command = $null; Args = @(); UnreadableReason = $null } }
    if (-not $path -or -not [IO.File]::Exists($path)) { return [pscustomobject]@{ Id = $Spec.Name; Path = $path; HasEntry = $false; Command = $null; Args = @(); UnreadableReason = $null } }
    try { $text = [IO.File]::ReadAllText($path) }
    catch { return [pscustomobject]@{ Id = $Spec.Name; Path = $path; HasEntry = $null; Command = $null; Args = @(); UnreadableReason = 'config file could not be read' } }
    if ($text -notmatch '\S') { return [pscustomobject]@{ Id = $Spec.Name; Path = $path; HasEntry = $false; Command = $null; Args = @(); UnreadableReason = $null } }
    if ($path -match '(?i)\.toml$') { return Read-RvtTomlClientEntry $text $path $Spec.Name }
    return Read-RvtJsonClientEntry $text $path $Spec
}

function Add-RvtUnknownReferenceWarning([string]$ClientId, [string]$Reason) {
    if (-not $script:bwResult) { return }
    $prefix = "${ClientId}: "
    if (@($script:bwResult.warnings | Where-Object { $_.code -eq 'CLIENT_REFERENCE_UNKNOWN' -and $_.message -like ($prefix + '*') }).Count) { return }
    Add-BwWarning 'CLIENT_REFERENCE_UNKNOWN' ("{0}: {1}" -f $ClientId, $Reason)
}

# Shared reference decision used by both -Inspect (Get-RvtOldServerCopies) and
# prune (Remove-StaleServerVersions). Returns normalized copy path -> List[clientId].
# When a client's entry cannot be read or uses an unknown launcher with no path
# under the product's server\ folder, every old copy counts as referenced by it
# and one CLIENT_REFERENCE_UNKNOWN warning is recorded per client.
function Get-RvtOldServerReferences([string]$InstallRoot, [string[]]$CopyDirs, $ClientEntries = $null) {
    $refsByCopy = @{}
    $normalizedCopies = @()
    foreach ($dir in @($CopyDirs)) {
        $norm = ConvertTo-RvtNormalizedPath $dir
        if (-not $norm) { continue }
        if (-not $refsByCopy.ContainsKey($norm)) {
            $refsByCopy[$norm] = New-Object System.Collections.Generic.List[string]
            $normalizedCopies += $norm
        }
    }
    if ($normalizedCopies.Count -eq 0) { return $refsByCopy }

    $normInstall = ConvertTo-RvtNormalizedPath $InstallRoot
    $serverParent = if ($normInstall) { ConvertTo-RvtNormalizedPath (Split-Path -Parent $normInstall) } else { $null }
    if ($null -eq $ClientEntries) {
        $ClientEntries = @(foreach ($spec in @(Get-McpClientSpecs)) { Get-RvtClientEntry $spec })
    }

    foreach ($entry in @($ClientEntries)) {
        if ($null -eq $entry) { continue }
        $clientId = [string]$entry.Id

        if ($entry.UnreadableReason) {
            foreach ($copy in $normalizedCopies) {
                if (-not $refsByCopy[$copy].Contains($clientId)) { $refsByCopy[$copy].Add($clientId) }
            }
            Add-RvtUnknownReferenceWarning $clientId ("{0}; keeping all old server copies." -f $entry.UnreadableReason)
            continue
        }

        if (-not $entry.HasEntry) { continue }

        $allPaths = New-Object System.Collections.Generic.List[string]
        $cmdNorm = ConvertTo-RvtNormalizedPath $entry.Command
        if ($cmdNorm) { $allPaths.Add($cmdNorm) }
        foreach ($ap in @(Get-RvtCandidateArgPaths $entry.Args)) { $allPaths.Add($ap) }

        $isProductExe = Test-RvtServerExeCommand $entry.Command
        $underServerParent = $false
        if ($serverParent) {
            foreach ($p in $allPaths) {
                if (Test-RvtPathInFolder $p $serverParent) { $underServerParent = $true; break }
            }
        }
        if (-not $isProductExe -and -not $underServerParent) {
            foreach ($copy in $normalizedCopies) {
                if (-not $refsByCopy[$copy].Contains($clientId)) { $refsByCopy[$copy].Add($clientId) }
            }
            Add-RvtUnknownReferenceWarning $clientId ("unknown launcher '{0}' does not name a path under {1}; keeping all old server copies." -f $entry.Command, $serverParent)
            continue
        }

        foreach ($copy in $normalizedCopies) {
            foreach ($p in $allPaths) {
                if (Test-RvtPathInFolder $p $copy -AllowEqual) {
                    if (-not $refsByCopy[$copy].Contains($clientId)) { $refsByCopy[$copy].Add($clientId) }
                    break
                }
            }
        }
    }
    return $refsByCopy
}

# Detected clients and clients that already have an rvt-mcp entry.
function Get-RvtClientStates([string]$Exe) {
    foreach ($spec in @(Get-McpClientSpecs)) {
        $detected = [bool](Test-McpClientDetected $spec)
        $entry = Get-RvtClientEntry $spec
        if (-not $detected -and -not $entry.HasEntry) { continue }
        $points = if ($entry.HasEntry -and $entry.Command) { Test-SamePath $entry.Command $Exe } elseif ($entry.HasEntry) { $false } else { $null }
        # Why -Client would refuse this client, so a caller can say so before asking for it.
        $unusable = if ($entry.UnreadableReason) { $entry.UnreadableReason } elseif (-not $points) { Get-ClientUnusableReason $spec }
        [ordered]@{ id = $spec.Name; detected = $detected; has_entry = $entry.HasEntry; points_to_current = $points
            command = $entry.Command; action = 'skipped'; scope = 'user'; path = $entry.Path
            reason = $(if ($unusable) { $unusable } else { 'not requested' }) }
    }
}

# Server copies beside current\: running or still named by a client entry.
function Get-RvtOldServerCopies([string]$InstallRoot, $ClientStates, [string[]]$InUseDirs = @()) {
    $parent = Split-Path -Parent $InstallRoot
    if (-not $parent -or -not (Test-Path -LiteralPath $parent -PathType Container)) { return }
    $dirs = @(Get-ChildItem -LiteralPath $parent -Directory | Where-Object {
        -not (Test-SamePath $_.FullName $InstallRoot) -and (Test-ServerCopy $_.FullName)
    })
    if ($dirs.Count -eq 0) { return }
    $refsByCopy = Get-RvtOldServerReferences -InstallRoot $InstallRoot -CopyDirs @($dirs | ForEach-Object { $_.FullName })
    foreach ($dir in $dirs) {
        $normDir = ConvertTo-RvtNormalizedPath $dir.FullName
        $refs = @()
        if ($normDir -and $refsByCopy.ContainsKey($normDir)) { $refs = @($refsByCopy[$normDir].ToArray()) }
        $running = (Test-RvtExecutableRunning (Join-Path $dir.FullName 'rvt-mcp.exe')) -or
            (Test-RvtExecutableRunning (Join-Path $dir.FullName 'RvtMcp.Server.exe')) -or
            (@($InUseDirs | Where-Object { Test-SamePath $_ $dir.FullName }).Count -gt 0)
        [ordered]@{ path = $dir.FullName; running = $running; referenced_by = $refs }
    }
}

function Get-RvtLegacyRootState([string]$LocalAppData = $env:LOCALAPPDATA) {
    $old = Join-Path $LocalAppData 'RvtMcp'
    $new = Join-Path $LocalAppData 'Bimwright\rvt-mcp'
    $hasMarker = Test-Path -LiteralPath (Join-Path $new '.migrated-from-rvtmcp-v2') -PathType Leaf
    $status = if (-not (Test-Path -LiteralPath $old)) {
        if ($hasMarker) { 'migrated' } else { 'absent' }
    } elseif (-not (Test-Path -LiteralPath $new)) {
        'pending'
    } elseif ($hasMarker) {
        'retained'
    } else {
        'conflict'
    }
    return [ordered]@{ path = $old; status = $status }
}

# The one plan -Inspect, -WhatIf and install follow (IC-YRS-01..03). -Years is
# exactly what changes: another managed year is kept as it is. Without -Years
# every managed year follows the package, and one it lacks is dropped.
function Get-RvtYearPlan([int[]]$Requested, [int[]]$Packed, [int[]]$Detected, [int[]]$Managed) {
    $selected = @(if ($Requested.Count) { $Requested | Sort-Object -Unique } else { $Packed | Where-Object { $Detected -contains $_ } })
    $others = @($Managed | Where-Object { $selected -notcontains $_ })
    # Add-ins from before the data folder moved keep using the old folder, which
    # this install moves away: the new server could not find them, so none is kept.
    $keep = @(if ($Requested.Count -and (Get-RvtLegacyRootState).status -ne 'pending') { $others })
    $rest = @($others | Where-Object { $keep -notcontains $_ })
    return [pscustomobject]@{
        Selected  = $selected
        Keep      = $keep
        Refresh   = @($rest | Where-Object { $Packed -contains $_ })
        Drop      = @($rest | Where-Object { $Packed -notcontains $_ })
        NotPacked = @($selected | Where-Object { $Packed -notcontains $_ })
    }
}

# Version of an installed add-in, for example 2.5.3+bf47ce05...; empty when unreadable.
function Get-RvtAddinVersion([int]$Year) {
    $dll = Join-Path (Get-AddinsRoot $Year) 'RvtMcp\RvtMcp.Plugin.dll'
    if (-not [IO.File]::Exists($dll)) { return '' }
    return ([string][Diagnostics.FileVersionInfo]::GetVersionInfo($dll).ProductVersion).Trim()
}

# State shared by -Inspect, install and uninstall: package, host, installed_before.
function Set-RvtResultState([int[]]$Packed, [int[]]$Selected, [int[]]$Managed) {
    if (-not $script:bwResult) { return }
    $receipt = Read-BwInstallReceipt $ServerInstallRoot
    Set-BwResultField 'package' ([ordered]@{ version = $setupVersion; commit = $(if ($manifest) { [string]$manifest.commit } else { $null }); packed_years = @($Packed) })
    Set-BwResultField 'host' ([ordered]@{ app = 'Revit'; process = 'Revit'; running = [bool]@(Get-Process -Name Revit -ErrorAction SilentlyContinue).Count
        years_detected = @(Get-InstalledRevitYears); years_selected = @($Selected) })
    Set-BwResultField 'installed_before' ([ordered]@{ version = $(if ($receipt) { [string]$receipt.version } else { $null }); source = $(if ($receipt) { 'receipt' } else { 'unknown' }); plugin_years = @($Managed) })
    Set-BwResultField 'mcp_entry' ([ordered]@{ command = (Join-Path $ServerInstallRoot 'rvt-mcp.exe'); args = @() })
    Set-BwResultField 'data' ([ordered]@{ root = (Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp'); action = 'kept'; remaining = @() })
    $script:bwResult.legacy_roots.Clear()
    Add-BwResultItem 'legacy_roots' (Get-RvtLegacyRootState)
    if ($script:bwResult.host.running) { Add-BwNextStep 'CLOSE_HOST' 'Close every Revit window, then run the installer again.' }
}

function Add-RvtPluginResults([int[]]$Selected, [int[]]$Refresh, [int[]]$Drop, [int[]]$Managed, [int[]]$Packed, [int[]]$Keep = @()) {
    foreach ($year in $Selected) {
        $missing = $Packed.Count -and $Packed -notcontains $year
        Add-BwResultItem 'plugins' ([ordered]@{ year = $year; path = (Join-Path (Get-AddinsRoot $year) 'RvtMcp')
            action = $(if ($missing) { 'blocked' } elseif ($Managed -contains $year) { 'updated' } else { 'installed' })
            reason = $(if ($missing) { 'not in this package' } else { $null }) })
    }
    foreach ($year in $Refresh) {
        Add-BwResultItem 'plugins' ([ordered]@{ year = $year; path = (Join-Path (Get-AddinsRoot $year) 'RvtMcp'); action = 'refreshed'; reason = 'already installed; replaced from this package' })
    }
    foreach ($year in $Drop) {
        Add-BwResultItem 'plugins' ([ordered]@{ year = $year; path = (Join-Path (Get-AddinsRoot $year) 'RvtMcp'); action = 'dropped'; reason = 'not in this package' })
        Add-BwWarning 'MANAGED_YEAR_DROPPED' "Revit ${year}: this package has no add-in for it, so the installed one is removed. Keep an older release for that year or use another Revit year."
    }
    foreach ($year in $Keep) {
        Add-BwResultItem 'plugins' ([ordered]@{ year = $year; path = (Join-Path (Get-AddinsRoot $year) 'RvtMcp'); action = 'unchanged'; reason = 'not selected' })
        $version = Get-RvtAddinVersion $year
        $release = $setupVersion.TrimStart('v')
        if ($version -eq ('{0}+{1}' -f $release, $(if ($manifest) { $manifest.commit }))) { continue }
        Add-BwWarning 'MANAGED_YEAR_KEPT' ("Revit {0} was not selected, so it keeps its rvt-mcp add-in ({1}) while the server becomes {2}. Some tools may not work in that Revit until you run the installer again and select it." -f $year, $(if ($version) { $version.Split('+')[0] } else { 'unknown version' }), $release)
    }
}

function Add-RvtClientNextSteps($States, [string]$Exe) {
    $stale = @($States | Where-Object { $_.has_entry -and $_.points_to_current -eq $false -and (Test-RvtServerExeCommand $_.command) })
    if ($stale.Count) {
        $detail = "{0} still start an older rvt-mcp server; point them at {1}" -f (($stale | ForEach-Object { $_.id }) -join ', '), $Exe
        if (@($stale | Where-Object { $_.id -ne 'claude-desktop' }).Count) { $detail += ' (or run install.ps1 -Client <name>)' }
        if (@($stale | Where-Object { $_.id -eq 'claude-desktop' }).Count) { $detail += '; for Claude Desktop install the rvt-mcp .mcpb from the release again' }
        Add-BwNextStep 'REPOINT_CLIENT' ($detail + '.')
    }
    if (-not @($States | Where-Object { $_.has_entry -and $_.points_to_current }).Count) {
        Add-BwNextStep 'CONFIGURE_CLIENT' "Add an MCP server named rvt-mcp with command $Exe to your MCP client, or run install.ps1 -Client <name>."
    }
}

# Installed apps entries that the Windows Setup (.exe) registered for this folder.
# Matched by folder, so an entry of another profile or product is never touched.
function Get-WindowsSetupEntries([string]$SetupDir) {
    $want = [IO.Path]::GetFullPath($SetupDir).TrimEnd('\')
    foreach ($key in @(Get-ChildItem -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue)) {
        $location = [string]$key.GetValue('InstallLocation')
        if ($location -and $location.TrimEnd('\') -eq $want) { $key.PSPath }
    }
}

# A machine installed with the Windows Setup (.exe) keeps its uninstaller under
# setup\. When this script updates rvt-mcp, the removal scripts there and the
# version that Installed apps shows move to this release as well.
function Update-WindowsSetup {
    $setupDir = Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp\setup'
    $entries = @(Get-WindowsSetupEntries $setupDir)
    if (-not $entries.Count -or -not (Test-Path -LiteralPath $setupDir -PathType Container)) { return }
    try {
        foreach ($name in 'install.ps1', 'install-contract.ps1', 'uninstall-all.ps1') {
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination (Join-Path $setupDir $name) -Force
        }
        foreach ($entry in $entries) { Set-ItemProperty -LiteralPath $entry -Name 'DisplayVersion' -Value $setupVersion.TrimStart('v') }
    } catch {
        Write-Warning ("Installed apps still shows the previous rvt-mcp version: {0}" -f $_.Exception.Message)
    }
}

# --- Main -----------------------------------------------------------------
$agentsGuide = Get-AgentsGuidePath $PSScriptRoot
if ($WireClient) {
    Write-Warning 'install.ps1 -WireClient is deprecated; merged into -Client.'
    $Client = @($Client | Where-Object { $_ -ne 'none' }) + @($WireClient)
}
$resolvedYears = @(Resolve-YearsArgument $Years)
$Client = @(Resolve-ClientArgument $Client)
if (-not $Uninstall -and $Client -contains 'claude-desktop') {
    throw (New-BwInstallError 'invalid_arguments' 'CLIENT_USE_MCPB' 'Claude Desktop is configured with the rvt-mcp .mcpb extension from the GitHub release, not by install.ps1. Remove claude-desktop from -Client.')
}

$packedYears = @(Get-PackageYears)
$hasPackage = ($packedYears.Count -gt 0) -or ($null -ne $manifest) -or ($SourceDir -and (Test-Path -LiteralPath (Join-Path $SourceDir 'plugins') -PathType Container))
$script:managedBefore = @(Get-ManagedYears)
$detectedYears = @(Get-InstalledRevitYears)

if ($Inspect) {
    $selected = @(if ($resolvedYears.Count) { $resolvedYears | Sort-Object -Unique } else { $detectedYears })
    $refresh = @(); $drop = @(); $notPacked = @(); $keep = @()
    if ($hasPackage) {
        $plan = Get-RvtYearPlan $resolvedYears $packedYears $detectedYears $script:managedBefore
        $selected = $plan.Selected; $refresh = $plan.Refresh; $drop = $plan.Drop; $notPacked = $plan.NotPacked; $keep = $plan.Keep
    }
    if ($notPacked.Count) {
        Add-BwWarning 'YEAR_NOT_IN_PACKAGE' ("This package does not ship Revit {0}; an install with these -Years would stop with exit code 30." -f ($notPacked -join ', '))
    }
    Set-RvtResultState $packedYears $selected $script:managedBefore
    $legacy = Get-RvtLegacyRootState
    if ($legacy.status -eq 'pending' -and @(Get-ServerProcessPathsUnder $legacy.path).Count) {
        Add-BwWarning 'LEGACY_ROOT_IN_USE' ("An rvt-mcp server is running from {0}; an install would stop with exit code 11 until the MCP clients that use it are closed." -f $legacy.path)
        Add-BwNextStep 'RESTART_CLIENT' "Close the MCP clients that run rvt-mcp from $($legacy.path), then run the installer again."
    } elseif ($legacy.status -eq 'conflict') {
        Add-BwWarning 'LEGACY_ROOT_CONFLICT' ("Both {0} and {1} exist without a completed migration marker; an install would stop with exit code 11." -f $legacy.path, (Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp'))
    }
    Add-RvtPluginResults $selected $refresh $drop $script:managedBefore $(if ($hasPackage) { $packedYears } else { @() }) $keep
    $exe = Join-Path $ServerInstallRoot 'rvt-mcp.exe'
    $states = @(Get-RvtClientStates $exe)
    Set-BwResultField 'server' ([ordered]@{
        path       = $exe
        action     = $(if (-not $serverSourceDir) { 'skipped' } elseif (Test-Path -LiteralPath $exe) { 'updated' } else { 'installed' })
        smoke_test = 'not_run'
        running    = (Test-RvtExecutableRunning $exe)
        old_copies = @(Get-RvtOldServerCopies $ServerInstallRoot $states)
    })
    foreach ($state in $states) { Add-BwResultItem 'clients' $state }
    Add-RvtClientNextSteps $states $exe
    if ($hasPackage -and (($selected.Count - $notPacked.Count) + $refresh.Count) -eq 0 -and -not $notPacked.Count) {
        Add-BwWarning 'NO_COMPATIBLE_HOST' 'No Revit year this package ships is installed; an install would stop with exit code 30.'
    }
    Complete-BwInstall 'ok' $ResultPath
    return
}

# No -Client: no client config changes (IC-CLI-01). Install reports the
# detected clients and the server path; uninstall keeps the server, so their
# entries still work.
$clientRequested = @($Client | Where-Object { $_ -ne 'none' }).Count -gt 0
$script:serverExistedBefore = Test-ServerCopy $ServerInstallRoot

$selectedYears = @()
$refreshYears = @()
$dropYears = @()
$keepYears = @()
$notPackedYears = @()
$targetYears = @()

if ($Uninstall) {
    # Removal must not depend on Revit still being installed.
    $targetYears = if ($resolvedYears.Count) { @($resolvedYears | Sort-Object -Unique) } else { 2022..2027 }
    $selectedYears = $targetYears
} else {
    $plan = Get-RvtYearPlan $resolvedYears $packedYears $detectedYears $script:managedBefore
    $selectedYears = $plan.Selected; $refreshYears = $plan.Refresh; $dropYears = $plan.Drop; $keepYears = $plan.Keep; $notPackedYears = $plan.NotPacked
    if (-not $resolvedYears.Count -and $selectedYears.Count) {
        Write-Host ("Detected Revit years: {0}" -f ($selectedYears -join ', '))
    }
    $targetYears = @(@($selectedYears) + $refreshYears | Sort-Object -Unique)
}
Set-RvtResultState $packedYears $selectedYears $script:managedBefore

$handled = @()
$skipped = @()
$previewed = @()
$removedDuplicates = @()
$verified = @()
$inUse = @()
$legacyServers = @()
$serverCommand = $null
$serverCheck = 'not run'
$configDefault = $null
$wiredClients = @()
# A caller-supplied -ServerInstallRoot's parent is not ours to prune or sweep.
$ownServerRoot = -not $PSBoundParameters.ContainsKey('ServerInstallRoot')
$script:installChanges = if ($Uninstall) { $null } else { New-Object System.Collections.Generic.List[object] }
$script:installStage = $null
$script:legacyRootRelocated = $false

try {
    # Validate every selected payload before replacing any installed file.
    if (-not $WhatIfPreference) { Assert-RevitClosed }
    if (-not $Uninstall) {
        Assert-NamedClientsUsable $Client
        try { Assert-SetupManifest -Root $SourceDir -Manifest $manifest }
        catch { throw (New-BwInstallError 'package_invalid' 'PACKAGE_INVALID' $_.Exception.Message) }
        if ($notPackedYears.Count) {
            throw (New-BwInstallError 'no_compatible_host' 'YEAR_NOT_IN_PACKAGE' ("This package does not ship Revit {0} (packed: {1}). Nothing was changed." -f ($notPackedYears -join ', '), $(if ($packedYears.Count) { $packedYears -join ', ' } else { 'none' })))
        }
        if ($targetYears.Count -eq 0) {
            throw (New-BwInstallError 'no_compatible_host' 'NO_COMPATIBLE_HOST' ("No Revit year to install: packed {0}; detected {1}. Nothing was changed." -f $(if ($packedYears.Count) { $packedYears -join ', ' } else { 'none' }), $(if ($detectedYears.Count) { $detectedYears -join ', ' } else { 'none' })))
        }
        foreach ($year in $dropYears) {
            Write-Warning ("Revit {0}: an add-in for it is installed but this package does not ship it; {1} it so no add-in from another release remains." -f $year, $(if ($WhatIfPreference) { 'would remove' } else { 'removing' }))
        }
        foreach ($year in $targetYears) {
            $yearTwo = "{0:D2}" -f ($year - 2000)
            $zip = Join-Path $pluginSourceDir "RvtMcp.Plugin.R$yearTwo.zip"
            if (-not (Test-Path -LiteralPath $zip)) { throw (New-BwInstallError 'package_invalid' 'PACKAGE_INVALID' "Missing plugin ZIP for Revit ${year}: $zip") }
            try { Assert-PluginArchive -Zip $zip -AddinFile "RvtMcp.R$yearTwo.addin" -Year $year }
            catch { throw (New-BwInstallError 'package_invalid' 'PACKAGE_INVALID' $_.Exception.Message) }
        }
        if ($serverSourceDir -and -not (Find-ServerSourceExe $serverSourceDir)) {
            throw (New-BwInstallError 'package_invalid' 'PACKAGE_INVALID' 'Setup server executable is missing.')
        }
    }
    # A machine-wide manifest with the same AddInId would shadow or be shadowed
    # by the per-user one, and a per-user installer cannot remove it.
    foreach ($year in $targetYears) {
        $machine = @(Find-RvtMcpManifests -Folder (Get-MachineAddinsRoot $year) -Year $year)
        if ($machine.Count) {
            $message = "A machine-wide RvtMcp add-in for Revit $year exists at $($machine -join ', ') (same AddInId). Remove it with administrator rights"
            if ($Uninstall) { Write-Warning "$message; it was left in place." }
            else { throw (New-BwInstallError 'blocked' 'MACHINE_WIDE_COPY' "$message, then run the installer again. Nothing was changed.") }
        }
    }
    if (-not $Uninstall) {
        if (-not $WhatIfPreference) {
            $script:installStage = [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) ('rvtmcp-install-' + [guid]::NewGuid().ToString('N'))))
            New-Item -ItemType Directory -Path $script:installStage | Out-Null
            foreach ($year in $targetYears) {
                $zip = Join-Path $pluginSourceDir ("RvtMcp.Plugin.R{0:D2}.zip" -f ($year - 2000))
                Expand-PluginArchive -Zip $zip -Destination (Join-Path $script:installStage "$year")
            }
            if ($serverSourceDir) {
                Copy-Item -LiteralPath $serverSourceDir -Destination (Join-Path $script:installStage 'server') -Recurse
                $serverSourceDir = Join-Path $script:installStage 'server'
                # Receipt: the next install reads the installed version from it (IC-PKG-06).
                $manifestFile = Join-Path $SourceDir 'manifest.json'
                if ($manifest -and (Test-Path -LiteralPath $manifestFile -PathType Leaf)) {
                    Copy-Item -LiteralPath $manifestFile -Destination (Join-Path $serverSourceDir 'manifest.json')
                }
            }
            # A browser-downloaded ZIP extracted by Explorer marks every file as
            # coming from the Internet; Copy-Item/Move-Item keep that mark, and .NET
            # Framework hosts refuse to load a marked plug-in (0x80131515).
            Get-ChildItem -LiteralPath $script:installStage -Recurse -File | Unblock-File
            # Recheck after staging; a user may have launched Revit meanwhile.
            Assert-RevitClosed
        }
        # Relocate the pre-rename %LOCALAPPDATA%\RvtMcp\ tree before the first
        # write under the new product root (server deploy, config seeding).
        Move-LegacyProductRoot -LocalAppData $env:LOCALAPPDATA
        if ($script:legacyRootRelocated) { $script:serverExistedBefore = Test-ServerCopy $ServerInstallRoot }
    }

    foreach ($year in $targetYears) {
        $yearTwo = "{0:D2}" -f ($year - 2000)
        $addinFile = "RvtMcp.R$yearTwo.addin"
        $addinsRoot = Get-AddinsRoot $year
        $pluginDir = Join-Path $addinsRoot 'RvtMcp'
        $addinPath = Join-Path $addinsRoot $addinFile
        $duplicates = @(Get-DuplicateAddinItems -Year $year -AddinsRoot $addinsRoot -KeepManifest $addinPath)

        if ($Uninstall) {
            $targets = @(@($pluginDir, $addinPath) + $duplicates | Where-Object { Test-Path -LiteralPath $_ })
            foreach ($item in $targets) {
                if ($PSCmdlet.ShouldProcess($item, 'Remove RvtMcp add-in')) { Remove-UninstallPath $item }
            }
            foreach ($item in $duplicates) { $removedDuplicates += ("{0}\{1}" -f $year, (Split-Path -Leaf $item)) }
            if ($targets.Count) {
                if ($WhatIfPreference) {
                    Write-Host ("[R{0}] preview uninstall from {1}" -f $yearTwo, $addinsRoot)
                    $previewed += "R$yearTwo"
                } else {
                    Write-Host ("[R{0}] uninstalled from {1}" -f $yearTwo, $addinsRoot)
                    $handled += "R$yearTwo"
                }
            } else {
                Write-Host ("[R{0}] nothing to remove at {1}" -f $yearTwo, $addinsRoot)
                $skipped += "R$yearTwo"
            }
            continue
        }

        foreach ($item in $duplicates) {
            if ($PSCmdlet.ShouldProcess($item, 'Remove duplicate RvtMcp add-in (same AddInId)')) { Move-ToRollback $item }
            $removedDuplicates += ("{0}\{1}" -f $year, (Split-Path -Leaf $item))
        }

        if ($PSCmdlet.ShouldProcess($pluginDir, 'Install staged plugin and addin manifest with rollback')) {
            $stagedPlugin = Join-Path $script:installStage "$year"
            Set-InstallPath -Source (Join-Path $stagedPlugin $addinFile) -Destination $addinPath
            Set-InstallPath -Source $stagedPlugin -Destination $pluginDir
        }

        if ($WhatIfPreference) {
            Write-Host ("[R{0}] preview install -> {1}" -f $yearTwo, $pluginDir)
            $previewed += "R$yearTwo"
        } else {
            Write-Host ("[R{0}] installed -> {1}" -f $yearTwo, $pluginDir)
            $handled += "R$yearTwo"
        }
    }

    if (-not $Uninstall) {
        # Remove managed years the new package no longer ships (IC-YRS-03).
        # Only touches RvtMcp's own manifest(s) and RvtMcp\ folder (IC-LAY-02).
        foreach ($year in $dropYears) {
            $yearTwo = "{0:D2}" -f ($year - 2000)
            $addinsRoot = Get-AddinsRoot $year
            $pluginDir = Join-Path $addinsRoot 'RvtMcp'
            $addinPath = Join-Path $addinsRoot "RvtMcp.R$yearTwo.addin"
            $duplicates = @(Get-DuplicateAddinItems -Year $year -AddinsRoot $addinsRoot -KeepManifest $addinPath)
            $dropTargets = @(@($pluginDir, $addinPath) + $duplicates | Where-Object { Test-Path -LiteralPath $_ })
            foreach ($item in $dropTargets) {
                if ($PSCmdlet.ShouldProcess($item, "Remove managed Revit $year add-in (not in this package)")) { Move-ToRollback $item }
            }
            Write-Host ("[R{0}] {1}dropped from {2} (not in this package)" -f $yearTwo, $(if ($WhatIfPreference) { 'preview ' } else { '' }), $addinsRoot)
        }

        $serverCommand = Install-RvtMcpServer -ServerDir $serverSourceDir -InstallRoot $ServerInstallRoot
        if ($serverCommand -and -not $WhatIfPreference) {
            Test-ServerExecutable -Path $serverCommand
            $serverCheck = 'OK'
        } elseif ($serverCommand) {
            $serverCheck = 'skipped (WhatIf)'
        }
        # Finish payload verification before any client points at the relocated
        # server. A later verification failure would restore the old data root.
        if (-not $WhatIfPreference) {
            foreach ($year in $targetYears) {
                $yearTwo = "{0:D2}" -f ($year - 2000)
                $addinsRoot = Get-AddinsRoot $year
                Assert-InstalledPlugin -Year $year -Zip (Join-Path $pluginSourceDir "RvtMcp.Plugin.R$yearTwo.zip") -AddinPath (Join-Path $addinsRoot "RvtMcp.R$yearTwo.addin") -PluginDir (Join-Path $addinsRoot 'RvtMcp')
                $verified += "R$yearTwo"
            }
            Complete-LegacyMigration
        }
        $configDefault = Set-DefaultToolsetsConfig -ConfigPath (Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp\rvtmcp.config.json')
        if ($clientRequested) {
            if ($serverCommand) {
                $wiredClients = @(Invoke-McpClientWiring -Clients $Client -Exe $serverCommand -Mode Add)
            } else {
                $wiredClients = @('-Client requested but this package has no server to point at')
            }
        } else {
            $detected = @(Get-McpClientSpecs | Where-Object { Test-McpClientDetected $_ } | ForEach-Object { $_.Name })
            if ($detected.Count) {
                $wiredClients = @("detected: $($detected -join ', ') - not changed; wire with -Client <names> or -Client all")
            }
        }
        # After client wiring: a client just repointed no longer holds an old copy (IC-LAY-04).
        if ($serverCommand -and $ownServerRoot) {
            if ($PruneOldServers) {
                Remove-StaleServerVersions -InstallRoot $ServerInstallRoot
            } else {
                $legacyServers = @(Get-OtherServerVersions -InstallRoot $ServerInstallRoot)
            }
        }
    }
    if ($Uninstall -and $clientRequested) {
        $wiredClients = @(Invoke-McpClientWiring -Clients $Client -Mode Remove)
    }
} catch {
    $installFailure = $_
    try { if ($null -ne $script:installChanges) { Undo-InstallChanges } }
    catch {
        # Keep the cause next to the rollback failure in errors[].
        $cause = $installFailure.Exception
        Add-BwResultItem 'errors' ([ordered]@{ code = $(if ($cause.Data -and $cause.Data['BwCode']) { [string]$cause.Data['BwCode'] } else { 'INSTALL_FAILED' }); message = $cause.Message })
        $_.Exception.Data['BwOutcome'] = 'failed_needs_repair'
        $_.Exception.Data['BwCode'] = 'ROLLBACK_INCOMPLETE'
        throw
    }
    if (-not $Uninstall -and (Get-BwErrorOutcome $installFailure.Exception) -eq 'error') {
        $installFailure.Exception.Data['BwOutcome'] = 'failed_rolled_back'
        $installFailure.Exception.Data['BwCode'] = 'INSTALL_FAILED'
    }
    throw $installFailure
} finally {
    if ($script:installStage) {
        try { Remove-InstallPath $script:installStage } catch { Write-Warning "Staging cleanup failed: $_" }
    }
}
# Keep backups until every add-in, server and client change has succeeded.
foreach ($change in $script:installChanges) {
    if (-not $change.Backup -or -not (Test-Path -LiteralPath $change.Backup)) { continue }
    if (Test-ServerCopy $change.Backup) {
        if (-not (Remove-ServerCopy $change.Backup)) { $inUse += $change.Backup }
    } else {
        try { Remove-InstallPath $change.Backup } catch { Write-Warning "Backup retained at $($change.Backup): $_" }
    }
}
# Previous runs may have left copies that a client was still running.
if (-not $Uninstall -and -not $WhatIfPreference -and $serverCommand -and $ownServerRoot) {
    foreach ($dir in Get-LeftoverServerCopies (Split-Path -Parent ([IO.Path]::GetFullPath($ServerInstallRoot)))) {
        if ($inUse -contains $dir.FullName) { continue }
        if (-not (Remove-ServerCopy $dir.FullName)) { $inUse += $dir.FullName }
    }
}
# A relocated legacy tree can leave an emptied <root>\rvt\ behind once its
# server\ was flattened to server\. Remove it only when completely empty.
if (-not $Uninstall -and -not $WhatIfPreference) {
    $strayRvt = Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp\rvt'
    if (Test-Path -LiteralPath $strayRvt -PathType Container) {
        if (@(Get-ChildItem -LiteralPath $strayRvt -Force -ErrorAction SilentlyContinue).Count -eq 0) {
            Remove-Item -LiteralPath $strayRvt -Recurse -Force
        } else {
            Write-Host ("Leftover: {0} kept (not empty) - inspect it and remove it manually" -f $strayRvt)
        }
    }
}
$script:installChanges = $null
if (-not $Uninstall -and -not $WhatIfPreference -and $ownServerRoot) { Update-WindowsSetup }

Write-Host ""
Write-Host "=== install.ps1 summary ==="
Write-Host ("Mode    : {0}" -f $(if ($Uninstall) { 'Uninstall' } else { 'Install' }))
if (-not $Uninstall) { Write-Host ("Version : {0}" -f $setupVersion) }
Write-Host ("Source  : {0}" -f $SourceDir)
Write-Host ("Years   : {0}" -f ($targetYears -join ', '))
Write-Host ("Handled : {0}" -f $(if ($handled.Count) { $handled -join ', ' } else { 'none' }))
if ($previewed.Count) { Write-Host ("Previewed: {0}" -f ($previewed -join ', ')) }
if ($skipped.Count) { Write-Host ("Skipped : {0}" -f ($skipped -join ', ')) }
if ($removedDuplicates.Count) { Write-Host ("Removed : {0}{1}" -f ($removedDuplicates -join ', '), $(if ($WhatIfPreference) { ' (preview)' } else { '' })) }
if ($refreshYears.Count) { Write-Host ("Replaced: {0} - already installed, now from this package{1}" -f ($refreshYears -join ', '), $(if ($WhatIfPreference) { ' (preview)' } else { '' })) }
if ($dropYears.Count) { Write-Host ("Dropped : {0} - not in this package, removed{1}" -f ($dropYears -join ', '), $(if ($WhatIfPreference) { ' (preview)' } else { '' })) }
if ($keepYears.Count) { Write-Host ("Kept    : {0} - not selected, add-in unchanged" -f ($keepYears -join ', ')) }
if ($verified.Count) { Write-Host ("Verified: {0} match the package" -f ($verified -join ', ')) }
if (-not $Uninstall) {
    if ($serverCommand) { Write-Host ("Server  : {0} (check: {1})" -f $serverCommand, $serverCheck) }
    else { Write-Host 'Server  : not in this package' }
    switch ($configDefault) {
        'seeded'    { Write-Host ("Config  : seeded toolsets=all -> {0}\Bimwright\rvt-mcp\rvtmcp.config.json" -f $env:LOCALAPPDATA) }
        'merged'    { Write-Host ("Config  : added toolsets=all to {0}\Bimwright\rvt-mcp\rvtmcp.config.json" -f $env:LOCALAPPDATA) }
        'kept'      { Write-Host 'Config  : kept existing toolsets setting' }
        'skipped'   { Write-Host 'Config  : unreadable config - unchanged' }
        'previewed' { Write-Host ("Config  : preview seed toolsets=all -> {0}\Bimwright\rvt-mcp\rvtmcp.config.json" -f $env:LOCALAPPDATA) }
    }
}
foreach ($w in $wiredClients) { Write-Host ("Client  : {0}" -f $w) }
if ($Uninstall -and -not $clientRequested) {
    Write-Host 'Client  : entries left in place - re-run with -Client <names> to unwire'
}
if ($inUse.Count) { Write-Host ("In use  : {0} - restart MCP clients; removed at next install" -f ($inUse -join ', ')) }
if ($legacyServers.Count) { Write-Host ("Legacy  : {0} - repoint clients to the Server path, then run install.ps1 -PruneOldServers" -f (($legacyServers | ForEach-Object { $_.Name }) -join ', ')) }
if (-not $Uninstall) { Write-Host ("Next    : restart wired MCP clients to load rvt-mcp; manual wiring: {0}" -f $agentsGuide) }

$outcome = 'ok'
if ($script:bwResult) {
    $exe = Join-Path $ServerInstallRoot 'rvt-mcp.exe'
    $states = @(Get-RvtClientStates $exe)
    $script:bwResult.legacy_roots.Clear()
    Add-BwResultItem 'legacy_roots' (Get-RvtLegacyRootState)
    if ($Uninstall) {
        foreach ($year in $script:managedBefore) {
            $targeted = $targetYears -contains $year
            $addinsRoot = Get-AddinsRoot $year
            $pluginDir = Join-Path $addinsRoot 'RvtMcp'
            $addinPath = Join-Path $addinsRoot ("RvtMcp.R{0:D2}.addin" -f ($year - 2000))
            $left = $targeted -and -not $WhatIfPreference -and (
                (Test-Path -LiteralPath $pluginDir) -or
                (Test-Path -LiteralPath $addinPath) -or
                (@(Find-RvtMcpManifests -Folder $addinsRoot -Year $year).Count -gt 0)
            )
            Add-BwResultItem 'plugins' ([ordered]@{ year = $year; path = $pluginDir
                action = $(if ($left) { 'failed' } elseif ($targeted) { 'removed' } else { 'unchanged' })
                reason = $(if ($left) { 'some files could not be removed; close the programs using them and run again' } else { $null }) })
        }
        Set-BwResultField 'server' ([ordered]@{ path = $exe; action = 'unchanged'; smoke_test = 'not_run'; running = (Test-RvtExecutableRunning $exe); old_copies = @() })
        Set-BwResultField 'data' ([ordered]@{ root = (Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp'); action = 'kept'; remaining = @() })
        Set-BwResultField 'mcp_entry' ([ordered]@{ command = $exe; args = @() })
        if (-not $WhatIfPreference -and $script:managedBefore.Count) { Add-BwNextStep 'RESTART_HOST' 'Restart Revit so it stops loading rvt-mcp.' }
    } else {
        Add-RvtPluginResults $selectedYears $refreshYears $dropYears $script:managedBefore @() $keepYears
        Set-BwResultField 'server' ([ordered]@{ path = $exe
            action = $(if (-not $serverCommand) { 'skipped' } elseif ($script:serverExistedBefore) { 'updated' } else { 'installed' })
            smoke_test = $(if ($serverCheck -eq 'OK') { 'pass' } else { 'not_run' })
            running = (Test-RvtExecutableRunning $exe)
            old_copies = @(Get-RvtOldServerCopies $ServerInstallRoot $states $inUse) })
        if (-not $WhatIfPreference) { Add-BwNextStep 'RESTART_HOST' 'Restart Revit to load the new rvt-mcp add-in.' }
        if ($inUse.Count) { Add-BwNextStep 'RESTART_CLIENT' ("Restart the MCP clients that still run an older rvt-mcp server: {0}" -f ($inUse -join ', ')) }
        elseif (@($states | Where-Object { $_.points_to_current }).Count) { Add-BwNextStep 'RESTART_CLIENT' 'Restart the MCP clients that use rvt-mcp to load the new server.' }
        Add-RvtClientNextSteps $states $exe
        Add-BwNextStep 'RUN_HEALTH_CHECK' 'After Revit and the MCP client restart, call revit_health.'
    }
    if (-not $clientRequested) { foreach ($state in $states) { Add-BwResultItem 'clients' $state } }
    elseif ($Uninstall) {
        # IC-CLI-07: a failed client (for example one whose config could not be read) may still have its entry.
        $left = @(@($states | Where-Object { $_.has_entry } | ForEach-Object { $_.id }) +
            @($script:bwResult.clients | Where-Object { $_.action -eq 'failed' } | ForEach-Object { $_.id }) | Select-Object -Unique)
        if ($left.Count) { Add-BwNextStep 'UNCONFIGURE_CLIENT' ("These clients still have an rvt-mcp entry, or their config could not be read: {0}" -f ($left -join ', ')) }
    }
    # IC-OUT-04: -WhatIf changes nothing, so clients it predicts to fail do not make it partial.
    if ((-not $WhatIfPreference -and @($script:bwResult.clients | Where-Object { $_.action -eq 'failed' }).Count) -or
        @($script:bwResult.plugins | Where-Object { $_.action -eq 'failed' }).Count -or
        @($script:bwResult.errors | Where-Object { $_.code -eq 'REMOVE_FAILED' }).Count) { $outcome = 'partial' }
}
Complete-BwInstall $outcome $ResultPath
