#Requires -Version 5.1
<#
.SYNOPSIS
  Remove RvtMcp from this machine: Revit add-ins, server, discovery files,
  spill cache and the rvt-mcp entry in every MCP client that has one.
  Personal data under %LOCALAPPDATA%\Bimwright\rvt-mcp is kept unless -Purge.
  A leftover legacy %LOCALAPPDATA%\RvtMcp folder gets the same treatment.

.DESCRIPTION
  Runs this sweep:
    1. RvtMcp add-ins for every Revit year 2022-2027, including other manifests
       that carry RvtMcp's AddInId such as Bimwright-era copies (delegates to
       install.ps1 -Uninstall).
    2. Legacy .NET global tool RvtMcp.Server, if present.
    3. The 'rvt-mcp' entry in each MCP client that has one (every supported
       client, Claude Desktop included; delegates to install.ps1 -Uninstall
       -Client all); other entries stay as they are. An entry that cannot be
       removed is reported (exit 40).
    4. Server copies, discovery files (revit-YYYY.json and revit-YYYY-PID.json)
       and the spill cache in
       %LOCALAPPDATA%\Bimwright\rvt-mcp\ (and a leftover legacy
       %LOCALAPPDATA%\RvtMcp\, if one still exists). A server copy that an MCP
       client is still running is kept whole and reported; close that client
       and run again. Everything else - settings, locales\, ToolBaker
       data (bake.db + sidecars, baked\), firm-profiles\, shared-parameters.txt,
       the .migrated-from-bimwright and .migrated-from-rvtmcp-v2 markers, logs,
       journals, captures and anything unrecognized - is kept. -Purge deletes
       the whole folder; -Purge -KeepLogs keeps logs. The shared
       %LOCALAPPDATA%\Bimwright\ parent and other bimwright product folders are
       never removed.
    5. The setup\ folder and the Installed apps entry of the Windows Setup
       (.exe), only when every step above is complete, so that an incomplete
       removal can be repeated from Installed apps.

  Each step is independently skippable if the target does not exist. Failure
  mid-step does not abort the chain. Exit codes (BW-INSTALL-001): 0 done, 2 not
  confirmed (no -Yes; the plan is reported and nothing changes), 10 Revit
  running, 40 partial (something was kept, for example a server a client still
  runs or a client entry that could not be removed).

.PARAMETER WhatIf
  Print the full plan, write nothing.

.PARAMETER Yes
  Confirm the removal. Without it the script reports the plan and changes
  nothing.

.PARAMETER ResultPath
  Write the result as JSON (schema bimwright.install/v1) to this file, outside
  the setup folder.

.PARAMETER KeepLogs
  Only matters with -Purge (without it, logs are kept anyway). Preserves:
  - any `logs\` subdirectory (recursively)
  - any loose `*.log` / `*.jsonl` files at the root of the product folder

.PARAMETER Purge
  Delete the whole %LOCALAPPDATA%\Bimwright\rvt-mcp\ tree during step 4 (and a
  leftover %LOCALAPPDATA%\RvtMcp\ tree), including settings, locales\,
  ToolBaker data (bake.db + sidecars, baked\), firm-profiles\,
  shared-parameters.txt, migration markers, journals, captures and logs.
  Combine with -KeepLogs to still keep logs.

.PARAMETER KeepWindowsSetup
  Leave the setup\ folder and the Installed apps entry of the Windows Setup
  (.exe). Its uninstaller passes this switch because it runs from that folder
  and removes both itself.

.EXAMPLE
  pwsh scripts/uninstall-all.ps1 -WhatIf
  pwsh scripts/uninstall-all.ps1 -Yes
  pwsh scripts/uninstall-all.ps1 -Yes -Purge
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$Yes,
    [switch]$KeepLogs,
    [switch]$Purge,
    [switch]$KeepWindowsSetup,
    [string]$ResultPath
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'install-contract.ps1')
$script:bwResult = New-BwInstallResult 'rvt-mcp' 'uninstall-all'
trap { Complete-BwInstallFailure $_ $ResultPath }
Assert-BwResultPathOutside $PSScriptRoot

$script:handled = @()
$script:skipped = @()
$script:failed  = @()

# Duplicated from install.ps1 on purpose: both scripts are standalone entry points.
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

# Duplicated from install.ps1 on purpose, as above.
# Installed apps entries that the Windows Setup (.exe) registered for this folder.
# Matched by folder, so an entry of another profile or product is never touched.
function Get-WindowsSetupEntries([string]$SetupDir) {
    $want = [IO.Path]::GetFullPath($SetupDir).TrimEnd('\')
    foreach ($key in @(Get-ChildItem -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue)) {
        $location = [string]$key.GetValue('InstallLocation')
        if ($location -and $location.TrimEnd('\') -eq $want) { $key.PSPath }
    }
}

function Remove-WindowsSetupEntries([string]$SetupDir) {
    foreach ($entry in @(Get-WindowsSetupEntries $SetupDir)) {
        if ($PSCmdlet.ShouldProcess($entry, 'Remove Installed apps entry')) {
            Remove-Item -LiteralPath $entry -Recurse -Force
            Write-Host '[windows-setup] removed the Installed apps entry of the Windows Setup'
        }
    }
}

# No prompt (BW-INSTALL-001): without -Yes or -WhatIf the plan is reported and
# nothing changes, so an agent without a console never hangs on a question.
function Confirm-Sweep {
    param([string[]]$PlannedTargets)
    Write-Host ""
    Write-Host "=== uninstall-all.ps1 - planned targets ==="
    foreach ($t in $PlannedTargets) { Write-Host "  - $t" }
    Write-Host ""
    return [bool]($Yes -or $WhatIfPreference)
}

# Steps 1 and 3: install.ps1 -Uninstall removes the add-ins and, with -Client
# all, the rvt-mcp entry from every client that has one. Its result file
# carries the per-plug-in and per-client outcome into this script's result.
function Invoke-Step1-Plugin {
    $installScript = Join-Path $PSScriptRoot 'install.ps1'
    if (-not (Test-Path $installScript)) {
        Write-Warning "[step1] install.ps1 not found at $installScript - cannot remove plugin"
        $script:failed += 'step1-plugin'
        return
    }
    $stepResult = Join-Path ([IO.Path]::GetTempPath()) ('rvtmcp-uninstall-' + [guid]::NewGuid().ToString('N') + '.json')
    try {
        & $installScript -Uninstall -Client all -ResultPath $stepResult -WhatIf:$WhatIfPreference
        $code = $LASTEXITCODE
        $step = $null
        if ([IO.File]::Exists($stepResult)) {
            $step = [IO.File]::ReadAllText($stepResult) | ConvertFrom-Json
            foreach ($item in @($step.plugins)) { Add-BwResultItem 'plugins' $item }
            foreach ($item in @($step.clients)) { Add-BwResultItem 'clients' $item }
            foreach ($item in @($step.warnings)) { Add-BwResultItem 'warnings' $item }
            foreach ($item in @($step.errors)) { Add-BwResultItem 'errors' $item }
            foreach ($item in @($step.next_steps)) { Add-BwNextStep ([string]$item.code) ([string]$item.detail) }
        }
        if ($code -eq 10) { throw (New-BwInstallError 'host_running' 'HOST_RUNNING' 'Revit running. Close every Revit window, then run uninstall-all.ps1 again; nothing was removed.') }
        # 40: partial removal (locked add-in file or a client entry could not be removed).
        if ($code -ne 0 -and $code -ne 40) { throw "install.ps1 -Uninstall exited with code $code" }
        $pluginFailed = $step -and (@($step.plugins | Where-Object { $_.action -eq 'failed' }).Count -gt 0 -or
            @($step.errors | Where-Object { $_.code -eq 'REMOVE_FAILED' }).Count -gt 0)
        # IC-OUT-04: under -WhatIf a failed client is only a prediction; the dry run still ends ok.
        $clientFailed = -not $WhatIfPreference -and $step -and (@($step.clients | Where-Object { $_.action -eq 'failed' }).Count -gt 0)
        if ($pluginFailed) { $script:failed += 'step1-plugin' } else { $script:handled += 'step1-plugin' }
        if ($clientFailed -or ($code -eq 40 -and -not $pluginFailed)) { $script:failed += 'step3-clients' } else { $script:handled += 'step3-clients' }
    } catch {
        if ((Get-BwErrorOutcome $_.Exception) -eq 'host_running') { throw }
        Write-Warning ("[step1] plugin uninstall failed: {0}" -f $_.Exception.Message)
        $script:failed += 'step1-plugin'
    } finally {
        if ([IO.File]::Exists($stepResult)) { Remove-Item -LiteralPath $stepResult -Force }
    }
}

function Invoke-Step2-DotnetTool {
    $toolName = 'RvtMcp.Server'
    try {
        $list = & dotnet tool list -g 2>&1 | Out-String
    } catch {
        Write-Warning "[step2] 'dotnet' not on PATH - cannot check global tools"
        $script:skipped += 'step2-dotnet-tool'
        return
    }

    if ($list -notmatch [regex]::Escape($toolName.ToLower())) {
        Write-Host "[step2] $toolName not installed - nothing to remove"
        $script:skipped += 'step2-dotnet-tool'
        return
    }

    try {
        if ($PSCmdlet.ShouldProcess($toolName, 'dotnet tool uninstall -g')) {
            & dotnet tool uninstall -g $toolName
        } else {
            Write-Host "[step2] (WhatIf) would run: dotnet tool uninstall -g $toolName"
        }
        $script:handled += 'step2-dotnet-tool'
    } catch {
        Write-Warning ("[step2] uninstall failed: {0}" -f $_.Exception.Message)
        $script:failed += 'step2-dotnet-tool'
    }
}

function Invoke-Step4-Discovery {
    param([string]$Root)
    if ($null -eq $script:serverInUse) { $script:serverInUse = @() }
    if ($null -eq $script:dataKept) { $script:dataKept = @() }
    if (-not (Test-Path -LiteralPath $Root)) {
        Write-Host "[step4] $Root not present - nothing to remove"
        $script:skipped += 'step4-discovery'
        return
    }

    $hadToolBakerData = (Test-Path -LiteralPath (Join-Path $Root 'bake.db')) -or (Test-Path -LiteralPath (Join-Path $Root 'baked')) -or
        (@(Get-ChildItem -LiteralPath $Root -Force -File -Filter 'bake.db-*' -ErrorAction SilentlyContinue).Count -gt 0)

    # Server copies first: a copy an MCP client still runs cannot be deleted
    # (its exe is locked). Keep it whole and report it instead of half-deleting.
    # Current layout uses server\; relocated legacy trees can still carry the
    # nested rvt\server\ shape.
    $inUse = @()
    foreach ($serverParent in @((Join-Path $Root 'server'), (Join-Path $Root 'rvt\server'))) {
        if (Test-Path -LiteralPath $serverParent) {
            foreach ($dir in Get-ChildItem -LiteralPath $serverParent -Directory -Force) {
                if ($PSCmdlet.ShouldProcess($dir.FullName, 'Remove server copy')) {
                    if (-not (Remove-ServerCopy $dir.FullName)) { $inUse += $dir.FullName }
                }
            }
        }
    }
    if ($inUse.Count) {
        Write-Warning ("[step4] server copies still used by an MCP client were kept: {0}. Close MCP clients that use rvt-mcp, then run again." -f ($inUse -join ', '))
        $script:failed += 'step4-discovery'
        $script:serverInUse += $inUse
    }

    # The Windows Setup's folder is not user data and is left to Remove-WindowsSetup.
    $windowsSetup = Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp\setup'
    $holdsWindowsSetup = $Root -eq (Split-Path -Parent $windowsSetup) -and (Test-Path -LiteralPath $windowsSetup)
    if ($Purge -and -not $KeepLogs -and $inUse.Count -eq 0 -and -not $holdsWindowsSetup) {
        if ($PSCmdlet.ShouldProcess($Root, 'Remove-Item -Recurse')) {
            try {
                Remove-Item -LiteralPath $Root -Recurse -Force
            } catch {
                Write-Warning ("[step4] failed to remove {0}: {1}" -f $Root, $_.Exception.Message)
                $script:failed += 'step4-discovery'
                if (Test-Path -LiteralPath $Root) {
                    $script:dataKept += @(Get-ChildItem -LiteralPath $Root -Force -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
                }
                return
            }
        }
        $verb = if ($WhatIfPreference) { 'preview remove' } else { 'removed' }
        Write-Host ("[step4] {0} {1}" -f $verb, $Root)
        $script:handled += 'step4-discovery'
        if ($hadToolBakerData) { $script:handled += 'step5-toolbaker (contained)' }
        return
    }

    # Default-deny: only known-safe entries are removed. Everything else -
    # settings, translations, ToolBaker data, logs, captures, and anything we do
    # not recognize - stays. LiteralPath everywhere: names may contain [ ].
    $preserved = @()
    $stepFailed = ($inUse.Count -gt 0)
    foreach ($e in Get-ChildItem -LiteralPath $Root -Force) {
        $inUseHere = $inUse.Count -gt 0 -and
            (@($inUse | Where-Object { $_.StartsWith($e.FullName.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0)
        if (($e.Name -eq 'rvt' -or $e.Name -eq 'server') -and $inUseHere) {
            $preserved += $e.Name
            continue
        }
        if ($holdsWindowsSetup -and $e.Name -eq 'setup') { continue }
        $remove = $false
        if ($Purge) {
            if (-not $KeepLogs) {
                $remove = $true
            } elseif ($e.PSIsContainer) {
                $remove = ($e.Name -ne 'logs')
            } else {
                $remove = ($e.Extension -notin @('.log', '.jsonl'))
            }
        } else {
            # Sweep both generations even when only an older version was installed.
            $remove = ($e.Name -in @('rvt', 'server', 'spill')) -or
                (-not $e.PSIsContainer -and $e.Name -match '^revit-\d{4}(?:-\d+)?\.json$')
        }
        if (-not $remove) {
            $preserved += $e.Name
            continue
        }
        if ($PSCmdlet.ShouldProcess($e.FullName, 'Remove-Item -Recurse')) {
            try {
                Remove-Item -LiteralPath $e.FullName -Recurse -Force
            } catch {
                Write-Warning ("[step4] failed to remove {0}: {1}" -f $e.FullName, $_.Exception.Message)
                $script:failed += 'step4-discovery'
                $stepFailed = $true
                $preserved += $e.Name
                continue
            }
        }
    }
    if (-not $WhatIfPreference -and (Test-Path -LiteralPath $Root) -and @(Get-ChildItem -LiteralPath $Root -Force).Count -eq 0) {
        try {
            Remove-Item -LiteralPath $Root -Force
        } catch {
            Write-Warning ("[step4] failed to remove empty {0}: {1}" -f $Root, $_.Exception.Message)
            $script:failed += 'step4-discovery'
            $stepFailed = $true
        }
    }
    $script:dataKept += @($preserved | ForEach-Object { Join-Path $Root $_ })
    $keptMsg = if ($preserved.Count -gt 0) { ($preserved -join ', ') } else { '(nothing to keep)' }
    $verb = if ($WhatIfPreference) { 'preview clean' } else { 'cleaned' }
    Write-Host ("[step4] {0} {1} (kept: {2})" -f $verb, $Root, $keptMsg)
    if (-not $Purge -and $preserved.Count -gt 0) {
        Write-Host "[step4] kept personal data and logs - run with -Purge to delete everything"
    }
    if (-not $stepFailed) { $script:handled += 'step4-discovery' }
    if ($Purge -and $hadToolBakerData) { $script:handled += 'step5-toolbaker (contained)' }
}

# Last on purpose: while anything else is left, the uninstaller and its Installed
# apps entry stay, so the removal can be repeated from there.
function Remove-WindowsSetup {
    param([string]$Root)
    $setupDir = Join-Path $Root 'setup'
    if (Test-Path -LiteralPath $setupDir) {
        if ($script:failed.Count) {
            Write-Host "[windows-setup] kept $setupDir and its Installed apps entry until the rest is removed"
            $script:dataKept += $setupDir
            return
        }
        if ($PSCmdlet.ShouldProcess($setupDir, 'Remove-Item -Recurse')) {
            try {
                Remove-Item -LiteralPath $setupDir -Recurse -Force
                if (@(Get-ChildItem -LiteralPath $Root -Force).Count -eq 0) { Remove-Item -LiteralPath $Root -Force }
            } catch {
                Write-Warning ("[windows-setup] failed to remove {0}: {1}" -f $setupDir, $_.Exception.Message)
                $script:failed += 'windows-setup'
                $script:dataKept += $setupDir
            }
        }
    }
    # An entry is of no use once its uninstaller is gone.
    if ($WhatIfPreference -or -not @(Get-ChildItem -LiteralPath $setupDir -Filter 'unins*.exe' -ErrorAction SilentlyContinue).Count) {
        Remove-WindowsSetupEntries $setupDir
    }
}

# --- Main ---
$step4Plan = 'Step4: %LOCALAPPDATA%\Bimwright\rvt-mcp\ server copies (kept while an MCP client still runs them), discovery files (revit-YYYY.json and revit-YYYY-PID.json) and spill cache (settings, translations, ToolBaker data, logs and captures are kept); a leftover %LOCALAPPDATA%\RvtMcp\ gets the same sweep'
if ($Purge) {
    $step4Plan = 'Step4 (-Purge): PERMANENTLY delete %LOCALAPPDATA%\Bimwright\rvt-mcp\ (and a leftover %LOCALAPPDATA%\RvtMcp\) including settings, translations, ToolBaker data, firm profiles, shared parameters, captures and logs; the Bimwright parent and sibling products are never touched'
    if ($KeepLogs) { $step4Plan += ' (logs kept)' }
}
$planned = @(
    'Step1: RvtMcp add-ins for Revit 2022-2027, including legacy manifests with the same AddInId (via install.ps1 -Uninstall)'
    'Step2: global tool RvtMcp.Server, if present'
    'Step3: the rvt-mcp entry in every MCP client that has one (via install.ps1 -Uninstall -Client all); other entries are kept'
    $step4Plan
    if (-not $KeepWindowsSetup) { 'Last: the setup\ folder and Installed apps entry of the Windows Setup (.exe), if present, once everything above is removed' }
)

$script:serverInUse = @()
$script:dataKept = @()
$dataRoot = Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp'
$serverExe = Join-Path $dataRoot 'server\current\rvt-mcp.exe'
$serverExistedBefore = Test-Path -LiteralPath $serverExe
Set-BwResultField 'mcp_entry' ([ordered]@{ command = $serverExe; args = @() })
# Without -Yes the sweep runs as -WhatIf, so the result file carries the plan
# (IC-PAR-03), and the run ends with exit 2.
$planOnly = -not (Confirm-Sweep $planned)
if ($planOnly) {
    Write-Host "Not confirmed: nothing is removed. Run again with -Yes to remove the items above."
    $WhatIfPreference = $true
}
$hostRunning = @(Get-Process -Name Revit -ErrorAction SilentlyContinue).Count -gt 0
Set-BwResultField 'host' ([ordered]@{ app = 'Revit'; process = 'Revit'; running = $hostRunning; years_detected = @(); years_selected = @() })
if ($hostRunning) {
    Add-BwNextStep 'CLOSE_HOST' 'Close every Revit window, then run uninstall-all.ps1 again.'
    if (-not $WhatIfPreference) { throw (New-BwInstallError 'host_running' 'HOST_RUNNING' 'Revit running. Close every Revit window, then run uninstall-all.ps1 again; nothing was removed.') }
}

try {
    Invoke-Step1-Plugin
    Invoke-Step2-DotnetTool
    Invoke-Step4-Discovery -Root (Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp')
    # A leftover pre-rename %LOCALAPPDATA%\RvtMcp\ gets the same Keep/Purge sweep.
    Invoke-Step4-Discovery -Root (Join-Path $env:LOCALAPPDATA 'RvtMcp')
    if (-not $KeepWindowsSetup) { Remove-WindowsSetup -Root $dataRoot }
} catch {
    if ((Get-BwErrorOutcome $_.Exception) -eq 'host_running') { throw }
    Write-Warning ("[main] unexpected error - summary follows. Error: {0}" -f $_.Exception.Message)
    $script:failed += 'main-unexpected-error'
    Add-BwResultItem 'errors' ([ordered]@{ code = 'UNEXPECTED'; message = $_.Exception.Message })
} finally {
    Write-Host ""
    Write-Host "=== uninstall-all.ps1 summary ==="
    $mode = if ($WhatIfPreference) { 'WhatIf (no changes)' } else { 'Execute' }
    Write-Host ("Mode   : {0}" -f $mode)
    Write-Host ("Handled: {0}" -f (($script:handled) -join ', '))
    if ($script:skipped.Count -gt 0) { Write-Host ("Skipped: {0}" -f (($script:skipped) -join ', ')) }
    if ($script:failed.Count  -gt 0) { Write-Host ("Failed : {0}" -f (($script:failed)  -join ', ')) }
}

$serverGone = -not (Test-Path -LiteralPath $serverExe)
Set-BwResultField 'server' ([ordered]@{ path = $serverExe
    action = $(if ($WhatIfPreference -or -not $serverExistedBefore -or -not $serverGone) { 'unchanged' } else { 'removed' })
    smoke_test = 'not_run'; running = (Test-BwExecutableRunning $serverExe)
    old_copies = @($script:serverInUse | ForEach-Object { [ordered]@{ path = $_; running = $true; referenced_by = @() } }) })
Set-BwResultField 'data' ([ordered]@{ root = $dataRoot
    action = $(if (-not $Purge) { 'kept' } elseif ($script:dataKept.Count -or $script:failed.Count) { 'partially_purged' } else { 'purged' })
    remaining = @($script:dataKept) })
if ($script:serverInUse.Count) { Add-BwNextStep 'RESTART_CLIENT' 'Close the MCP clients that still run rvt-mcp, then run uninstall-all.ps1 again.' }
if (-not $WhatIfPreference) { Add-BwNextStep 'RESTART_HOST' 'Restart Revit so it stops loading rvt-mcp.' }
if ($planOnly) {
    Add-BwResultItem 'errors' ([ordered]@{ code = 'CONFIRMATION_REQUIRED'; message = 'Run uninstall-all.ps1 with -Yes to remove rvt-mcp; nothing was removed. The planned actions are listed in this result.' })
    Complete-BwInstall 'invalid_arguments' $ResultPath
}
Complete-BwInstall $(if ($script:failed.Count -gt 0) { 'partial' } else { 'ok' }) $ResultPath
