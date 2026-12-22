#Requires -Version 5.1
# No Pester dependency. Execute production functions against isolated temporary files.
# Profile env vars (USERPROFILE, APPDATA, LOCALAPPDATA) are redirected to a
# sandbox under the test root for the whole run, so a function that ignores its
# fixture path cannot reach real user data.
[CmdletBinding()]
param([string]$ResultPath, [string]$TestRootParent = [IO.Path]::GetTempPath(), [string]$TestNameFilter)
$ErrorActionPreference = 'Stop'
$testRoot = Join-Path $TestRootParent ('rvt-installer-tests-' + [guid]::NewGuid().ToString('N'))
$sandboxUserProfile = Join-Path $testRoot 'profile\userprofile'
$sandboxAppData = Join-Path $testRoot 'profile\appdata'
$sandboxLocalAppData = Join-Path $testRoot 'profile\localappdata'
# Windows PowerShell finds LocalApplicationData under USERPROFILE. Without this folder it gets an empty path and
# writes its module cache (Microsoft\Windows\PowerShell\) into the current folder, which is the repository.
New-Item -ItemType Directory -Path "$sandboxUserProfile\AppData\Local", $sandboxAppData, $sandboxLocalAppData -Force | Out-Null
$savedUserProfile = $env:USERPROFILE
$savedAppData = $env:APPDATA
$savedLocalAppData = $env:LOCALAPPDATA
$env:USERPROFILE = $sandboxUserProfile
$env:APPDATA = $sandboxAppData
$env:LOCALAPPDATA = $sandboxLocalAppData
if ($env:USERPROFILE -ne $sandboxUserProfile -or $env:APPDATA -ne $sandboxAppData -or $env:LOCALAPPDATA -ne $sandboxLocalAppData) {
    throw 'Profile env redirection failed'
}
$installer = Join-Path $PSScriptRoot '../../scripts/install.ps1'
$tokens = $null; $parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile(
    (Resolve-Path $installer), [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count) { throw ($parseErrors | Out-String) }
foreach ($fn in $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true)) {
    . ([scriptblock]::Create($fn.Extent.Text))
}
# Contract helpers (result file, exit codes). The main body ends with
# Complete-BwInstall, which exits; here it only records the outcome.
. (Join-Path $PSScriptRoot '../../scripts/install-contract.ps1')
function Complete-BwInstall([string]$Outcome, [string]$ResultPath) { $script:lastOutcome = $Outcome }
# Real client CLIs find their config through the OS profile folder, not the
# redirected USERPROFILE: a real `codex mcp add rvt-mcp -- x` from a direct
# Invoke-McpClientWiring call rewrote the user's own ~/.codex/config.toml.
# Hide them for the whole run and record any call instead; the FakeCli stubs
# inside Invoke-FixtureSetup still shadow these for tests that opt in.
$savedCodexHome = $env:CODEX_HOME
$env:CODEX_HOME = Join-Path $sandboxUserProfile '.codex'
$realCliCalls = New-Object System.Collections.Generic.List[string]
function Get-Command { param($Name, $ErrorAction)
    if ($Name -in @('claude', 'codex', 'grok')) { return }
    Microsoft.PowerShell.Core\Get-Command @PSBoundParameters
}
function claude { $realCliCalls.Add('claude ' + ($args -join ' ')) }
function codex { $realCliCalls.Add('codex ' + ($args -join ' ')) }
function grok { $realCliCalls.Add('grok ' + ($args -join ' ')) }
$results = New-Object System.Collections.Generic.List[object]
# Stub server (IC-HST-03): with --sleep it keeps running and holds its own exe
# open (read, share read+delete) like the .NET single-file host of rvt-mcp.exe.
$stubExe = Join-Path $testRoot 'stub-server.exe'
$stubSource = Join-Path $testRoot 'stub-server.cs'
[IO.File]::WriteAllText($stubSource, 'class P { static int Main(string[] a) { if (a.Length > 0 && a[0] == "--sleep") { using (new System.IO.FileStream(System.Reflection.Assembly.GetEntryAssembly().Location, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read | System.IO.FileShare.Delete)) System.Threading.Thread.Sleep(120000); } return 0; } }')
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /target:exe "/out:$stubExe" $stubSource | Out-Null
if (-not (Test-Path -LiteralPath $stubExe)) { throw 'Could not build the stub server' }
$script:stubs = New-Object System.Collections.Generic.List[object]
# Runs the stub as rvt-mcp.exe in $Dir with $Dir as its working directory, the
# way Claude Desktop starts the server: that folder then cannot be renamed.
function Start-ServerStub([string]$Dir) {
    New-Item -ItemType Directory -Path $Dir -Force | Out-Null
    $exe = Join-Path $Dir 'rvt-mcp.exe'
    Copy-Item -LiteralPath $stubExe -Destination $exe -Force
    $proc = Start-Process -FilePath $exe -ArgumentList '--sleep' -WorkingDirectory $Dir -WindowStyle Hidden -PassThru
    $script:stubs.Add($proc)
    Start-Sleep -Milliseconds 500
    Assert (-not $proc.HasExited) 'Stub server did not keep running'
    return $proc
}
# Only the stub processes this script started.
function Stop-ServerStubs {
    foreach ($proc in $script:stubs) { if (-not $proc.HasExited) { $proc.Kill(); $null = $proc.WaitForExit(10000) } }
    $script:stubs.Clear()
}
function Assert($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Test([string]$Name, [scriptblock]$Body) {
    if ($TestNameFilter -and $Name -notmatch $TestNameFilter) { return }
    try { & $Body; $results.Add([pscustomobject]@{name=$Name;passed=$true}); Write-Host "PASS $Name" }
    catch { $results.Add([pscustomobject]@{name=$Name;passed=$false;error=$_.Exception.Message}); Write-Host "FAIL $Name : $_" }
}
function Assert-Throws([scriptblock]$Body, [string]$Pattern) {
    $message = $null
    try { & $Body | Out-Null } catch { $message = $_.Exception.Message }
    Assert ($null -ne $message -and $message -match $Pattern) "Expected error matching '$Pattern', got '$message'"
}
$mainStatement = $ast.EndBlock.Statements | Where-Object { $_.Extent.Text.StartsWith('$agentsGuide =') } | Select-Object -First 1
$mainBody = [scriptblock]::Create((Get-Content -LiteralPath $installer -Raw).Substring($mainStatement.Extent.StartOffset))
function New-AddinXml([int]$Year, [string]$Marker, [string]$Assembly = 'RvtMcp\RvtMcp.Plugin.dll', [string]$Id) {
    if (-not $Id) { $Id = Get-RvtMcpAddinId $Year }
    return @"
<?xml version="1.0" encoding="utf-8"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>$Marker</Name>
    <Assembly>$Assembly</Assembly>
    <FullClassName>RvtMcp.Plugin.App</FullClassName>
    <AddInId>{$Id}</AddInId>
    <VendorId>bimwright</VendorId>
  </AddIn>
</RevitAddIns>
"@
}
function New-SetupFixture([string]$Parent = $testRoot) {
    $root = Join-Path $Parent ([guid]::NewGuid().ToString('N'))
    $source = Join-Path $root 'source'
    New-Item -ItemType Directory -Path "$source/plugins", "$source/server", "$root/server/current", "$root/server/0.6.1", "$root/server/dev", "$root/machine" -Force | Out-Null
    Set-Content -LiteralPath "$source/server/rvt-mcp.exe" 'new-server'
    Set-Content -LiteralPath "$root/server/current/rvt-mcp.exe" 'old-server-current'
    Set-Content -LiteralPath "$root/server/0.6.1/rvt-mcp.exe" 'old-server-061'
    Set-Content -LiteralPath "$root/server/dev/rvt-mcp.exe" 'dev-build'
    foreach ($year in @(2026,2027)) {
        $yy = $year - 2000
        $payload = Join-Path $root "payload-$year"
        $addins = Join-Path $root "addins/$year"
        New-Item -ItemType Directory -Path $payload, "$addins/RvtMcp" -Force | Out-Null
        Set-Content -LiteralPath "$payload/RvtMcp.Plugin.dll" "new-plugin-$year"
        Set-Content -LiteralPath "$payload/RvtMcp.R$yy.addin" (New-AddinXml $year "new-addin-$year")
        Set-Content -LiteralPath "$addins/RvtMcp/RvtMcp.Plugin.dll" "old-plugin-$year"
        Set-Content -LiteralPath "$addins/RvtMcp/old-only.dll" 'old dependency'
        Set-Content -LiteralPath "$addins/RvtMcp.R$yy.addin" (New-AddinXml $year "old-addin-$year")
        Compress-Archive -Path (Join-Path ([Management.Automation.WildcardPattern]::Escape($payload)) '*') -DestinationPath "$source/plugins/RvtMcp.Plugin.R$yy.zip"
    }
    $manifest = [pscustomobject]@{files=@(Get-ChildItem -LiteralPath $source -File -Recurse | ForEach-Object {
        [pscustomobject]@{path=$_.FullName.Substring($source.Length+1);sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}
    })}
    return [pscustomobject]@{Root=$root;Source=$source;Running=$false;SmokeFails=$false;Manifest=$manifest}
}
function Invoke-FixtureSetup {
    [CmdletBinding(SupportsShouldProcess=$true)]
    param($Fixture, [string[]]$Client=@(), [string]$WireClient, [switch]$PruneOldServers, [switch]$Uninstall, [switch]$Inspect, [object[]]$Years=@(2026,2027), [string]$ServerInstallRoot)
    # Only OS boundaries are redirected. Main control flow, ZIP extraction,
    # directory replacement and rollback are production code.
    function Get-AddinsRoot([int]$year) { Join-Path $Fixture.Root "addins/$year" }
    function Get-MachineAddinsRoot([int]$year) { Join-Path $Fixture.Root "machine/$year" }
    function Get-Process { param($Name, $ErrorAction)
        if ($Name -eq 'claude' -and $Fixture.PSObject.Properties['ClaudeRunning'] -and $Fixture.ClaudeRunning) {
            return [pscustomobject]@{Name='claude';Id=99;Path='C:\Program Files\WindowsApps\Claude_9.9_x64__testpfn\app\claude.exe'}
        }
        if ($Name -eq 'Revit') {
            if ($Fixture.Running) { return [pscustomobject]@{Name='Revit';Id=1234} }
            return
        }
        if (@($Name | Where-Object { $_ -in @('rvt-mcp', 'RvtMcp.Server') }).Count) {
            return Microsoft.PowerShell.Management\Get-Process @PSBoundParameters
        }
    }
    function Test-ServerExecutable { param([string]$Path, [int]$TimeoutSeconds) if ($Fixture.SmokeFails) { throw 'Server executable could not start (stub). Antivirus or policy may have blocked it.' } }
    if ($Fixture.PSObject.Properties['VerificationFails'] -and $Fixture.VerificationFails) {
        function Assert-InstalledPlugin { throw 'Installed plugin verification failed (stub).' }
    }
    # Client CLIs never touch the real PATH here: detected only when the
    # fixture opts in with Add-Member FakeCli $true, then calls are recorded.
    $Fixture | Add-Member -NotePropertyName CliCalls -NotePropertyValue (New-Object 'System.Collections.Generic.List[string]') -Force
    function Get-Command { param($Name, $ErrorAction)
        if ($Name -in @('claude', 'codex', 'grok')) {
            if ($Fixture.PSObject.Properties['FakeCli'] -and $Fixture.FakeCli) { return [pscustomobject]@{Name=$Name;Source="C:\fake\$Name.exe"} }
            return
        }
        Microsoft.PowerShell.Core\Get-Command @PSBoundParameters
    }
    if ($Fixture.PSObject.Properties['FakeCli'] -and $Fixture.FakeCli) {
        # Optional CliOutput @{ 'mcp add' = '...' } replays the real CLI's text.
        function claude {
            $Fixture.CliCalls.Add('claude ' + ($args -join ' '))
            $key = "$($args[0]) $($args[1])"
            if ($Fixture.PSObject.Properties['CliOutput'] -and $Fixture.CliOutput.ContainsKey($key)) { $Fixture.CliOutput[$key] }
            # Optional CliStderr @{ 'mcp remove' = '...' } writes to the error stream like the real CLI's stderr.
            if ($Fixture.PSObject.Properties['CliStderr'] -and $Fixture.CliStderr.ContainsKey($key)) { Write-Error $Fixture.CliStderr[$key] }
        }
        function codex {
            $Fixture.CliCalls.Add('codex ' + ($args -join ' '))
            $key = "$($args[0]) $($args[1])"
            if ($Fixture.PSObject.Properties['CliOutput'] -and $Fixture.CliOutput.ContainsKey($key)) { $Fixture.CliOutput[$key] }
        }
        function grok {
            $Fixture.CliCalls.Add('grok ' + ($args -join ' '))
            $key = "$($args[0]) $($args[1])"
            if ($Fixture.PSObject.Properties['CliOutput'] -and $Fixture.CliOutput.ContainsKey($key)) { $Fixture.CliOutput[$key] }
        }
    }
    $SourceDir=$Fixture.Source; $pluginSourceDir=Join-Path $SourceDir 'plugins'; $serverSourceDir=Join-Path $SourceDir 'server'
    if (-not $ServerInstallRoot) { $ServerInstallRoot=Join-Path $Fixture.Root 'server\current' }
    $manifest=$Fixture.Manifest; $setupVersion='0.6.3'; $ResultPath=$null
    $script:bwResult = New-BwInstallResult 'rvt-mcp' $(if ($Inspect) { 'inspect' } elseif ($Uninstall) { 'uninstall' } else { 'install' })
    & $mainBody
}
function New-LegacyRootFixture {
    # The pre-rename %LOCALAPPDATA%\RvtMcp\ tree: config, ToolBaker data,
    # locales, and server copies nested as rvt\server\<name>.
    $old = Join-Path $sandboxLocalAppData 'RvtMcp'
    New-Item -ItemType Directory -Path "$old/baked/x", "$old/locales", "$old/rvt/server/current", "$old/rvt/server/0.6.2" -Force | Out-Null
    Set-Content -LiteralPath "$old/rvtmcp.config.json" '{"custom":true}'
    Set-Content -LiteralPath "$old/baked/x/tool.json" '{}'
    Set-Content -LiteralPath "$old/locales/strings.vi.json" '{"k":"v"}'
    [IO.File]::WriteAllBytes((Join-Path $old 'bake.db'), [byte[]](0, 1, 128, 255))
    [IO.File]::WriteAllBytes((Join-Path $old 'bake.db-wal'), [byte[]](255, 128, 1, 0))
    Set-Content -LiteralPath "$old/rvt/server/current/rvt-mcp.exe" 'old-server-current'
    Set-Content -LiteralPath "$old/rvt/server/0.6.2/rvt-mcp.exe" 'old-server-062'
    return $old
}
function Clear-ProductRoots {
    # The sandbox profile is shared for the whole run; relocation tests must
    # not inherit each other's roots.
    Remove-Item -LiteralPath (Join-Path $sandboxLocalAppData 'RvtMcp') -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath (Join-Path $sandboxLocalAppData 'Bimwright') -Recurse -Force -ErrorAction SilentlyContinue
}
function Assert-OldInstall($Fixture) {
    foreach ($year in @(2026,2027)) {
        Assert ((Get-Content -LiteralPath "$($Fixture.Root)/addins/$year/RvtMcp/RvtMcp.Plugin.dll" -Raw).Trim() -eq "old-plugin-$year") "Old $year plugin not restored"
        Assert ((Get-Content -LiteralPath "$($Fixture.Root)/addins/$year/RvtMcp.R$($year-2000).addin" -Raw).Contains("old-addin-$year")) "Old $year manifest not restored"
        Assert (Test-Path -LiteralPath "$($Fixture.Root)/addins/$year/RvtMcp/old-only.dll") 'Old dependency not restored'
    }
    Assert ((Get-Content -LiteralPath "$($Fixture.Root)/server/0.6.1/rvt-mcp.exe" -Raw).Trim() -eq 'old-server-061') 'Legacy server version changed'
    Assert ((Get-Content -LiteralPath "$($Fixture.Root)/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'old-server-current') 'Previous current server not restored'
}
try {
    Test 'Upgrade replaces add-ins and current server, keeps legacy versions, reports next steps' {
        $fixture = New-SetupFixture
        $output = Invoke-FixtureSetup $fixture 3>&1 6>&1 | Out-String -Width 4096
        foreach ($year in @(2026,2027)) {
            Assert ((Get-Content -LiteralPath "$($fixture.Root)/addins/$year/RvtMcp/RvtMcp.Plugin.dll" -Raw).Trim() -eq "new-plugin-$year") 'Plugin not upgraded'
            Assert (-not (Test-Path -LiteralPath "$($fixture.Root)/addins/$year/RvtMcp/old-only.dll")) 'Stale dependency survived upgrade'
            Assert ((Get-Content -LiteralPath "$($fixture.Root)/addins/$year/RvtMcp.R$($year-2000).addin" -Raw).Contains("new-addin-$year")) 'Manifest not upgraded'
        }
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'new-server') 'Server not upgraded'
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/server/0.6.1/rvt-mcp.exe" -Raw).Trim() -eq 'old-server-061') 'Legacy version removed without -PruneOldServers'
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/server/dev/rvt-mcp.exe" -Raw).Trim() -eq 'dev-build') 'dev copy touched'
        Assert ($output -match 'Server\s*:.*current\\rvt-mcp\.exe') 'Server path missing from summary'
        Assert ($output -match 'Legacy\s*:\s*0\.6\.1') 'Legacy version not reported'
        Assert ($output -match 'PruneOldServers') 'Prune guidance missing'
        Assert ($output -match 'Next\s*:.*AGENTS\.md') 'Next step missing'
        Assert ($output -match 'Verified:\s*R26, R27') 'Verification not reported'
        Assert (@(Get-ChildItem -LiteralPath $fixture.Root -Recurse -Filter '*.rvtmcp-rollback-*').Count -eq 0) 'Transaction backups leaked after success'
    }
    Test 'Install works when paths contain spaces' {
        $parent = Join-Path $testRoot 'with space'
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
        $fixture = New-SetupFixture $parent
        Invoke-FixtureSetup $fixture | Out-Null
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'new-server') 'Server not installed under a path with spaces'
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/addins/2027/RvtMcp/RvtMcp.Plugin.dll" -Raw).Trim() -eq 'new-plugin-2027') 'Add-in not installed under a path with spaces'
    }
    Test 'PruneOldServers removes older versions and keeps dev' {
        $fixture = New-SetupFixture
        Invoke-FixtureSetup $fixture -PruneOldServers | Out-Null
        Assert (-not (Test-Path -LiteralPath "$($fixture.Root)/server/0.6.1")) 'Previous version not pruned'
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'new-server') 'Server not upgraded'
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/server/dev/rvt-mcp.exe" -Raw).Trim() -eq 'dev-build') 'Non-version server dir was cleaned'
        Assert (@(Get-ChildItem -LiteralPath $fixture.Root -Recurse -Filter '*.rvtmcp-rollback-*').Count -eq 0) 'Transaction backups leaked after success'
    }
    Test 'Server copy still running is kept whole and swept once free' {
        $fixture = New-SetupFixture
        Copy-Item -LiteralPath "$env:WINDIR\System32\PING.EXE" -Destination "$($fixture.Root)/server/current/rvt-mcp.exe" -Force
        $proc = Start-Process -FilePath "$($fixture.Root)\server\current\rvt-mcp.exe" -ArgumentList '-n','30','127.0.0.1' -WindowStyle Hidden -PassThru
        try {
            Start-Sleep -Milliseconds 500
            $output = Invoke-FixtureSetup $fixture 3>&1 6>&1 | Out-String -Width 4096
            Assert ((Get-Content -LiteralPath "$($fixture.Root)/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'new-server') 'Server not upgraded'
            $kept = @(Get-ChildItem -LiteralPath "$($fixture.Root)/server" -Directory | Where-Object Name -like 'current.rvtmcp-rollback-*')
            Assert ($kept.Count -eq 1 -and (Test-Path -LiteralPath (Join-Path $kept[0].FullName 'rvt-mcp.exe'))) 'Running copy was not kept whole'
            Assert ($output -match 'In use\s*:') 'In-use copy not reported'
        } finally { Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue; $null = $proc.WaitForExit(5000) }
        Start-Sleep -Milliseconds 300
        Invoke-FixtureSetup $fixture | Out-Null
        Assert (@(Get-ChildItem -LiteralPath "$($fixture.Root)/server" -Directory | Where-Object Name -like 'current.rvtmcp-rollback-*').Count -eq 0) 'Leftover not swept after the process exited'
    }
    Test 'Leftover sweep only touches exact rollback names' {
        $fixture = New-SetupFixture
        $s = "$($fixture.Root)/server"
        $leftover = "$s/current.rvtmcp-rollback-$([guid]::NewGuid().ToString('N'))"
        New-Item -ItemType Directory -Path $leftover, "$s/current.backup", "$s/0.6.1.rvtmcp-rollback-xyz" -Force | Out-Null
        Set-Content -LiteralPath "$leftover/rvt-mcp.exe" 'old'
        Set-Content -LiteralPath "$s/current.backup/rvt-mcp.exe" 'keep'
        Set-Content -LiteralPath "$s/0.6.1.rvtmcp-rollback-xyz/rvt-mcp.exe" 'keep'
        Invoke-FixtureSetup $fixture | Out-Null
        Assert (-not (Test-Path -LiteralPath $leftover)) 'Exact leftover was not swept'
        Assert ((Test-Path -LiteralPath "$s/current.backup/rvt-mcp.exe") -and (Test-Path -LiteralPath "$s/0.6.1.rvtmcp-rollback-xyz/rvt-mcp.exe")) 'Sweep touched a non-matching name'
    }
    Test 'Deprecated -WireClient warns and merges into -Client; none and default do not warn' {
        $fixture = New-SetupFixture
        $fixture | Add-Member -NotePropertyName FakeCli -NotePropertyValue $true
        $output = Invoke-FixtureSetup $fixture -WireClient claude 3>&1 6>&1 | Out-String -Width 4096
        Assert ($output -match 'WireClient is deprecated') 'Deprecation warning missing'
        Assert (@($fixture.CliCalls | Where-Object { $_ -like 'claude mcp add *' }).Count -eq 1) 'WireClient did not merge into -Client'
        foreach ($clientArgs in @(@{Client='none'}, @{})) {
            $f = New-SetupFixture
            $out = Invoke-FixtureSetup $f @clientArgs 3>&1 6>&1 | Out-String -Width 4096
            Assert (-not ($out -match 'deprecated')) 'Warned without an explicit client'
        }
    }
    Test 'Revit running blocks the upgrade before any replacement' {
        $fixture = New-SetupFixture; $fixture.Running=$true
        Assert-Throws { Invoke-FixtureSetup $fixture } 'Revit running'
        Assert-OldInstall $fixture
    }
    Test 'WhatIf preserves installation, stages nothing and runs no smoke check' {
        $fixture = New-SetupFixture; $fixture.SmokeFails = $true
        Invoke-FixtureSetup $fixture -WhatIf -PruneOldServers 3>&1 6>&1 | Out-Null
        Assert-OldInstall $fixture
        Assert ($null -eq $script:installStage) 'WhatIf staged payload'
    }
    Test 'Smoke-check failure restores add-ins, previous server, pruned versions and legacy manifests' {
        $fixture = New-SetupFixture; $fixture.SmokeFails = $true
        $a = "$($fixture.Root)/addins/2026"
        New-Item -ItemType Directory -Path "$a/Bimwright" -Force | Out-Null
        Set-Content -LiteralPath "$a/Bimwright/Bimwright.Rvt.Plugin.dll" 'legacy'
        Set-Content -LiteralPath "$a/Bimwright.R26.addin" (New-AddinXml 2026 'legacy' 'Bimwright\Bimwright.Rvt.Plugin.dll')
        Assert-Throws { Invoke-FixtureSetup $fixture -PruneOldServers } 'could not start'
        Assert-OldInstall $fixture
        Assert ((Test-Path -LiteralPath "$a/Bimwright.R26.addin") -and (Test-Path -LiteralPath "$a/Bimwright/Bimwright.Rvt.Plugin.dll")) 'Legacy add-in not restored'
        Assert (@(Get-ChildItem -LiteralPath $fixture.Root -Recurse -Filter '*.rvtmcp-rollback-*').Count -eq 0) 'Rollback left backups behind'
    }
    Test 'Machine-wide copy with our AddInId blocks the install before any change' {
        $fixture = New-SetupFixture
        New-Item -ItemType Directory -Path "$($fixture.Root)/machine/2027" -Force | Out-Null
        Set-Content -LiteralPath "$($fixture.Root)/machine/2027/RvtMcp.R27.addin" (New-AddinXml 2027 'machine-wide')
        Assert-Throws { Invoke-FixtureSetup $fixture } 'machine-wide'
        Assert-OldInstall $fixture
    }
    Test 'Duplicate and legacy add-ins with our AddInId are removed; others untouched' {
        $fixture = New-SetupFixture
        $a = "$($fixture.Root)/addins/2026"
        New-Item -ItemType Directory -Path "$a/Bimwright", "$a/Other", "$a/Shared", "$($fixture.Root)/external" -Force | Out-Null
        Set-Content -LiteralPath "$a/Bimwright/Bimwright.Rvt.Plugin.dll" 'legacy'
        Set-Content -LiteralPath "$a/Bimwright.R26.addin" (New-AddinXml 2026 'legacy' 'Bimwright\Bimwright.Rvt.Plugin.dll')
        Set-Content -LiteralPath "$a/Shared/Shared.dll" 'shared'
        Set-Content -LiteralPath "$a/Stray.R26.addin" (New-AddinXml 2026 'stray' 'Shared\Shared.dll')
        Set-Content -LiteralPath "$a/User.addin" (New-AddinXml 2026 'user' 'Shared\Shared.dll' '99999999-2222-3333-4444-555555555555')
        Set-Content -LiteralPath "$($fixture.Root)/external/RvtMcp.Plugin.dll" 'dev build'
        Set-Content -LiteralPath "$a/Dev.R26.addin" (New-AddinXml 2026 'dev' (Join-Path $fixture.Root 'external\RvtMcp.Plugin.dll'))
        Set-Content -LiteralPath "$a/Other/Other.dll" 'other'
        Set-Content -LiteralPath "$a/Other.addin" (New-AddinXml 2026 'other' 'Other\Other.dll' '11111111-2222-3333-4444-555555555555')
        Set-Content -LiteralPath "$a/Broken.addin" 'not xml'
        $output = Invoke-FixtureSetup $fixture 3>&1 6>&1 | Out-String -Width 4096
        Assert (-not (Test-Path -LiteralPath "$a/Bimwright.R26.addin") -and -not (Test-Path -LiteralPath "$a/Bimwright")) 'Legacy add-in survived'
        Assert (-not (Test-Path -LiteralPath "$a/Dev.R26.addin") -and -not (Test-Path -LiteralPath "$a/Stray.R26.addin")) 'Duplicate manifest survived'
        Assert (Test-Path -LiteralPath "$($fixture.Root)/external/RvtMcp.Plugin.dll") 'External assembly folder was touched'
        Assert (Test-Path -LiteralPath "$a/Shared/Shared.dll") 'Folder still used by another manifest was removed'
        foreach ($keep in 'Other.addin', 'Other/Other.dll', 'Broken.addin', 'User.addin') { Assert (Test-Path -LiteralPath "$a/$keep") "Unrelated $keep touched" }
        Assert ($output.Contains('2026\Bimwright.R26.addin') -and $output.Contains('2026\Dev.R26.addin')) 'Removed duplicates not reported'
        Assert (@(Get-ChildItem -LiteralPath $fixture.Root -Recurse -Filter '*.rvtmcp-rollback-*').Count -eq 0) 'Backups leaked'
    }
    Test 'WhatIf previews duplicate removal without removing' {
        $fixture = New-SetupFixture
        Set-Content -LiteralPath "$($fixture.Root)/addins/2026/Bimwright.R26.addin" (New-AddinXml 2026 'legacy' 'Bimwright\Bimwright.Rvt.Plugin.dll')
        $output = Invoke-FixtureSetup $fixture -WhatIf 3>&1 6>&1 | Out-String -Width 4096
        Assert (Test-Path -LiteralPath "$($fixture.Root)/addins/2026/Bimwright.R26.addin") 'WhatIf removed a duplicate'
        Assert ($output -match 'Bimwright\.R26\.addin.*preview') 'WhatIf did not preview the removal'
    }
    Test 'Installed server files are unblocked' {
        $fixture = New-SetupFixture
        Set-Content -LiteralPath "$($fixture.Source)/server/rvt-mcp.exe" -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3"
        Invoke-FixtureSetup $fixture | Out-Null
        $streams = @(Get-Item -LiteralPath "$($fixture.Root)/server/current/rvt-mcp.exe" -Stream * | Where-Object Stream -eq 'Zone.Identifier')
        Assert ($streams.Count -eq 0) 'Server exe still carries Mark-of-the-Web'
    }
    Test 'Test-ServerExecutable accepts exit 0 and rejects non-zero exit and missing files' {
        Test-ServerExecutable -Path "$env:WINDIR\System32\cmd.exe" -Arguments '/c exit 0'
        Assert-Throws { Test-ServerExecutable -Path "$env:WINDIR\System32\cmd.exe" -Arguments '/c exit 3' } 'exit code 3'
        Assert-Throws { Test-ServerExecutable -Path (Join-Path $testRoot 'missing.exe') } 'could not start'
    }
    foreach ($kind in @('missing','corrupt','missing-manifest')) {
        Test "$kind ZIP blocks all replacements" {
            $fixture = New-SetupFixture
            $fixture.Manifest = $null # Exercise ZIP validation in the legacy no-manifest layout.
            $zip = Join-Path $fixture.Source 'plugins/RvtMcp.Plugin.R27.zip'
            if ($kind -eq 'missing') { Remove-Item -LiteralPath $zip }
            elseif ($kind -eq 'corrupt') { Set-Content -LiteralPath $zip 'not a ZIP' }
            else { Compress-Archive -LiteralPath "$($fixture.Root)/payload-2027/RvtMcp.Plugin.dll" -DestinationPath $zip -Force }
            Assert-Throws { Invoke-FixtureSetup $fixture } '.'
            Assert-OldInstall $fixture
        }
    }
    Test 'Plugin ZIP with an unexpected AddInId or assembly fails before any change' {
        foreach ($case in 'id','assembly') {
            $fixture = New-SetupFixture
            $fixture.Manifest = $null
            $payload = "$($fixture.Root)/payload-2027"
            $xml = if ($case -eq 'id') { New-AddinXml 2027 'bad' 'RvtMcp\RvtMcp.Plugin.dll' '11111111-2222-3333-4444-555555555555' } else { New-AddinXml 2027 'bad' 'Other\RvtMcp.Plugin.dll' }
            Set-Content -LiteralPath "$payload/RvtMcp.R27.addin" $xml
            Compress-Archive -Path "$payload/*" -DestinationPath "$($fixture.Source)/plugins/RvtMcp.Plugin.R27.zip" -Force
            Assert-Throws { Invoke-FixtureSetup $fixture } 'unexpected add-in manifest'
            Assert-OldInstall $fixture
        }
    }
    Test 'Verification rejects a modified file or a second manifest with our AddInId' {
        $root = Join-Path $testRoot ([guid]::NewGuid().ToString('N'))
        $payload = "$root/payload"; $addins = "$root/addins"
        New-Item -ItemType Directory -Path $payload, "$addins/RvtMcp", "$root/machine" -Force | Out-Null
        Set-Content -LiteralPath "$payload/RvtMcp.Plugin.dll" 'plugin'
        Set-Content -LiteralPath "$payload/RvtMcp.R27.addin" (New-AddinXml 2027 'x')
        Compress-Archive -Path "$payload/*" -DestinationPath "$root/p.zip"
        Copy-Item -LiteralPath "$payload/RvtMcp.Plugin.dll" -Destination "$addins/RvtMcp/"
        Copy-Item -LiteralPath "$payload/RvtMcp.R27.addin" -Destination "$addins/"
        function Get-MachineAddinsRoot([int]$year) { Join-Path $root 'machine' }
        $verify = { Assert-InstalledPlugin -Year 2027 -Zip "$root/p.zip" -AddinPath "$addins/RvtMcp.R27.addin" -PluginDir "$addins/RvtMcp" }
        & $verify
        Set-Content -LiteralPath "$addins/RvtMcp/RvtMcp.Plugin.dll" 'tampered'
        Assert-Throws $verify 'differs from the package'
        Copy-Item -LiteralPath "$payload/RvtMcp.Plugin.dll" -Destination "$addins/RvtMcp/" -Force
        Set-Content -LiteralPath "$root/machine/Copy.addin" (New-AddinXml 2027 'dup')
        Assert-Throws $verify 'exactly one manifest'
    }
    Test 'Revit years are detected only when Revit.exe exists' {
        $keyRoot = "HKCU:\Software\RvtMcpInstallerTest-$([guid]::NewGuid().ToString('N'))"
        $pf = Join-Path $testRoot ([guid]::NewGuid().ToString('N'))
        try {
            $loc2024 = Join-Path $pf 'custom\Revit 2024'
            New-Item -ItemType Directory -Path $loc2024, (Join-Path $pf 'Autodesk\Revit 2027') -Force | Out-Null
            Set-Content -LiteralPath (Join-Path $loc2024 'Revit.exe') 'exe'
            Set-Content -LiteralPath (Join-Path $pf 'Autodesk\Revit 2027\Revit.exe') 'exe'
            New-Item -Path "$keyRoot\2024\REVIT-05" -Force | Out-Null
            New-ItemProperty -Path "$keyRoot\2024\REVIT-05" -Name InstallationLocation -Value ($loc2024 + '\') | Out-Null
            New-Item -Path "$keyRoot\2023\ObjectDBX" -Force | Out-Null
            New-Item -Path "$keyRoot\2025\REVIT-05" -Force | Out-Null
            New-ItemProperty -Path "$keyRoot\2025\REVIT-05" -Name InstallationLocation -Value (Join-Path $pf 'missing\') | Out-Null
            $years = @(Get-InstalledRevitYears -RegistryRoot $keyRoot -ProgramFilesRoot $pf)
            Assert (($years -join ',') -eq '2024,2027') "Detected: $($years -join ',')"
        } finally { Remove-Item -LiteralPath $keyRoot -Recurse -Force -ErrorAction SilentlyContinue }
    }
    Test 'Uninstall covers every year without detection and removes legacy duplicates' {
        $fixture = New-SetupFixture
        $a23 = "$($fixture.Root)/addins/2023"
        New-Item -ItemType Directory -Path "$a23/RvtMcp", "$a23/Bimwright", "$a23/Other" -Force | Out-Null
        Set-Content -LiteralPath "$a23/RvtMcp/RvtMcp.Plugin.dll" 'x'
        Set-Content -LiteralPath "$a23/RvtMcp.R23.addin" (New-AddinXml 2023 'ours')
        Set-Content -LiteralPath "$a23/Bimwright/Bimwright.Rvt.Plugin.dll" 'legacy'
        Set-Content -LiteralPath "$a23/Bimwright.R23.addin" (New-AddinXml 2023 'legacy' 'Bimwright\Bimwright.Rvt.Plugin.dll')
        Set-Content -LiteralPath "$a23/Other/Other.dll" 'o'
        Set-Content -LiteralPath "$a23/Other.addin" (New-AddinXml 2023 'other' 'Other\Other.dll' '11111111-2222-3333-4444-555555555555')
        Invoke-FixtureSetup $fixture -Uninstall -Years @() 3>&1 6>&1 | Out-Null
        foreach ($year in 2023, 2026, 2027) {
            $yy = $year - 2000
            Assert (-not (Test-Path -LiteralPath "$($fixture.Root)/addins/$year/RvtMcp") -and -not (Test-Path -LiteralPath "$($fixture.Root)/addins/$year/RvtMcp.R$yy.addin")) "RvtMcp $year not removed"
        }
        Assert (-not (Test-Path -LiteralPath "$a23/Bimwright.R23.addin") -and -not (Test-Path -LiteralPath "$a23/Bimwright")) 'Legacy add-in not removed'
        Assert ((Test-Path -LiteralPath "$a23/Other.addin") -and (Test-Path -LiteralPath "$a23/Other/Other.dll")) 'Unrelated add-in touched'
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'old-server-current') 'Uninstall touched the server'
    }
    Test 'Locked later addin restores the already-upgraded earlier year' {
        $fixture = New-SetupFixture
        $locked = [IO.File]::Open("$($fixture.Root)/addins/2027/RvtMcp.R27.addin", 'Open', 'Read', 'None')
        try { Assert-Throws { Invoke-FixtureSetup $fixture } 'used by another process|being used|access.*denied' }
        finally { $locked.Dispose() }
        Assert-OldInstall $fixture
    }
    Test 'Manifest checksum failure is detected before installation' {
        $fixture = New-SetupFixture
        $manifest = [pscustomobject]@{files=@([pscustomobject]@{path='server/rvt-mcp.exe';sha256=('0' * 64)})}
        Assert-Throws { Assert-SetupManifest -Root $fixture.Source -Manifest $manifest } 'checksum failed'
        Assert-OldInstall $fixture
    }
    Test 'Rollback removes a newly created server' {
        $fixture = New-SetupFixture
        $newServer = Join-Path $fixture.Root 'server/new-version'
        $script:installChanges = New-Object System.Collections.Generic.List[object]
        Set-InstallPath -Source (Join-Path $fixture.Source 'server') -Destination $newServer
        Undo-InstallChanges
        Assert (-not (Test-Path -LiteralPath $newServer)) 'New server survived rollback'
        $script:installChanges=$null
    }
    Test 'Incomplete rollback reports retained backup and continues restoring other paths' {
        $fixture = New-SetupFixture
        $dir = Join-Path $fixture.Root 'rollback'
        New-Item -ItemType Directory -Path "$dir/new" -Force | Out-Null
        $path1 = Join-Path $dir 'one.txt'; $path2 = Join-Path $dir 'two.txt'
        Set-Content -LiteralPath $path1 'old-one'; Set-Content -LiteralPath $path2 'old-two'
        Set-Content -LiteralPath "$dir/new/one.txt" 'new-one'; Set-Content -LiteralPath "$dir/new/two.txt" 'new-two'
        $script:installChanges = New-Object System.Collections.Generic.List[object]
        Set-InstallPath -Source "$dir/new/one.txt" -Destination $path1
        Set-InstallPath -Source "$dir/new/two.txt" -Destination $path2
        $locked = [IO.File]::Open($path2, 'Open', 'Read', 'None')
        try { Assert-Throws { Undo-InstallChanges } 'Rollback incomplete' }
        finally { $locked.Dispose() }
        Assert ((Get-Content -LiteralPath $path1 -Raw).Trim() -eq 'old-one') 'Rollback stopped before earlier path'
        Assert (Test-Path -LiteralPath $script:installChanges[1].Backup) 'Failed rollback deleted its recovery backup'
        $script:installChanges=$null
    }
    Test 'Install seeds toolsets=all config and keeps an explicit toolsets choice' {
        $cfgPath = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp\rvtmcp.config.json'
        Remove-Item -LiteralPath $cfgPath -Force -ErrorAction SilentlyContinue
        $fixture = New-SetupFixture
        $output = Invoke-FixtureSetup $fixture 3>&1 6>&1 | Out-String -Width 4096
        Assert (Test-Path -LiteralPath $cfgPath) 'rvtmcp.config.json not seeded'
        $cfg = Get-Content -LiteralPath $cfgPath -Raw | ConvertFrom-Json
        Assert (@($cfg.toolsets) -contains 'all') 'toolsets=all not seeded'
        Assert ($output -match 'Config\s*:\s*seeded toolsets=all') 'Config seed not reported'
        # An explicit toolsets choice survives the next install.
        Set-Content -LiteralPath $cfgPath '{"toolsets":["query","meta"],"enableToast":false}'
        $output = Invoke-FixtureSetup $fixture 3>&1 6>&1 | Out-String -Width 4096
        $cfg = Get-Content -LiteralPath $cfgPath -Raw | ConvertFrom-Json
        Assert (($cfg.toolsets -join ',') -eq 'query,meta') 'User toolsets clobbered'
        Assert ($cfg.enableToast -eq $false) 'Other config keys clobbered'
        Assert ($output -match 'Config\s*:\s*kept existing') 'Kept setting not reported'
    }
    Test 'Install merges toolsets=all into a config that lacks the key' {
        $cfgPath = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp\rvtmcp.config.json'
        New-Item -ItemType Directory -Path (Split-Path -Parent $cfgPath) -Force | Out-Null
        Set-Content -LiteralPath $cfgPath '{"enableToast":false}'
        $fixture = New-SetupFixture
        Invoke-FixtureSetup $fixture | Out-Null
        $cfg = Get-Content -LiteralPath $cfgPath -Raw | ConvertFrom-Json
        Assert (@($cfg.toolsets) -contains 'all') 'toolsets=all not merged'
        Assert ($cfg.enableToast -eq $false) 'Existing key clobbered by merge'
        Assert (@(Get-ChildItem -LiteralPath $fixture.Root -Recurse -Filter '*.rvtmcp-rollback-*').Count -eq 0) 'Transaction backups leaked after success'
    }
    Test 'WhatIf reports the seed without writing the config' {
        $cfgPath = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp\rvtmcp.config.json'
        Remove-Item -LiteralPath $cfgPath -Force -ErrorAction SilentlyContinue
        $fixture = New-SetupFixture
        $output = Invoke-FixtureSetup $fixture -WhatIf 3>&1 6>&1 | Out-String -Width 4096
        Assert (-not (Test-Path -LiteralPath $cfgPath)) 'WhatIf wrote the config'
        Assert ($output -match 'preview seed toolsets=all') 'Seed preview missing'
    }
    Test 'Client wiring: auto wires present file clients; JSONC comments and siblings survive' {
        $fixture = New-SetupFixture
        New-Item -ItemType Directory -Path "$sandboxUserProfile\.cursor", "$sandboxUserProfile\.config\kilo" -Force | Out-Null
        $cursor = "$sandboxUserProfile\.cursor\mcp.json"
        Set-Content -LiteralPath $cursor -Value '{ "mcpServers": { "other": { "command": "x" } } }'
        $kilo = "$sandboxUserProfile\.config\kilo\kilo.jsonc"
        Set-Content -LiteralPath $kilo -Value "// kilo config`n{`n  /* keep me */`n  `"mcp`": {}`n}"
        $output = Invoke-FixtureSetup $fixture -Client 'auto' | Out-Null
        $c = Get-Content -LiteralPath $cursor -Raw | ConvertFrom-Json
        Assert ($c.mcpServers.'rvt-mcp'.command -match 'server[\\/]+current[\\/]+rvt-mcp\.exe$') 'cursor entry missing or mispointed'
        Assert ($c.mcpServers.other.command -eq 'x') 'cursor sibling clobbered'
        Assert (Test-Path -LiteralPath "$cursor.bak") 'cursor backup missing'
        $kraw = Get-Content -LiteralPath $kilo -Raw
        Assert ($kraw.Contains('keep me') -and $kraw.Contains('// kilo config')) 'JSONC comments lost'
        $k = ConvertFrom-JsoncText $kraw
        Assert ($k.mcp.'rvt-mcp'.command[0] -match 'server[\\/]+current[\\/]+rvt-mcp\.exe$') 'kilo entry missing'
        Assert ($k.mcp.'rvt-mcp'.type -eq 'local') 'kilo entry shape wrong'
        # Second run must be idempotent, not a duplicate.
        $res = Invoke-McpClientWiring -Clients 'cursor' -Exe "$($fixture.Root)\server\current\rvt-mcp.exe" -Mode Add
        Assert ($res -match 'already') 're-wire not idempotent'
        Assert (@((ConvertFrom-Json (Get-Content -LiteralPath $cursor -Raw)).mcpServers.PSObject.Properties.Name).Count -eq 2) 'duplicate entry added'
    }
    Test 'Client wiring repoints versioned paths and preserves custom launchers' {
        $fixture = New-SetupFixture
        $exe = "$($fixture.Root)\server\current\rvt-mcp.exe"
        New-Item -ItemType Directory -Path "$sandboxUserProfile\.cursor" -Force | Out-Null
        $cursor = "$sandboxUserProfile\.cursor\mcp.json"
        # The whole command value is replaced, not just its rvt\server\<ver> tail
        # (a pre-0.6.3 path carries the same RvtMcp prefix as the new one).
        $legacy = 'C:\\Users\\Someone\\AppData\\Local\\RvtMcp\\rvt\\server\\0.6.2\\rvt-mcp.exe'
        Set-Content -LiteralPath $cursor -Value ('{ "mcpServers": { "rvt-mcp": { "command": "' + $legacy + '", "args": ["--read-only"] } } }')
        $res = Invoke-McpClientWiring -Clients 'cursor' -Exe $exe -Mode Add
        Assert ($res -match 'repointed') "expected repoint, got: $res"
        $c = Get-Content -LiteralPath $cursor -Raw | ConvertFrom-Json
        Assert ($c.mcpServers.'rvt-mcp'.command -eq $exe) "not repointed to exactly $exe, got: $($c.mcpServers.'rvt-mcp'.command)"
        Assert ($c.mcpServers.'rvt-mcp'.args[0] -eq '--read-only') 'existing args lost'
        # Same for the array-shaped command of opencode/kilo.
        New-Item -ItemType Directory -Path "$sandboxUserProfile\.config\kilo" -Force | Out-Null
        $kilo = "$sandboxUserProfile\.config\kilo\kilo.jsonc"
        Set-Content -LiteralPath $kilo -Value ('{ "mcp": { "rvt-mcp": { "type": "local", "command": ["' + $legacy + '"], "enabled": true } } }')
        $res = Invoke-McpClientWiring -Clients 'kilo' -Exe $exe -Mode Add
        Assert ($res -match 'repointed') "expected kilo repoint, got: $res"
        $k = Get-Content -LiteralPath $kilo -Raw | ConvertFrom-Json
        Assert ($k.mcp.'rvt-mcp'.command[0] -eq $exe) "kilo not repointed to exactly $exe, got: $($k.mcp.'rvt-mcp'.command[0])"
        # The old root's own current\ copy and versioned copies under the new
        # root repoint too; the new root's current\ is never repointed.
        foreach ($old in @('C:\\Users\\Someone\\AppData\\Local\\RvtMcp\\rvt\\server\\current\\rvt-mcp.exe',
                           'C:\\Users\\Someone\\AppData\\Local\\Bimwright\\rvt-mcp\\server\\0.7.0\\rvt-mcp.exe')) {
            Set-Content -LiteralPath $cursor -Value ('{ "mcpServers": { "rvt-mcp": { "command": "' + $old + '" } } }')
            $res = Invoke-McpClientWiring -Clients 'cursor' -Exe $exe -Mode Add
            Assert ($res -match 'repointed') "expected repoint for $old, got: $res"
            Assert ((Get-Content -LiteralPath $cursor -Raw | ConvertFrom-Json).mcpServers.'rvt-mcp'.command -eq $exe) "$old not repointed to $exe"
        }
        # A custom launcher is reported and left alone.
        Set-Content -LiteralPath $cursor -Value '{ "mcpServers": { "rvt-mcp": { "command": "C:\\tools\\my-wrapper.cmd" } } }'
        $res = Invoke-McpClientWiring -Clients 'cursor' -Exe $exe -Mode Add
        Assert ($res -match 'custom') "expected custom, got: $res"
        Assert ((Get-Content -LiteralPath $cursor -Raw).Contains('my-wrapper.cmd')) 'custom launcher clobbered'
    }
    Test 'Client wiring: explicit uninstalled client reports; uninstall removes only rvt-mcp' {
        $fixture = New-SetupFixture
        $res = Invoke-McpClientWiring -Clients 'zed' -Exe 'x' -Mode Add
        Assert ($res -match 'not detected') "expected not-detected report, got: $res"
        Assert (-not (Test-Path "$sandboxUserProfile\.config\zed")) 'undetected client dir created'
        New-Item -ItemType Directory -Path "$sandboxUserProfile\.cursor" -Force | Out-Null
        $cursor = "$sandboxUserProfile\.cursor\mcp.json"
        Set-Content -LiteralPath $cursor -Value '{ "mcpServers": { "other": { "command": "x" }, "rvt-mcp": { "command": "y" } } }'
        Invoke-FixtureSetup $fixture -Client 'cursor' -Uninstall | Out-Null
        $c = Get-Content -LiteralPath $cursor -Raw | ConvertFrom-Json
        Assert (-not $c.mcpServers.PSObject.Properties['rvt-mcp']) 'rvt-mcp entry not removed'
        Assert ($c.mcpServers.other.command -eq 'x') 'sibling removed'
        Assert (Test-Path -LiteralPath "$cursor.bak") 'removal backup missing'
    }
    Test 'Client wiring: malformed config warned not clobbered; WhatIf writes nothing' {
        $fixture = New-SetupFixture
        New-Item -ItemType Directory -Path "$sandboxUserProfile\.cursor" -Force | Out-Null
        $cursor = "$sandboxUserProfile\.cursor\mcp.json"
        Set-Content -LiteralPath $cursor -Value '{ "mcpServers": { oops'
        $res = Invoke-McpClientWiring -Clients 'cursor' -Exe 'x' -Mode Add 3>&1 | Out-String
        Assert ($res -match 'not valid JSON') "expected malformed report, got: $res"
        Assert ((Get-Content -LiteralPath $cursor -Raw).Contains('oops')) 'malformed file clobbered'
        # IC-CLI-02: named malformed client is refused before changing anything; -Client all skips it.
        Assert-Throws { Invoke-FixtureSetup $fixture -Client 'cursor' -WhatIf } 'not valid JSON'
        Invoke-FixtureSetup $fixture -Client 'all' -WhatIf 3>&1 6>&1 | Out-Null
        Assert ((Get-Content -LiteralPath $cursor -Raw).Contains('oops')) 'WhatIf wrote client config'
    }
    Test 'Client wiring: CLI clients detected only via PATH and invoked through their CLI' {
        $fixture = New-SetupFixture
        $fixture | Add-Member -NotePropertyName FakeCli -NotePropertyValue $true
        Invoke-FixtureSetup $fixture -Client 'claude' | Out-Null
        Assert (@($fixture.CliCalls | Where-Object { $_ -like 'claude mcp add *' }).Count -eq 1) "claude mcp add not invoked: $($fixture.CliCalls -join ';')"
        Assert (@($fixture.CliCalls | Where-Object { $_ -like '*rvt-mcp*' }).Count -ge 1) 'entry name missing from cli call'
    }
    Test 'Client wiring: claude stderr from the best-effort local remove does not fail a fresh install' {
        # Real `claude mcp remove -s local` on a fresh machine prints this to stderr;
        # under $ErrorActionPreference = 'Stop' Windows PowerShell 5.1 threw on it.
        $fixture = New-SetupFixture
        $fixture | Add-Member -NotePropertyName FakeCli -NotePropertyValue $true
        $fixture | Add-Member -NotePropertyName CliStderr -NotePropertyValue @{ 'mcp remove' = 'No MCP server named "rvt-mcp" in local scope' }
        $fixture | Add-Member -NotePropertyName CliOutput -NotePropertyValue @{ 'mcp get' = 'rvt-mcp:' }
        Remove-Item -LiteralPath "$sandboxUserProfile\.claude.json" -Force -ErrorAction SilentlyContinue
        $output = Invoke-FixtureSetup $fixture -Client 'claude' 6>&1 | Out-String -Width 4096
        Assert ($output -match 'Client\s*:\s*claude: wired') "fresh claude wiring not reported as wired: $output"
        Assert (@($fixture.CliCalls | Where-Object { $_ -like 'claude mcp add *' }).Count -eq 1) "claude mcp add not invoked after the remove: $($fixture.CliCalls -join ';')"
    }
    Test 'Client wiring: claude-desktop resolves the MSIX LocalCache config and preserves cowork keys' {
        $fixture = New-SetupFixture
        Remove-Item -LiteralPath "$sandboxLocalAppData\Packages" -Recurse -Force -ErrorAction SilentlyContinue
        $pkgDir = "$sandboxLocalAppData\Packages\Claude_testpfn\LocalCache\Roaming\Claude"
        New-Item -ItemType Directory -Path $pkgDir -Force | Out-Null
        $cfg = "$pkgDir\claude_desktop_config.json"
        Set-Content -LiteralPath $cfg -Value @'
{
  "mcpServers": { "other": { "command": "x" } },
  "coworkUserFilesPath": "C:\\Users\\Cowork\\Claude",
  "preferences": { "coworkBrowserToolsEnabled": true }
}
'@
        $exe = "$($fixture.Root)\server\current\rvt-mcp.exe"
        $res = Invoke-McpClientWiring -Clients 'claude-desktop' -Exe $exe -Mode Add
        Assert ($res -match 'wired|added') "expected wired, got: $res"
        Assert ($res -match [regex]::Escape($cfg)) 'resolved MSIX path not reported'
        $d = Get-Content -LiteralPath $cfg -Raw | ConvertFrom-Json
        Assert ($d.mcpServers.'rvt-mcp'.command -match 'server[\\/]+current[\\/]+rvt-mcp\.exe$') 'rvt-mcp entry missing at MSIX path'
        Assert ($d.mcpServers.other.command -eq 'x') 'sibling server lost'
        Assert ($d.coworkUserFilesPath -eq 'C:\Users\Cowork\Claude') 'cowork key lost'
        Assert ($d.preferences.coworkBrowserToolsEnabled -eq $true) 'cowork prefs lost'
        Assert (-not (Test-Path "$sandboxUserProfile\.claude.json")) 'claude code file touched by desktop wiring'
        # Uninstall pulls only the rvt-mcp member.
        Invoke-McpClientWiring -Clients 'claude-desktop' -Mode Remove | Out-Null
        $d = Get-Content -LiteralPath $cfg -Raw | ConvertFrom-Json
        Assert (-not $d.mcpServers.PSObject.Properties['rvt-mcp']) 'uninstall left the entry'
        Assert ($d.coworkUserFilesPath -eq 'C:\Users\Cowork\Claude') 'uninstall lost cowork keys'
    }
    Test 'Client wiring: direct calls never reach the real client CLIs' {
        # Regression: these calls run outside Invoke-FixtureSetup, so only the
        # run-wide guards stand between them and the user's real codex config.
        $realCliCalls.Clear()
        Assert ($env:CODEX_HOME -eq (Join-Path $sandboxUserProfile '.codex')) "CODEX_HOME not sandboxed: $env:CODEX_HOME"
        $res = Invoke-McpClientWiring -Clients 'claude', 'codex', 'grok' -Exe 'x' -Mode Add
        foreach ($cli in 'claude', 'codex', 'grok') {
            Assert ($res -match "^${cli}: $cli CLI not on PATH") "real $cli CLI was visible to the installer: $res"
        }
        Assert ($realCliCalls.Count -eq 0) "client CLI invoked: $($realCliCalls -join '; ')"
        $null = Invoke-ClientCli codex @('mcp', 'list')
        Assert ($realCliCalls -contains 'codex mcp list') 'a direct CLI call escaped the run-wide stub'
    }
    Test 'Client wiring: claude-desktop prefers the MSIX package cache over a stray Roaming dir' {
        # Regression: %APPDATA%\Claude exists (native leftovers) but the app is
        # MSIX and only reads its package LocalCache - and the package family
        # name is arbitrary, not necessarily Claude_*.
        $fixture = New-SetupFixture
        Remove-Item -LiteralPath "$sandboxLocalAppData\Packages" -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Path "$sandboxAppData\Claude" -Force | Out-Null
        New-Item -ItemType Directory -Path "$sandboxLocalAppData\Packages\Anthropic.Claude_9zz\LocalCache\Roaming\Claude" -Force | Out-Null
        # IC-CLI-06: auto skips claude-desktop (uses .mcpb); MSIX cache still resolves directly.
        $autoRes = Invoke-McpClientWiring -Clients 'auto' -Exe 'x' -Mode Add
        Assert (-not ($autoRes -match 'claude-desktop')) "auto wired claude-desktop despite IC-CLI-06: $autoRes"
        $res = Invoke-McpClientWiring -Clients 'claude-desktop' -Exe 'x' -Mode Add
        Assert ($res -match 'claude-desktop') "claude-desktop did not pick up the MSIX package: $res"
        $expected = "$sandboxLocalAppData\Packages\Anthropic.Claude_9zz\LocalCache\Roaming\Claude\claude_desktop_config.json"
        Assert (Test-Path -LiteralPath $expected) 'entry not created inside the MSIX cache'
        Assert (-not (Test-Path "$sandboxAppData\Claude\claude_desktop_config.json")) 'wrote to the Roaming dir the MSIX app ignores'
        Remove-Item -LiteralPath "$sandboxAppData\Claude" -Recurse -Force
    }
    Test 'Client wiring: claude-desktop is refused on install (IC-CLI-06) and warns when running during direct removal' {
        $fixture = New-SetupFixture
        Remove-Item -LiteralPath "$sandboxLocalAppData\Packages" -Recurse -Force -ErrorAction SilentlyContinue
        $fixture | Add-Member -NotePropertyName ClaudeRunning -NotePropertyValue $true
        $pkgDir = "$sandboxLocalAppData\Packages\Claude_pfn2\LocalCache\Roaming\Claude"
        New-Item -ItemType Directory -Path $pkgDir -Force | Out-Null
        $cfg = "$pkgDir\claude_desktop_config.json"
        Set-Content -LiteralPath $cfg -Value '{ "mcpServers": { "rvt-mcp": { "command": "C:\\old\\rvt-mcp.exe" } } }'
        Assert-Throws { Invoke-FixtureSetup $fixture -Client 'claude-desktop' } '\.mcpb'
        $outRemove = Invoke-FixtureSetup $fixture -Uninstall -Client 'claude-desktop' 6>&1 | Out-String -Width 4096
        Assert ($outRemove -match 'claude-desktop:.*app is running') "running-app warning missing: $outRemove"
        Assert (-not (Get-Content -LiteralPath $cfg -Raw | ConvertFrom-Json).mcpServers.PSObject.Properties['rvt-mcp']) 'entry not removed on -Uninstall -Client claude-desktop'
        Remove-Item -LiteralPath "$sandboxLocalAppData\Packages" -Recurse -Force -ErrorAction SilentlyContinue
        $resNotDet = Invoke-McpClientWiring -Clients 'claude-desktop' -Exe 'x' -Mode Add
        Assert ($resNotDet -match 'claude-desktop: not detected') 'not-detected report missing on a clean machine'
        Assert (-not (Test-Path "$sandboxAppData\Claude\claude_desktop_config.json")) 'created a config for an undetected client'
    }
    Test 'Client wiring: IC-CLI-01 default install and -Client none leave configs alone; plain uninstall keeps wired entry' {
        Remove-Item -LiteralPath "$sandboxUserProfile\.cursor" -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Path "$sandboxUserProfile\.cursor" -Force | Out-Null
        $cursor = "$sandboxUserProfile\.cursor\mcp.json"
        Set-Content -LiteralPath $cursor -Value '{ "mcpServers": {} }'
        $output = Invoke-FixtureSetup (New-SetupFixture) -Client 'none' 6>&1 | Out-String -Width 4096
        Assert ((Get-Content -LiteralPath $cursor -Raw).Trim() -eq '{ "mcpServers": {} }') '-Client none touched client config'
        Assert (-not (Test-Path -LiteralPath "$cursor.bak")) 'backup created on no-op'
        Assert ($output -match 'wire with -Client') 'detection hint missing'
        $fixture = New-SetupFixture
        $output = Invoke-FixtureSetup $fixture 6>&1 | Out-String -Width 4096
        Assert ((Get-Content -LiteralPath $cursor -Raw).Trim() -eq '{ "mcpServers": {} }') "IC-CLI-01: default install touched cursor config: $output"
        Assert (-not (Test-Path -LiteralPath "$cursor.bak")) 'IC-CLI-01: backup created without -Client'
        Assert ($output -match 'wire with -Client') 'IC-CLI-01: detection hint missing on default install'
        Invoke-FixtureSetup $fixture -Client 'cursor' 6>&1 | Out-Null
        $c = Get-Content -LiteralPath $cursor -Raw | ConvertFrom-Json
        Assert ($c.mcpServers.'rvt-mcp'.command -match 'server[\\/]+current[\\/]+rvt-mcp\.exe$') 'explicit -Client cursor did not wire cursor'
        Invoke-FixtureSetup $fixture -Uninstall 6>&1 | Out-Null
        Assert ((Get-Content -LiteralPath $cursor -Raw | ConvertFrom-Json).mcpServers.'rvt-mcp') 'plain uninstall removed the client entry'
    }
    Test 'Client wiring: keys that differ only in case do not make a config look broken' {
        # Claude Code keeps per-project keys such as C:/a/Desktop and C:/a/desktop.
        New-Item -ItemType Directory -Path "$sandboxUserProfile\.cursor" -Force | Out-Null
        $cursor = "$sandboxUserProfile\.cursor\mcp.json"
        Set-Content -LiteralPath $cursor -Value '{ "projects": { "C:/a/Desktop": {}, "C:/a/desktop": {} }, "mcpServers": {} }'
        $res = Invoke-McpClientWiring -Clients 'cursor' -Exe 'C:\x\rvt-mcp.exe' -Mode Add 3>&1 | Out-String
        Assert ($res -match 'added') "expected added, got: $res"
        $raw = Get-Content -LiteralPath $cursor -Raw
        Assert ($raw.Contains('"rvt-mcp"')) 'entry not written'
        Assert ($raw.Contains('C:/a/Desktop') -and $raw.Contains('C:/a/desktop')) 'case-variant key lost'
    }
    Test 'Client wiring: claude repoints an existing versioned user entry that mcp add would refuse' {
        $fixture = New-SetupFixture
        $fixture | Add-Member -NotePropertyName FakeCli -NotePropertyValue $true
        # Real `claude mcp add` refuses to replace an entry and leaves the old command.
        $fixture | Add-Member -NotePropertyName CliOutput -NotePropertyValue @{ 'mcp add' = 'MCP server rvt-mcp already exists in user config'; 'mcp get' = 'rvt-mcp:' }
        $claudeJson = "$sandboxUserProfile\.claude.json"
        Set-Content -LiteralPath $claudeJson -Value '{ "numStartups": 3, "mcpServers": { "rvt-mcp": { "type": "stdio", "command": "C:\\Users\\Someone\\AppData\\Local\\RvtMcp\\rvt\\server\\0.6.2\\rvt-mcp.exe", "args": ["--read-only"], "env": {} } }, "projects": { "D:/x": { "mcpServers": {} } } }'
        $output = Invoke-FixtureSetup $fixture -Client 'claude' 6>&1 | Out-String -Width 4096
        $j = Get-Content -LiteralPath $claudeJson -Raw | ConvertFrom-Json
        Remove-Item -LiteralPath $claudeJson, "$claudeJson.bak" -Force -ErrorAction SilentlyContinue
        Assert ($j.mcpServers.'rvt-mcp'.command -eq "$($fixture.Root)\server\current\rvt-mcp.exe") "user entry not repointed, got: $($j.mcpServers.'rvt-mcp'.command)"
        Assert ($j.mcpServers.'rvt-mcp'.args[0] -eq '--read-only') 'existing args lost'
        Assert ($j.numStartups -eq 3) 'unrelated claude state lost'
        Assert ($output -match 'Client\s*:\s*claude: repointed') "repoint not reported: $output"
    }
    Test 'Client wiring: a refused claude mcp add is not reported as wired' {
        $fixture = New-SetupFixture
        $fixture | Add-Member -NotePropertyName FakeCli -NotePropertyValue $true
        # The entry lives where ~/.claude.json cannot show it (CLAUDE_CONFIG_DIR).
        Remove-Item -LiteralPath "$sandboxUserProfile\.claude.json" -Force -ErrorAction SilentlyContinue
        $fixture | Add-Member -NotePropertyName CliOutput -NotePropertyValue @{ 'mcp add' = 'MCP server rvt-mcp already exists in user config'; 'mcp get' = "rvt-mcp:`n  Command: C:\old\rvt\server\0.6.2\rvt-mcp.exe" }
        $output = Invoke-FixtureSetup $fixture -Client 'claude' 6>&1 | Out-String -Width 4096
        Assert (-not ($output -match 'claude: wired')) "refused add reported as wired: $output"
        Assert ($output -match 'claude: existing rvt-mcp entry left unchanged') "refusal not reported: $output"
    }
    # --- Legacy data-root relocation: %LOCALAPPDATA%\RvtMcp -> Bimwright\rvt-mcp ---
    Test 'Move-LegacyProductRoot: absent old root is a no-op' {
        Clear-ProductRoots
        $script:installChanges = New-Object System.Collections.Generic.List[object]
        Move-LegacyProductRoot -LocalAppData $sandboxLocalAppData
        Assert ($script:installChanges.Count -eq 0) 'recorded a change for nothing'
        Assert (-not (Test-Path -LiteralPath "$sandboxLocalAppData/Bimwright")) 'created the family root for nothing'
        $script:installChanges = $null
    }
    Test 'Move-LegacyProductRoot: relocates whole and flattens rvt\server; undo is byte-identical' {
        Clear-ProductRoots
        $old = New-LegacyRootFixture
        $new = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp'
        $script:installChanges = New-Object System.Collections.Generic.List[object]
        Move-LegacyProductRoot -LocalAppData $sandboxLocalAppData
        Assert (-not (Test-Path -LiteralPath $old)) 'old root still present'
        Assert ((Get-Content -LiteralPath "$new/rvtmcp.config.json" -Raw).Contains('custom')) 'config not relocated'
        Assert ((Get-Content -LiteralPath "$new/baked/x/tool.json" -Raw).Trim() -eq '{}') 'baked data not relocated'
        Assert ((Get-Content -LiteralPath "$new/locales/strings.vi.json" -Raw).Contains('"k"')) 'locales not relocated'
        Assert ((Get-Content -LiteralPath "$new/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'old-server-current') 'nested server not flattened'
        Assert ((Get-Content -LiteralPath "$new/server/0.6.2/rvt-mcp.exe" -Raw).Trim() -eq 'old-server-062') 'versioned server not relocated'
        Assert (@($script:installChanges | Where-Object { $_.Kind -eq 'Relocate' }).Count -eq 2) 'both renames not recorded'
        Undo-InstallChanges
        Assert (-not (Test-Path -LiteralPath $new)) 'undo left the new root behind'
        Assert ((Get-Content -LiteralPath "$old/rvt/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'old-server-current') 'undo did not restore the nested server'
        Assert ((Get-Content -LiteralPath "$old/rvtmcp.config.json" -Raw).Contains('custom')) 'undo lost config data'
        $script:installChanges = $null
        Clear-ProductRoots
    }
    Test 'Move-LegacyProductRoot: both roots present throws before any move' {
        Clear-ProductRoots
        $old = New-LegacyRootFixture
        $new = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp'
        New-Item -ItemType Directory -Path $new -Force | Out-Null
        $script:installChanges = New-Object System.Collections.Generic.List[object]
        Assert-Throws { Move-LegacyProductRoot -LocalAppData $sandboxLocalAppData } 'Move or remove'
        Assert (Test-Path -LiteralPath "$old/rvt/server/current") 'old root moved despite the conflict'
        Assert ($script:installChanges.Count -eq 0) 'a partial move was recorded'
        $script:installChanges = $null
        Clear-ProductRoots
    }
    Test 'Move-LegacyProductRoot: completed migration keeps both roots and current data' {
        Clear-ProductRoots
        $old = New-LegacyRootFixture
        $new = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp'
        New-Item -ItemType Directory -Path $new -Force | Out-Null
        Set-Content -LiteralPath "$new/.migrated-from-rvtmcp-v2" ([DateTime]::UtcNow.ToString('o'))
        Set-Content -LiteralPath "$new/rvtmcp.config.json" '{"current":"custom"}'
        $script:installChanges = New-Object System.Collections.Generic.List[object]
        Move-LegacyProductRoot -LocalAppData $sandboxLocalAppData
        Assert ((Get-Content -LiteralPath "$new/rvtmcp.config.json" -Raw).Contains('current')) 'current settings overwritten'
        Assert (Test-Path -LiteralPath "$old/baked/x/tool.json") 'legacy recovery data removed'
        Assert ($script:installChanges.Count -eq 0) 'completed migration recorded a move'
        $script:installChanges = $null
        Clear-ProductRoots
    }
    Test 'Move-LegacyProductRoot: conflicting roots do not stop WhatIf client preview' {
        Clear-ProductRoots
        $old = New-LegacyRootFixture
        $new = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp'
        New-Item -ItemType Directory -Path $new -Force | Out-Null
        $fixture = New-SetupFixture
        # IC-CLI-02: named unavailable client stops before preview; -Client all previews without failing.
        $output = Invoke-FixtureSetup $fixture -Client 'all' -WhatIf 3>&1 6>&1 | Out-String -Width 4096
        Assert ($output -match 'Client\s*:') 'conflict prevented the client preview'
        Assert ($output -match 'migration.*blocked') 'migration conflict not reported'
        Assert (Test-Path -LiteralPath "$old/baked/x/tool.json") 'WhatIf changed legacy tools'
        Clear-ProductRoots
    }
    Test 'Move-LegacyProductRoot -WhatIf prints planned moves and writes nothing' {
        Clear-ProductRoots
        $old = New-LegacyRootFixture
        $script:installChanges = New-Object System.Collections.Generic.List[object]
        $output = Move-LegacyProductRoot -LocalAppData $sandboxLocalAppData -WhatIf 6>&1 | Out-String
        Assert ($output -match 'preview move') 'planned moves not previewed'
        Assert (Test-Path -LiteralPath "$old/rvt/server/current/rvt-mcp.exe") 'WhatIf moved files'
        Assert (-not (Test-Path -LiteralPath "$sandboxLocalAppData/Bimwright")) 'WhatIf created directories'
        $script:installChanges = $null
        Clear-ProductRoots
    }
    Test 'Install relocates the old data root, upgrades in place and keeps siblings' {
        Clear-ProductRoots
        $fixture = New-SetupFixture
        $old = New-LegacyRootFixture
        $new = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp'
        New-Item -ItemType Directory -Path "$sandboxLocalAppData/Bimwright/ipt-mcp", "$sandboxLocalAppData/Bimwright/Dwg" -Force | Out-Null
        Set-Content -LiteralPath "$sandboxLocalAppData/Bimwright/ipt-mcp/keep.txt" 'k'
        Set-Content -LiteralPath "$sandboxLocalAppData/Bimwright/Dwg/keep.txt" 'k'
        $output = Invoke-FixtureSetup $fixture -ServerInstallRoot "$new/server/current" 3>&1 6>&1 | Out-String -Width 4096
        Assert (-not (Test-Path -LiteralPath $old)) 'old root still present after install'
        Assert ((Get-Content -LiteralPath "$new/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'new-server') 'new server not installed at the new root'
        Assert ((Get-Content -LiteralPath "$new/server/0.6.2/rvt-mcp.exe" -Raw).Trim() -eq 'old-server-062') 'relocated versioned server lost'
        Assert (-not (Test-Path -LiteralPath "$new/rvt")) 'emptied rvt\ was not removed'
        Assert (@(Get-OtherServerVersions -InstallRoot "$new/server/current" | Where-Object Name -eq '0.6.2').Count -eq 1) 'relocated 0.6.2 not seen as a legacy version'
        $cfg = Get-Content -LiteralPath "$new/rvtmcp.config.json" -Raw | ConvertFrom-Json
        Assert ($cfg.custom -eq $true -and @($cfg.toolsets) -contains 'all') 'relocated config not merged'
        Assert ((Get-Content -LiteralPath "$sandboxLocalAppData/Bimwright/ipt-mcp/keep.txt" -Raw).Trim() -eq 'k') 'ipt-mcp sibling touched'
        Assert ((Get-Content -LiteralPath "$sandboxLocalAppData/Bimwright/Dwg/keep.txt" -Raw).Trim() -eq 'k') 'Dwg sibling touched'
        foreach ($year in @(2026,2027)) {
            Assert ((Get-Content -LiteralPath "$($fixture.Root)/addins/$year/RvtMcp/RvtMcp.Plugin.dll" -Raw).Trim() -eq "new-plugin-$year") 'Plugin not upgraded'
        }
        Clear-ProductRoots
    }
    Test 'Both roots existing stops the install before any change' {
        Clear-ProductRoots
        $fixture = New-SetupFixture
        $old = New-LegacyRootFixture
        $new = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp'
        New-Item -ItemType Directory -Path "$new/server/current" -Force | Out-Null
        Set-Content -LiteralPath "$new/server/current/rvt-mcp.exe" 'newer-server'
        Assert-Throws { Invoke-FixtureSetup $fixture -ServerInstallRoot "$new/server/current" } 'Move or remove'
        Assert (Test-Path -LiteralPath "$old/rvtmcp.config.json") 'old root touched'
        Assert (Test-Path -LiteralPath "$old/rvt/server/current/rvt-mcp.exe") 'old server moved'
        Assert ((Get-Content -LiteralPath "$new/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'newer-server') 'new root touched'
        Assert-OldInstall $fixture
        Clear-ProductRoots
    }
    Test 'Failure after relocation restores the old root byte-identically' {
        Clear-ProductRoots
        $fixture = New-SetupFixture; $fixture.SmokeFails = $true
        $old = New-LegacyRootFixture
        $new = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp'
        Assert-Throws { Invoke-FixtureSetup $fixture -ServerInstallRoot "$new/server/current" } 'could not start'
        Assert (-not (Test-Path -LiteralPath $new)) 'new root survived rollback'
        Assert (-not (Test-Path -LiteralPath "$sandboxLocalAppData/Bimwright")) 'family root left behind - not restored'
        Assert ((Get-Content -LiteralPath "$old/rvt/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'old-server-current') 'nested current not restored'
        Assert ((Get-Content -LiteralPath "$old/rvt/server/0.6.2/rvt-mcp.exe" -Raw).Trim() -eq 'old-server-062') 'versioned copy not restored'
        Assert ((Get-Content -LiteralPath "$old/rvtmcp.config.json" -Raw).Contains('custom')) 'config not restored'
        Assert-OldInstall $fixture
        Assert (@(Get-ChildItem -LiteralPath $fixture.Root -Recurse -Filter '*.rvtmcp-rollback-*').Count -eq 0) 'backups left behind'
        Assert (@(Get-ChildItem -LiteralPath $sandboxLocalAppData -Recurse -Filter '*.rvtmcp-rollback-*' -ErrorAction SilentlyContinue).Count -eq 0) 'backups left under profile'
        Clear-ProductRoots
    }
    Test 'Plugin verification failure restores legacy data without repointing the client' {
        Clear-ProductRoots
        $fixture = New-SetupFixture
        $fixture | Add-Member -NotePropertyName VerificationFails -NotePropertyValue $true
        $old = New-LegacyRootFixture
        $new = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp'
        $claudeJson = Join-Path $sandboxUserProfile '.claude.json'
        @{mcpServers=@{'rvt-mcp'=@{command="$old\rvt\server\current\rvt-mcp.exe";args=@('--read-only')}}} |
            ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $claudeJson
        $clientHash = (Get-FileHash -LiteralPath $claudeJson).Hash
        $dataHashes = @(Get-ChildItem -LiteralPath $old -File -Recurse -Force | ForEach-Object {
            [pscustomobject]@{Path=$_.FullName;Hash=(Get-FileHash -LiteralPath $_.FullName).Hash}
        })
        try {
            Assert-Throws { Invoke-FixtureSetup $fixture -ServerInstallRoot "$new/server/current" -Client 'claude' } 'verification failed'
            Assert (-not (Test-Path -LiteralPath $new)) 'new root survived rollback'
            foreach ($file in $dataHashes) {
                Assert ((Get-FileHash -LiteralPath $file.Path).Hash -eq $file.Hash) "legacy bytes changed: $($file.Path)"
            }
            Assert ((Get-FileHash -LiteralPath $claudeJson).Hash -eq $clientHash) 'client points to the rolled-back installation'
            Assert-OldInstall $fixture
        } finally {
            Remove-Item -LiteralPath $claudeJson, "$claudeJson.bak" -Force -ErrorAction SilentlyContinue
            Clear-ProductRoots
        }
    }
    Test 'Current-profile upgrades from v1.0.x and v1.1.0 preserve personal data and client args/env' {
        foreach ($version in '1.0.1', '1.1.0') {
            Clear-ProductRoots
            Remove-Item -LiteralPath "$sandboxUserProfile\.cursor" -Recurse -Force -ErrorAction SilentlyContinue
            $fixture = New-SetupFixture
            $current = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp'
            New-Item -ItemType Directory -Path "$current/server/current", "$current/baked/personal", "$sandboxUserProfile/.cursor" -Force | Out-Null
            Set-Content -LiteralPath "$current/server/current/rvt-mcp.exe" "old-server-$version"
            Set-Content -LiteralPath "$current/rvtmcp.config.json" '{"toolsets":["query"],"readOnly":true,"custom":"keep"}'
            Set-Content -LiteralPath "$current/baked/personal/code.cs" 'return "personal tool";'
            Set-Content -LiteralPath "$current/baked/registry.json" '{"personal":{"source":"personal/code.cs"}}'
            foreach ($name in 'bake.db', 'bake.db-wal', 'bake.db-shm') {
                [IO.File]::WriteAllBytes((Join-Path $current $name), [byte[]](0, 1, 128, 255))
            }
            $dataHashes = @(Get-ChildItem -LiteralPath $current -File -Recurse | Where-Object { $_.FullName -notlike '*\server\*' } | ForEach-Object {
                [pscustomobject]@{Path=$_.FullName;Hash=(Get-FileHash -LiteralPath $_.FullName).Hash}
            })
            $cursor = Join-Path $sandboxUserProfile '.cursor\mcp.json'
            @{mcpServers=@{'rvt-mcp'=@{command="$current\server\$version\rvt-mcp.exe";args=@('--read-only','--toolsets','query');env=@{BIMWRIGHT_TARGET='2024'}};other=@{command='other.exe'}}} |
                ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $cursor
            $clientHash = (Get-FileHash -LiteralPath $cursor).Hash
            try {
                $output = Invoke-FixtureSetup $fixture -ServerInstallRoot "$current/server/current" -Client 'cursor' 3>&1 6>&1 | Out-String -Width 4096
                foreach ($file in $dataHashes) {
                    Assert ((Get-FileHash -LiteralPath $file.Path).Hash -eq $file.Hash) "$version upgrade changed personal data: $($file.Path)"
                }
                Assert ((Get-Content -LiteralPath "$current/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'new-server') "$version server not replaced"
                $entry = (Get-Content -LiteralPath $cursor -Raw | ConvertFrom-Json).mcpServers
                Assert ([IO.Path]::GetFullPath($entry.'rvt-mcp'.command) -eq [IO.Path]::GetFullPath("$current/server/current/rvt-mcp.exe")) "$version client not repointed to current"
                Assert (($entry.'rvt-mcp'.args -join ',') -eq '--read-only,--toolsets,query') "$version client args changed"
                Assert ($entry.'rvt-mcp'.env.BIMWRIGHT_TARGET -eq '2024') "$version client env changed"
                Assert ($entry.other.command -eq 'other.exe') "$version unrelated client entry changed"
                Assert ((Get-FileHash -LiteralPath "$cursor.bak").Hash -eq $clientHash) "$version client backup differs"
                Assert ($output -match 'Next\s*:.*restart') "$version restart guidance missing"
            } finally {
                Remove-Item -LiteralPath $cursor, "$cursor.bak" -Force -ErrorAction SilentlyContinue
                Clear-ProductRoots
            }
        }
    }
    Test 'Current-profile verification failure preserves personal data and client launch settings' {
        Clear-ProductRoots
        $fixture = New-SetupFixture
        $fixture | Add-Member -NotePropertyName VerificationFails -NotePropertyValue $true
        $current = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp'
        New-Item -ItemType Directory -Path "$current/server/current", "$current/baked/personal", "$sandboxUserProfile/.cursor" -Force | Out-Null
        Set-Content -LiteralPath "$current/server/current/rvt-mcp.exe" 'old-current-server'
        Set-Content -LiteralPath "$current/rvtmcp.config.json" '{"toolsets":["query"],"custom":true}'
        Set-Content -LiteralPath "$current/baked/personal/code.cs" 'return "keep";'
        [IO.File]::WriteAllBytes((Join-Path $current 'bake.db-wal'), [byte[]](255, 128, 1, 0))
        $cursor = Join-Path $sandboxUserProfile '.cursor\mcp.json'
        @{mcpServers=@{'rvt-mcp'=@{command="$current\server\1.1.0\rvt-mcp.exe";args=@('--read-only');env=@{BIMWRIGHT_TARGET='2024'}}}} |
            ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $cursor
        $hashes = @(Get-ChildItem -LiteralPath $current -File -Recurse | ForEach-Object {
            [pscustomobject]@{Path=$_.FullName;Hash=(Get-FileHash -LiteralPath $_.FullName).Hash}
        })
        $clientHash = (Get-FileHash -LiteralPath $cursor).Hash
        try {
            Assert-Throws { Invoke-FixtureSetup $fixture -ServerInstallRoot "$current/server/current" -Client 'cursor' } 'verification failed'
            foreach ($file in $hashes) {
                Assert ((Get-FileHash -LiteralPath $file.Path).Hash -eq $file.Hash) "failed current-profile upgrade changed $($file.Path)"
            }
            Assert ((Get-FileHash -LiteralPath $cursor).Hash -eq $clientHash) 'failed upgrade repointed the client'
            Assert (-not (Test-Path -LiteralPath "$cursor.bak")) 'failed upgrade reached client wiring'
            Assert-OldInstall $fixture
        } finally {
            Remove-Item -LiteralPath $cursor, "$cursor.bak" -Force -ErrorAction SilentlyContinue
            Clear-ProductRoots
        }
    }
    Test 'WhatIf previews relocation without touching the filesystem' {
        Clear-ProductRoots
        $fixture = New-SetupFixture
        $old = New-LegacyRootFixture
        $output = Invoke-FixtureSetup $fixture -WhatIf 3>&1 6>&1 | Out-String -Width 4096
        Assert ($output -match 'preview move') 'relocation not previewed'
        Assert (Test-Path -LiteralPath "$old/rvt/server/current/rvt-mcp.exe") 'WhatIf moved files'
        Assert (-not (Test-Path -LiteralPath "$sandboxLocalAppData/Bimwright")) 'WhatIf created the family root'
        Assert-OldInstall $fixture
        Clear-ProductRoots
    }
    Test 'Shipped scripts parse as Windows PowerShell 5.1 reads them on an ANSI code page' {
        # powershell.exe decodes a BOM-less script with the system ANSI code page
        # (1252 en-US, 1258 vi-VN); UTF-8 punctuation such as an em dash then
        # decodes to a smart quote that ends the string early.
        foreach ($name in 'install.ps1', 'uninstall-all.ps1') {
            $path = (Resolve-Path (Join-Path $PSScriptRoot "../../scripts/$name")).Path
            foreach ($cp in 1252, 1258) {
                $reader = New-Object IO.StreamReader($path, [Text.Encoding]::GetEncoding($cp), $true)
                try { $text = $reader.ReadToEnd() } finally { $reader.Dispose() }
                $errs = $null
                $null = [System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$null, [ref]$errs)
                Assert ($errs.Count -eq 0) "$name has $($errs.Count) parse errors under code page $cp (first at line $(if ($errs.Count) { $errs[0].Extent.StartLineNumber }))"
            }
        }
    }
    Test 'IC-HST-03 Upgrade while a client runs the server from server\current swaps files, reports running in old_copies, and sweeps once free' {
        $fixture = New-SetupFixture
        $proc = Start-ServerStub "$($fixture.Root)\server\current"
        try {
            $oldHash = (Get-FileHash -LiteralPath "$($fixture.Root)/server/current/rvt-mcp.exe" -Algorithm SHA256).Hash
            $output = Invoke-FixtureSetup $fixture 3>&1 6>&1 | Out-String -Width 4096
            Assert ((Get-Content -LiteralPath "$($fixture.Root)/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'new-server') 'Server not upgraded'
            $kept = @(Get-ChildItem -LiteralPath "$($fixture.Root)/server" -Directory | Where-Object Name -like 'current.rvtmcp-rollback-*')
            Assert ($kept.Count -eq 1 -and (Test-Path -LiteralPath (Join-Path $kept[0].FullName 'rvt-mcp.exe'))) 'Running copy was not kept whole'
            Assert ((Get-FileHash -LiteralPath (Join-Path $kept[0].FullName 'rvt-mcp.exe') -Algorithm SHA256).Hash -eq $oldHash) 'Kept copy is not the running server'
            Assert ($output -match 'In use\s*:') 'In-use copy not reported'
            Assert ($null -ne $script:bwResult -and @($script:bwResult.server.old_copies | Where-Object { $_.path -eq $kept[0].FullName -and $_.running -eq $true }).Count -eq 1) "Old copy not reported as running in old_copies: $($script:bwResult.server.old_copies | ConvertTo-Json -Compress)"
            Assert (@($script:bwResult.next_steps | Where-Object { $_.code -eq 'RESTART_CLIENT' }).Count -eq 1) 'Missing RESTART_CLIENT next step'
            Assert (-not $proc.HasExited) 'The running server stopped'
        } finally { Stop-ServerStubs }
        Start-Sleep -Milliseconds 300
        Invoke-FixtureSetup $fixture | Out-Null
        Assert (@(Get-ChildItem -LiteralPath "$($fixture.Root)/server" -Directory | Where-Object Name -like 'current.rvtmcp-rollback-*').Count -eq 0) 'Leftover not swept after the process exited'
    }
    Test 'IC-HST-03 Failed upgrade while old server runs from server\current restores old server in place' {
        $fixture = New-SetupFixture; $fixture.SmokeFails = $true
        $proc = Start-ServerStub "$($fixture.Root)\server\current"
        try {
            $oldHash = (Get-FileHash -LiteralPath "$($fixture.Root)/server/current/rvt-mcp.exe" -Algorithm SHA256).Hash
            $before = @(Get-ChildItem -LiteralPath $fixture.Root -Recurse -Force | Where-Object { $_.FullName -notlike "$($fixture.Source)*" } | ForEach-Object { $_.FullName.Substring($fixture.Root.Length) } | Sort-Object)
            Assert-Throws { Invoke-FixtureSetup $fixture } 'could not start'
            $after = @(Get-ChildItem -LiteralPath $fixture.Root -Recurse -Force | Where-Object { $_.FullName -notlike "$($fixture.Source)*" } | ForEach-Object { $_.FullName.Substring($fixture.Root.Length) } | Sort-Object)
            Assert (($after -join '|') -eq ($before -join '|')) "Rollback did not restore the tree: $(Compare-Object $before $after | Out-String)"
            Assert ((Get-FileHash -LiteralPath "$($fixture.Root)/server/current/rvt-mcp.exe" -Algorithm SHA256).Hash -eq $oldHash) 'Old server not back in server\current'
            Assert (@(Get-ChildItem -LiteralPath $fixture.Root -Recurse -Filter '*.rvtmcp-rollback-*').Count -eq 0) 'Rollback left backups behind'
            Assert (-not $proc.HasExited) 'The running server stopped'
        } finally { Stop-ServerStubs }
    }
    Test 'IC-LAY-03 IC-HST-03 Server running from legacy root blocks relocation with LEGACY_ROOT_IN_USE' {
        Clear-ProductRoots
        $fixture = New-SetupFixture
        $old = New-LegacyRootFixture
        $new = Join-Path $sandboxLocalAppData 'Bimwright\rvt-mcp'
        $proc = Start-ServerStub (Join-Path $old 'rvt\server\current')
        try {
            $err = $null
            try { Invoke-FixtureSetup $fixture -ServerInstallRoot "$new/server/current" | Out-Null } catch { $err = $_.Exception }
            Assert ($err -and $err.Data['BwCode'] -eq 'LEGACY_ROOT_IN_USE' -and $err.Data['BwOutcome'] -eq 'blocked') "Expected blocked LEGACY_ROOT_IN_USE; got '$(if ($err) { $err.Data['BwCode'] })': $(if ($err) { $err.Message })"
            Assert (Test-Path -LiteralPath "$old/rvtmcp.config.json") 'Legacy root was touched'
            Assert (-not (Test-Path -LiteralPath $new)) 'New root was created despite LEGACY_ROOT_IN_USE'
            Assert (-not $proc.HasExited) 'The running server stopped'
        } finally {
            Stop-ServerStubs
            Clear-ProductRoots
        }
    }
    Test 'IC-CLI-04 Codex command-only repoint preserves env, args and comments without calling codex mcp add' {
        $fixture = New-SetupFixture
        $fixture | Add-Member -NotePropertyName FakeCli -NotePropertyValue $true
        $codexDir = $env:CODEX_HOME
        New-Item -ItemType Directory -Path $codexDir -Force | Out-Null
        $toml = Join-Path $codexDir 'config.toml'
        $oldExe = 'C:\\Users\\Someone\\AppData\\Local\\RvtMcp\\rvt\\server\\0.6.2\\rvt-mcp.exe'
        $orig = "# header`r`n[mcp_servers.rvt-mcp]`r`ncommand = `"$oldExe`" # keep`r`nargs = [`"--read-only`"]`r`n[mcp_servers.rvt-mcp.env]`r`nBIMWRIGHT_ENABLE_SEND_CODE = `"0`"`r`n[other]`r`nx = 1`r`n"
        [IO.File]::WriteAllText($toml, $orig, (New-Object Text.UTF8Encoding($false)))
        try {
            $output = Invoke-FixtureSetup $fixture -Client 'codex' 6>&1 | Out-String -Width 4096
            Assert ($output -match 'codex: repointed') "codex not repointed: $output"
            Assert (@($fixture.CliCalls | Where-Object { $_ -like 'codex mcp add*' }).Count -eq 0) "codex mcp add was called over existing entry: $($fixture.CliCalls -join ';')"
            $updated = [IO.File]::ReadAllText($toml)
            $expectedExe = ("$($fixture.Root)\server\current\rvt-mcp.exe" | ConvertTo-Json -Compress)
            Assert ($updated.Contains("command = $expectedExe")) "codex command not updated:`n$updated"
            Assert ($updated.Contains('args = ["--read-only"]') -and $updated.Contains('BIMWRIGHT_ENABLE_SEND_CODE = "0"') -and $updated.Contains('# keep') -and $updated.Contains('[other]')) "codex TOML data lost:`n$updated"
            Assert (Test-Path -LiteralPath "$toml.bak") 'codex .bak not written'
        } finally {
            Remove-Item -LiteralPath $toml, "$toml.bak" -Force -ErrorAction SilentlyContinue
        }
    }
    Test 'IC-CLI-04 Claude user-scope add never runs mcp remove -s local and warns PROJECT_ENTRY_SHADOWS' {
        $fixture = New-SetupFixture
        $fixture | Add-Member -NotePropertyName FakeCli -NotePropertyValue $true
        $fixture | Add-Member -NotePropertyName CliOutput -NotePropertyValue @{ 'mcp get' = "rvt-mcp:`n  Scope: Local config" }
        Remove-Item -LiteralPath "$sandboxUserProfile\.claude.json" -Force -ErrorAction SilentlyContinue
        $output = Invoke-FixtureSetup $fixture -Client 'claude' 6>&1 | Out-String -Width 4096
        Assert (@($fixture.CliCalls | Where-Object { $_ -like 'claude mcp remove*-s local*' }).Count -eq 0) "claude silently removed local entry: $($fixture.CliCalls -join ';')"
        Assert (@($fixture.CliCalls | Where-Object { $_ -like 'claude mcp add -s user rvt-mcp*' }).Count -eq 1) "claude user add missing: $($fixture.CliCalls -join ';')"
        Assert (@($script:bwResult.warnings | Where-Object { $_.code -eq 'PROJECT_ENTRY_SHADOWS' }).Count -eq 1) 'PROJECT_ENTRY_SHADOWS warning missing for claude'
    }
    Test 'IC-CLI-04 Grok add passes --scope user and warns PROJECT_ENTRY_SHADOWS on project shadow' {
        $fixture = New-SetupFixture
        $fixture | Add-Member -NotePropertyName FakeCli -NotePropertyValue $true
        $fixture | Add-Member -NotePropertyName CliOutput -NotePropertyValue @{ 'mcp list' = 'rvt-mcp (project)' }
        $output = Invoke-FixtureSetup $fixture -Client 'grok' 6>&1 | Out-String -Width 4096
        Assert (@($fixture.CliCalls | Where-Object { $_ -like 'grok mcp add --scope user --transport stdio rvt-mcp *' }).Count -eq 1) "grok --scope user add missing: $($fixture.CliCalls -join ';')"
        Assert (@($script:bwResult.warnings | Where-Object { $_.code -eq 'PROJECT_ENTRY_SHADOWS' }).Count -eq 1) 'PROJECT_ENTRY_SHADOWS warning missing for grok'
    }
    Test 'IC-CLI-03 Client write failure during install rolls back plugins, server and config with CLIENT_FAILED' {
        $fixture = New-SetupFixture
        New-Item -ItemType Directory -Path "$sandboxUserProfile\.cursor" -Force | Out-Null
        $cursor = "$sandboxUserProfile\.cursor\mcp.json"
        Set-Content -LiteralPath $cursor -Value '{ "mcpServers": {} }'
        Set-ItemProperty -LiteralPath $cursor -Name IsReadOnly -Value $true
        try {
            $err = $null
            try { Invoke-FixtureSetup $fixture -Client 'cursor' | Out-Null } catch { $err = $_.Exception }
            Assert ($err -and $err.Data['BwOutcome'] -eq 'failed_rolled_back' -and $err.Data['BwCode'] -eq 'CLIENT_FAILED') "Expected failed_rolled_back/CLIENT_FAILED, got $(if ($err) { $err.Data['BwOutcome'] + '/' + $err.Data['BwCode'] }): $(if ($err) { $err.Message })"
            Assert-OldInstall $fixture
            Assert (-not (Test-Path -LiteralPath "$cursor.bak")) 'Client .bak left behind after rollback'
        } finally {
            Set-ItemProperty -LiteralPath $cursor -Name IsReadOnly -Value $false -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $cursor, "$cursor.bak" -Force -ErrorAction SilentlyContinue
        }
    }
    Test 'IC-LAY-04 PruneOldServers runs after client wiring and keeps copies still referenced by another client' {
        $fixture = New-SetupFixture
        # Place the fixture root under a directory named rvt-mcp so its paths
        # match the real %LOCALAPPDATA%\Bimwright\rvt-mcp\server\<ver>\ shape.
        $rvtRoot = Join-Path $fixture.Root 'rvt-mcp'
        New-Item -ItemType Directory -Path $rvtRoot -Force | Out-Null
        foreach ($sub in 'server', 'addins', 'machine') { Move-Item -LiteralPath (Join-Path $fixture.Root $sub) -Destination (Join-Path $rvtRoot $sub) }
        $fixture.Root = $rvtRoot
        New-Item -ItemType Directory -Path "$sandboxUserProfile\.cursor", "$sandboxAppData\Devin" -Force | Out-Null
        $old061 = Join-Path $fixture.Root 'server\0.6.1\rvt-mcp.exe'
        $old060Dir = Join-Path $fixture.Root 'server\0.6.0'
        New-Item -ItemType Directory -Path $old060Dir -Force | Out-Null
        $old060 = Join-Path $old060Dir 'rvt-mcp.exe'
        Set-Content -LiteralPath $old060 'old-server-060'
        $cursor = "$sandboxUserProfile\.cursor\mcp.json"
        $devin = "$sandboxAppData\Devin\mcp_config.json"
        Set-Content -LiteralPath $cursor ('{ "mcpServers": { "rvt-mcp": { "command": "' + $old061.Replace('\', '\\') + '" } } }')
        Set-Content -LiteralPath $devin ('{ "mcpServers": { "rvt-mcp": { "command": "' + $old060.Replace('\', '\\') + '" } } }')
        try {
            # Repoint cursor (0.6.1 -> current), leave devin pointing at 0.6.0:
            # 0.6.1 should now be pruned (no longer referenced), 0.6.0 kept (still referenced by devin).
            Invoke-FixtureSetup $fixture -Client 'cursor' -PruneOldServers 3>&1 6>&1 | Out-Null
            Assert (-not (Test-Path -LiteralPath (Split-Path -Parent $old061))) '0.6.1 was not pruned after cursor repointed'
            Assert (Test-Path -LiteralPath $old060) '0.6.0 was pruned while devin still referenced it'
            Assert (@($script:bwResult.server.old_copies | Where-Object { @($_.referenced_by) -contains 'devin' }).Count -eq 1) '0.6.0 not reported with referenced_by devin'
        } finally {
            Remove-Item -LiteralPath $cursor, "$cursor.bak", $devin, "$devin.bak" -Force -ErrorAction SilentlyContinue
        }
    }
    Test 'IC-YRS-02 -Years changes only those years, warns about the others, and -Inspect and -WhatIf say the same' {
        $fixture = New-SetupFixture
        foreach ($mode in @{ Inspect = $true }, @{ WhatIf = $true }, @{}) {
            Invoke-FixtureSetup $fixture -Years @(2026) @mode 3>&1 6>&1 | Out-Null
            $actions = @($script:bwResult.plugins | ForEach-Object { '{0} {1}' -f $_.year, $_.action }) -join ', '
            Assert ($actions -eq '2026 updated, 2027 unchanged') "$($mode.Keys): $actions"
            $warning = @($script:bwResult.warnings | Where-Object { $_.code -eq 'MANAGED_YEAR_KEPT' })
            Assert ($warning.Count -eq 1 -and $warning[0].message -match '2027' -and $warning[0].message -match '0\.6\.3') "$($mode.Keys): $($warning | ConvertTo-Json -Compress)"
        }
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/addins/2026/RvtMcp/RvtMcp.Plugin.dll" -Raw).Trim() -eq 'new-plugin-2026') 'Selected 2026 not updated'
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/addins/2027/RvtMcp/RvtMcp.Plugin.dll" -Raw).Trim() -eq 'old-plugin-2027') 'Unselected 2027 changed'
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/addins/2027/RvtMcp.R27.addin" -Raw).Contains('old-addin-2027')) 'Unselected 2027 manifest changed'
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/server/current/rvt-mcp.exe" -Raw).Trim() -eq 'new-server') 'Server not updated'
    }
    Test 'IC-YRS-02 A kept year that already matches the package gets no warning' {
        $fixture = New-SetupFixture
        function Get-RvtAddinVersion([int]$Year) { '0.6.3+abc' }
        $fixture.Manifest | Add-Member -NotePropertyName commit -NotePropertyValue 'abc'
        Invoke-FixtureSetup $fixture -Years @(2026) -Inspect | Out-Null
        Assert (@($script:bwResult.plugins | Where-Object { $_.year -eq 2027 -and $_.action -eq 'unchanged' }).Count -eq 1) '2027 not kept'
        Assert (@($script:bwResult.warnings | Where-Object { $_.code -eq 'MANAGED_YEAR_KEPT' }).Count -eq 0) 'Warned about a matching add-in'
    }
    Test 'IC-YRS-02 IC-LAY-03 A year whose add-in uses the old data folder is updated with the move' {
        Clear-ProductRoots
        $fixture = New-SetupFixture
        $null = New-LegacyRootFixture
        try {
            Invoke-FixtureSetup $fixture -Years @(2026) 3>&1 6>&1 | Out-Null
            Assert ((Get-Content -LiteralPath "$($fixture.Root)/addins/2027/RvtMcp/RvtMcp.Plugin.dll" -Raw).Trim() -eq 'new-plugin-2027') '2027 was left on the old data folder'
        } finally { Clear-ProductRoots }
    }
    Test 'IC-YRS-02 Without -Years every managed year follows the package' {
        $fixture = New-SetupFixture
        # Whether Revit 2026 and 2027 are on this PC only decides the action name.
        Invoke-FixtureSetup $fixture -Years @() 3>&1 6>&1 | Out-Null
        Assert (@($script:bwResult.plugins | Where-Object { $_.action -in 'updated', 'refreshed' }).Count -eq 2) "Plugins: $($script:bwResult.plugins | ConvertTo-Json -Compress)"
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/addins/2026/RvtMcp/RvtMcp.Plugin.dll" -Raw).Trim() -eq 'new-plugin-2026') 'Managed 2026 not updated'
        Assert ((Get-Content -LiteralPath "$($fixture.Root)/addins/2027/RvtMcp/RvtMcp.Plugin.dll" -Raw).Trim() -eq 'new-plugin-2027') 'Managed 2027 not updated'
    }
    Test 'IC-CLI-07 install.ps1 -Uninstall -Client removes Codex TOML entry without CLI and cuts Claude JSON on failing CLI' {
        $fixture = New-SetupFixture
        $codexDir = $env:CODEX_HOME
        New-Item -ItemType Directory -Path $codexDir -Force | Out-Null
        $toml = Join-Path $codexDir 'config.toml'
        $exeEsc = ("$($fixture.Root)\server\current\rvt-mcp.exe").Replace('\', '\\')
        [IO.File]::WriteAllText($toml, "model = `"x`"`n`n[mcp_servers.rvt-mcp]`ncommand = `"$exeEsc`"`n[mcp_servers.rvt-mcp.env]`nA = `"1`"`n`n# keep`n[mcp_servers.other]`ncommand = `"keep`"`n", (New-Object Text.UTF8Encoding($false)))
        $claudeJson = "$sandboxUserProfile\.claude.json"
        [IO.File]::WriteAllText($claudeJson, ('{ "mcpServers": { "other": { "command": "keep" }, "rvt-mcp": { "command": "' + $exeEsc + '" } } }'), (New-Object Text.UTF8Encoding($false)))
        $fixture | Add-Member -NotePropertyName FakeCli -NotePropertyValue $true
        try {
            Invoke-FixtureSetup $fixture -Uninstall -Client 'codex,claude' | Out-Null
            $tomlText = [IO.File]::ReadAllText($toml)
            Assert ($tomlText -notmatch 'mcp_servers\.rvt-mcp') "Codex entry survived: $tomlText"
            Assert ($tomlText -match '\[mcp_servers\.other\]' -and $tomlText -match '# keep') "Other TOML content lost: $tomlText"
            $cj = [IO.File]::ReadAllText($claudeJson) | ConvertFrom-Json
            Assert (-not $cj.mcpServers.PSObject.Properties['rvt-mcp'] -and $cj.mcpServers.other.command -eq 'keep') 'Claude entry not cut from file when fake CLI did not edit disk'
            Assert ($script:lastOutcome -eq 'ok') "Expected ok, got $script:lastOutcome"
        } finally {
            Remove-Item -LiteralPath $toml, "$toml.bak", $claudeJson, "$claudeJson.bak" -Force -ErrorAction SilentlyContinue
        }
    }
    Test 'IC-CLI-03 Client write failure with an existing .bak preserves it and removes the extra .bak.* on rollback' {
        $fixture = New-SetupFixture
        Remove-Item -LiteralPath "$sandboxUserProfile\.cursor" -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Path "$sandboxUserProfile\.cursor" -Force | Out-Null
        $cursor = "$sandboxUserProfile\.cursor\mcp.json"
        $origBak = "$cursor.bak"
        Set-Content -LiteralPath $cursor -Value '{ "mcpServers": {} }'
        Set-Content -LiteralPath $origBak -Value '{"keep":"existing-bak"}'
        $origBakHash = (Get-FileHash -LiteralPath $origBak -Algorithm SHA256).Hash
        Set-ItemProperty -LiteralPath $cursor -Name IsReadOnly -Value $true
        try {
            $err = $null
            try { Invoke-FixtureSetup $fixture -Client 'cursor' | Out-Null } catch { $err = $_.Exception }
            Assert ($err -and $err.Data['BwOutcome'] -eq 'failed_rolled_back' -and $err.Data['BwCode'] -eq 'CLIENT_FAILED') "Expected failed_rolled_back/CLIENT_FAILED, got $(if ($err) { $err.Data['BwOutcome'] + '/' + $err.Data['BwCode'] }): $(if ($err) { $err.Message })"
            Assert-OldInstall $fixture
            Assert ((Get-FileHash -LiteralPath $origBak -Algorithm SHA256).Hash -eq $origBakHash) 'Existing .bak changed on rollback'
            $extras = @(Get-ChildItem -LiteralPath "$sandboxUserProfile\.cursor" -File -Force | Where-Object { $_.Name -ne 'mcp.json.bak' -and $_.Name -like 'mcp.json.bak.*' })
            Assert ($extras.Count -eq 0) "Extra backup left behind after rollback: $($extras.Name -join ', ')"
        } finally {
            Set-ItemProperty -LiteralPath $cursor -Name IsReadOnly -Value $false -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath "$sandboxUserProfile\.cursor" -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    Test 'Get-RvtProcessImagePath falls back to Process.Path when the native lookup cannot be built' {
        $dir = Join-Path $testRoot ('addtype-' + [guid]::NewGuid().ToString('N'))
        $proc = Start-ServerStub $dir
        try {
            $exe = Join-Path $dir 'rvt-mcp.exe'
            $otherExe = Join-Path $dir 'other\rvt-mcp.exe'
            # Run in a fresh child shell so the native lookup is not already
            # built and its builder is actually reached.
            $shell = (Get-Process -Id $PID).Path
            $scriptPath = (Resolve-Path $installer).Path
            $contractPath = Join-Path (Split-Path $scriptPath) 'install-contract.ps1'
            $childScript = Join-Path $dir 'check-addtype-fallback.ps1'
            [IO.File]::WriteAllText($childScript, @"
`$ErrorActionPreference = 'Stop'
. '$($contractPath.Replace("'", "''"))'
`$tokens = `$null; `$errs = `$null
`$ast = [System.Management.Automation.Language.Parser]::ParseFile('$($scriptPath.Replace("'", "''"))', [ref]`$tokens, [ref]`$errs)
foreach (`$fn in `$ast.FindAll({ param(`$n) `$n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and `$n.Name -in @('Get-RvtProcessImagePath', 'Test-RvtExecutableRunning') }, `$true)) {
    . ([scriptblock]::Create(`$fn.Extent.Text))
}
`$script:buildCalls = 0
function New-BwNativePathType { `$script:buildCalls++; throw 'Blocked by policy' }
`$running = Test-RvtExecutableRunning '$($exe.Replace("'", "''"))'
`$missing = Test-RvtExecutableRunning '$($otherExe.Replace("'", "''"))'
if (-not `$running) { throw 'Expected Test-RvtExecutableRunning to return true via Process.Path fallback' }
if (`$missing) { throw 'Expected Test-RvtExecutableRunning to return false for another path' }
if (`$script:buildCalls -lt 1) { throw 'Shadowed New-BwNativePathType was not called' }
if (`$script:bwNativeType) { throw 'The native lookup unexpectedly loaded' }
"@)
            $ErrorActionPreference = 'Continue'
            $out = & $shell -NoProfile -ExecutionPolicy Bypass -File $childScript 2>&1 | Out-String
            $code = $LASTEXITCODE
            $ErrorActionPreference = 'Stop'
            Assert ($code -eq 0) "Child fallback check failed (exit $code): $out"
        } finally {
            Stop-ServerStubs
        }
    }
    Test 'IC-PAR-04 Windows PowerShell 5.1 install succeeds when PSModulePath shadows Microsoft.PowerShell.Archive with PowerShell 7' {
        $ps51 = (Get-Command powershell.exe -ErrorAction SilentlyContinue).Source
        Assert ($null -ne $ps51) 'Windows PowerShell 5.1 (powershell.exe) not found'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $caseRoot = Join-Path $testRoot ('ic-par-04-' + [guid]::NewGuid().ToString('N'))
        $setupDir = Join-Path $caseRoot 'setup'
        $boxAppData = Join-Path $caseRoot 'profile\appdata'
        $boxLocalAppData = Join-Path $caseRoot 'profile\localappdata'
        $boxUserProfile = Join-Path $caseRoot 'profile\userprofile'
        $resultFile = Join-Path $caseRoot 'result.json'
        New-Item -ItemType Directory -Path "$setupDir\plugins", "$setupDir\server", $boxAppData, $boxLocalAppData, "$boxUserProfile\AppData\Local" -Force | Out-Null

        $repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        foreach ($name in 'install.ps1', 'install-contract.ps1', 'uninstall.ps1', 'uninstall-all.ps1') {
            Copy-Item -LiteralPath (Join-Path $repoRoot "scripts/$name") -Destination (Join-Path $setupDir $name) -Force
        }
        Copy-Item -LiteralPath (Join-Path $repoRoot 'AGENTS.md') -Destination (Join-Path $setupDir 'AGENTS.md') -Force
        Copy-Item -LiteralPath $stubExe -Destination (Join-Path $setupDir 'server\rvt-mcp.exe') -Force

        $year = 2025
        $yy = '25'
        $zipStage = Join-Path $caseRoot 'zip-stage'
        New-Item -ItemType Directory -Path $zipStage -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $zipStage "RvtMcp.R$yy.addin"), (New-AddinXml $year "ic-par-04-$year"))
        [IO.File]::WriteAllText((Join-Path $zipStage 'RvtMcp.Plugin.dll'), 'ic-par-04-plugin')
        $zipPath = Join-Path $setupDir "plugins\RvtMcp.Plugin.R$yy.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($zipStage, $zipPath)

        $prefix = [IO.Path]::GetFullPath($setupDir).TrimEnd('\') + '\'
        $manifestFiles = @(Get-ChildItem -LiteralPath $setupDir -Recurse -File | Sort-Object FullName | ForEach-Object {
            [ordered]@{ path = $_.FullName.Substring($prefix.Length).Replace('\', '/'); sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(); bytes = $_.Length }
        })
        $manifestObj = [ordered]@{
            name                = 'RvtMcp.Setup'
            version             = '99.0.0'
            commit              = 'fixture'
            dirty               = $false
            platform            = 'win-x64'
            packedYears         = @($year)
            supportedYears      = @($year)
            supportedRevitYears = @($year)
            server              = [ordered]@{ command = 'server/rvt-mcp.exe'; selfContained = $true; requiresDotnet = $false }
            plugins             = @([ordered]@{ year = $year; path = "plugins/RvtMcp.Plugin.R$yy.zip"; sha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant(); bytes = (Get-Item -LiteralPath $zipPath).Length })
            files               = $manifestFiles
        }
        [IO.File]::WriteAllText((Join-Path $setupDir 'manifest.json'), ($manifestObj | ConvertTo-Json -Depth 10))

        # Prefer the real PowerShell 7 Modules folder when installed; otherwise
        # place a synthetic shadow module first on PSModulePath that throws the
        # same 3-arg ExtractToDirectory error PS 5.1 hits under PS 7's module.
        $ps7Modules = 'C:\Program Files\PowerShell\7\Modules'
        if (Test-Path -LiteralPath (Join-Path $ps7Modules 'Microsoft.PowerShell.Archive\Microsoft.PowerShell.Archive.psm1') -PathType Leaf) {
            $shadowDir = $ps7Modules
        } else {
            $shadowDir = Join-Path $caseRoot 'shadow-modules'
            $modDir = Join-Path $shadowDir 'Microsoft.PowerShell.Archive'
            New-Item -ItemType Directory -Path $modDir -Force | Out-Null
            Set-Content -LiteralPath (Join-Path $modDir 'Microsoft.PowerShell.Archive.psd1') -Value "@{ ModuleVersion = '9.9.9'; RootModule = 'Microsoft.PowerShell.Archive.psm1'; FunctionsToExport = @('Expand-Archive') }"
            Set-Content -LiteralPath (Join-Path $modDir 'Microsoft.PowerShell.Archive.psm1') -Value 'function Expand-Archive { throw ''Cannot find an overload for "ExtractToDirectory" and the argument count: "3".'' }'
        }
        $winPsModules = Join-Path $env:WINDIR 'system32\WindowsPowerShell\v1.0\Modules'
        # Spawn powershell.exe via ProcessStartInfo (not pwsh's `&` operator,
        # which strips PS7's $PSHOME\Modules before launching powershell.exe).
        # Non-PowerShell parents (Node, Python, Git Bash, AI agents) pass the
        # inherited PSModulePath verbatim through CreateProcess.
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $ps51
        $installScript = Join-Path $setupDir 'install.ps1'
        $psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$installScript`" -Years `"$year`" -ResultPath `"$resultFile`""
        $psi.UseShellExecute = $false
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $psi.EnvironmentVariables['PSModulePath'] = "$shadowDir;$winPsModules"
        $psi.EnvironmentVariables['APPDATA'] = $boxAppData
        $psi.EnvironmentVariables['LOCALAPPDATA'] = $boxLocalAppData
        $psi.EnvironmentVariables['USERPROFILE'] = $boxUserProfile
        $proc = [System.Diagnostics.Process]::Start($psi)
        $stdout = $proc.StandardOutput.ReadToEnd()
        $stderr = $proc.StandardError.ReadToEnd()
        $proc.WaitForExit()
        $code = $proc.ExitCode
        $out = "$stdout`n$stderr"
        Assert ($code -eq 0) "PS 5.1 install with shadowed PSModulePath failed (exit $code): $out"
        Assert (Test-Path -LiteralPath $resultFile -PathType Leaf) 'Missing install result JSON'
        $res = Get-Content -LiteralPath $resultFile -Raw | ConvertFrom-Json
        Assert ($res.outcome -eq 'ok') "Expected outcome ok, got $($res.outcome)"
        $installedDll = Join-Path $boxAppData "Autodesk\Revit\Addins\$year\RvtMcp\RvtMcp.Plugin.dll"
        $installedAddin = Join-Path $boxAppData "Autodesk\Revit\Addins\$year\RvtMcp.R$yy.addin"
        Assert ((Test-Path -LiteralPath $installedDll -PathType Leaf) -and (Get-Content -LiteralPath $installedDll -Raw).Trim() -eq 'ic-par-04-plugin') 'Plugin DLL not extracted'
        Assert (Test-Path -LiteralPath $installedAddin -PathType Leaf) 'Addin manifest not installed'
    }
} finally {
    Stop-ServerStubs
    $env:USERPROFILE = $savedUserProfile
    $env:APPDATA = $savedAppData
    $env:LOCALAPPDATA = $savedLocalAppData
    $env:CODEX_HOME = $savedCodexHome
    $report = [ordered]@{powershell=$PSVersionTable.PSVersion.ToString();installerSha256=(Get-FileHash $installer -Algorithm SHA256).Hash;results=@($results.ToArray())}
    if ($ResultPath) { $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $ResultPath -Encoding UTF8 }
    # Only remove the uniquely created test directory under the resolved temp root.
    $resolved = [IO.Path]::GetFullPath($testRoot)
    $tempRoot = [IO.Path]::GetFullPath($TestRootParent).TrimEnd('\') + '\'
    if (-not $resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test cleanup path' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
if (@($results | Where-Object { -not $_.passed }).Count) { throw 'Installer regression tests failed' }
