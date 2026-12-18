#Requires -Version 7.0
# A packaged gateway whose program file is replaced while it runs (issue #160).
#
# rvt-mcp.exe is a single-file program that reads some libraries from its own
# file on first use. This starts the real packaged exe in a throwaway profile,
# swaps its folder the way install.ps1 does, and checks that the old process
# asks for a client restart instead of blaming Revit. The only "Revit" is a
# named pipe in this process that accepts connections and never answers.
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$ServerExe)
$ErrorActionPreference = 'Stop'
$ServerExe = (Resolve-Path -LiteralPath $ServerExe).Path
$root = Join-Path ([IO.Path]::GetTempPath()) ('rvtmcp-stale-' + [guid]::NewGuid().ToString('N'))
$code = 'GATEWAY_RESTART_REQUIRED'
$failures = 0

function Assert($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Test([string]$Name, [scriptblock]$Body) {
    try { & $Body; Write-Host "PASS $Name" }
    catch { $script:failures++; Write-Host "FAIL $Name : $_" }
}

function Start-Gateway([string]$Name) {
    $dir = Join-Path $root "$Name\server\current"
    $userProfile = Join-Path $root "$Name\user"
    $data = Join-Path $userProfile 'AppData\Local\Bimwright\rvt-mcp'
    New-Item -ItemType Directory -Path $dir, $data -Force | Out-Null
    Copy-Item -Path (Join-Path (Split-Path -Parent $ServerExe) '*') -Destination $dir -Recurse
    $pipe = "RvtMcp-test-$([guid]::NewGuid().ToString('N'))"
    $listener = [IO.Pipes.NamedPipeServerStream]::new($pipe, 'InOut', 1, 'Byte', 'Asynchronous, CurrentUserOnly')
    $accepted = $listener.WaitForConnectionAsync()
    $id = "revit-2027-$PID"
    [ordered]@{
        schema_version = 3; host_app = 'revit'; host_year = 2027; revit_year = 2027; target_id = $id; pid = $PID
        process_start_utc = (Get-Process -Id $PID).StartTime.ToUniversalTime().ToString('o')
        transport = 'pipe'; port = $null; pipe_name = $pipe; auth_token = 'test'; capabilities = @('tool_catalog')
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $data "$id.json")

    $psi = [Diagnostics.ProcessStartInfo]::new((Join-Path $dir (Split-Path -Leaf $ServerExe)))
    $psi.ArgumentList.Add('--toolsets'); $psi.ArgumentList.Add('query,meta')
    $psi.WorkingDirectory = $root
    foreach ($key in @($psi.Environment.Keys | Where-Object { $_ -like 'BIMWRIGHT_*' })) { $null = $psi.Environment.Remove($key) }
    # Windows resolves the per-user folders from USERPROFILE, not from LOCALAPPDATA.
    $psi.Environment['USERPROFILE'] = $userProfile
    $psi.Environment['APPDATA'] = Join-Path $userProfile 'AppData\Roaming'
    $psi.Environment['LOCALAPPDATA'] = Join-Path $userProfile 'AppData\Local'
    $psi.Environment['BIMWRIGHT_DISABLE_UPDATE_CHECK'] = '1'
    $psi.RedirectStandardInput = $psi.RedirectStandardOutput = $psi.RedirectStandardError = $true
    $gateway = [pscustomobject]@{ Process = [Diagnostics.Process]::Start($psi); Dir = $dir; Data = $data; Pipe = $listener; Accepted = $accepted; NextId = 1 }
    $null = $gateway.Process.StandardError.ReadToEndAsync()
    $null = Invoke-Rpc $gateway 'initialize' @{ protocolVersion = '2025-06-18'; capabilities = @{}; clientInfo = @{ name = 'stale-gateway-test'; version = '1' } }
    $gateway.Process.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    return $gateway
}

function Invoke-Rpc($Gateway, [string]$Method, $Params) {
    $id = $Gateway.NextId++
    $Gateway.Process.StandardInput.WriteLine((@{ jsonrpc = '2.0'; id = $id; method = $Method; params = $Params } | ConvertTo-Json -Depth 10 -Compress))
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    while ([DateTime]::UtcNow -lt $deadline) {
        $read = $Gateway.Process.StandardOutput.ReadLineAsync()
        if (-not $read.Wait([int][Math]::Max(1, ($deadline - [DateTime]::UtcNow).TotalMilliseconds))) { break }
        if ($null -eq $read.Result) { throw "The gateway exited during $Method" }
        $message = $read.Result | ConvertFrom-Json
        if ($message.PSObject.Properties['id'] -and $message.id -eq $id -and -not $message.PSObject.Properties['method']) { return $message }
    }
    throw "No answer to $Method"
}
function Invoke-Tool($Gateway, [string]$Name, $Arguments = @{}) {
    $result = (Invoke-Rpc $Gateway 'tools/call' @{ name = $Name; arguments = $Arguments }).result
    $text = [string]$result.content[0].text
    $json = try { $text | ConvertFrom-Json } catch { $null }
    return [pscustomobject]@{ IsError = [bool]($result.PSObject.Properties['isError'] -and $result.isError); Text = $text; Json = $json }
}
# What install.ps1 does when the folder is in use: the old files move out, the new ones take their place.
function Update-Gateway($Gateway, [string]$NewExe) {
    $old = $Gateway.Dir + '.rvtmcp-rollback-test'
    New-Item -ItemType Directory -Path $old | Out-Null
    Get-ChildItem -LiteralPath $Gateway.Dir | Move-Item -Destination $old
    Copy-Item -LiteralPath $NewExe -Destination (Join-Path $Gateway.Dir (Split-Path -Leaf $ServerExe))
}
function Stop-Gateway($Gateway) {
    $Gateway.Pipe.Dispose()
    if (-not $Gateway.Process.HasExited) { $Gateway.Process.Kill(); $null = $Gateway.Process.WaitForExit(10000) }
}

try {
    Test 'A gateway replaced by another build asks for a client restart on every path' {
        $gateway = Start-Gateway 'replaced'
        try {
            Update-Gateway $gateway (Join-Path $env:WINDIR 'System32\PING.EXE')
            $list = Invoke-Tool $gateway 'revit_list_available_targets'
            Assert ($list.Json.count -eq 1) "Fake Revit not listed: $($list.Text)"
            Assert ($list.Json.gateway_restart_required -match "^$code") "The list does not ask for a restart: $($list.Text)"
            Assert ($null -eq $list.Json.update_available) 'The list still offers the update that was just installed'
            $null = Invoke-Tool $gateway 'revit_switch_target' @{ version = "pid:$PID"; verify = $false }
            $view = Invoke-Tool $gateway 'revit_get_current_view_info'
            Assert ($view.IsError -and $view.Json.error -match "^$code") "Tool call: $($view.Text)"
            Assert ($view.Json.target.code -eq $code -and $view.Json.target.sent -eq $false) "Target payload: $($view.Text)"
            foreach ($updates in $false, $true) {
                $health = Invoke-Tool $gateway 'revit_health' @{ check_updates = $updates }
                Assert ($health.IsError -and $health.Text -match $code) "revit_health(check_updates=$updates): $($health.Text)"
            }
            # It may open the pipe before the missing library stops it, but "sent: false" has to be true.
            if ($gateway.Accepted.IsCompleted) {
                $read = $gateway.Pipe.ReadAsync([byte[]]::new(1), 0, 1)
                Assert ($read.Wait(10000) -and $read.Result -eq 0) 'The gateway sent something to Revit but reported sent: false'
            }
        } finally { Stop-Gateway $gateway }
    }
    Test 'Reinstalling the same build does not ask for a restart' {
        $gateway = Start-Gateway 'same'
        try {
            Update-Gateway $gateway $ServerExe
            (Get-Item -LiteralPath (Join-Path $gateway.Dir (Split-Path -Leaf $ServerExe))).LastWriteTimeUtc = [DateTime]::UtcNow
            $view = Invoke-Tool $gateway 'revit_get_current_view_info'
            Assert ($gateway.Accepted.IsCompleted) "The gateway did not reach the pipe: $($view.Text)"
            Assert ($view.Text -notmatch $code) "Restart asked for without need: $($view.Text)"
            $list = Invoke-Tool $gateway 'revit_list_available_targets'
            Assert (-not $list.Json.PSObject.Properties['gateway_restart_required']) "Restart asked for without need: $($list.Text)"
        } finally { Stop-Gateway $gateway }
    }
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
if ($failures) { Write-Host "$failures failed"; exit 1 }
