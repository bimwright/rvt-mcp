#Requires -Version 5.1
# Installer contract tests, BW-INSTALL-001 revision 1.4. This file is identical
# in rvt-mcp, dwg-mcp, nwd-mcp and ipt-mcp; product values and the setup
# fixture live in InstallerContract.Product.ps1.
#
# Each case runs install.ps1 / uninstall-all.ps1 as a real child process from
# a synthetic setup root, with USERPROFILE, APPDATA, LOCALAPPDATA, TEMP,
# ProgramData, CODEX_HOME and PATH pointed at a throwaway folder whose name
# has non-ASCII characters. No real installation, client config or host app
# is touched. No Pester dependency.
[CmdletBinding()]
param([string]$ResultPath, [string]$TestRootParent = [IO.Path]::GetTempPath(), [string]$NamePattern = '.*')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'InstallerContract.Product.ps1')

$shell = (Get-Process -Id $PID).Path
$testRoot = Join-Path $TestRootParent ('bw-installer-contract-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$results = New-Object System.Collections.Generic.List[object]
$savedEnv = @{}
foreach ($name in 'USERPROFILE', 'APPDATA', 'LOCALAPPDATA', 'TEMP', 'TMP', 'ProgramData', 'CODEX_HOME', 'PATH') { $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name) }

if (@(Get-Process -Name $Product.HostProcess -ErrorAction SilentlyContinue).Count) {
    throw "$($Product.HostProcess) is running on this machine. Close it before running the installer contract tests."
}

# Stub servers: exit 0 (healthy) or 1 (blocked by policy) whatever the arguments.
function New-StubExe([string]$Path, [int]$ExitCode) {
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $source = $Path + '.cs'
    [IO.File]::WriteAllText($source, "class P { static int Main(string[] a) { return $ExitCode; } }")
    & $csc /nologo /target:exe "/out:$Path" $source | Out-Null
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $Path)) { throw "Could not build the stub server with $csc" }
}
$stubOk = Join-Path $testRoot 'stub-ok.exe'
$stubFail = Join-Path $testRoot 'stub-fail.exe'
New-StubExe $stubOk 0
New-StubExe $stubFail 1

function Assert($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Assert-SameTree([string]$Before, [string]$Message) {
    $after = Get-Tree
    if ($after -ceq $Before) { return }
    $diff = @(Compare-Object @($Before -split "`n") @($after -split "`n") | Select-Object -First 8 | ForEach-Object { $_.SideIndicator + ' ' + $_.InputObject })
    throw ($Message + ":`n" + ($diff -join "`n"))
}
function Test([string]$Name, [scriptblock]$Body) {
    if ($Name -notmatch $NamePattern) { return }
    try { & $Body; $results.Add([pscustomobject]@{ name = $Name; passed = $true }); Write-Host "PASS $Name" }
    catch { $results.Add([pscustomobject]@{ name = $Name; passed = $false; error = $_.Exception.Message; stack = $_.ScriptStackTrace }); Write-Host "FAIL $Name : $_" }
    finally { Restore-Env }
}

function Restore-Env { foreach ($name in $savedEnv.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnv[$name]) } }

# A fresh case: sandbox profile under a non-ASCII folder name, and a setup root.
function New-Case([string]$ServerStub = $stubOk) {
    $script:case = Join-Path $testRoot ([guid]::NewGuid().ToString('N') + '\Ng' + [char]0x01B0 + [char]0x1EDD + 'i d' + [char]0x00F9 + 'ng')
    $script:profileRoot = Join-Path $script:case 'profile'
    $script:setup = Join-Path $script:case 'setup'
    $env:USERPROFILE = Join-Path $script:profileRoot 'user'
    $env:APPDATA = Join-Path $script:profileRoot 'roaming'
    $env:LOCALAPPDATA = Join-Path $script:profileRoot 'local'
    $env:TEMP = Join-Path $script:profileRoot 'temp'; $env:TMP = $env:TEMP
    $env:ProgramData = Join-Path $script:profileRoot 'programdata'
    $env:CODEX_HOME = Join-Path $env:USERPROFILE '.codex'
    # No client CLI (claude, codex, grok, dotnet) can be found and run for real.
    $env:PATH = (Join-Path $env:WINDIR 'System32') + ';' + $env:WINDIR
    foreach ($dir in $env:USERPROFILE, $env:APPDATA, $env:LOCALAPPDATA, $env:TEMP, $env:ProgramData) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    New-ProductSetup $script:setup $ServerStub
    $script:serverExe = Join-Path $env:LOCALAPPDATA ("Bimwright\{0}\server\current\{1}" -f $Product.Id, $Product.ServerExe)
    $script:dataRoot = Join-Path $env:LOCALAPPDATA ("Bimwright\{0}" -f $Product.Id)
    $script:cursor = Join-Path $env:USERPROFILE '.cursor\mcp.json'
}

# Run a setup script as a child process; return exit code, parsed result and raw text.
function Invoke-Setup([string]$Script, [string[]]$Arguments, [switch]$NoResultPath) {
    # Windows PowerShell 5.1 turns a child's stderr line into a terminating error under Stop.
    $ErrorActionPreference = 'Continue'
    $resultFile = Join-Path $script:case ('result-' + [guid]::NewGuid().ToString('N') + '.json')
    $all = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $script:setup $Script)) + $Arguments
    if (-not $NoResultPath) { $all += @('-ResultPath', $resultFile) }
    $output = & $shell @all 2>&1 | Out-String
    $code = $LASTEXITCODE
    $raw = if ([IO.File]::Exists($resultFile)) { [IO.File]::ReadAllText($resultFile) } else { $null }
    return [pscustomobject]@{ Code = $code; Raw = $raw; Result = $(if ($raw) { $raw | ConvertFrom-Json } else { $null }); Output = $output }
}

# Run a setup script through -Command after defining $Prelude, so a function
# can stand in for a cmdlet (functions win over cmdlets) and inject a failure.
function Invoke-SetupWithPrelude([string]$Script, [string]$Prelude, [string[]]$Arguments) {
    $ErrorActionPreference = 'Continue'
    $resultFile = Join-Path $script:case ('result-' + [guid]::NewGuid().ToString('N') + '.json')
    # Parameter names stay bare; values are quoted.
    $quoted = @($Arguments | ForEach-Object { if ($_ -match '^-[A-Za-z]+$') { $_ } else { "'" + $_.Replace("'", "''") + "'" } }) -join ' '
    $command = "$Prelude; & '$((Join-Path $script:setup $Script).Replace("'", "''"))' $quoted -ResultPath '$($resultFile.Replace("'", "''"))'; exit `$LASTEXITCODE"
    $output = & $shell -NoProfile -ExecutionPolicy Bypass -Command $command 2>&1 | Out-String
    $code = $LASTEXITCODE
    $raw = if ([IO.File]::Exists($resultFile)) { [IO.File]::ReadAllText($resultFile) } else { $null }
    return [pscustomobject]@{ Code = $code; Raw = $raw; Result = $(if ($raw) { $raw | ConvertFrom-Json } else { $null }); Output = $output }
}

# A process with the host's name, for host-running cases.
function Start-FakeHost {
    $fakeHost = Join-Path $script:case ($Product.HostProcess + '.exe')
    Copy-Item -LiteralPath (Join-Path $env:WINDIR 'System32\PING.EXE') -Destination $fakeHost
    return Start-Process -FilePath $fakeHost -ArgumentList '-n', '120', '127.0.0.1' -WindowStyle Hidden -PassThru
}
function Stop-FakeHost($Process) { Stop-Process -Id $Process.Id -Force -ErrorAction SilentlyContinue; $Process.WaitForExit(5000) | Out-Null }

# A client CLI on the sandbox PATH that fails every command.
function Add-FailingCli([string]$Name) {
    $bin = Join-Path $script:case 'bin'
    New-Item -ItemType Directory -Path $bin -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $bin "$Name.cmd"), "@echo $Name fixture failure 1>&2`r`n@exit /b 1`r`n")
    $env:PATH = $bin + ';' + $env:PATH
}

function Get-ClientResult($Run, [string]$Id) { return @($Run.Result.clients | Where-Object { $_.id -eq $Id }) | Select-Object -First 1 }

# Every file under the sandbox profile with its hash: equal trees mean nothing
# changed. Windows and PowerShell keep their own caches in TEMP, ProgramData,
# AppData\...\Microsoft and the profile's AppData (StartupProfileData,
# cversions.db); an installer never writes there, so those are left out.
$treeNoise = '^(temp|programdata)(\\|$)|^user\\AppData(\\|$)|^(local|roaming)\\Microsoft(\\|$)'
function Get-Tree {
    if (-not (Test-Path -LiteralPath $script:profileRoot)) { return '' }
    $prefix = $script:profileRoot.TrimEnd('\') + '\'
    return (@(Get-ChildItem -LiteralPath $script:profileRoot -Recurse -Force | Sort-Object FullName | ForEach-Object {
        $relative = $_.FullName.Substring($prefix.Length)
        if ($relative -notmatch $treeNoise) {
            $relative + '|' + $(if ($_.PSIsContainer) { 'dir' } else { (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash })
        }
    }) -join "`n")
}

function Write-Text([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding($false)))
}

function Assert-Outcome($Run, [int]$Code, [string]$Outcome) {
    Assert ($Run.Code -eq $Code) ("Expected exit {0}, got {1}. Output:`n{2}" -f $Code, $Run.Code, $Run.Output)
    Assert ($null -ne $Run.Result) "No result file. Output:`n$($Run.Output)"
    Assert ($Run.Result.schema -eq 'bimwright.install/v1') "Wrong schema: $($Run.Result.schema)"
    Assert ($Run.Result.outcome -eq $Outcome -and $Run.Result.exit_code -eq $Code) "Expected outcome $Outcome/$Code, got $($Run.Result.outcome)/$($Run.Result.exit_code)"
    Assert ($Run.Raw -notmatch '[^\x00-\x7F]') 'Result file has non-ASCII characters (IC-OUT-03)'
}

function Has-NextStep($Run, [string]$Code) { return @($Run.Result.next_steps | Where-Object { $_.code -eq $Code }).Count -gt 0 }
function Has-Warning($Run, [string]$Code) { return @($Run.Result.warnings | Where-Object { $_.code -eq $Code }).Count -gt 0 }
function Get-OldCopy($Run, [string]$Dir) {
    $norm = [IO.Path]::GetFullPath($Dir).TrimEnd('\')
    return @($Run.Result.server.old_copies | Where-Object {
        $_.path -and [string]::Equals([IO.Path]::GetFullPath([string]$_.path).TrimEnd('\'), $norm, [StringComparison]::OrdinalIgnoreCase)
    }) | Select-Object -First 1
}
function New-OldServerCopy([string]$Version = '0.5.0') {
    $dir = Join-Path $script:dataRoot ("server\$Version")
    $exe = Join-Path $dir $Product.ServerExe
    Write-Text $exe 'old server'
    return [pscustomobject]@{ Dir = $dir; Exe = $exe }
}
function Invoke-ChildScript([string]$Code, [string[]]$Arguments = @()) {
    $ErrorActionPreference = 'Continue'
    $file = Join-Path $script:case ('child-' + [guid]::NewGuid().ToString('N') + '.ps1')
    [IO.File]::WriteAllText($file, $Code, (New-Object Text.UTF8Encoding($true)))
    $all = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $file) + $Arguments
    $output = & $shell @all 2>&1 | Out-String
    return [pscustomobject]@{ Code = $LASTEXITCODE; Output = $output }
}

$year = $Product.PackedYears[0]
try {
    Test 'IC-INS-01 Inspect changes nothing and reports the plan' {
        New-Case; New-Item -ItemType Directory -Path (Split-Path -Parent $script:cursor) -Force | Out-Null
        $before = Get-Tree
        $run = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $run 0 'ok'
        Assert-SameTree $before 'Inspect changed the profile'
        Assert ($run.Result.mode -eq 'inspect' -and $run.Result.product -eq $Product.Id) 'Wrong mode/product'
        Assert ($run.Result.mcp_entry.command -eq $script:serverExe) "mcp_entry is $($run.Result.mcp_entry.command), expected $script:serverExe (IC-OUT-03 round trip)"
        Assert (@($run.Result.plugins | Where-Object { $_.year -eq $year -and $_.action -eq 'installed' }).Count -eq 1) 'Plan lacks the plug-in'
        Assert (@($run.Result.clients | Where-Object { $_.id -eq 'cursor' -and $_.detected -and -not $_.has_entry }).Count -eq 1) 'Detected client missing'
        Assert (Has-NextStep $run 'CONFIGURE_CLIENT') 'No CONFIGURE_CLIENT step'
        foreach ($field in 'package', 'host', 'installed_before', 'server', 'data', 'legacy_roots', 'warnings', 'errors') {
            Assert ($run.Result.PSObject.Properties.Name -contains $field) "Missing field $field (IC-OUT-05)"
        }
    }
    Test 'IC-OUT-01 WhatIf changes nothing' {
        New-Case; $before = Get-Tree
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year", '-WhatIf')
        Assert-Outcome $run 0 'ok'
        Assert ($run.Result.dry_run -eq $true) 'dry_run not set'
        Assert-SameTree $before 'WhatIf changed the profile'
    }
    Test 'IC-PAR-02 A parameter binding error exits 1 without a result file' {
        New-Case
        $run = Invoke-Setup 'install.ps1' @('-NoSuchParameter', 'x')
        Assert ($run.Code -eq 1 -and $null -eq $run.Raw) "Expected exit 1 and no result file, got $($run.Code)"
    }
    Test 'IC-CLI-01 Fresh install without -Client changes no client config' {
        New-Case; Write-Text $script:cursor '{ "mcpServers": { "other": { "command": "keep" } } }'
        $cursorBefore = (Get-FileHash -LiteralPath $script:cursor).Hash
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year")
        Assert-Outcome $run 0 'ok'
        Assert (Test-Path -LiteralPath $script:serverExe) 'Server not at server\current'
        Assert (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $script:serverExe) 'manifest.json')) 'No install receipt (IC-PKG-06)'
        Assert (Test-Path -LiteralPath (Get-ProductPluginPath $year)) 'Plug-in not installed'
        Assert ($run.Result.server.smoke_test -eq 'pass') 'Smoke test not reported'
        Assert ((Get-FileHash -LiteralPath $script:cursor).Hash -eq $cursorBefore) 'Client config changed without -Client'
        Assert (-not (Test-Path -LiteralPath ($script:cursor + '.bak'))) 'Client backup written without -Client'
        Assert ((Has-NextStep $run 'CONFIGURE_CLIENT') -and (Has-NextStep $run 'RUN_HEALTH_CHECK')) 'Missing next steps (IC-OUT-06)'
    }
    Test 'IC-PKG-07 A package marked as downloaded from the internet installs and repairs a plug-in and server without that mark' {
        # Explorer puts the mark of a downloaded ZIP on every file it extracts;
        # .NET Framework hosts then refuse to load the plug-in (0x80131515).
        New-Case
        $mark = "[ZoneTransfer]`r`nZoneId=3"
        Get-ChildItem -LiteralPath $script:setup -Recurse -File | ForEach-Object { Set-Content -LiteralPath $_.FullName -Stream Zone.Identifier -Value $mark }
        # PowerShell 7 cannot read or set the mark on a path of 260 characters or
        # more, so do that in a short folder; a move keeps the mark.
        $short = Join-Path $testRoot 'mark'; $null = New-Item -ItemType Directory -Path $short -Force
        $installed = @(@($env:APPDATA, (Join-Path $short 'p')), @((Split-Path -Parent $script:serverExe), (Join-Path $short 's')))
        foreach ($step in 'Install', 'Repair') {
            Assert-Outcome (Invoke-Setup 'install.ps1' @('-Years', "$year")) 0 'ok'
            Assert (@(Get-ChildItem -LiteralPath (Get-ProductPluginPath $year) -Recurse -File).Count -gt 0 -and (Test-Path -LiteralPath $script:serverExe)) "${step}: nothing installed"
            foreach ($pair in $installed) { [IO.Directory]::Move($pair[0], $pair[1]) }
            $files = @(Get-ChildItem -LiteralPath $short -Recurse -File)
            $marked = @($files | Where-Object { Get-Item -LiteralPath $_.FullName -Stream Zone.Identifier -ErrorAction SilentlyContinue } | ForEach-Object { $_.Name } | Sort-Object -Unique)
            Assert ($marked.Count -eq 0) "${step}: still marked: $($marked -join ', ')"
            # What an older installer left behind, for the repair step.
            $files | ForEach-Object { Set-Content -LiteralPath $_.FullName -Stream Zone.Identifier -Value $mark }
            foreach ($pair in $installed) { [IO.Directory]::Move($pair[1], $pair[0]) }
        }
    }
    Test 'IC-PAR-01 IC-CLI-03 A -Client list passed through -File configures exactly those clients' {
        New-Case; Write-Text $script:cursor '{ "mcpServers": { "other": { "command": "keep" } } }'
        $cline = Join-Path $env:APPDATA 'Code\User\globalStorage\saoudrizwan.claude-dev\settings\cline_mcp_settings.json'
        Write-Text $cline '{ "mcpServers": {} }'
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year", '-Client', 'cursor,cline')
        Assert-Outcome $run 0 'ok'
        $cursorConfig = [IO.File]::ReadAllText($script:cursor) | ConvertFrom-Json
        Assert ($cursorConfig.mcpServers.other.command -eq 'keep') 'Other cursor entry lost'
        Assert ($cursorConfig.mcpServers.($Product.Id).command -eq $script:serverExe) 'Cursor not configured'
        Assert ((([IO.File]::ReadAllText($cline)) | ConvertFrom-Json).mcpServers.($Product.Id).command -eq $script:serverExe) 'Cline not configured'
        Assert (@($run.Result.clients | Where-Object { $_.action -eq 'added' }).Count -eq 2) 'Client results not reported'
    }
    Test 'IC-CLI-02 -Client all skips a detected CLI client that is not usable instead of failing' {
        New-Case; New-Item -ItemType Directory -Path (Join-Path $env:USERPROFILE '.grok') -Force | Out-Null
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year", '-Client', 'all')
        Assert-Outcome $run 0 'ok'
        Assert (@($run.Result.clients | Where-Object { $_.id -eq 'grok' -and $_.action -eq 'skipped' }).Count -eq 1) 'grok not reported as skipped'
    }
    Test 'IC-CLI-06 Claude Desktop is refused with exit 2 and nothing changes' {
        New-Case; $before = Get-Tree
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year", '-Client', 'claude-desktop')
        Assert-Outcome $run 2 'invalid_arguments'
        Assert-SameTree $before 'Profile changed'
    }
    Test 'IC-HST-01 A running host blocks the install with exit 10' {
        New-Case; $before = Get-Tree
        $process = Start-FakeHost
        try {
            $run = Invoke-Setup 'install.ps1' @('-Years', "$year")
            Assert-Outcome $run 10 'host_running'
            Assert (Has-NextStep $run 'CLOSE_HOST') 'No CLOSE_HOST step'
            Assert-SameTree $before 'Profile changed while the host ran'
        } finally { Stop-FakeHost $process }
    }
    Test 'IC-PKG-04 A tampered payload exits 20 and nothing changes' {
        New-Case; $before = Get-Tree
        [IO.File]::AppendAllText((Get-ProductPayloadFile $script:setup), 'tampered')
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year")
        Assert-Outcome $run 20 'package_invalid'
        Assert-SameTree $before 'Profile changed'
    }
    Test 'IC-YRS-01 A year the package does not ship exits 30' {
        New-Case; $before = Get-Tree
        $run = Invoke-Setup 'install.ps1' @('-Years', "$($Product.NotPackedYear)")
        Assert-Outcome $run 30 'no_compatible_host'
        Assert-SameTree $before 'Profile changed'
    }
    Test 'IC-OUT-04 A failed smoke test rolls back and exits 50' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        $before = Get-Tree
        New-ProductSetup $script:setup $stubFail
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year")
        Assert-Outcome $run 50 'failed_rolled_back'
        Assert-SameTree $before 'Rollback left changes behind'
    }
    Test 'IC-YRS-02 IC-YRS-03 IC-UNI-04 Update keeps data, reads the receipt and drops a year the package lacks' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        $userData = Join-Path $script:dataRoot 'user-data.txt'
        Write-Text $userData 'keep me'
        Add-ProductManagedYear $Product.ExtraManagedYear
        $run = Invoke-Setup 'install.ps1'
        Assert-Outcome $run 0 'ok'
        Assert ([IO.File]::ReadAllText($userData) -eq 'keep me') 'User data changed'
        Assert ($run.Result.installed_before.version -eq '99.0.0' -and $run.Result.installed_before.source -eq 'receipt') 'Receipt not read'
        Assert ($run.Result.server.action -eq 'updated') "Server action $($run.Result.server.action)"
        Assert (@($run.Result.plugins | Where-Object { $_.year -eq $Product.ExtraManagedYear -and $_.action -eq 'dropped' }).Count -eq 1) 'Dropped year not reported'
        Assert (@($run.Result.warnings | Where-Object { $_.code -eq 'MANAGED_YEAR_DROPPED' }).Count -eq 1) 'No MANAGED_YEAR_DROPPED warning'
        Assert (-not (Test-Path -LiteralPath (Get-ProductPluginPath $Product.ExtraManagedYear))) 'Dropped year still installed'
    }
    Test 'IC-YRS-02 IC-YRS-03 A year not named in -Years is kept with a warning, even when the package lacks it' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        Add-ProductManagedYear $Product.ExtraManagedYear
        $before = @(Get-ChildItem -LiteralPath (Get-ProductPluginPath $Product.ExtraManagedYear) -Recurse -File | Get-FileHash | ForEach-Object { $_.Hash }) -join ','
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year")
        Assert-Outcome $run 0 'ok'
        Assert (@($run.Result.plugins | Where-Object { $_.year -eq $Product.ExtraManagedYear -and $_.action -eq 'unchanged' }).Count -eq 1) 'Kept year not reported'
        Assert (Has-Warning $run 'MANAGED_YEAR_KEPT') 'No MANAGED_YEAR_KEPT warning'
        Assert ($before -and (@(Get-ChildItem -LiteralPath (Get-ProductPluginPath $Product.ExtraManagedYear) -Recurse -File | Get-FileHash | ForEach-Object { $_.Hash }) -join ',') -eq $before) 'Kept year changed'
    }
    Test 'IC-CLI-05 IC-CLI-07 Claude Desktop 19: the moved config is read and cleaned, the one left behind is ignored' {
        New-Case
        $old = (Join-Path $script:dataRoot ("server\0.5.0\{0}" -f $Product.ServerExe)).Replace('\', '\\')
        $entry = '"mcpServers": { "other": { "command": "keep" }, "' + $Product.Id + '": { "command": "' + $old + '" } }'
        $left = Join-Path $env:LOCALAPPDATA 'Packages\Claude_test\LocalCache\Roaming\Claude\claude_desktop_config.json'
        $moved = Join-Path $env:LOCALAPPDATA 'Claude-Data\claude_test\claude_desktop_config.json'
        # The note the app leaves in Claude-Data is not an installed app.
        Write-Text (Join-Path $env:LOCALAPPDATA 'Claude-Data\README.txt') 'Do not delete'
        $desktop = Get-ClientResult (Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")) 'claude-desktop'
        Assert ($null -eq $desktop) "Detected from README.txt alone: $($desktop | ConvertTo-Json -Compress)"
        Write-Text $left ('{ ' + $entry + ' }')
        # The app moved its folder but has no config there yet.
        New-Item -ItemType Directory -Path (Split-Path -Parent $moved) -Force | Out-Null
        foreach ($text in $null, '{ "preferences": { "a": 1 }, "mcpServers": {} }') {
            if ($text) { Write-Text $moved $text }
            $desktop = Get-ClientResult (Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")) 'claude-desktop'
            Assert ($desktop.detected -and $desktop.path -eq $moved -and $desktop.has_entry -eq $false) "Read the config left behind: $($desktop | ConvertTo-Json -Compress)"
        }
        # Of two app folders, the one written last is in use.
        $other = Join-Path $env:LOCALAPPDATA 'Claude-Data\another_test\claude_desktop_config.json'
        Write-Text $other ('{ ' + $entry + ' }')
        [IO.File]::SetLastWriteTimeUtc($other, [datetime]'2020-01-01')
        $desktop = Get-ClientResult (Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")) 'claude-desktop'
        Assert ($desktop.path -eq $moved -and $desktop.has_entry -eq $false) "Read the older app folder: $($desktop | ConvertTo-Json -Compress)"
        Write-Text $moved ('{ "preferences": { "a": 1 }, ' + $entry + ' }')
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year")
        Assert-Outcome $run 0 'ok'
        Assert (@($run.Result.next_steps | Where-Object { $_.code -eq 'REPOINT_CLIENT' -and $_.detail -match 'claude-desktop' }).Count -eq 1) 'The old entry in the moved config is not reported'
        Assert-Outcome (Invoke-Setup 'uninstall-all.ps1' @('-Yes')) 0 'ok'
        $config = [IO.File]::ReadAllText($moved) | ConvertFrom-Json
        Assert (-not $config.mcpServers.PSObject.Properties[$Product.Id]) 'Entry kept in the moved config'
        Assert ($config.mcpServers.other.command -eq 'keep' -and $config.preferences.a -eq 1) 'Other settings lost'
    }
    Test 'IC-CLI-05 IC-LAY-04 A client that starts an old server copy gets REPOINT_CLIENT' {
        New-Case
        $old = Join-Path $script:dataRoot ("server\0.5.0\{0}" -f $Product.ServerExe)
        Write-Text $old 'old server'
        Write-Text $script:cursor ('{ "mcpServers": { "' + $Product.Id + '": { "command": "' + $old.Replace('\', '\\') + '" } } }')
        $run = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $run 0 'ok'
        Assert (@($run.Result.clients | Where-Object { $_.id -eq 'cursor' -and $_.has_entry -and $_.points_to_current -eq $false }).Count -eq 1) 'Stale entry not reported'
        Assert (Has-NextStep $run 'REPOINT_CLIENT') 'No REPOINT_CLIENT step'
        Assert (@($run.Result.server.old_copies | Where-Object { @($_.referenced_by) -contains 'cursor' }).Count -eq 1) 'Old copy not linked to cursor'
    }
    Test 'IC-UNI-01 install.ps1 -Uninstall removes the plug-in and keeps server and client entries' {
        New-Case; New-Item -ItemType Directory -Path (Split-Path -Parent $script:cursor) -Force | Out-Null
        $null = Invoke-Setup 'install.ps1' @('-Years', "$year", '-Client', 'cursor')
        $run = Invoke-Setup 'install.ps1' @('-Uninstall')
        Assert-Outcome $run 0 'ok'
        Assert (-not (Test-Path -LiteralPath (Get-ProductPluginPath $year))) 'Plug-in still installed'
        Assert (Test-Path -LiteralPath $script:serverExe) 'Server removed'
        Assert (([IO.File]::ReadAllText($script:cursor)) -match [regex]::Escape($Product.Id)) 'Client entry removed'
    }
    Test 'IC-UNI-03 A plug-in file that cannot be removed gives exit 40 and a failed plug-in' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        $locked = Get-ChildItem -LiteralPath (Get-ProductPluginPath $year) -File | Select-Object -First 1
        $stream = [IO.File]::Open($locked.FullName, 'Open', 'Read', 'None')
        try {
            $run = Invoke-Setup 'install.ps1' @('-Uninstall')
            Assert-Outcome $run 40 'partial'
            Assert (@($run.Result.plugins | Where-Object { $_.year -eq $year -and $_.action -eq 'failed' }).Count -eq 1) 'Plug-in not reported failed'
            Assert (@($run.Result.errors | Where-Object { $_.code -eq 'REMOVE_FAILED' }).Count -ge 1) 'No REMOVE_FAILED error'
        } finally { $stream.Dispose() }
    }
    Test 'IC-PAR-03 uninstall-all without -Yes exits 2 and removes nothing' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        $before = Get-Tree
        $run = Invoke-Setup 'uninstall-all.ps1' @()
        Assert-Outcome $run 2 'invalid_arguments'
        Assert-SameTree $before 'Profile changed without -Yes'
        Assert ($run.Result.dry_run -eq $true) 'Plan is not marked dry_run'
        Assert (@($run.Result.plugins | Where-Object { $_.year -eq $year -and $_.action -eq 'removed' }).Count -eq 1) 'Plan does not list the plug-in to remove'
        Assert ($run.Result.server.path -eq $script:serverExe) 'Plan does not name the server'
        Assert (@($run.Result.errors | Where-Object { $_.code -eq 'CONFIRMATION_REQUIRED' }).Count -eq 1) 'No CONFIRMATION_REQUIRED error'
    }
    Test 'IC-UNI-02 IC-CLI-07 uninstall-all -Yes removes plug-in, server and client entries and keeps data' {
        New-Case; New-Item -ItemType Directory -Path (Split-Path -Parent $script:cursor) -Force | Out-Null
        $null = Invoke-Setup 'install.ps1' @('-Years', "$year", '-Client', 'cursor')
        $userData = Join-Path $script:dataRoot 'user-data.txt'
        Write-Text $userData 'keep me'
        $run = Invoke-Setup 'uninstall-all.ps1' @('-Yes')
        Assert-Outcome $run 0 'ok'
        Assert (-not (Test-Path -LiteralPath (Get-ProductPluginPath $year))) 'Plug-in still installed'
        Assert (-not (Test-Path -LiteralPath $script:serverExe)) 'Server still installed'
        Assert (([IO.File]::ReadAllText($script:cursor)) -notmatch [regex]::Escape('"' + $Product.Id + '"')) 'Client entry kept'
        Assert ([IO.File]::ReadAllText($userData) -eq 'keep me') 'User data removed without -Purge'
        Assert ($run.Result.data.action -eq 'kept') "data.action $($run.Result.data.action)"
    }
    Test 'IC-PAR-02 A -ResultPath inside the setup folder exits 2, writes nothing there, and a later install works' {
        New-Case; $before = Get-Tree
        $inside = Join-Path $script:setup 'plan.json'
        $run = Invoke-Setup 'install.ps1' @('-Inspect', '-ResultPath', $inside) -NoResultPath
        Assert ($run.Code -eq 2) "Expected exit 2, got $($run.Code). Output:`n$($run.Output)"
        Assert (-not (Get-ChildItem -LiteralPath $script:setup -Filter 'plan.json*' -Force)) 'A result file was written inside the setup folder'
        Assert-SameTree $before 'Profile changed'
        $next = Invoke-Setup 'install.ps1' @('-Years', "$year")
        Assert-Outcome $next 0 'ok'
    }
    Test 'IC-PAR-01 A -Years list passed through -File keeps both years' {
        New-Case; $before = Get-Tree
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year,$($Product.NotPackedYear)")
        Assert-Outcome $run 30 'no_compatible_host'
        $error30 = @($run.Result.errors | Where-Object { $_.code -eq 'YEAR_NOT_IN_PACKAGE' }) | Select-Object -First 1
        Assert ($error30 -and $error30.message -match "$($Product.NotPackedYear)" -and $error30.message -notmatch "$year$($Product.NotPackedYear)") "Years list not split: $($error30.message)"
        Assert-SameTree $before 'Profile changed'
    }
    Test 'IC-INS-04 Inspect with a year the package lacks warns like the install would' {
        New-Case
        $run = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$($Product.NotPackedYear)")
        Assert-Outcome $run 0 'ok'
        Assert (@($run.Result.warnings | Where-Object { $_.code -eq 'YEAR_NOT_IN_PACKAGE' }).Count -eq 1) 'No YEAR_NOT_IN_PACKAGE warning'
    }
    Test 'IC-OUT-02 An unexpected error still writes a result with outcome error' {
        New-Case
        $run = Invoke-SetupWithPrelude 'install.ps1' 'function Get-Process { throw ''injected failure'' }' @('-Inspect', '-Years', "$year")
        Assert-Outcome $run 1 'error'
        Assert (@($run.Result.errors | Where-Object { $_.message -match 'injected failure' }).Count -eq 1) 'Injected error not recorded'
    }
    Test 'IC-CLI-02 A named client that is not usable exits 2 and nothing changes' {
        New-Case; $before = Get-Tree
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year", '-Client', 'cursor')
        Assert-Outcome $run 2 'invalid_arguments'
        Assert (@($run.Result.errors | Where-Object { $_.code -eq 'CLIENT_UNAVAILABLE' }).Count -eq 1) 'No CLIENT_UNAVAILABLE error'
        Assert-SameTree $before 'Profile changed'
    }
    Test 'IC-CLI-05 IC-CLI-03 -Client repoints an entry for an old server copy and keeps a custom launcher' {
        New-Case
        $old = Join-Path $script:dataRoot ("server\0.5.0\{0}" -f $Product.ServerExe)
        Write-Text $old 'old server'
        Write-Text $script:cursor ('{ "mcpServers": { "other": { "command": "keep" }, "' + $Product.Id + '": { "command": "' + $old.Replace('\', '\\') + '" } } }')
        $cline = Join-Path $env:APPDATA 'Code\User\globalStorage\saoudrizwan.claude-dev\settings\cline_mcp_settings.json'
        $customText = '{ "mcpServers": { "' + $Product.Id + '": { "command": "C:\\tools\\wrapper.exe" } } }'
        Write-Text $cline $customText
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year", '-Client', 'cursor,cline')
        Assert-Outcome $run 0 'ok'
        $config = [IO.File]::ReadAllText($script:cursor) | ConvertFrom-Json
        Assert ($config.mcpServers.($Product.Id).command -eq $script:serverExe) "Cursor entry not repointed: $($config.mcpServers.($Product.Id).command)"
        Assert ($config.mcpServers.other.command -eq 'keep') 'Other cursor entry lost'
        Assert (Test-Path -LiteralPath ($script:cursor + '.bak')) 'No cursor backup (IC-CLI-03)'
        $cursorResult = Get-ClientResult $run 'cursor'
        Assert ($cursorResult.action -eq 'repointed' -and $cursorResult.points_to_current -eq $true -and $cursorResult.detected -eq $true) "Cursor result: $($cursorResult | ConvertTo-Json -Compress)"
        Assert ([IO.File]::ReadAllText($cline) -ceq $customText) 'Custom launcher entry changed'
        Assert ((Get-ClientResult $run 'cline').action -eq 'skipped') 'Custom entry not reported as skipped'
    }
    Test 'IC-LAY-02 A failed first install rolls back fully and a retry installs' {
        New-Case $stubFail; $before = Get-Tree
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year")
        Assert-Outcome $run 50 'failed_rolled_back'
        Assert-SameTree $before 'Rollback left folders behind'
        New-ProductSetup $script:setup $stubOk
        $retry = Invoke-Setup 'install.ps1' @('-Years', "$year")
        Assert-Outcome $retry 0 'ok'
    }
    Test 'IC-HST-01 A running host blocks -Uninstall and uninstall-all with exit 10 and CLOSE_HOST' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        $before = Get-Tree
        $process = Start-FakeHost
        try {
            foreach ($run in @((Invoke-Setup 'install.ps1' @('-Uninstall')), (Invoke-Setup 'uninstall-all.ps1' @('-Yes')))) {
                Assert-Outcome $run 10 'host_running'
                Assert (Has-NextStep $run 'CLOSE_HOST') "No CLOSE_HOST step in $($run.Result.mode)"
            }
            Assert-SameTree $before 'Profile changed while the host ran'
        } finally { Stop-FakeHost $process }
    }
    Test 'IC-CLI-07 uninstall-all removes a Codex entry from config.toml when the codex CLI is missing' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        $toml = Join-Path $env:CODEX_HOME 'config.toml'
        Write-Text $toml ("model = ""x""`n`n[mcp_servers.$($Product.Id)]`ncommand = ""$($script:serverExe.Replace('\', '\\'))""`n`n[mcp_servers.$($Product.Id).env]`nA = ""1""`n`n# other server`n[mcp_servers.other]`ncommand = ""keep""`n")
        $run = Invoke-Setup 'uninstall-all.ps1' @('-Yes')
        Assert-Outcome $run 0 'ok'
        $text = [IO.File]::ReadAllText($toml)
        Assert ($text -notmatch [regex]::Escape("mcp_servers.$($Product.Id)")) "Codex table kept:`n$text"
        Assert ($text -match '\[mcp_servers\.other\]' -and $text -match '# other server' -and $text -match 'model = "x"') "Other TOML content lost:`n$text"
        Assert (Test-Path -LiteralPath ($toml + '.bak')) 'No codex backup'
        Assert ((Get-ClientResult $run 'codex').action -eq 'removed') 'Codex not reported removed'
    }
    Test 'IC-CLI-07 A client entry that cannot be removed gives exit 40 and UNCONFIGURE_CLIENT' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        $claudeJson = Join-Path $env:USERPROFILE '.claude.json'
        Write-Text $claudeJson ('{ "mcpServers": { "' + $Product.Id + '": { "command": "' + $script:serverExe.Replace('\', '\\') + '" } } }')
        Set-ItemProperty -LiteralPath $claudeJson -Name IsReadOnly -Value $true
        Add-FailingCli 'claude'
        $run = Invoke-Setup 'uninstall-all.ps1' @('-Yes')
        Assert-Outcome $run 40 'partial'
        Assert ((Get-ClientResult $run 'claude').action -eq 'failed') 'claude not reported failed'
        Assert (Has-NextStep $run 'UNCONFIGURE_CLIENT') 'No UNCONFIGURE_CLIENT step'
    }
    Test 'IC-CLI-07 A failing client CLI does not read as removed; the entry is cut from the file' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        $claudeJson = Join-Path $env:USERPROFILE '.claude.json'
        Write-Text $claudeJson ('{ "mcpServers": { "other": { "command": "keep" }, "' + $Product.Id + '": { "command": "' + $script:serverExe.Replace('\', '\\') + '" } } }')
        Add-FailingCli 'claude'
        $run = Invoke-Setup 'uninstall-all.ps1' @('-Yes')
        Assert-Outcome $run 0 'ok'
        $config = [IO.File]::ReadAllText($claudeJson) | ConvertFrom-Json
        Assert (-not $config.mcpServers.PSObject.Properties[$Product.Id] -and $config.mcpServers.other.command -eq 'keep') 'claude entry not removed from ~/.claude.json'
    }
    if ($Product.LegacyRoot) {
        Test 'IC-LAY-03 An unmarked legacy root next to the current root blocks with exit 11' {
            New-Case
            Write-Text (Join-Path $env:LOCALAPPDATA ($Product.LegacyRoot + '\old.txt')) 'old'
            Write-Text (Join-Path $script:dataRoot 'new.txt') 'new'
            $before = Get-Tree
            $run = Invoke-Setup 'install.ps1' @('-Years', "$year")
            Assert-Outcome $run 11 'blocked'
            Assert-SameTree $before 'Profile changed'
        }
    }
    Test 'IC-LAY-04 IC-CLI-05 Prune and Inspect keep an old copy when env precedes command' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        $cfgText = '{ "mcpServers": { "' + $Product.Id + '": { "env": { "HELPER": "C:\\tools\\helper.exe" }, "command": "' + $old.Exe.Replace('\', '\\') + '" } } }'
        Write-Text $script:cursor $cfgText
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -contains 'cursor') "Inspect missed cursor reference: $($inspect.Raw)"
        $inspectClient = Get-ClientResult $inspect 'cursor'
        Assert ($inspectClient.command -eq $old.Exe -and $inspectClient.points_to_current -eq $false) "Inspect read wrong command: $($inspectClient | ConvertTo-Json -Compress)"
        Assert (-not (Has-Warning $inspect 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN on Inspect'
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (Test-Path -LiteralPath $old.Exe) 'Old server copy was deleted despite cursor reference'
        $pruneCopy = Get-OldCopy $prune $old.Dir
        Assert ($pruneCopy -and @($pruneCopy.referenced_by) -contains 'cursor') "Prune result disagrees with Inspect: $($prune.Raw)"
        Assert ([IO.File]::ReadAllText($script:cursor) -ceq $cfgText) 'Cursor config changed without -Client'
        Assert (-not (Has-Warning $prune 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN on Prune'
    }
    Test 'IC-LAY-04 IC-CLI-05 Prune and Inspect keep an old copy when command uses forward slashes' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        $slashPath = $old.Exe.Replace('\', '/')
        Write-Text $script:cursor ('{ "mcpServers": { "' + $Product.Id + '": { "command": "' + $slashPath + '" } } }')
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -contains 'cursor') "Inspect missed forward-slash reference: $($inspect.Raw)"
        Assert (-not (Has-Warning $inspect 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN on Inspect'
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (Test-Path -LiteralPath $old.Exe) 'Old server copy with forward-slash reference was deleted'
        $pruneCopy = Get-OldCopy $prune $old.Dir
        Assert ($pruneCopy -and @($pruneCopy.referenced_by) -contains 'cursor') "Prune result disagrees with Inspect: $($prune.Raw)"
    }
    Test 'IC-LAY-04 Prune and Inspect keep an old copy in JSONC with comments and trailing comma' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        $jsonc = "// top comment`n{`n  /* block comment */`n  `"mcpServers`": {`n    `"$($Product.Id)`": {`n      // ignore `"C:\\tools\\comment.exe`"`n      `"command`": `"$($old.Exe.Replace('\', '\\'))`",`n      `"args`": [`"--read-only`",],`n    },`n  },`n}`n"
        Write-Text $script:cursor $jsonc
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -contains 'cursor') "Inspect missed JSONC reference: $($inspect.Raw)"
        Assert (-not (Has-Warning $inspect 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN on Inspect'
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (Test-Path -LiteralPath $old.Exe) 'Old server copy referenced in JSONC was deleted'
        $pruneCopy = Get-OldCopy $prune $old.Dir
        Assert ($pruneCopy -and @($pruneCopy.referenced_by) -contains 'cursor') "Prune result disagrees with Inspect: $($prune.Raw)"
    }
    Test 'IC-LAY-04 IC-CLI-05 Prune and Inspect keep an old copy referenced by a Codex TOML entry' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        $toml = Join-Path $env:CODEX_HOME 'config.toml'
        Write-Text $toml ("[mcp_servers.$($Product.Id)]`ncommand = `"$($old.Exe.Replace('\', '\\'))`"`nargs = ['--read-only']`n")
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -contains 'codex') "Inspect missed codex reference: $($inspect.Raw)"
        $inspectClient = Get-ClientResult $inspect 'codex'
        Assert ($inspectClient.command -eq $old.Exe -and $inspectClient.points_to_current -eq $false) "Inspect codex state wrong: $($inspectClient | ConvertTo-Json -Compress)"
        Assert (-not (Has-Warning $inspect 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN on Inspect'
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (Test-Path -LiteralPath $old.Exe) 'Old server copy referenced by Codex was deleted'
        $pruneCopy = Get-OldCopy $prune $old.Dir
        Assert ($pruneCopy -and @($pruneCopy.referenced_by) -contains 'codex') "Prune result disagrees with Inspect: $($prune.Raw)"
    }
    Test 'IC-LAY-04 IC-CLI-05 Prune and Inspect keep an old copy referenced by an OpenCode array command' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        $opencode = Join-Path $env:USERPROFILE '.config\opencode\opencode.json'
        Write-Text $opencode ('{ "mcp": { "' + $Product.Id + '": { "type": "local", "command": ["' + $old.Exe.Replace('\', '\\') + '", "--read-only"], "enabled": true } } }')
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -contains 'opencode') "Inspect missed opencode reference: $($inspect.Raw)"
        $inspectClient = Get-ClientResult $inspect 'opencode'
        Assert ($inspectClient.command -eq $old.Exe -and $inspectClient.points_to_current -eq $false) "Inspect opencode state wrong: $($inspectClient | ConvertTo-Json -Compress)"
        Assert (-not (Has-Warning $inspect 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN on Inspect'
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (Test-Path -LiteralPath $old.Exe) 'Old server copy referenced by opencode was deleted'
        $pruneCopy = Get-OldCopy $prune $old.Dir
        Assert ($pruneCopy -and @($pruneCopy.referenced_by) -contains 'opencode') "Prune result disagrees with Inspect: $($prune.Raw)"
    }
    Test 'IC-LAY-04 IC-CLI-05 Prune and Inspect keep an old copy referenced by a Zed object command' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        $zed = Join-Path $env:APPDATA 'Zed\settings.json'
        Write-Text $zed ('{ "context_servers": { "' + $Product.Id + '": { "command": { "path": "' + $old.Exe.Replace('\', '\\') + '", "args": ["--read-only"] } } } }')
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -contains 'zed') "Inspect missed zed reference: $($inspect.Raw)"
        $inspectClient = Get-ClientResult $inspect 'zed'
        Assert ($inspectClient.command -eq $old.Exe -and $inspectClient.points_to_current -eq $false) "Inspect zed state wrong: $($inspectClient | ConvertTo-Json -Compress)"
        Assert (-not (Has-Warning $inspect 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN on Inspect'
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (Test-Path -LiteralPath $old.Exe) 'Old server copy referenced by zed was deleted'
        $pruneCopy = Get-OldCopy $prune $old.Dir
        Assert ($pruneCopy -and @($pruneCopy.referenced_by) -contains 'zed') "Prune result disagrees with Inspect: $($prune.Raw)"
    }
    Test 'IC-LAY-04 Prune and Inspect keep an old copy passed in a launcher args list' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        Write-Text $script:cursor ('{ "mcpServers": { "' + $Product.Id + '": { "command": "C:\\tools\\wrapper.exe", "args": ["--server", "' + $old.Exe.Replace('\', '\\') + '"] } } }')
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -contains 'cursor') "Inspect missed launcher-arg reference: $($inspect.Raw)"
        Assert (-not (Has-Warning $inspect 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN when args name a product path'
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (Test-Path -LiteralPath $old.Exe) 'Old server copy referenced via launcher args was deleted'
        $pruneCopy = Get-OldCopy $prune $old.Dir
        Assert ($pruneCopy -and @($pruneCopy.referenced_by) -contains 'cursor') "Prune result disagrees with Inspect: $($prune.Raw)"
        Assert (-not (Has-Warning $prune 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN on Prune'
    }
    Test 'IC-LAY-04 Prune and Inspect keep old copies and warn on an unknown launcher' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        Write-Text $script:cursor ('{ "mcpServers": { "' + $Product.Id + '": { "command": "C:\\tools\\wrapper.exe", "args": ["--custom"] } } }')
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -contains 'cursor') "Inspect did not mark old copy referenced by unknown launcher: $($inspect.Raw)"
        $inspectWarns = @($inspect.Result.warnings | Where-Object { $_.code -eq 'CLIENT_REFERENCE_UNKNOWN' })
        Assert ($inspectWarns.Count -eq 1 -and $inspectWarns[0].message -match '^cursor:') "Expected one cursor CLIENT_REFERENCE_UNKNOWN warning on Inspect: $($inspect.Raw)"
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (Test-Path -LiteralPath $old.Exe) 'Old server copy was deleted despite unknown launcher'
        $pruneCopy = Get-OldCopy $prune $old.Dir
        Assert ($pruneCopy -and @($pruneCopy.referenced_by) -contains 'cursor') "Prune result disagrees with Inspect: $($prune.Raw)"
        $pruneWarns = @($prune.Result.warnings | Where-Object { $_.code -eq 'CLIENT_REFERENCE_UNKNOWN' })
        Assert ($pruneWarns.Count -eq 1 -and $pruneWarns[0].message -match '^cursor:') "Expected one cursor CLIENT_REFERENCE_UNKNOWN warning on Prune: $($prune.Raw)"
    }
    Test 'IC-LAY-04 Prune and Inspect keep old copies and warn when an entry cannot be parsed' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        Write-Text $script:cursor ('{ "mcpServers": { "' + $Product.Id + '": { "command": "C:\\tools\\broken" oops } } }')
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -contains 'cursor') "Inspect did not keep old copy on unparseable entry: $($inspect.Raw)"
        $inspectWarns = @($inspect.Result.warnings | Where-Object { $_.code -eq 'CLIENT_REFERENCE_UNKNOWN' })
        Assert ($inspectWarns.Count -eq 1 -and $inspectWarns[0].message -match '^cursor:') "Expected one cursor CLIENT_REFERENCE_UNKNOWN warning on Inspect: $($inspect.Raw)"
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (Test-Path -LiteralPath $old.Exe) 'Old server copy was deleted despite unparseable entry'
        $pruneCopy = Get-OldCopy $prune $old.Dir
        Assert ($pruneCopy -and @($pruneCopy.referenced_by) -contains 'cursor') "Prune result disagrees with Inspect: $($prune.Raw)"
        $pruneWarns = @($prune.Result.warnings | Where-Object { $_.code -eq 'CLIENT_REFERENCE_UNKNOWN' })
        Assert ($pruneWarns.Count -eq 1 -and $pruneWarns[0].message -match '^cursor:') "Expected one cursor CLIENT_REFERENCE_UNKNOWN warning on Prune: $($prune.Raw)"
    }
    Test 'IC-LAY-04 Prune removes an unreferenced old copy when client points at current' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        Write-Text $script:cursor ('{ "mcpServers": { "' + $Product.Id + '": { "command": "' + $script:serverExe.Replace('\', '\\') + '" } } }')
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by).Count -eq 0) "Inspect falsely linked current-pointing client to old copy: $($inspect.Raw)"
        Assert ((Get-ClientResult $inspect 'cursor').points_to_current -eq $true) 'Cursor not reported pointing to current'
        Assert (-not (Has-Warning $inspect 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN on Inspect'
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (-not (Test-Path -LiteralPath $old.Dir)) 'Unreferenced old server copy was not pruned'
        Assert ($null -eq (Get-OldCopy $prune $old.Dir)) "Pruned copy still listed in old_copies: $($prune.Raw)"
        Assert (-not (Has-Warning $prune 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN on Prune'
    }
    Test 'IC-LAY-04 IC-HST-03 Prune and Inspect keep a running old server copy' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        Copy-Item -LiteralPath (Join-Path $env:WINDIR 'System32\PING.EXE') -Destination $old.Exe -Force
        $proc = Start-Process -FilePath $old.Exe -ArgumentList '-n', '120', '127.0.0.1' -WorkingDirectory $script:case -WindowStyle Hidden -PassThru
        try {
            Start-Sleep -Milliseconds 300
            Assert (-not $proc.HasExited) 'Fake old server process exited early'
            $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
            Assert-Outcome $inspect 0 'ok'
            $inspectCopy = Get-OldCopy $inspect $old.Dir
            Assert ($inspectCopy -and $inspectCopy.running -eq $true) "Inspect did not report running old copy: $($inspect.Raw)"
            $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
            Assert-Outcome $prune 0 'ok'
            Assert (Test-Path -LiteralPath $old.Exe) 'Running old server copy was deleted'
            $pruneCopy = Get-OldCopy $prune $old.Dir
            Assert ($pruneCopy -and $pruneCopy.running -eq $true) "Prune did not report running old copy: $($prune.Raw)"
        } finally { Stop-FakeHost $proc }
    }
    Test 'IC-LAY-04 IC-HST-03 Prune and Inspect keep an old copy running under the legacy server exe name' {
        New-Case
        $oldDir = Join-Path $script:dataRoot 'server\0.5.0'
        $legacyExe = Join-Path $oldDir $Product.LegacyServerExe
        New-Item -ItemType Directory -Path $oldDir -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $env:WINDIR 'System32\PING.EXE') -Destination $legacyExe -Force
        $proc = Start-Process -FilePath $legacyExe -ArgumentList '-n', '120', '127.0.0.1' -WorkingDirectory $script:case -WindowStyle Hidden -PassThru
        try {
            Start-Sleep -Milliseconds 300
            Assert (-not $proc.HasExited) 'Fake legacy server process exited early'
            $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
            Assert-Outcome $inspect 0 'ok'
            $inspectCopy = Get-OldCopy $inspect $oldDir
            Assert ($inspectCopy -and $inspectCopy.running -eq $true) "Inspect did not report the copy running as $($Product.LegacyServerExe): $($inspect.Raw)"
            $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
            Assert-Outcome $prune 0 'ok'
            Assert (Test-Path -LiteralPath $legacyExe) "Old copy running as $($Product.LegacyServerExe) was deleted"
            $pruneCopy = Get-OldCopy $prune $oldDir
            Assert ($pruneCopy -and $pruneCopy.running -eq $true) "Prune did not report the copy running as $($Product.LegacyServerExe): $($prune.Raw)"
        } finally { Stop-FakeHost $proc }
    }
    Test 'IC-UNI-02 IC-HST-03 uninstall-all keeps an old copy running under the legacy server exe name whole' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        $oldDir = Join-Path $script:dataRoot 'server\0.5.0'
        $legacyExe = Join-Path $oldDir $Product.LegacyServerExe
        # Sorts before the exe, so a sweep that does not probe the exe first deletes it.
        $sidecar = Join-Path $oldDir 'appsettings.json'
        Write-Text $sidecar '{}'
        Copy-Item -LiteralPath (Join-Path $env:WINDIR 'System32\PING.EXE') -Destination $legacyExe -Force
        $proc = Start-Process -FilePath $legacyExe -ArgumentList '-n', '120', '127.0.0.1' -WorkingDirectory $script:case -WindowStyle Hidden -PassThru
        try {
            Start-Sleep -Milliseconds 300
            Assert (-not $proc.HasExited) 'Fake legacy server process exited early'
            $run = Invoke-Setup 'uninstall-all.ps1' @('-Yes')
            Assert-Outcome $run 40 'partial'
            Assert ((Test-Path -LiteralPath $legacyExe) -and (Test-Path -LiteralPath $sidecar)) "Old copy running as $($Product.LegacyServerExe) was not kept whole"
            Assert ($null -ne (Get-OldCopy $run $oldDir)) "Kept copy not listed in old_copies: $($run.Raw)"
            Assert (Has-NextStep $run 'RESTART_CLIENT') 'No RESTART_CLIENT step'
            Assert (-not (Test-Path -LiteralPath $script:serverExe)) 'Server still installed'
        } finally { Stop-FakeHost $proc }
    }
    Test 'IC-LAY-04 Prune and Inspect match copy folders by full segment so 0.5.01 does not match 0.5.0' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        $siblingExe = Join-Path $script:dataRoot ("server\0.5.01\{0}" -f $Product.ServerExe)
        Write-Text $script:cursor ('{ "mcpServers": { "' + $Product.Id + '": { "command": "' + $siblingExe.Replace('\', '\\') + '" } } }')
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -notcontains 'cursor') "0.5.01 falsely matched 0.5.0 on Inspect: $($inspect.Raw)"
        Assert (-not (Has-Warning $inspect 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN on Inspect'
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (-not (Test-Path -LiteralPath $old.Dir)) '0.5.0 was kept because of 0.5.01 prefix'
        Assert (-not (Has-Warning $prune 'CLIENT_REFERENCE_UNKNOWN')) 'Unexpected CLIENT_REFERENCE_UNKNOWN on Prune'
    }
    Test 'IC-LAY-04 Inspect reads /*, */, // and # inside JSON and TOML strings as data' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        # Launchers whose args name the old copy: the copy is linked only when
        # the args after a comment marker inside a string are read.
        $jsonCommand = 'C:/tools/*cache/run//wrapper.exe'
        $jsonc = "{`n  /* real block comment */`n  `"mcpServers`": {`n    `"$($Product.Id)`": {`n      // real line comment`n      `"command`": `"$jsonCommand`",`n      `"args`": [`"--url=http://x/*/y`", `"$($old.Exe.Replace('\', '/'))`"]`n    }`n  }`n}`n"
        Write-Text $script:cursor $jsonc
        $tomlCommand = 'C:\tools\wrapper#1.exe'
        Write-Text (Join-Path $env:CODEX_HOME 'config.toml') ("[mcp_servers.$($Product.Id)] # real comment`ncommand = `"$($tomlCommand.Replace('\', '\\'))`" # real comment`nargs = [`"--tag=#x`", '$($old.Exe)'] # real comment`n")
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $cursorClient = Get-ClientResult $inspect 'cursor'
        Assert ($cursorClient.command -ceq $jsonCommand) "JSON command not read exactly: $($cursorClient | ConvertTo-Json -Compress)"
        $codexClient = Get-ClientResult $inspect 'codex'
        Assert ($codexClient.command -ceq $tomlCommand) "TOML command not read exactly: $($codexClient | ConvertTo-Json -Compress)"
        $copy = Get-OldCopy $inspect $old.Dir
        Assert ($copy -and @($copy.referenced_by) -contains 'cursor' -and @($copy.referenced_by) -contains 'codex') "Args after a comment marker were not read: $($inspect.Raw)"
        Assert (-not (Has-Warning $inspect 'CLIENT_REFERENCE_UNKNOWN')) "Unexpected CLIENT_REFERENCE_UNKNOWN: $($inspect.Raw)"
    }
    Test 'IC-LAY-04 Prune and Inspect keep old copies and warn when an unterminated /* opens an entry value' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        # Not valid JSONC: the block comment never closes.
        $cfgText = '{ "mcpServers": { "' + $Product.Id + '": /* "C:/tools/*cache" { "command": "' + $old.Exe.Replace('\', '\\') + '" } } }'
        Write-Text $script:cursor $cfgText
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -contains 'cursor') "Inspect did not keep old copy on an unreadable entry: $($inspect.Raw)"
        $inspectWarns = @($inspect.Result.warnings | Where-Object { $_.code -eq 'CLIENT_REFERENCE_UNKNOWN' })
        Assert ($inspectWarns.Count -eq 1 -and $inspectWarns[0].message -match '^cursor:') "Expected one cursor CLIENT_REFERENCE_UNKNOWN warning on Inspect: $($inspect.Raw)"
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (Test-Path -LiteralPath $old.Exe) 'Old server copy was deleted despite an unreadable entry'
        $pruneCopy = Get-OldCopy $prune $old.Dir
        Assert ($pruneCopy -and @($pruneCopy.referenced_by) -contains 'cursor') "Prune result disagrees with Inspect: $($prune.Raw)"
        $pruneWarns = @($prune.Result.warnings | Where-Object { $_.code -eq 'CLIENT_REFERENCE_UNKNOWN' })
        Assert ($pruneWarns.Count -eq 1 -and $pruneWarns[0].message -match '^cursor:') "Expected one cursor CLIENT_REFERENCE_UNKNOWN warning on Prune: $($prune.Raw)"
        Assert ([IO.File]::ReadAllText($script:cursor) -ceq $cfgText) 'Cursor config changed without -Client'
    }
    Test 'IC-LAY-04 Prune and Inspect keep old copies and warn when a single-quoted /* value breaks an OpenCode entry' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        # Not valid JSON: the single-quoted value leaves /* outside any string.
        $opencode = Join-Path $env:USERPROFILE '.config\opencode\opencode.json'
        $cfgText = '{ "mcp": { "' + $Product.Id + '": { "type": "local", "command": ["' + $old.Exe.Replace('\', '\\') + '", ''C:/tools/*cache''], "enabled": true } } }'
        Write-Text $opencode $cfgText
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -contains 'opencode') "Inspect did not keep old copy on an unreadable entry: $($inspect.Raw)"
        $inspectWarns = @($inspect.Result.warnings | Where-Object { $_.code -eq 'CLIENT_REFERENCE_UNKNOWN' })
        Assert ($inspectWarns.Count -eq 1 -and $inspectWarns[0].message -match '^opencode:') "Expected one opencode CLIENT_REFERENCE_UNKNOWN warning on Inspect: $($inspect.Raw)"
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (Test-Path -LiteralPath $old.Exe) 'Old server copy was deleted despite an unreadable entry'
        $pruneCopy = Get-OldCopy $prune $old.Dir
        Assert ($pruneCopy -and @($pruneCopy.referenced_by) -contains 'opencode') "Prune result disagrees with Inspect: $($prune.Raw)"
        $pruneWarns = @($prune.Result.warnings | Where-Object { $_.code -eq 'CLIENT_REFERENCE_UNKNOWN' })
        Assert ($pruneWarns.Count -eq 1 -and $pruneWarns[0].message -match '^opencode:') "Expected one opencode CLIENT_REFERENCE_UNKNOWN warning on Prune: $($prune.Raw)"
        Assert ([IO.File]::ReadAllText($opencode) -ceq $cfgText) 'OpenCode config changed without -Client'
    }
    Test 'IC-LAY-04 Prune and Inspect keep old copies and warn when the config is broken after a readable entry' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        # The entry names the current server and reads fine, but the file is not valid JSON as a whole.
        $cfgText = '{ "mcpServers": { "' + $Product.Id + '": { "command": "' + $script:serverExe.Replace('\', '\\') + '" }, "other": { "command": "keep" oops } } }'
        Write-Text $script:cursor $cfgText
        $inspect = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $inspect 0 'ok'
        $cursorClient = Get-ClientResult $inspect 'cursor'
        Assert ($cursorClient -and $null -eq $cursorClient.has_entry -and $cursorClient.reason -match 'not valid JSON') "Entry in a broken config reported as known: $($cursorClient | ConvertTo-Json -Compress)"
        $inspectCopy = Get-OldCopy $inspect $old.Dir
        Assert ($inspectCopy -and @($inspectCopy.referenced_by) -contains 'cursor') "Inspect did not keep old copy for a broken config: $($inspect.Raw)"
        $inspectWarns = @($inspect.Result.warnings | Where-Object { $_.code -eq 'CLIENT_REFERENCE_UNKNOWN' })
        Assert ($inspectWarns.Count -eq 1 -and $inspectWarns[0].message -match '^cursor:') "Expected one cursor CLIENT_REFERENCE_UNKNOWN warning on Inspect: $($inspect.Raw)"
        $prune = Invoke-Setup 'install.ps1' @('-Years', "$year", '-PruneOldServers')
        Assert-Outcome $prune 0 'ok'
        Assert (Test-Path -LiteralPath $old.Exe) 'Old server copy was deleted although the config holding the entry is broken'
        $pruneCopy = Get-OldCopy $prune $old.Dir
        Assert ($pruneCopy -and @($pruneCopy.referenced_by) -contains 'cursor') "Prune result disagrees with Inspect: $($prune.Raw)"
        $pruneWarns = @($prune.Result.warnings | Where-Object { $_.code -eq 'CLIENT_REFERENCE_UNKNOWN' })
        Assert ($pruneWarns.Count -eq 1 -and $pruneWarns[0].message -match '^cursor:') "Expected one cursor CLIENT_REFERENCE_UNKNOWN warning on Prune: $($prune.Raw)"
        Assert ([IO.File]::ReadAllText($script:cursor) -ceq $cfgText) 'Cursor config changed without -Client'
    }
    Test 'IC-INS-01 Inspect reports a client config it cannot read as has_entry null with the reason' {
        New-Case
        $broken = '{ "mcpServers": { "other": { "command": "keep" } '
        Write-Text $script:cursor $broken
        $before = Get-Tree
        $run = Invoke-Setup 'install.ps1' @('-Inspect', '-Years', "$year")
        Assert-Outcome $run 0 'ok'
        $cursorClient = Get-ClientResult $run 'cursor'
        Assert ($cursorClient -and $cursorClient.detected -eq $true -and $null -eq $cursorClient.has_entry -and $cursorClient.reason -match 'not valid JSON') "Broken config not reported with has_entry null and a reason: $($cursorClient | ConvertTo-Json -Compress)"
        Assert-SameTree $before 'Inspect changed the profile'
    }
    Test 'IC-UNI-01 install.ps1 -Uninstall is not stopped or failed by client configs it cannot read' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        # An unterminated /* inside the entry, and a truncated file with no entry.
        $cursorText = '{ "mcpServers": { "' + $Product.Id + '": { "command": "' + $script:serverExe.Replace('\', '\\') + '" /* open } } }'
        Write-Text $script:cursor $cursorText
        $gemini = Join-Path $env:USERPROFILE '.gemini\settings.json'
        $geminiText = '{ "mcpServers": { "other": { "command": "keep" } '
        Write-Text $gemini $geminiText
        $run = Invoke-Setup 'install.ps1' @('-Uninstall')
        Assert-Outcome $run 0 'ok'
        Assert (@($run.Result.clients | Where-Object { $_.action -eq 'failed' }).Count -eq 0) "A client was reported failed: $($run.Raw)"
        Assert (-not (Has-NextStep $run 'UNCONFIGURE_CLIENT')) 'UNCONFIGURE_CLIENT reported although -Uninstall keeps client entries'
        Assert (-not (Test-Path -LiteralPath (Get-ProductPluginPath $year))) 'Plug-in still installed'
        Assert (Test-Path -LiteralPath $script:serverExe) 'Server removed'
        Assert ([IO.File]::ReadAllText($script:cursor) -ceq $cursorText) 'Cursor config changed'
        Assert ([IO.File]::ReadAllText($gemini) -ceq $geminiText) 'Gemini config changed'
    }
    Test 'IC-CLI-07 IC-UNI-02 uninstall-all reports a client config it cannot read as failed, leaves it unchanged and removes the rest' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        $entry = '"' + $Product.Id + '": { "command": "' + $script:serverExe.Replace('\', '\\') + '" }'
        $gemini = Join-Path $env:USERPROFILE '.gemini\settings.json'
        Write-Text $gemini ('{ "mcpServers": { "other": { "command": "keep" }, ' + $entry + ' } }')
        $claudeJson = Join-Path $env:USERPROFILE '.claude.json'
        Write-Text $claudeJson ('{ "mcpServers": { ' + $entry + ' } }')
        $broken = '{ "mcpServers": { "other": { "command": "keep" } '
        Write-Text $script:cursor $broken
        $run = Invoke-Setup 'uninstall-all.ps1' @('-Yes')
        Assert-Outcome $run 40 'partial'
        $cursorClient = Get-ClientResult $run 'cursor'
        Assert ($cursorClient.action -eq 'failed' -and $cursorClient.reason -match 'could not be read') "Unreadable cursor config not reported failed: $($cursorClient | ConvertTo-Json -Compress)"
        Assert (Has-NextStep $run 'UNCONFIGURE_CLIENT') 'No UNCONFIGURE_CLIENT step'
        Assert ([IO.File]::ReadAllText($script:cursor) -ceq $broken) 'Unreadable cursor config was written'
        Assert (@(Get-ChildItem -LiteralPath (Split-Path -Parent $script:cursor) -Force -Filter 'mcp.json.bak*').Count -eq 0) 'Backup written beside the unreadable cursor config'
        Assert (-not (Test-Path -LiteralPath $script:serverExe)) 'Server still installed'
        Assert (-not (Test-Path -LiteralPath (Get-ProductPluginPath $year))) 'Plug-in still installed'
        foreach ($id in 'gemini', 'claude') { Assert ((Get-ClientResult $run $id).action -eq 'removed') "$id entry not reported removed: $($run.Raw)" }
        $geminiConfig = [IO.File]::ReadAllText($gemini) | ConvertFrom-Json
        Assert (-not $geminiConfig.mcpServers.PSObject.Properties[$Product.Id] -and $geminiConfig.mcpServers.other.command -eq 'keep') 'gemini entry not removed'
        Assert (-not ([IO.File]::ReadAllText($claudeJson) | ConvertFrom-Json).mcpServers.PSObject.Properties[$Product.Id]) 'claude entry not removed'
    }
    Test 'IC-CLI-07 uninstall-all reports an unreadable ~/.claude.json as failed when the claude CLI is missing' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        $claudeJson = Join-Path $env:USERPROFILE '.claude.json'
        $broken = '{ "projects": {}, "mcpServers": '
        Write-Text $claudeJson $broken
        Write-Text $script:cursor ('{ "mcpServers": { "' + $Product.Id + '": { "command": "' + $script:serverExe.Replace('\', '\\') + '" } } }')
        $run = Invoke-Setup 'uninstall-all.ps1' @('-Yes')
        Assert-Outcome $run 40 'partial'
        $claudeClient = Get-ClientResult $run 'claude'
        Assert ($claudeClient.action -eq 'failed' -and $claudeClient.reason -match 'could not be read') "Unreadable ~/.claude.json not reported failed with its reason: $($claudeClient | ConvertTo-Json -Compress)"
        Assert (Has-NextStep $run 'UNCONFIGURE_CLIENT') 'No UNCONFIGURE_CLIENT step'
        Assert ([IO.File]::ReadAllText($claudeJson) -ceq $broken) 'Unreadable ~/.claude.json was written'
        Assert (@(Get-ChildItem -LiteralPath $env:USERPROFILE -Force -Filter '.claude.json.bak*').Count -eq 0) 'Backup written beside the unreadable ~/.claude.json'
        Assert ((Get-ClientResult $run 'cursor').action -eq 'removed') "cursor entry not reported removed: $($run.Raw)"
        Assert (-not (Test-Path -LiteralPath $script:serverExe)) 'Server still installed'
    }
    Test 'IC-CLI-07 IC-PAR-03 IC-OUT-04 -WhatIf and the plan without -Yes predict the failed clients of the real run and end as dry runs' {
        New-Case; $null = Invoke-Setup 'install.ps1' @('-Years', "$year")
        # A file client and the claude CLI client (CLI not on PATH), each with a config that is not valid JSON.
        Write-Text $script:cursor '{ "mcpServers": { "other": { "command": "keep" } '
        Write-Text (Join-Path $env:USERPROFILE '.claude.json') '{ "projects": {}, "mcpServers": '
        $before = Get-Tree
        $direct = Invoke-Setup 'install.ps1' @('-Uninstall', '-Client', 'all', '-WhatIf')
        $whatIf = Invoke-Setup 'uninstall-all.ps1' @('-WhatIf')
        $noYes = Invoke-Setup 'uninstall-all.ps1' @()
        Assert-SameTree $before 'The plan changed the profile'
        $run = Invoke-Setup 'uninstall-all.ps1' @('-Yes')
        Assert-Outcome $run 40 'partial'
        Assert (Has-NextStep $run 'UNCONFIGURE_CLIENT') 'No UNCONFIGURE_CLIENT step in the real run'
        foreach ($plan in $direct, $whatIf, $noYes) {
            Assert ($plan.Result.dry_run -eq $true) "Plan is not marked dry_run: $($plan.Raw)"
            foreach ($id in 'cursor', 'claude') {
                $planned = Get-ClientResult $plan $id
                $real = Get-ClientResult $run $id
                Assert ($real.action -eq 'failed' -and $real.reason -match 'could not be read') "Real run did not report $id failed: $($real | ConvertTo-Json -Compress)"
                Assert ($planned.action -eq $real.action -and $planned.reason -ceq $real.reason) "Plan for $id is $($planned | ConvertTo-Json -Compress); the real run reported $($real | ConvertTo-Json -Compress)"
            }
            Assert (Has-NextStep $plan 'UNCONFIGURE_CLIENT') "No UNCONFIGURE_CLIENT step in the plan: $($plan.Raw)"
        }
        # IC-OUT-04: -WhatIf changes nothing, so it ends ok/0 although it predicts failed clients.
        Assert-Outcome $direct 0 'ok'
        Assert-Outcome $whatIf 0 'ok'
        # The plan without -Yes still ends with exit 2.
        Assert-Outcome $noYes 2 'invalid_arguments'
    }
    Test 'IC-CLI-03 Repointing a client keeps an existing .bak byte-identical and writes a new backup beside it' {
        New-Case
        $old = New-OldServerCopy '0.5.0'
        $preEdit = '{ "mcpServers": { "' + $Product.Id + '": { "command": "' + $old.Exe.Replace('\', '\\') + '" } } }'
        Write-Text $script:cursor $preEdit
        $origBak = $script:cursor + '.bak'
        Write-Text $origBak '{"previous":"keep-me-byte-identical"}'
        $origBakHash = (Get-FileHash -LiteralPath $origBak -Algorithm SHA256).Hash
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year", '-Client', 'cursor')
        Assert-Outcome $run 0 'ok'
        Assert (([IO.File]::ReadAllText($script:cursor) | ConvertFrom-Json).mcpServers.($Product.Id).command -eq $script:serverExe) 'Cursor was not repointed'
        Assert ((Get-FileHash -LiteralPath $origBak -Algorithm SHA256).Hash -eq $origBakHash) 'Existing .bak was overwritten'
        $extraBaks = @(Get-ChildItem -LiteralPath (Split-Path -Parent $script:cursor) -File -Force | Where-Object { $_.Name -ne 'mcp.json.bak' -and $_.Name -like 'mcp.json.bak.*' })
        Assert ($extraBaks.Count -eq 1) "Expected 1 new backup beside .bak, found $($extraBaks.Count)"
        Assert ([IO.File]::ReadAllText($extraBaks[0].FullName) -ceq $preEdit) 'New backup does not hold pre-edit config'
    }
    Test 'IC-CLI-03 IC-LAY-02 Failed install leaves client config and existing .bak unchanged with no extra .bak.*' {
        New-Case $stubFail
        $old = New-OldServerCopy '0.5.0'
        $preEdit = '{ "mcpServers": { "' + $Product.Id + '": { "command": "' + $old.Exe.Replace('\', '\\') + '" } } }'
        Write-Text $script:cursor $preEdit
        $origBak = $script:cursor + '.bak'
        Write-Text $origBak '{"previous":"keep-me-byte-identical"}'
        $preEditHash = (Get-FileHash -LiteralPath $script:cursor -Algorithm SHA256).Hash
        $origBakHash = (Get-FileHash -LiteralPath $origBak -Algorithm SHA256).Hash
        $run = Invoke-Setup 'install.ps1' @('-Years', "$year", '-Client', 'cursor')
        Assert-Outcome $run 50 'failed_rolled_back'
        Assert ((Get-FileHash -LiteralPath $script:cursor -Algorithm SHA256).Hash -eq $preEditHash) 'Cursor config changed on rolled-back install'
        Assert ((Get-FileHash -LiteralPath $origBak -Algorithm SHA256).Hash -eq $origBakHash) 'Existing .bak changed on rolled-back install'
        $extraBaks = @(Get-ChildItem -LiteralPath (Split-Path -Parent $script:cursor) -File -Force | Where-Object { $_.Name -ne 'mcp.json.bak' -and $_.Name -like 'mcp.json.bak.*' })
        Assert ($extraBaks.Count -eq 0) "Extra backup left behind after rollback: $($extraBaks.Name -join ', ')"
    }
    Test 'IC-HST-03 Test-BwExecutableRunning finds a running server after its executable is moved aside' {
        New-Case
        $dirA = Join-Path $script:case 'run-a'
        $dirB = Join-Path $script:case 'run-b'
        New-Item -ItemType Directory -Path $dirA -Force | Out-Null
        $exeA = Join-Path $dirA $Product.ServerExe
        $exeB = Join-Path $dirB $Product.ServerExe
        Copy-Item -LiteralPath (Join-Path $env:WINDIR 'System32\PING.EXE') -Destination $exeA -Force
        # Start with working directory inside $dirA (as Claude Desktop launches
        # the server from server\current): Windows refuses renaming $dirA, so
        # the installer moves the files inside it to $dirB (Move-DirectoryContents).
        $proc = Start-Process -FilePath $exeA -ArgumentList '-n', '120', '127.0.0.1' -WorkingDirectory $dirA -WindowStyle Hidden -PassThru
        try {
            Start-Sleep -Milliseconds 300
            Assert (-not $proc.HasExited) 'Fake server process exited early'
            $dirRenamed = $false
            try { Move-Item -LiteralPath $dirA -Destination $dirB -ErrorAction Stop; $dirRenamed = $true } catch { }
            if (-not $dirRenamed) {
                New-Item -ItemType Directory -Path $dirB -Force | Out-Null
                Move-Item -LiteralPath $exeA -Destination $exeB -ErrorAction Stop
            }
            $contract = Join-Path $script:setup 'install-contract.ps1'
            $child = Invoke-ChildScript @'
param([string]$Contract, [string]$ExeA, [string]$ExeB)
$ErrorActionPreference = 'Stop'
. $Contract
$atB = Test-BwExecutableRunning $ExeB
$atA = Test-BwExecutableRunning $ExeA
if (-not $atB) { throw "Expected Test-BwExecutableRunning true for moved path $ExeB" }
if ($atA) { throw "Expected Test-BwExecutableRunning false for old path $ExeA" }
'@ @($contract, $exeA, $exeB)
            Assert ($child.Code -eq 0) "Child check failed (exit $($child.Code)):`n$($child.Output)"
        } finally { Stop-FakeHost $proc }
    }
    Test 'IC-HST-03 Test-BwExecutableRunning falls back to Process.Path when the native lookup cannot be built' {
        New-Case
        $dir = Join-Path $script:case 'run-fallback'
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $exe = Join-Path $dir $Product.ServerExe
        $otherExe = Join-Path $dir ('other\' + $Product.ServerExe)
        Copy-Item -LiteralPath (Join-Path $env:WINDIR 'System32\PING.EXE') -Destination $exe -Force
        $proc = Start-Process -FilePath $exe -ArgumentList '-n', '120', '127.0.0.1' -WorkingDirectory $script:case -WindowStyle Hidden -PassThru
        try {
            Start-Sleep -Milliseconds 300
            Assert (-not $proc.HasExited) 'Fake server process exited early'
            $contract = Join-Path $script:setup 'install-contract.ps1'
            $child = Invoke-ChildScript @'
param([string]$Contract, [string]$Exe, [string]$OtherExe)
$ErrorActionPreference = 'Stop'
. $Contract
$script:buildCalls = 0
function New-BwNativePathType { $script:buildCalls++; throw 'Blocked by policy' }
$running = Test-BwExecutableRunning $Exe
$missing = Test-BwExecutableRunning $OtherExe
if (-not $running) { throw "Expected Test-BwExecutableRunning true via fallback for $Exe" }
if ($missing) { throw "Expected Test-BwExecutableRunning false for $OtherExe" }
if ($script:buildCalls -ne 1) { throw "Expected the native lookup to be built once and remembered; calls=$($script:buildCalls)" }
if ($script:bwNativeType) { throw 'The native lookup unexpectedly loaded' }
'@ @($contract, $exe, $otherExe)
            Assert ($child.Code -eq 0) "Child fallback check failed (exit $($child.Code)):`n$($child.Output)"
        } finally { Stop-FakeHost $proc }
    }
    Test 'IC-HST-03 The live-path lookup runs no compiler, so it works when TEMP cannot be written' {
        New-Case
        $contract = Join-Path $script:setup 'install-contract.ps1'
        # Add-Type of Windows PowerShell compiles with csc.exe through files in TEMP,
        # which failed on an English Windows when TEMP held Vietnamese letters.
        $child = Invoke-ChildScript @'
param([string]$Contract)
$ErrorActionPreference = 'Stop'
. $Contract
$env:TEMP = Join-Path $env:TEMP 'missing\folder'; $env:TMP = $env:TEMP
$script:addTypeCalls = 0
function Add-Type { $script:addTypeCalls++; throw 'Add-Type is not needed' }
$self = Get-Process -Id $PID
$path = Get-BwProcessImagePath $self
if (-not $script:bwNativeType) { throw 'The native lookup was not built' }
if ($script:addTypeCalls -ne 0) { throw "The native lookup called Add-Type $($script:addTypeCalls) time(s)" }
if ($path -ne $self.Path) { throw "Expected the live path $($self.Path), got $path" }
'@ @($contract)
        Assert ($child.Code -eq 0) "Child no-compiler check failed (exit $($child.Code)):`n$($child.Output)"
    }
} finally {
    Restore-Env
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if ($ResultPath) {
    $report = [ordered]@{ powershell = $PSVersionTable.PSVersion.ToString(); spec = 'BW-INSTALL-001 1.4'; results = @($results.ToArray()) }
    [IO.File]::WriteAllText($ResultPath, ($report | ConvertTo-Json -Depth 6))
}
$failed = @($results | Where-Object { -not $_.passed })
Write-Host ("{0} passed, {1} failed" -f ($results.Count - $failed.Count), $failed.Count)
if ($failed.Count) { exit 1 }
exit 0
