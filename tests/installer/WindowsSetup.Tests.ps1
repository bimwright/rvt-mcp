#Requires -Version 5.1
# Tests of the Windows Setup (.exe), BW-INSTALL-001 IC-GUI. They compile the real
# wizard over a synthetic setup payload and run it silently, so every case goes
# through the same pages, bridge and scripts a user's click goes through.
#
# USERPROFILE, APPDATA, LOCALAPPDATA and TEMP point at a throwaway folder with a
# non-ASCII name. HKCU cannot be redirected for a child process, so the test
# build registers in Installed apps under its own random AppId and that key is
# removed at the end. No real installation, client config or Revit is touched.
[CmdletBinding()]
param([string]$ResultPath, [string]$NamePattern = '.*')
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'InstallerContract.Product.ps1')

if (@(Get-Process -Name Revit -ErrorAction SilentlyContinue).Count) { throw 'Revit is running on this machine. Close it before running the Windows Setup tests.' }

$shell = (Get-Process -Id $PID).Path
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('bw-windows-setup-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$results = New-Object System.Collections.Generic.List[object]
$savedEnv = @{}
foreach ($name in 'USERPROFILE', 'APPDATA', 'LOCALAPPDATA', 'TEMP', 'TMP', 'ProgramData', 'CODEX_HOME', 'PATH') { $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name) }
$appId = 'Bimwright.rvt-mcp.Test.' + [guid]::NewGuid().ToString('N')
$installedApps = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\${appId}_is1"
$year = $Product.PackedYears[0]

function Assert($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Restore-Env { foreach ($name in $savedEnv.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnv[$name]) } }
function Test([string]$Name, [scriptblock]$Body) {
    if ($Name -notmatch $NamePattern) { return }
    try { & $Body; $results.Add([pscustomobject]@{ name = $Name; passed = $true }); Write-Host "PASS $Name" }
    catch { $results.Add([pscustomobject]@{ name = $Name; passed = $false; error = $_.Exception.Message; stack = $_.ScriptStackTrace }); Write-Host "FAIL $Name : $_" }
    finally { Restore-Env; Remove-Item -LiteralPath $installedApps -Recurse -Force -ErrorAction SilentlyContinue }
}

function Write-Text([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding($false)))
}

# A server stub that exits at once, or keeps running when started with "wait".
function New-Stub([string]$Path) {
    [IO.File]::WriteAllText($Path + '.cs', 'class P { static int Main(string[] a) { if (a.Length > 0 && a[0] == "wait") System.Threading.Thread.Sleep(120000); return 0; } }')
    & (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /target:exe "/out:$Path" ($Path + '.cs') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the stub server' }
}

# A fresh profile with Cursor and Cline present and neither connected.
function New-Case {
    $script:case = Join-Path $testRoot ([guid]::NewGuid().ToString('N').Substring(0, 8) + '\Ng' + [char]0x01B0 + [char]0x1EDD + 'i d' + [char]0x00F9 + 'ng')
    $env:USERPROFILE = Join-Path $script:case 'user'
    $env:APPDATA = Join-Path $script:case 'roaming'
    $env:LOCALAPPDATA = Join-Path $script:case 'local'
    $env:TEMP = Join-Path $script:case 'temp'; $env:TMP = $env:TEMP
    $env:ProgramData = Join-Path $script:case 'programdata'
    $env:CODEX_HOME = Join-Path $env:USERPROFILE '.codex'
    $env:PATH = (Join-Path $env:WINDIR 'System32') + ';' + $env:WINDIR # no real client CLI
    foreach ($dir in $env:USERPROFILE, $env:APPDATA, $env:LOCALAPPDATA, $env:TEMP, $env:ProgramData) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $script:root = Join-Path $env:LOCALAPPDATA 'Bimwright\rvt-mcp'
    $script:serverExe = Join-Path $script:root 'server\current\rvt-mcp.exe'
    $script:setupDir = Join-Path $script:root 'setup'
    $script:cursor = Join-Path $env:USERPROFILE '.cursor\mcp.json'
    $script:cline = Join-Path $env:APPDATA 'Code\User\globalStorage\saoudrizwan.claude-dev\settings\cline_mcp_settings.json'
    Write-Text $script:cursor '{ "mcpServers": { "other": { "command": "keep" } } }'
    Write-Text $script:cline '{ "mcpServers": {} }'
}

function Invoke-Exe([string]$Path, [string[]]$Arguments) {
    $script:log = Join-Path $script:case ([guid]::NewGuid().ToString('N') + '.log')
    $process = Start-Process -FilePath $Path -ArgumentList (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$script:log`"") + $Arguments) -PassThru
    if (-not $process.WaitForExit(180000)) { $process.Kill(); throw "$Path did not finish" }
    return $process.ExitCode
}
function Get-LogTail { if (Test-Path -LiteralPath $script:log) { (Get-Content -LiteralPath $script:log -Tail 25) -join "`n" } }
function Install-Exe([string[]]$Arguments = @()) {
    $code = Invoke-Exe $script:setupExe (@("/YEARS=$year") + $Arguments)
    Assert ($code -eq 0) "Setup exited with $code.`n$(Get-LogTail)"
}
# The uninstaller hands over to a copy of itself; its work is done when the Installed apps entry is gone.
function Uninstall-Exe([string[]]$Arguments = @()) {
    $null = Invoke-Exe (Join-Path $script:setupDir 'unins000.exe') $Arguments
    for ($i = 0; $i -lt 100 -and (Test-Path -LiteralPath $script:setupDir); $i++) { Start-Sleep -Milliseconds 100 }
}
function Invoke-Script([string]$Name, [string[]]$Arguments) {
    $ErrorActionPreference = 'Continue'
    $output = & $shell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $script:payload $Name) @Arguments 2>&1 | Out-String
    return [pscustomobject]@{ Code = $LASTEXITCODE; Output = $output }
}
function Start-FakeRevit {
    $exe = Join-Path $script:case 'Revit.exe'
    Copy-Item -LiteralPath (Join-Path $env:WINDIR 'System32\PING.EXE') -Destination $exe
    return Start-Process -FilePath $exe -ArgumentList '-n', '180', '127.0.0.1' -WindowStyle Hidden -PassThru
}
function Stop-Started($Process) { Stop-Process -Id $Process.Id -Force -ErrorAction SilentlyContinue; $Process.WaitForExit(5000) | Out-Null }
function Get-Files([string]$Root) {
    if (-not (Test-Path -LiteralPath $Root)) { return '' }
    return (@(Get-ChildItem -LiteralPath $Root -Recurse -File -Force | Sort-Object FullName | ForEach-Object { $_.FullName.Substring($Root.Length) + '|' + (Get-FileHash -LiteralPath $_.FullName).Hash }) -join "`n")
}

try {
    $stub = Join-Path $testRoot 'stub.exe'
    New-Stub $stub
    $script:payload = Join-Path $testRoot 'payload'
    New-ProductSetup $script:payload $stub
    $build = & $shell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $productRepo 'scripts/package-windows-setup.ps1') -Stage $script:payload -OutputDir (Join-Path $testRoot 'out') -AppId $appId 2>&1 | Out-String
    $script:setupExe = Join-Path $testRoot 'out\RvtMcp.Setup-v99.0.0-win-x64.exe'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $script:setupExe)) { throw "The Windows Setup did not build:`n$build" }

    Test 'IC-GUI-01 The package script writes a checksum sidecar for the .exe' {
        $expected = (Get-FileHash -LiteralPath $script:setupExe -Algorithm SHA256).Hash.ToLowerInvariant() + '  RvtMcp.Setup-v99.0.0-win-x64.exe'
        Assert ([IO.File]::ReadAllText($script:setupExe + '.sha256') -ceq $expected) 'Wrong .sha256 content'
    }
    Test 'IC-GUI-01 The package script refuses a stage that differs from its manifest' {
        $copy = Join-Path $testRoot 'changed'
        Copy-Item -LiteralPath $script:payload -Destination $copy -Recurse
        foreach ($change in @({ [IO.File]::WriteAllText((Join-Path $copy 'extra.txt'), 'x') }, { Remove-Item -LiteralPath (Join-Path $copy 'extra.txt'); [IO.File]::AppendAllText((Join-Path $copy 'AGENTS.md'), 'x') })) {
            & $change
            $ErrorActionPreference = 'Continue'
            $output = & $shell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $productRepo 'scripts/package-windows-setup.ps1') -Stage $copy -OutputDir (Join-Path $testRoot 'refused') -AppId $appId 2>&1 | Out-String
            $code = $LASTEXITCODE
            $ErrorActionPreference = 'Stop'
            Assert ($code -ne 0 -and ($output -replace '\s+', ' ') -match 'does not match its manifest') "Accepted a changed stage: $output"
            Assert (-not (Test-Path -LiteralPath (Join-Path $testRoot 'refused\*.exe'))) 'Built an .exe from a changed stage'
        }
    }
    Test 'IC-GUI-02 IC-CLI-01 Setup installs the package files, registers in Installed apps and changes no AI app' {
        New-Case
        $cursorBefore = [IO.File]::ReadAllText($script:cursor)
        Install-Exe
        Assert ((Get-FileHash -LiteralPath $script:serverExe).Hash -eq (Get-FileHash -LiteralPath $stub).Hash) 'The server is not the packaged one'
        Assert (Test-Path -LiteralPath (Join-Path (Get-ProductPluginPath $year) 'RvtMcp.Plugin.dll')) 'Add-in not installed'
        Assert ([IO.File]::ReadAllText($script:cursor) -ceq $cursorBefore) 'An AI app changed without /CLIENTS'
        $entry = Get-ItemProperty -LiteralPath $installedApps
        Assert ($entry.DisplayVersion -eq '99.0.0' -and $entry.InstallLocation.TrimEnd('\') -eq $script:setupDir) "Installed apps entry: $($entry.DisplayVersion) $($entry.InstallLocation)"
        $names = @(Get-ChildItem -LiteralPath $script:setupDir | ForEach-Object { $_.Name })
        $expected = 'install-contract.ps1', 'install.ps1', 'rvt-mcp.ico', 'setup-bridge.ps1', 'unins000.dat', 'unins000.exe', 'uninstall-all.ps1'
        Assert (-not (Compare-Object $expected $names)) "setup\ holds: $($names -join ',')"
        Assert (-not (Get-ChildItem -LiteralPath $env:TEMP -Directory -Filter 'is-*')) 'Setup left its extracted files in TEMP'
    }
    Test 'IC-GUI-03 IC-CLI-03 /CLIENTS connects exactly the named AI app' {
        New-Case
        Install-Exe @('/CLIENTS=cursor')
        $config = [IO.File]::ReadAllText($script:cursor) | ConvertFrom-Json
        Assert ($config.mcpServers.'rvt-mcp'.command -eq $script:serverExe -and $config.mcpServers.other.command -eq 'keep') 'Cursor config is wrong'
        Assert ([IO.File]::ReadAllText($script:cline) -notmatch 'rvt-mcp') 'Cline changed without being named'
    }
    Test 'IC-GUI-04 An AI app that cannot be connected stops Setup before any change' {
        New-Case
        $before = Get-Files $script:case
        $code = Invoke-Exe $script:setupExe @("/YEARS=$year", '/CLIENTS=codex')
        Remove-Item -LiteralPath $script:log
        Assert ($code -ne 0) 'Setup reported success'
        Assert (-not (Test-Path -LiteralPath $script:root) -and -not (Test-Path -LiteralPath $installedApps)) 'Setup changed something'
        Assert ([IO.File]::ReadAllText($script:cursor) -match 'keep') 'Cursor config changed'
        Assert ($before) 'Empty fixture'
    }
    Test 'IC-GUI-04 IC-HST-01 A running Revit stops Setup and leaves no Installed apps entry' {
        New-Case
        $revit = Start-FakeRevit
        try {
            $code = Invoke-Exe $script:setupExe @("/YEARS=$year", '/CLIENTS=cursor')
            Assert ($code -ne 0) 'Setup reported success'
            Assert (-not (Test-Path -LiteralPath $script:root) -and -not (Test-Path -LiteralPath $installedApps)) 'Setup changed something'
            Assert ([IO.File]::ReadAllText($script:cursor) -notmatch 'rvt-mcp') 'Cursor was connected'
        } finally { Stop-Started $revit }
    }
    Test 'IC-GUI-05 IC-UNI-04 Running Setup again updates in place and keeps user data and the client entry' {
        New-Case
        Install-Exe @('/CLIENTS=cursor')
        $data = Join-Path $script:root 'user-data.txt'
        Write-Text $data 'keep me'
        $cursorBefore = [IO.File]::ReadAllText($script:cursor)
        Install-Exe
        Assert ([IO.File]::ReadAllText($data) -eq 'keep me') 'User data lost'
        Assert ([IO.File]::ReadAllText($script:cursor) -ceq $cursorBefore) 'Client entry changed'
        Assert (@(Get-ChildItem -LiteralPath $script:setupDir -Filter 'unins*.exe').Count -eq 1) 'A second uninstaller was registered'
    }
    Test 'IC-GUI-05 An update with install.ps1 moves Installed apps and the removal scripts to its release' {
        New-Case
        Install-Exe
        Set-ItemProperty -LiteralPath $installedApps -Name DisplayVersion -Value '1.0.0'
        [IO.File]::WriteAllText((Join-Path $script:setupDir 'uninstall-all.ps1'), 'old')
        $run = Invoke-Script 'install.ps1' @('-Years', "$year")
        Assert ($run.Code -eq 0) "install.ps1 exited with $($run.Code): $($run.Output)"
        Assert ((Get-ItemProperty -LiteralPath $installedApps).DisplayVersion -eq '99.0.0') 'Installed apps shows the old version'
        Assert ((Get-FileHash -LiteralPath (Join-Path $script:setupDir 'uninstall-all.ps1')).Hash -eq (Get-FileHash -LiteralPath (Join-Path $script:payload 'uninstall-all.ps1')).Hash) 'The removal script is still the old one'
    }
    Test 'IC-GUI-06 IC-UNI-02 The Windows uninstaller removes the product and keeps user data' {
        New-Case
        Install-Exe @('/CLIENTS=cursor')
        $data = Join-Path $script:root 'user-data.txt'
        Write-Text $data 'keep me'
        Uninstall-Exe
        Assert (-not (Test-Path -LiteralPath $installedApps)) "Installed apps entry left.`n$(Get-LogTail)"
        Assert (-not (Test-Path -LiteralPath $script:serverExe) -and -not (Test-Path -LiteralPath (Get-ProductPluginPath $year)) -and -not (Test-Path -LiteralPath $script:setupDir)) 'Product files left'
        $config = [IO.File]::ReadAllText($script:cursor) | ConvertFrom-Json
        Assert (-not $config.mcpServers.'rvt-mcp' -and $config.mcpServers.other.command -eq 'keep') 'Client entry left, or another entry lost'
        Assert ([IO.File]::ReadAllText($data) -eq 'keep me') 'User data removed'
    }
    Test 'IC-GUI-06 /PURGE removes the whole product folder and leaves sibling products alone' {
        New-Case
        Install-Exe
        Write-Text (Join-Path $script:root 'user-data.txt') 'delete me'
        $sibling = Join-Path (Split-Path -Parent $script:root) 'dwg-mcp\keep.txt'
        Write-Text $sibling 'keep me'
        Uninstall-Exe @('/PURGE')
        Assert (-not (Test-Path -LiteralPath $script:root)) "Left: $(Get-Files $script:root)`n$(Get-LogTail)"
        Assert ([IO.File]::ReadAllText($sibling) -eq 'keep me') 'A sibling product was touched'
        Assert (-not (Test-Path -LiteralPath $installedApps)) 'Installed apps entry left'
    }
    Test 'IC-GUI-07 IC-HST-01 A running Revit stops the Windows uninstaller and keeps it registered' {
        New-Case
        Install-Exe
        $before = Get-Files $script:root
        $revit = Start-FakeRevit
        try { $null = Invoke-Exe (Join-Path $script:setupDir 'unins000.exe') @() } finally { Stop-Started $revit }
        Assert ((Get-Files $script:root) -ceq $before) 'Files changed'
        Assert (Test-Path -LiteralPath $installedApps) 'The uninstaller unregistered itself'
    }
    Test 'IC-GUI-07 A server an AI app still runs keeps the Windows uninstaller registered, and a second run finishes' {
        New-Case
        Install-Exe
        $server = Start-Process -FilePath $script:serverExe -ArgumentList 'wait' -WindowStyle Hidden -PassThru
        try { $null = Invoke-Exe (Join-Path $script:setupDir 'unins000.exe') @() } finally { Stop-Started $server }
        Assert ((Test-Path -LiteralPath $installedApps) -and (Test-Path -LiteralPath $script:setupDir)) 'The uninstaller unregistered itself'
        Uninstall-Exe
        Assert (-not (Test-Path -LiteralPath $installedApps) -and -not (Test-Path -LiteralPath $script:serverExe)) 'The second run did not finish'
    }
    Test 'IC-GUI-08 uninstall-all.ps1 also removes the setup folder and its Installed apps entry' {
        foreach ($purge in $false, $true) {
            New-Case
            Install-Exe
            $plan = Invoke-Script 'uninstall-all.ps1' @('-WhatIf')
            Assert ($plan.Code -eq 0 -and (Test-Path -LiteralPath $installedApps) -and (Test-Path -LiteralPath $script:setupDir)) "-WhatIf changed something: $($plan.Output)"
            $run = Invoke-Script 'uninstall-all.ps1' $(if ($purge) { @('-Yes', '-Purge') } else { @('-Yes') })
            Assert ($run.Code -eq 0) "uninstall-all.ps1 exited with $($run.Code): $($run.Output)"
            Assert (-not (Test-Path -LiteralPath $script:setupDir) -and -not (Test-Path -LiteralPath $installedApps)) "Left behind (purge=$purge)"
        }
    }
    Test 'IC-GUI-08 uninstall-all.ps1 in another profile leaves the Installed apps entry alone' {
        New-Case
        Install-Exe
        New-Case
        Assert ((Invoke-Script 'install.ps1' @('-Years', "$year")).Code -eq 0) 'install.ps1 failed'
        Assert ((Invoke-Script 'uninstall-all.ps1' @('-Yes')).Code -eq 0) 'uninstall-all.ps1 failed'
        Assert (Test-Path -LiteralPath $installedApps) 'Removed an entry of another profile'
    }
} finally {
    Restore-Env
    Remove-Item -LiteralPath $installedApps -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
}

if ($ResultPath) {
    $report = [ordered]@{ powershell = $PSVersionTable.PSVersion.ToString(); spec = 'BW-INSTALL-001 IC-GUI'; results = @($results.ToArray()) }
    [IO.File]::WriteAllText($ResultPath, ($report | ConvertTo-Json -Depth 6))
}
$failed = @($results | Where-Object { -not $_.passed })
Write-Host ("{0} passed, {1} failed" -f ($results.Count - $failed.Count), $failed.Count)
if ($failed.Count) { exit 1 }
exit 0
