#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$ContractPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$RepoRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
if (-not $ContractPath) {
    $ContractPath = Join-Path $RepoRoot 'docs/readme-contract.json'
}
if (-not (Test-Path -LiteralPath $ContractPath)) {
    throw "DOC-CONTRACT-MISSING: Cannot find contract manifest at $ContractPath"
}

$contract = Get-Content -LiteralPath $ContractPath -Raw -Encoding UTF8 | ConvertFrom-Json
$violations = [System.Collections.Generic.List[string]]::new()
function Add-Violation([string]$RuleId, [string]$Location, [string]$Message) {
    $violations.Add("[$RuleId] ${Location}: $Message")
}

$forbiddenRegex = "[\u2014\u2013\u2022\u00B7]"

function Get-MarkdownHeadings([string[]]$Lines) {
    $result = @()
    $inFence = $false
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        $line = $Lines[$i]
        if ($line -match '^\s*(`{3,}|~{3,})') {
            $inFence = -not $inFence
            continue
        }
        if (-not $inFence -and $line -match '^##\s+(.+?)\s*$') {
            $result += [PSCustomObject]@{ Line = $i + 1; Text = $Matches[1] }
        }
    }
    return $result
}

function Test-ForbiddenChars([string]$RelPath, [string]$FullPath) {
    $lines = @(Get-Content -LiteralPath $FullPath -Encoding UTF8)
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $forbiddenRegex) {
            $found = ([regex]::Matches($lines[$i], $forbiddenRegex) | ForEach-Object {
                'U+' + ([int][char]$_.Value).ToString('X4')
            } | Sort-Object -Unique) -join ', '
            Add-Violation 'DOC-CHAR-01' "${RelPath}:$($i + 1)" "Forbidden character(s) found: $found"
        }
    }
}

function Test-RelativeLinks([string]$RelPath, [string]$FullPath) {
    $baseDir = Split-Path -Parent $FullPath
    $lines = @(Get-Content -LiteralPath $FullPath -Encoding UTF8)
    $inFence = $false
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line -match '^\s*(`{3,}|~{3,})') {
            $inFence = -not $inFence
            continue
        }
        if ($inFence) { continue }
        $stripped = [regex]::Replace($line, '`[^`]*`', '')
        $targets = [System.Collections.Generic.List[string]]::new()
        foreach ($m in [regex]::Matches($stripped, '\[[^\]]*\]\(([^)]+)\)')) {
            $targets.Add($m.Groups[1].Value.Trim())
        }
        foreach ($m in [regex]::Matches($stripped, 'href="([^"]+)"')) {
            $targets.Add($m.Groups[1].Value.Trim())
        }
        foreach ($raw in $targets) {
            if (-not $raw -or $raw -match '^(https?:|mailto:|#)') { continue }
            $targetPath = ($raw -split '#', 2)[0]
            $targetPath = ($targetPath -split '\?', 2)[0]
            if (-not $targetPath) { continue }
            if ($targetPath -match '(^|/)internal-docs(/|$)') {
                Add-Violation 'DOC-LINK-01' "${RelPath}:$($i + 1)" "Link must not reference internal-docs: $raw"
                continue
            }
            $candidate = [IO.Path]::GetFullPath((Join-Path $baseDir $targetPath))
            $rootPrefix = $RepoRoot.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
            if (-not $candidate.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase) -and
                -not [string]::Equals($candidate, $RepoRoot, [StringComparison]::OrdinalIgnoreCase)) {
                Add-Violation 'DOC-LINK-01' "${RelPath}:$($i + 1)" "Relative link escapes repository root: $raw"
                continue
            }
            if (-not (Test-Path -LiteralPath $candidate)) {
                Add-Violation 'DOC-LINK-01' "${RelPath}:$($i + 1)" "Broken relative link target: $raw"
            }
        }
    }
}

# 1. Check required language READMEs exist (DOC-I18N-01) and check per-README rules
$enReadmePath = Join-Path $RepoRoot 'README.md'
if (-not (Test-Path -LiteralPath $enReadmePath)) {
    Add-Violation 'DOC-I18N-01' 'README.md' 'Missing primary README.md'
}

$enHeadingCount = $null
foreach ($langFile in $contract.requiredLanguages) {
    $full = Join-Path $RepoRoot $langFile
    if (-not (Test-Path -LiteralPath $full)) {
        Add-Violation 'DOC-I18N-01' $langFile "Required README language file missing: $langFile"
        continue
    }

    $rawText = Get-Content -LiteralPath $full -Raw -Encoding UTF8
    $lines = @(Get-Content -LiteralPath $full -Encoding UTF8)
    $byteCount = [Text.Encoding]::UTF8.GetByteCount($rawText)

    # DOC-SIZE-01
    if ($lines.Count -gt $contract.maxLines) {
        Add-Violation 'DOC-SIZE-01' $langFile "Line count $($lines.Count) exceeds maxLines $($contract.maxLines)"
    }
    if ($byteCount -gt $contract.maxBytes) {
        Add-Violation 'DOC-SIZE-01' $langFile "UTF-8 size $byteCount bytes exceeds maxBytes $($contract.maxBytes)"
    }

    # DOC-SIZE-02 (prose paragraph <= maxParagraphChars)
    $inFence = $false
    $paraText = ''
    $paraStart = 0
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line -match '^\s*(`{3,}|~{3,})') {
            if ($paraText.Length -gt $contract.maxParagraphChars) {
                Add-Violation 'DOC-SIZE-02' "${langFile}:$paraStart" "Prose paragraph length $($paraText.Length) exceeds $($contract.maxParagraphChars)"
            }
            $paraText = ''
            $inFence = -not $inFence
            continue
        }
        $isBreak = $inFence -or [string]::IsNullOrWhiteSpace($line) -or
            ($line -match '^\s*(#|\||<|<!--|-->|---|- |\d+\. )')
        if ($isBreak) {
            if ($paraText.Length -gt $contract.maxParagraphChars) {
                Add-Violation 'DOC-SIZE-02' "${langFile}:$paraStart" "Prose paragraph length $($paraText.Length) exceeds $($contract.maxParagraphChars)"
            }
            $paraText = ''
            continue
        }
        if (-not $paraText) { $paraStart = $i + 1 }
        $paraText = if ($paraText) { "$paraText $($line.Trim())" } else { $line.Trim() }
    }
    if ($paraText.Length -gt $contract.maxParagraphChars) {
        Add-Violation 'DOC-SIZE-02' "${langFile}:$paraStart" "Prose paragraph length $($paraText.Length) exceeds $($contract.maxParagraphChars)"
    }

    # DOC-CHAR-01
    Test-ForbiddenChars $langFile $full

    # DOC-CHAR-02 (no '* ' unordered bullets outside fences; language bar uses '|')
    $inFence = $false
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^\s*(`{3,}|~{3,})') { $inFence = -not $inFence; continue }
        if (-not $inFence -and $lines[$i] -match '^\s*\*\s+') {
            Add-Violation 'DOC-CHAR-02' "${langFile}:$($i + 1)" "Use '- ' instead of '* ' for unordered list items"
        }
    }
    $headerSlice = ($lines | Select-Object -First ([Math]::Min($lines.Count, 30))) -join "`n"
    if ($headerSlice -notmatch 'English\s*\|' -and $headerSlice -notmatch '\|\s*<a href="README\.vi\.md"' -and $headerSlice -notmatch 'README\.md">English</a>\s*\|') {
        Add-Violation 'DOC-CHAR-02' $langFile "Header language bar must use '|' separator"
    }

    # DOC-NO-REL-01
    $headings = @(Get-MarkdownHeadings $lines)
    foreach ($h in $headings) {
        if ($h.Text -match "\(v?\d+\.\d+" -or $h.Text -match "What'?s New in v" -or $h.Text -eq 'Current Status') {
            Add-Violation 'DOC-NO-REL-01' "${langFile}:$($h.Line)" "Version/changelog heading is not allowed in README: '$($h.Text)'"
        }
    }

    # DOC-LINK-01
    Test-RelativeLinks $langFile $full

    # DOC-I18N-01 heading parity
    if ($langFile -eq 'README.md') {
        $enHeadingCount = $headings.Count
    } elseif ($null -ne $enHeadingCount -and $headings.Count -ne $enHeadingCount) {
        Add-Violation 'DOC-I18N-01' $langFile "Heading count ($($headings.Count)) does not match README.md ($enHeadingCount)"
    }

    # DOC-FAM-01 (all 5 family repos present)
    foreach ($fam in $contract.familyRepos) {
        $expectedUrl = "https://github.com/bimwright/$fam"
        if ($rawText -notlike "*$expectedUrl*") {
            Add-Violation 'DOC-FAM-01' $langFile "Missing bimwright family link: $expectedUrl"
        }
    }
}

# 2. Primary README.md structural & positioning checks
if (Test-Path -LiteralPath $enReadmePath) {
    $enRaw = Get-Content -LiteralPath $enReadmePath -Raw -Encoding UTF8
    $enLines = @(Get-Content -LiteralPath $enReadmePath -Encoding UTF8)
    $enHeadings = @(Get-MarkdownHeadings $enLines)

    # DOC-TOP-01
    $overviewHeading = $enHeadings | Where-Object { $_.Text -eq 'Overview' } | Select-Object -First 1
    if (-not $overviewHeading) {
        Add-Violation 'DOC-TOP-01' 'README.md' 'Missing required ## Overview heading'
    } else {
        if ($overviewHeading.Line -gt $contract.maxOverviewLine) {
            Add-Violation 'DOC-TOP-01' "README.md:$($overviewHeading.Line)" "## Overview starts at line $($overviewHeading.Line), max allowed is $($contract.maxOverviewLine)"
        }
        $nextHeadingLine = ($enHeadings | Where-Object { $_.Line -gt $overviewHeading.Line } | Select-Object -First 1).Line
        if (-not $nextHeadingLine) { $nextHeadingLine = $enLines.Count + 1 }
        $overviewSlice = ($enLines[($overviewHeading.Line - 1)..($nextHeadingLine - 2)]) -join "`n"
        if ($overviewSlice -notmatch '(?m)^\|.+\|\s*\r?\n\|---') {
            Add-Violation 'DOC-TOP-01' "README.md:$($overviewHeading.Line)" '## Overview must include an At a Glance Markdown table'
        }
    }
    $h1Count = ([regex]::Matches($enRaw, '(?m)^#\s+\S|<h1\b')).Count
    if ($h1Count -ne 1) {
        Add-Violation 'DOC-TOP-01' 'README.md' "Expected exactly 1 H1 heading, found $h1Count"
    }

    # DOC-TOP-02
    $plain = [regex]::Replace($enRaw, '<!--.*?-->', '', 'Singleline')
    $plain = [regex]::Replace($plain, '<[^>]+>', ' ')
    $plain = [regex]::Replace($plain, '\s+', ' ').Trim()
    $head1500 = $plain.Substring(0, [Math]::Min($plain.Length, 1500))
    foreach ($kw in $contract.requiredKeywords) {
        if ($head1500 -notmatch [regex]::Escape($kw)) {
            Add-Violation 'DOC-TOP-02' 'README.md' "Missing required positioning keyword '$kw' in first 1500 plain-text characters"
        }
    }
    if ($enHeadings.Count -gt 0 -and $enHeadings[0].Text -ne 'Overview') {
        Add-Violation 'DOC-TOP-02' "README.md:$($enHeadings[0].Line)" "First ## heading must be 'Overview', found '$($enHeadings[0].Text)'"
    }
    if ($contract.PSObject.Properties.Name -contains 'forbiddenTerms') {
        foreach ($term in $contract.forbiddenTerms) {
            if ($enRaw -match "(?i)\b$([regex]::Escape($term))\b") {
                Add-Violation 'DOC-TOP-02' 'README.md' "Forbidden positioning/client term found in README.md: '$term'"
            }
        }
    }

    # DOC-SEC-01
    $actualNames = @($enHeadings | ForEach-Object { $_.Text })
    $optional = @($contract.optionalHeadings)
    $expectedRequired = @($contract.requiredHeadings | Where-Object { $_ -notin $optional })
    $actualWithoutOptional = @($actualNames | Where-Object { $_ -notin $optional })
    $allowedOrder = @($contract.requiredHeadings)

    if (($actualWithoutOptional -join '|') -ne ($expectedRequired -join '|')) {
        Add-Violation 'DOC-SEC-01' 'README.md' "Heading order mismatch. Expected required sequence: [$($expectedRequired -join ', ')]; got: [$($actualNames -join ', ')]"
    } else {
        $lastIdx = -1
        foreach ($hName in $actualNames) {
            $idx = [Array]::IndexOf($allowedOrder, $hName)
            if ($idx -lt 0 -or $idx -le $lastIdx) {
                Add-Violation 'DOC-SEC-01' 'README.md' "Unexpected or out-of-order heading '$hName'. Allowed order: [$($allowedOrder -join ', ')]"
                break
            }
            $lastIdx = $idx
        }
    }

    # DOC-QS-01 (mcp-gateway only)
    if ($contract.profile -eq 'mcp-gateway') {
        $qs = $enHeadings | Where-Object { $_.Text -eq 'Quick Start' } | Select-Object -First 1
        if ($qs) {
            $nextH = ($enHeadings | Where-Object { $_.Line -gt $qs.Line } | Select-Object -First 1).Line
            if (-not $nextH) { $nextH = $enLines.Count + 1 }
            $qsLen = $nextH - $qs.Line
            if ($qsLen -gt $contract.maxQuickStartLines) {
                Add-Violation 'DOC-QS-01' "README.md:$($qs.Line)" "## Quick Start is $qsLen lines (max $($contract.maxQuickStartLines))"
            }
            $qsSlice = ($enLines[($qs.Line - 1)..($nextH - 2)]) -join "`n"
            if ($qsSlice -notmatch '(?m)^###\s+Option 1: Agent-assisted install\b') {
                Add-Violation 'DOC-QS-01' "README.md:$($qs.Line)" 'Missing ### Option 1: Agent-assisted install'
            }
            if ($qsSlice -notmatch '(?m)^###\s+Option 2: Manual install\b') {
                Add-Violation 'DOC-QS-01' "README.md:$($qs.Line)" 'Missing ### Option 2: Manual install'
            }
            $promptMatch = [regex]::Match($qsSlice, '(?s)```text\r?\n(.*?)\r?\n```')
            if (-not $promptMatch.Success) {
                Add-Violation 'DOC-QS-01' "README.md:$($qs.Line)" 'Option 1 must include a fenced ```text prompt block'
            } else {
                $promptLines = @($promptMatch.Groups[1].Value -split '\r?\n' | Where-Object { $_.Trim() -ne '' })
                if ($promptLines.Count -gt 2) {
                    Add-Violation 'DOC-QS-01' "README.md:$($qs.Line)" "Option 1 prompt block must be <= 2 lines (found $($promptLines.Count))"
                }
            }
            foreach ($step in @('1\.', '2\.', '3\.')) {
                if ($qsSlice -notmatch "(?m)^$step\s+") {
                    Add-Violation 'DOC-QS-01' "README.md:$($qs.Line)" "Option 2 must include numbered step $step"
                }
            }
            if ($qsSlice -notmatch '-WhatIf' -or $qsSlice -notmatch 'install\.ps1') {
                Add-Violation 'DOC-QS-01' "README.md:$($qs.Line)" 'Option 2 must show both -WhatIf preview and install.ps1'
            }
        }
    }
}

# 3. Check required docs and all nested docs/**/*.md (DOC-CHAR-01, DOC-LINK-01, DOC-TREE-01)
$checkedDocs = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
if ($contract.PSObject.Properties.Name -contains 'requiredDocs') {
    foreach ($docRel in $contract.requiredDocs) {
        $docFull = Join-Path $RepoRoot $docRel
        if (-not (Test-Path -LiteralPath $docFull)) {
            Add-Violation 'DOC-LINK-01' $docRel "Required modular doc missing: $docRel"
            continue
        }
        $null = $checkedDocs.Add($docRel)
        Test-ForbiddenChars $docRel $docFull
        Test-RelativeLinks $docRel $docFull
    }
}
$docsDir = Join-Path $RepoRoot 'docs'
if (Test-Path -LiteralPath $docsDir) {
    $rootPrefix = $RepoRoot.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    foreach ($md in Get-ChildItem -LiteralPath $docsDir -Filter '*.md' -File -Recurse) {
        $docRel = $md.FullName.Substring($rootPrefix.Length).Replace('\', '/')
        if ($checkedDocs.Contains($docRel)) { continue }
        Test-ForbiddenChars $docRel $md.FullName
        Test-RelativeLinks $docRel $md.FullName
    }
}

# 4. mcp-gateway tool count, metadata, and public-tree checks
if ($contract.profile -eq 'mcp-gateway') {
    # DOC-TOOL-01
    $toolsSectionSum = $null
    if (Test-Path -LiteralPath $enReadmePath) {
        $enLines = Get-Content -LiteralPath $enReadmePath -Encoding UTF8
        $enHeadings = @(Get-MarkdownHeadings $enLines)
        $toolsH = $enHeadings | Where-Object { $_.Text -eq 'Tools' } | Select-Object -First 1
        if ($toolsH) {
            $nextH = ($enHeadings | Where-Object { $_.Line -gt $toolsH.Line } | Select-Object -First 1).Line
            if (-not $nextH) { $nextH = $enLines.Count + 1 }
            $sum = 0
            $roSum = 0
            foreach ($line in $enLines[($toolsH.Line - 1)..($nextH - 2)]) {
                if ($line -match '^\|\s*`[^`]+`[^|]*\|\s*[^|]+\|\s*(\d+)\s*\|\s*(\d+)\s*\|') {
                    $roSum += [int]$Matches[1]
                    $sum += [int]$Matches[2]
                }
            }
            $toolsSectionSum = $sum
            if ($sum -ne [int]$contract.expectedTotalTools) {
                Add-Violation 'DOC-TOOL-01' "README.md:$($toolsH.Line)" "Toolset table count sum ($sum) != expectedTotalTools ($($contract.expectedTotalTools))"
            }
            if ($roSum -ne [int]$contract.expectedReadOnlyAllTools) {
                Add-Violation 'DOC-TOOL-01' "README.md:$($toolsH.Line)" "Toolset table read-only sum ($roSum) != expectedReadOnlyAllTools ($($contract.expectedReadOnlyAllTools))"
            }
        }
    }
    $toolsDocPath = Join-Path $RepoRoot 'docs/tools.md'
    if (Test-Path -LiteralPath $toolsDocPath) {
        $toolsDocLines = @(Get-Content -LiteralPath $toolsDocPath -Encoding UTF8)
        $docToolCount = (@($toolsDocLines | Where-Object { $_ -match '^\|\s*`[a-z]+_[a-z0-9_]+`\s*\|\s*(Yes|No)\s*\|' })).Count
        if ($docToolCount -ne [int]$contract.expectedTotalTools) {
            Add-Violation 'DOC-TOOL-01' 'docs/tools.md' "Documented tool rows ($docToolCount) != expectedTotalTools ($($contract.expectedTotalTools))"
        }
    }
    $serverDir = Join-Path $RepoRoot 'src/server'
    if (Test-Path -LiteralPath $serverDir) {
        $codeToolCount = 0
        foreach ($cs in Get-ChildItem -LiteralPath $serverDir -Recurse -Filter '*.cs') {
            $c = Get-Content -LiteralPath $cs.FullName -Raw -Encoding UTF8
            $codeToolCount += ([regex]::Matches($c, '\[McpServerTool\b[^\]]*\]')).Count
        }
        if ($codeToolCount -gt 0 -and $codeToolCount -ne [int]$contract.expectedTotalTools) {
            Add-Violation 'DOC-TOOL-01' 'src/server' "Registered [McpServerTool] count in code ($codeToolCount) != expectedTotalTools ($($contract.expectedTotalTools))"
        }
    }

    # DOC-META-01
    if ($contract.serverJson) {
        $sjPath = Join-Path $RepoRoot $contract.serverJson
        if (Test-Path -LiteralPath $sjPath) {
            Test-ForbiddenChars $contract.serverJson $sjPath
            $sj = Get-Content -LiteralPath $sjPath -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($sj.description -notmatch [regex]::Escape($contract.appName)) {
                Add-Violation 'DOC-META-01' $contract.serverJson "server.json description must include '$($contract.appName)'"
            }
        }
    }
    if ($contract.serverCsproj) {
        $cpPath = Join-Path $RepoRoot $contract.serverCsproj
        if (Test-Path -LiteralPath $cpPath) {
            Test-ForbiddenChars $contract.serverCsproj $cpPath
            $cpRaw = Get-Content -LiteralPath $cpPath -Raw -Encoding UTF8
            if ($cpRaw -match '<PackageTags>([^<]+)</PackageTags>') {
                $tags = $Matches[1]
                if ($tags -notmatch [regex]::Escape($contract.appName.ToLowerInvariant())) {
                    Add-Violation 'DOC-META-01' $contract.serverCsproj "PackageTags must include '$($contract.appName.ToLowerInvariant())'"
                }
            }
        }
    }
    if ($contract.serverInstructionsFile) {
        $siPath = Join-Path $RepoRoot $contract.serverInstructionsFile
        if (Test-Path -LiteralPath $siPath) {
            Test-ForbiddenChars $contract.serverInstructionsFile $siPath
        }
    }

    # DOC-TREE-01
    if ($contract.publicTreeScript) {
        $ptPath = Join-Path $RepoRoot $contract.publicTreeScript
        if (Test-Path -LiteralPath $ptPath) {
            $ptRaw = Get-Content -LiteralPath $ptPath -Raw -Encoding UTF8
            foreach ($docRel in $contract.requiredDocs) {
                if ($ptRaw -notlike "*'$docRel'*") {
                    Add-Violation 'DOC-TREE-01' $contract.publicTreeScript "Required public doc '$docRel' is not allowlisted"
                }
            }
        }
    }
}

if ($violations.Count -gt 0) {
    throw "README contract ($($contract.contractVersion)) failed with $($violations.Count) violation(s):`n$($violations -join "`n")"
}

"README contract ($($contract.contractVersion)) passed for $($contract.repo) [$($contract.profile)]."
