#Requires -Version 5.1
<#
.SYNOPSIS
  Runs install.ps1 / uninstall-all.ps1 for the Windows Setup wizard
  (RvtMcp.Setup.iss) and hands their JSON result back as an INI file, which is
  what Inno Setup can read.

.DESCRIPTION
  The wizard holds no install logic. This script only passes the user's choices
  on and turns bimwright.install/v1 results into short text for the pages.
  It exits with the engine's own exit code (BW-INSTALL-001).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidateSet('Inspect', 'Preview', 'Install', 'Uninstall')][string]$Action,
    [Parameter(Mandatory = $true)][string]$Engine,  # folder with install.ps1 (and uninstall-all.ps1)
    [Parameter(Mandatory = $true)][string]$Answer,  # INI file to write, outside $Engine
    [string]$Years,
    [string]$Client,
    [switch]$Purge
)
$ErrorActionPreference = 'Stop'
# Started from PowerShell 7, this Windows PowerShell inherits its module path
# and would load modules it cannot use.
$env:PSModulePath = (Join-Path $PSHOME 'Modules') + ';' + (Join-Path $env:ProgramFiles 'WindowsPowerShell\Modules')

$clientNames = @{
    'claude' = 'Claude Code'; 'claude-desktop' = 'Claude Desktop'; 'codex' = 'Codex'; 'grok' = 'Grok'
    'cursor' = 'Cursor'; 'cline' = 'Cline / Roo Code'; 'gemini' = 'Gemini CLI'; 'antigravity' = 'Antigravity'
    'devin' = 'Devin'; 'lmstudio' = 'LM Studio'; 'kiro' = 'Kiro'; 'qwen' = 'Qwen Code'; 'windsurf' = 'Windsurf'
    'opencode' = 'OpenCode'; 'kilo' = 'Kilo Code'; 'vscode' = 'VS Code'; 'kun' = 'Kun'; 'zed' = 'Zed'
    'cherry-studio' = 'Cherry Studio'
}
function Get-ClientName([string]$Id) { if ($clientNames.ContainsKey($Id)) { $clientNames[$Id] } else { $Id } }

$lines = New-Object System.Collections.Generic.List[string]
function Add-Line([string]$Key, $Value) { $lines.Add($Key + '=' + (([string]$Value) -replace '\s+', ' ').Trim()) }
function Add-List([string]$Section, [object[]]$Items) {
    $lines.Add("[$Section]")
    Add-Line 'count' @($Items).Count
    for ($i = 0; $i -lt @($Items).Count; $i++) {
        foreach ($key in $Items[$i].Keys) { Add-Line "$key$i" $Items[$i][$key] }
    }
}

# connected: starts this server. old: starts another rvt-mcp copy, can be
# repointed. custom: an entry install.ps1 leaves alone. unusable: -Client would
# refuse it, for the given reason. link: install.ps1 only hands over a link.
function Get-ClientState($State) {
    if ($State.has_entry -and $State.points_to_current) { return 'connected' }
    if ($State.has_entry) {
        $leaf = if ($State.command) { ([string]$State.command -split '[\\/]')[-1] } else { '' }
        if ($leaf -notin 'rvt-mcp.exe', 'RvtMcp.Server.exe') { return 'custom' }
    }
    if ($State.reason -and $State.reason -ne 'not requested') { return 'unusable' }
    if ($State.has_entry) { return 'old' }
    if ($State.id -eq 'cherry-studio') { return 'link' }
    return 'new'
}

# The link that finishes a handoff (IC-OUT-07), if install.ps1 gave one.
function Get-ClientLink($State) { if ($State.action -eq 'handoff' -and $State.reason -match '[a-z]+://\S+$') { $Matches[0] } }

# install.ps1 words its next steps for an agent with a shell; a wizard user
# needs the same step in terms of this Setup.
function Get-StepText($Step) {
    switch ([string]$Step.code) {
        'RESTART_HOST'     { if ($Action -eq 'Uninstall') { return $null } else { return 'Open Revit, then open a model.' } }
        'RESTART_CLIENT'   { return 'Restart the AI apps that use rvt-mcp.' }
        'CONFIGURE_CLIENT' { if ($handoffs.Count) { return $null } else { return 'Connect an AI app: run this Setup again and tick it, or add it by hand.' } }
        'REPOINT_CLIENT'   {
            # The detail starts with the client ids: "codex, claude-desktop still start ...".
            $ids = ([string]$Step.detail -split ' still start ')[0] -split ', '
            $apps = @($ids | Where-Object { $_ -ne 'claude-desktop' } | ForEach-Object { Get-ClientName $_ })
            if ($apps.Count) { 'Still on an older rvt-mcp: {0}. Run this Setup again and tick them; the list says why if one cannot be ticked.' -f ($apps -join ', ') }
            if ($ids -contains 'claude-desktop') { 'Claude Desktop still starts an older rvt-mcp. Install its extension again (link below).' }
            return
        }
        'RUN_HEALTH_CHECK' { return 'Ask your AI app to run revit_health to check the connection.' }
        default            { return [string]$Step.detail }
    }
}

# Same for warnings. Those about old server copies are left out: the wizard does not manage these.
function Get-WarningText($Warning) {
    switch ([string]$Warning.code) {
        'LEGACY_ROOT_IN_USE'       { return 'Close your AI apps before you click Install. One of them still runs rvt-mcp from {0}, and that folder has to move.' -f $result.legacy_roots[0].path }
        'LEGACY_ROOT_CONFLICT'     { return 'Move one of two data folders elsewhere before you click Install: {0} or {1}. Setup cannot tell which one holds your data.' -f $result.legacy_roots[0].path, $result.data.root }
        'CLIENT_REFERENCE_UNKNOWN' { return $null }
        default                    { return [string]$Warning.message }
    }
}

# What a partial removal left behind, with the reason when there is one.
function Get-KeptText {
    $copies = @($result.server.old_copies | Where-Object { $_ } | ForEach-Object { $_.path })
    $copies
    foreach ($plugin in $result.plugins) { if ($plugin.action -eq 'failed') { 'Revit {0} add-in: {1}' -f $plugin.year, $plugin.path } }
    foreach ($state in $result.clients) { if ($state.action -eq 'failed') { '{0}: {1}' -f (Get-ClientName $state.id), $state.reason } }
    # Without -Purge, data.remaining is what the user chose to keep.
    if ($Purge) {
        foreach ($path in $result.data.remaining) {
            if (-not @($copies | Where-Object { $_.StartsWith($path + '\', [StringComparison]::OrdinalIgnoreCase) }).Count) { $path }
        }
    }
}

$json = $Answer + '.json'
Remove-Item -LiteralPath $json, $Answer -Force -ErrorAction SilentlyContinue
$arguments = @{ ResultPath = $json }
if ($Action -eq 'Uninstall') {
    $script = Join-Path $Engine 'uninstall-all.ps1'
    $arguments.Yes = $true
    $arguments.KeepWindowsSetup = $true
    if ($Purge) { $arguments.Purge = $true }
} else {
    $script = Join-Path $Engine 'install.ps1'
    if ($Years) { $arguments.Years = $Years }
    if ($Client) { $arguments.Client = $Client }
    if ($Action -eq 'Inspect') { $arguments.Inspect = $true }
    if ($Action -eq 'Preview') { $arguments.WhatIf = $true }
}
& $script @arguments
$code = $LASTEXITCODE

$result = $null
if ([IO.File]::Exists($json)) { $result = [IO.File]::ReadAllText($json) | ConvertFrom-Json }
$lines.Add('[result]')
Add-Line 'code' $code
if ($result) {
    $handoffs = @($result.clients | Where-Object { Get-ClientLink $_ })
    Add-Line 'outcome' $result.outcome
    Add-Line 'message' (@($result.errors | ForEach-Object { $_.message }) -join ' ')
    Add-Line 'installed' $(if ($result.installed_before) { $result.installed_before.version })
    Add-Line 'running' $(if ($result.host -and $result.host.running) { 1 } else { 0 })
    Add-Line 'server' $(if ($result.mcp_entry) { $result.mcp_entry.command })
    Add-List 'years' @(foreach ($plugin in $result.plugins) { [ordered]@{ year = $plugin.year; action = $plugin.action } })
    Add-List 'clients' @(foreach ($state in $result.clients) {
        [ordered]@{ id = $state.id; name = (Get-ClientName $state.id); state = (Get-ClientState $state); action = $state.action; reason = $state.reason; link = (Get-ClientLink $state) }
    })
    Add-List 'warnings' @(foreach ($warning in $result.warnings) { $text = Get-WarningText $warning; if ($text) { @{ text = $text } } })
    Add-List 'steps' @(
        foreach ($state in $handoffs) { @{ text = 'Click "Finish connecting {0}" below and confirm it in the app.' -f (Get-ClientName $state.id) } }
        foreach ($step in $result.next_steps) { foreach ($text in @(Get-StepText $step)) { if ($text) { @{ text = $text } } } }
    )
    Add-List 'kept' @(if ($Action -eq 'Uninstall') { foreach ($text in @(Get-KeptText)) { @{ text = $text } } })
}
# UTF-16 with a BOM: the encoding Windows reads INI files in without loss.
[IO.File]::WriteAllLines($Answer, $lines, [Text.Encoding]::Unicode)
exit $code
