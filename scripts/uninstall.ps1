#Requires -Version 5.1
<#
.SYNOPSIS
    Remove rvt-mcp from this machine: same as uninstall-all.ps1 (BW-INSTALL-001).
    Without -Yes it reports the plan and changes nothing. Arguments are passed on.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param([switch]$Yes, [switch]$KeepLogs, [switch]$Purge, [string]$ResultPath)
# Stop: a missing uninstall-all.ps1 must end with a non-zero exit, not 0.
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'uninstall-all.ps1') @PSBoundParameters
exit $LASTEXITCODE
