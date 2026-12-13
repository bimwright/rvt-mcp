#Requires -Version 5.1
# Shared installer contract helpers (BW-INSTALL-001 v1.4). Keep this file
# byte-identical in rvt-mcp, dwg-mcp, nwd-mcp and ipt-mcp.
#
# install.ps1 and uninstall-all.ps1 build one result object while they run and
# write it to -ResultPath as ASCII JSON when they finish. Exit codes:
#   0 ok, 1 error, 2 invalid_arguments, 10 host_running, 11 blocked,
#   20 package_invalid, 30 no_compatible_host, 40 partial,
#   50 failed_rolled_back, 60 failed_needs_repair.

$script:BwExitCodes = @{
    ok = 0; error = 1; invalid_arguments = 2; host_running = 10; blocked = 11
    package_invalid = 20; no_compatible_host = 30; partial = 40
    failed_rolled_back = 50; failed_needs_repair = 60
}

function New-BwInstallResult([string]$Product, [string]$Mode) {
    return [ordered]@{
        schema           = 'bimwright.install/v1'
        mode             = $Mode
        product          = $Product
        package          = $null
        dry_run          = [bool]$WhatIfPreference
        exit_code        = 0
        outcome          = 'ok'
        host             = $null
        installed_before = $null
        server           = $null
        plugins          = New-Object System.Collections.Generic.List[object]
        clients          = New-Object System.Collections.Generic.List[object]
        legacy_roots     = New-Object System.Collections.Generic.List[object]
        data             = $null
        mcp_entry        = $null
        next_steps       = New-Object System.Collections.Generic.List[object]
        warnings         = New-Object System.Collections.Generic.List[object]
        errors           = New-Object System.Collections.Generic.List[object]
    }
}

# An exception that carries its contract outcome. The message stays the
# human-readable text callers and tests already match on.
function New-BwInstallError([string]$Outcome, [string]$Code, [string]$Message) {
    $exception = New-Object System.InvalidOperationException $Message
    $exception.Data['BwOutcome'] = $Outcome
    $exception.Data['BwCode'] = $Code
    return $exception
}

# A result file inside the setup folder is an unlisted file there, so the next
# install would stop with exit 20 (IC-PAR-02). Refuse it with exit 2 and write
# no file: the trap reads the cleared script-level $ResultPath.
function Assert-BwResultPathOutside([string]$Root) {
    if (-not $script:ResultPath -or -not $Root) { return }
    $full = [IO.Path]::GetFullPath($script:ResultPath)
    $prefix = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    if (-not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { return }
    $script:ResultPath = $null
    throw (New-BwInstallError 'invalid_arguments' 'RESULT_PATH_IN_SETUP' "-ResultPath $full is inside the setup folder $Root; a file there makes the next install fail its package check. Write the result outside it, for example to %TEMP%. Nothing was changed.")
}

function Get-BwErrorOutcome($Exception) {
    if ($Exception -and $Exception.Data -and $Exception.Data['BwOutcome']) { return [string]$Exception.Data['BwOutcome'] }
    return 'error'
}

function Add-BwResultItem([string]$List, $Item) {
    if (-not $script:bwResult) { return }
    $script:bwResult[$List].Add($Item)
}

function Add-BwNextStep([string]$Code, [string]$Detail) {
    if (-not $script:bwResult) { return }
    if (@($script:bwResult.next_steps | Where-Object { $_.code -eq $Code }).Count) { return }
    $script:bwResult.next_steps.Add([ordered]@{ code = $Code; detail = $Detail })
}

function Add-BwWarning([string]$Code, [string]$Message) {
    Add-BwResultItem 'warnings' ([ordered]@{ code = $Code; message = $Message })
}

# JSON with every non-ASCII UTF-16 unit escaped, so the bytes are the same on
# Windows PowerShell 5.1 and PowerShell 7 whatever the console code page is.
function ConvertTo-BwAsciiJson($Value) {
    $json = $Value | ConvertTo-Json -Depth 12
    return [regex]::Replace($json, '[^\x00-\x7F]', { param($m) '\u{0:x4}' -f [int][char]$m.Value })
}

# Write to a temporary file beside the target, then swap it in: a reader never
# sees a half-written result.
function Write-BwInstallResult([string]$Path) {
    if (-not $Path -or -not $script:bwResult) { return }
    $full = [IO.Path]::GetFullPath($Path)
    $parent = Split-Path -Parent $full
    if ($parent -and -not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
    $temporary = $full + '.tmp-' + [guid]::NewGuid().ToString('N')
    [IO.File]::WriteAllText($temporary, (ConvertTo-BwAsciiJson $script:bwResult), (New-Object Text.UTF8Encoding($false)))
    if ([IO.File]::Exists($full)) { [IO.File]::Replace($temporary, $full, [System.Management.Automation.Language.NullString]::Value) }
    else { [IO.File]::Move($temporary, $full) }
}

# Set the outcome, write the result file and end the script with its exit code.
# Tests that run the script body in-process replace this function.
function Complete-BwInstall([string]$Outcome, [string]$ResultPath) {
    $code = $script:BwExitCodes[$Outcome]
    if ($null -eq $code) { $Outcome = 'error'; $code = 1 }
    if ($script:bwResult) {
        $script:bwResult.outcome = $Outcome
        $script:bwResult.exit_code = $code
        $script:bwResult.dry_run = [bool]$WhatIfPreference
    }
    try { Write-BwInstallResult $ResultPath }
    catch { [Console]::Error.WriteLine("Could not write the result file ${ResultPath}: $($_.Exception.Message)") }
    exit $code
}

# Called from the script-level trap: record the error, write the result, exit.
function Complete-BwInstallFailure($ErrorRecord, [string]$ResultPath) {
    $exception = $ErrorRecord.Exception
    $outcome = Get-BwErrorOutcome $exception
    $code = if ($exception.Data -and $exception.Data['BwCode']) { [string]$exception.Data['BwCode'] } else { 'UNEXPECTED' }
    Add-BwResultItem 'errors' ([ordered]@{ code = $code; message = $exception.Message })
    [Console]::Error.WriteLine($exception.Message)
    Complete-BwInstall $outcome $ResultPath
}

# True when the code page can write $Text exactly, without best-fit characters.
function Test-BwAnsiSpells([string]$Text, [int]$CodePage) {
    $encoding = [Text.Encoding]::GetEncoding($CodePage, [Text.EncoderFallback]::ExceptionFallback, [Text.DecoderFallback]::ExceptionFallback)
    try { $null = $encoding.GetBytes($Text); return $true } catch { return $false }
}

# Windows PowerShell compiles Add-Type with csc.exe through files in TEMP, and
# that fails when the ANSI code page cannot write the TEMP path (for example a
# Vietnamese user name on an English Windows). Returns the 8.3 form of the TEMP
# folder to compile in then, or $null to keep Add-Type's default. PowerShell 7
# compiles in memory and never needs it.
function Get-BwCompileTempDir([string]$TempPath = [IO.Path]::GetTempPath(), [int]$CodePage = [Text.Encoding]::Default.CodePage) {
    if ($PSVersionTable.PSVersion.Major -ge 6) { return $null }
    if (Test-BwAnsiSpells $TempPath $CodePage) { return $null }
    try { $short = (New-Object -ComObject Scripting.FileSystemObject).GetFolder($TempPath).ShortPath } catch { return $null }
    if ($short -and (Test-BwAnsiSpells $short $CodePage)) { return $short }
    return $null
}

# Live image path of a running process. Windows caches the launch path in
# Process.Path (PEB), so a running server exe whose folder was moved still
# reports its old path there; QueryFullProcessImageName returns the current
# on-disk path. Falls back to Process.Path when Add-Type is blocked.
function Get-BwProcessImagePath($Process) {
    if ($Process -is [Diagnostics.Process]) {
        if (-not ('BwInstallerNative' -as [type]) -and -not $script:bwNativePathFailed) {
            try {
                $source = @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class BwInstallerNative {
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);
    public static string GetProcessPath(int pid) {
        IntPtr h = OpenProcess(0x1000u, false, pid);
        if (h == IntPtr.Zero) return null;
        try {
            var sb = new StringBuilder(2048);
            int sz = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref sz) ? sb.ToString() : null;
        } finally { CloseHandle(h); }
    }
}
"@
                $compileTemp = Get-BwCompileTempDir
                if ($compileTemp) {
                    $parameters = New-Object CodeDom.Compiler.CompilerParameters
                    $parameters.GenerateInMemory = $true
                    $parameters.TempFiles = New-Object CodeDom.Compiler.TempFileCollection($compileTemp, $false)
                    Add-Type -TypeDefinition $source -CompilerParameters $parameters
                } else {
                    Add-Type -TypeDefinition $source
                }
            } catch { $script:bwNativePathFailed = $true }
        }
        if ('BwInstallerNative' -as [type]) {
            try {
                $live = [BwInstallerNative]::GetProcessPath($Process.Id)
                if ($live) { return $live }
            } catch { }
        }
    }
    try { return $Process.Path } catch { return $null }
}

# Processes whose executable is exactly $Path. Path is unreadable for some
# processes (other users, protected); those cannot be ours.
function Test-BwExecutableRunning([string]$Path) {
    if (-not $Path) { return $false }
    $name = [IO.Path]::GetFileNameWithoutExtension($Path)
    $full = [IO.Path]::GetFullPath($Path)
    foreach ($process in @(Get-Process -Name $name -ErrorAction SilentlyContinue)) {
        $processPath = Get-BwProcessImagePath $process
        if ($processPath) {
            try {
                if ([string]::Equals([IO.Path]::GetFullPath($processPath), $full, [StringComparison]::OrdinalIgnoreCase)) { return $true }
            } catch { }
        }
    }
    return $false
}

# Version recorded by the last install (server\current\manifest.json).
function Read-BwInstallReceipt([string]$ServerRoot) {
    $path = Join-Path $ServerRoot 'manifest.json'
    if (-not [IO.File]::Exists($path)) { return $null }
    try { return ([IO.File]::ReadAllText($path) | ConvertFrom-Json) } catch { return $null }
}

function Set-BwResultField([string]$Name, $Value) {
    if (-not $script:bwResult) { return }
    $script:bwResult[$Name] = $Value
}
