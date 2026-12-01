#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$checker = Join-Path $repoRoot 'scripts/check-readme-contract.ps1'

function New-ValidFixture([string]$Root) {
    New-Item -ItemType Directory -Path (Join-Path $Root 'docs') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $Root 'docs/benchmarks') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $Root 'scripts') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $Root 'src/server') -Force | Out-Null

    $contract = @{
        contractVersion = 'BW-DOC-001'
        repo = 'rvt-mcp'
        profile = 'mcp-gateway'
        appName = 'Revit'
        maxLines = 250
        maxBytes = 20480
        maxParagraphChars = 600
        maxHeaderEndLine = 25
        maxOverviewLine = 35
        maxQuickStartLines = 45
        requiredKeywords = @('Revit', '2022-2027', 'BIM', 'MCP', '.NET', 'local', 'elements', 'views', 'schedules')
        forbiddenTerms = @('Cursor')
        requiredHeadings = @('Overview', 'Capabilities', 'Showcase', 'Quick Start', 'Architecture', 'Supported Versions', 'Tools', 'Safety and Permissions', 'Documentation', 'The bimwright Family', 'License')
        optionalHeadings = @('Showcase')
        requiredLanguages = @('README.md', 'README.vi.md', 'README.zh-CN.md', 'README.ja.md')
        familyRepos = @('rvt-mcp', 'dwg-mcp', 'nwd-mcp', 'ipt-mcp', 'bim-wiki')
        expectedTotalTools = 2
        expectedDefaultTools = 2
        expectedReadOnlyAllTools = 1
        serverCsproj = 'src/server/Test.csproj'
        serverJson = 'server.json'
        serverInstructionsFile = 'src/server/ServerInstructions.cs'
        publicTreeScript = 'scripts/check-public-tree.ps1'
        requiredDocs = @('docs/install.md', 'docs/mcp-client-wiring.md', 'docs/tools.md', 'docs/configuration.md', 'docs/safety.md', 'docs/host-ui.md', 'docs/workflows.md')
    }
    ($contract | ConvertTo-Json -Depth 4) | Set-Content -LiteralPath (Join-Path $Root 'docs/readme-contract.json') -Encoding UTF8

    foreach ($f in @('LICENSE', 'ARCHITECTURE.md', 'AGENTS.md', 'CHANGELOG.md', 'docs/benchmarks/sample.md',
        'docs/install.md', 'docs/mcp-client-wiring.md', 'docs/configuration.md', 'docs/safety.md', 'docs/host-ui.md', 'docs/workflows.md')) {
        '# Doc' | Set-Content -LiteralPath (Join-Path $Root $f) -Encoding UTF8
    }

    @'
# Tools
| Tool | Read-only | Purpose |
|---|---:|---|
| `revit_one` | Yes | First |
| `revit_two` | No | Second |
'@ | Set-Content -LiteralPath (Join-Path $Root 'docs/tools.md') -Encoding UTF8

    '{"description":"MCP gateway for Autodesk Revit 2022-2027 BIM automation."}' | Set-Content -LiteralPath (Join-Path $Root 'server.json') -Encoding UTF8
    '<Project><PropertyGroup><PackageTags>mcp;revit;bim</PackageTags></PropertyGroup></Project>' | Set-Content -LiteralPath (Join-Path $Root 'src/server/Test.csproj') -Encoding UTF8
    'public class ServerInstructions { const string P = "Revit 2022-2027"; }' | Set-Content -LiteralPath (Join-Path $Root 'src/server/ServerInstructions.cs') -Encoding UTF8
    'public class T { [McpServerTool(Name = "revit_one", ReadOnly = true)] public void A(){} [McpServerTool(Name = "revit_two", ReadOnly = false)] public void B(){} }' | Set-Content -LiteralPath (Join-Path $Root 'src/server/Tools.cs') -Encoding UTF8
    "`$publicDocs = @('docs/install.md','docs/mcp-client-wiring.md','docs/tools.md','docs/configuration.md','docs/safety.md','docs/host-ui.md','docs/workflows.md')" | Set-Content -LiteralPath (Join-Path $Root 'scripts/check-public-tree.ps1') -Encoding UTF8

    $readme = @'
<!-- mcp-name: io.github.bimwright/rvt-mcp -->
<h1 align="center">rvt-mcp</h1>
<p align="center">Local MCP gateway for Autodesk Revit 2022-2027.</p>
<p align="center">English | <a href="README.vi.md">Tieng Viet</a> | <a href="README.zh-CN.md">zh</a> | <a href="README.ja.md">ja</a></p>

## Overview

Local .NET MCP gateway for Autodesk Revit 2022-2027 BIM elements, views, and schedules.

| Aspect | Details |
|---|---|
| Host | Autodesk Revit 2022-2027 |

## Capabilities

- Query and edit BIM elements, views, and schedules.

## Quick Start

### Option 1: Agent-assisted install

```text
Check the current version of Revit in this PC and install the BIMwright rvt-mcp latest release for me
```

### Option 2: Manual install (PowerShell Setup ZIP)

1. Download release ZIP.
2. Run `-WhatIf` then `install.ps1`.
3. Build from source.

## Architecture

See [ARCHITECTURE.md](ARCHITECTURE.md).

## Supported Versions

2022-2027.

## Tools

| Toolset | Default | Read-only | Count | Examples |
|---|---:|---:|---:|---|
| `query` | Yes | 1 | 2 | `revit_one`, `revit_two` |

See [docs/tools.md](docs/tools.md).

## Safety and Permissions

See [docs/safety.md](docs/safety.md).

## Documentation

See [docs/install.md](docs/install.md).

## The bimwright Family

- [rvt-mcp](https://github.com/bimwright/rvt-mcp)
- [dwg-mcp](https://github.com/bimwright/dwg-mcp)
- [nwd-mcp](https://github.com/bimwright/nwd-mcp)
- [ipt-mcp](https://github.com/bimwright/ipt-mcp)
- [bim-wiki](https://github.com/bimwright/bim-wiki)

## License

Apache-2.0. See [LICENSE](LICENSE).
'@
    foreach ($lang in @('README.md', 'README.vi.md', 'README.zh-CN.md', 'README.ja.md')) {
        $readme | Set-Content -LiteralPath (Join-Path $Root $lang) -Encoding UTF8
    }
}

function Assert-RuleFails([string]$Name, [string]$ExpectedRule, [scriptblock]$Mutate) {
    $dir = Join-Path ([IO.Path]::GetTempPath()) ('rvt-readme-contract-' + [Guid]::NewGuid().ToString('N'))
    try {
        New-ValidFixture $dir
        & $Mutate $dir
        $failed = $false
        try {
            & $checker -RepoRoot $dir | Out-Null
        } catch {
            if ($_.Exception.Message.Contains("[$ExpectedRule]")) {
                $failed = $true
            } else {
                throw "Case '$Name' failed with unexpected error: $($_.Exception.Message)"
            }
        }
        if (-not $failed) {
            throw "Case '$Name' unexpectedly passed (expected rule $ExpectedRule to fail)."
        }
    } finally {
        if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
    }
}

# 1. Valid baseline fixture passes
$baseDir = Join-Path ([IO.Path]::GetTempPath()) ('rvt-readme-contract-ok-' + [Guid]::NewGuid().ToString('N'))
try {
    New-ValidFixture $baseDir
    & $checker -RepoRoot $baseDir | Out-Null
} finally {
    if (Test-Path -LiteralPath $baseDir) { Remove-Item -LiteralPath $baseDir -Recurse -Force }
}

# 2. Negative fixtures covering every rule
Assert-RuleFails 'size-lines' 'DOC-SIZE-01' { param($d)
    Add-Content -LiteralPath (Join-Path $d 'README.md') -Value (("line`n") * 260)
}
Assert-RuleFails 'long-paragraph' 'DOC-SIZE-02' { param($d)
    Add-Content -LiteralPath (Join-Path $d 'README.md') -Value ("`n" + ('a' * 650))
}
Assert-RuleFails 'ban-em-dash' 'DOC-CHAR-01' { param($d)
    Add-Content -LiteralPath (Join-Path $d 'README.md') -Value ("`nBad " + [char]0x2014 + " dash")
}
Assert-RuleFails 'ban-en-dash' 'DOC-CHAR-01' { param($d)
    Add-Content -LiteralPath (Join-Path $d 'docs/install.md') -Value ("`n2022" + [char]0x2013 + "2027")
}
Assert-RuleFails 'ban-bullet' 'DOC-CHAR-01' { param($d)
    Add-Content -LiteralPath (Join-Path $d 'README.md') -Value ("`n" + [char]0x2022 + " item")
}
Assert-RuleFails 'ban-middot' 'DOC-CHAR-01' { param($d)
    Add-Content -LiteralPath (Join-Path $d 'README.md') -Value ("`nA " + [char]0x00B7 + " B")
}
Assert-RuleFails 'star-bullet' 'DOC-CHAR-02' { param($d)
    Add-Content -LiteralPath (Join-Path $d 'README.md') -Value "`n* Star item"
}
Assert-RuleFails 'missing-keyword' 'DOC-TOP-02' { param($d)
    $p = Join-Path $d 'README.md'
    (Get-Content -LiteralPath $p -Raw) -replace 'schedules', 'tables' | Set-Content -LiteralPath $p -Encoding UTF8
}
Assert-RuleFails 'forbidden-term-cursor' 'DOC-TOP-02' { param($d)
    Add-Content -LiteralPath (Join-Path $d 'README.md') -Value "`nWorks with Cursor."
}
Assert-RuleFails 'wrong-heading-order' 'DOC-SEC-01' { param($d)
    $p = Join-Path $d 'README.md'
    (Get-Content -LiteralPath $p -Raw) -replace '## Capabilities', '## Custom Intro' | Set-Content -LiteralPath $p -Encoding UTF8
}
Assert-RuleFails 'quickstart-missing-whatif' 'DOC-QS-01' { param($d)
    $p = Join-Path $d 'README.md'
    (Get-Content -LiteralPath $p -Raw) -replace '-WhatIf', '-Preview' | Set-Content -LiteralPath $p -Encoding UTF8
}
Assert-RuleFails 'changelog-heading' 'DOC-NO-REL-01' { param($d)
    Add-Content -LiteralPath (Join-Path $d 'README.md') -Value "`n## Health (v2.5.2)"
}
Assert-RuleFails 'broken-link' 'DOC-LINK-01' { param($d)
    Add-Content -LiteralPath (Join-Path $d 'README.md') -Value "`nSee [missing](docs/does-not-exist.md)."
}
Assert-RuleFails 'i18n-heading-mismatch' 'DOC-I18N-01' { param($d)
    Add-Content -LiteralPath (Join-Path $d 'README.vi.md') -Value "`n## Extra Section"
}
Assert-RuleFails 'missing-family-repo' 'DOC-FAM-01' { param($d)
    $p = Join-Path $d 'README.md'
    (Get-Content -LiteralPath $p -Raw) -replace 'https://github.com/bimwright/bim-wiki', 'https://example.com' | Set-Content -LiteralPath $p -Encoding UTF8
}
Assert-RuleFails 'tool-count-mismatch' 'DOC-TOOL-01' { param($d)
    Add-Content -LiteralPath (Join-Path $d 'src/server/Tools.cs') -Value "`npublic class Extra { [McpServerTool(Name = `"revit_three`", ReadOnly = false)] public void C(){} }"
}
Assert-RuleFails 'metadata-missing-host' 'DOC-META-01' { param($d)
    '{"description":"Generic MCP gateway."}' | Set-Content -LiteralPath (Join-Path $d 'server.json') -Encoding UTF8
}
Assert-RuleFails 'public-tree-missing-allowlist' 'DOC-TREE-01' { param($d)
    '$publicDocs = @()' | Set-Content -LiteralPath (Join-Path $d 'scripts/check-public-tree.ps1') -Encoding UTF8
}

# 3. Live check against this repository
$liveResult = & $checker -RepoRoot $repoRoot
"README contract fixture checks passed: 19/19. Live: $liveResult"
