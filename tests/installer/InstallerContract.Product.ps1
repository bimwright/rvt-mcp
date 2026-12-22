#Requires -Version 5.1
# rvt-mcp values and setup fixture for InstallerContract.Tests.ps1 (BW-INSTALL-001).
# Each gateway has its own copy of this file; the test file itself is shared.

$Product = @{
    Id               = 'rvt-mcp'
    HostProcess      = 'Revit'
    ServerExe        = 'rvt-mcp.exe'
    PackedYears      = @(2025)
    NotPackedYear    = 2024
    ExtraManagedYear = 2026
    # Pre-rename data root under %LOCALAPPDATA%; $null when the product has none.
    LegacyRoot       = 'RvtMcp'
    # Server executable name of releases before the rename; old copies may still run it.
    LegacyServerExe  = 'RvtMcp.Server.exe'
}

$productRepo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$productTokens = $null; $productErrors = $null
$productAst = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $productRepo 'scripts/install.ps1'), [ref]$productTokens, [ref]$productErrors)
$getAddinIdFn = $productAst.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Get-RvtMcpAddinId' }, $true)
. ([scriptblock]::Create($getAddinIdFn.Extent.Text))

# Where the plug-in payload for one host year lands. Revit's Addins\<year>\ folder
# is shared with other vendors (IC-LAY-02), so RvtMcp\ is the product-owned
# directory that exists iff this year is installed and holds removable files.
function Get-ProductPluginPath([int]$Year) { Join-Path $env:APPDATA "Autodesk\Revit\Addins\$Year\RvtMcp" }

function New-ProductAddinXml([int]$Year) {
    $id = Get-RvtMcpAddinId $Year
    return "<?xml version=`"1.0`" encoding=`"utf-8`"?><RevitAddIns><AddIn Type=`"Application`"><Name>RvtMcp Fixture $Year</Name><Assembly>RvtMcp\RvtMcp.Plugin.dll</Assembly><FullClassName>RvtMcp.Plugin.App</FullClassName><AddInId>{$id}</AddInId><VendorId>bimwright</VendorId></AddIn></RevitAddIns>"
}

# A complete synthetic setup root: scripts from this repo, a fake per-year
# plug-in ZIP, the stub server and a manifest with every file's checksum.
function New-ProductSetup([string]$Root, [string]$ServerStub) {
    # Windows PowerShell finds LocalApplicationData under USERPROFILE. Without this folder it gets an empty path and
    # writes its module cache (Microsoft\Windows\PowerShell\) into the current folder, which is the repository.
    New-Item -ItemType Directory -Path "$env:USERPROFILE\AppData\Local" -Force | Out-Null
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    New-Item -ItemType Directory -Path $Root -Force | Out-Null
    foreach ($name in 'install.ps1', 'install-contract.ps1', 'uninstall.ps1', 'uninstall-all.ps1') {
        Copy-Item -LiteralPath (Join-Path $productRepo "scripts/$name") -Destination (Join-Path $Root $name) -Force
    }
    Copy-Item -LiteralPath (Join-Path $productRepo 'AGENTS.md') -Destination (Join-Path $Root 'AGENTS.md') -Force
    $pluginsDir = Join-Path $Root 'plugins'
    New-Item -ItemType Directory -Path $pluginsDir -Force | Out-Null
    foreach ($year in $Product.PackedYears) {
        $yy = '{0:00}' -f ($year - 2000)
        $zipPath = Join-Path $pluginsDir "RvtMcp.Plugin.R$yy.zip"
        if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
        $stage = Join-Path ([IO.Path]::GetTempPath()) ('rvt-ic-zip-' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $stage -Force | Out-Null
        try {
            [IO.File]::WriteAllText((Join-Path $stage "RvtMcp.R$yy.addin"), (New-ProductAddinXml $year))
            [IO.File]::WriteAllText((Join-Path $stage 'RvtMcp.Plugin.dll'), "fixture plug-in $year")
            [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath)
        } finally {
            Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    New-Item -ItemType Directory -Path (Join-Path $Root 'server') -Force | Out-Null
    Copy-Item -LiteralPath $ServerStub -Destination (Join-Path $Root 'server/rvt-mcp.exe') -Force
    Write-ProductManifest $Root
}

function Write-ProductManifest([string]$Root) {
    $prefix = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    $files = @(Get-ChildItem -LiteralPath $Root -Recurse -File | Where-Object { $_.Name -ne 'manifest.json' } | Sort-Object FullName | ForEach-Object {
        [ordered]@{ path = $_.FullName.Substring($prefix.Length).Replace('\', '/'); sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(); bytes = $_.Length }
    })
    $plugins = @(foreach ($year in $Product.PackedYears) {
        $rel = 'plugins/RvtMcp.Plugin.R{0:00}.zip' -f ($year - 2000)
        $full = Join-Path $Root $rel
        [ordered]@{ year = $year; path = $rel; sha256 = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant(); bytes = (Get-Item -LiteralPath $full).Length }
    })
    $manifest = [ordered]@{
        name                = 'RvtMcp.Setup'
        version             = '99.0.0'
        commit              = 'fixture'
        dirty               = $false
        platform            = 'win-x64'
        packedYears         = @($Product.PackedYears)
        supportedYears      = @($Product.PackedYears)
        supportedRevitYears = @($Product.PackedYears)
        server              = [ordered]@{ command = 'server/rvt-mcp.exe'; selfContained = $true; requiresDotnet = $false }
        plugins             = $plugins
        files               = $files
    }
    [IO.File]::WriteAllText((Join-Path $Root 'manifest.json'), ($manifest | ConvertTo-Json -Depth 10))
}

# A plug-in for another year that an older release installed.
function Add-ProductManagedYear([int]$Year) {
    $pluginDir = Get-ProductPluginPath $Year
    $addinsRoot = Split-Path -Parent $pluginDir
    New-Item -ItemType Directory -Path $pluginDir -Force | Out-Null
    $yy = '{0:00}' -f ($Year - 2000)
    [IO.File]::WriteAllText((Join-Path $addinsRoot "RvtMcp.R$yy.addin"), (New-ProductAddinXml $Year))
    [IO.File]::WriteAllText((Join-Path $pluginDir 'RvtMcp.Plugin.dll'), "older release $Year")
}

# A file inside the setup payload, to tamper with.
function Get-ProductPayloadFile([string]$Root) {
    Join-Path $Root ('plugins/RvtMcp.Plugin.R{0:00}.zip' -f ($Product.PackedYears[0] - 2000))
}
