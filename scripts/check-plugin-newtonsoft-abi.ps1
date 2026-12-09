#Requires -Version 7.0
<#
.SYNOPSIS
  Guard Revit plugin shells against host-incompatible Newtonsoft.Json upgrades and IL calls.

.DESCRIPTION
  Note (2026-12-09):
  Revit 2022-2027 preload their own older Newtonsoft.Json into the default load context
  (verified: 11.0.2 on Revit 2022; 13.0.1 on Revit 2024, 2026, 2027) before loading add-ins.
  Newtonsoft.Json 13.0.4 introduced the single-argument overload JToken.ToString(Formatting),
  which C# overload resolution prefers over JToken.ToString(Formatting, params JsonConverter[]).
  Compiling plugin shells against 13.0.4+ binds single-arg ToString(Formatting) calls to the
  new overload and throws MissingMethodException inside Revit at startup.

  This guard checks:
    1. Plugin shell .csproj files keep Newtonsoft.Json pinned to < 13.0.4 (13.0.3).
    2. When -AssemblyPath is supplied, the compiled plugin PE metadata contains no
       MemberRef to Newtonsoft.Json.Linq.JToken/JObject/JArray/JContainer/JValue/JProperty
       ToString(Formatting) (1 parameter).

.EXAMPLE
  pwsh scripts/check-plugin-newtonsoft-abi.ps1
  pwsh scripts/check-plugin-newtonsoft-abi.ps1 -ProjectPath src/plugin-r22/RvtMcp.Plugin.R22.csproj -AssemblyPath src/plugin-r22/bin/Release/net48/RvtMcp.Plugin.dll
#>
[CmdletBinding()]
param(
    [string]$RepoRoot,
    [string]$ProjectPath,
    [string]$AssemblyPath
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$MaxAllowedVersion = [version]'13.0.3'
$TrackedJTokenTypes = @(
    'JToken', 'JContainer', 'JObject', 'JArray', 'JValue', 'JProperty', 'JConstructor', 'JRaw'
)

function Emit-CiError([string]$Message) {
    if ($env:GITHUB_ACTIONS -eq 'true') {
        $escaped = $Message -replace '%', '%25' -replace "`r", '%0D' -replace "`n", '%0A'
        Write-Host "::error title=Revit Newtonsoft.Json ABI Guard::$escaped"
    }
}

function Test-PluginCsprojPin([string]$CsprojPath) {
    if (-not (Test-Path -LiteralPath $CsprojPath -PathType Leaf)) {
        return @("Plugin project file not found: $CsprojPath")
    }
    [xml]$xml = Get-Content -LiteralPath $CsprojPath -Raw
    $refs = @($xml.SelectNodes("//PackageReference[@Include='Newtonsoft.Json']"))
    if ($refs.Count -eq 0) {
        return @("$CsprojPath does not declare a Newtonsoft.Json PackageReference.")
    }

    $errors = New-Object System.Collections.Generic.List[string]
    foreach ($ref in $refs) {
        $verText = [string]$ref.GetAttribute('Version')
        if ([string]::IsNullOrWhiteSpace($verText)) {
            $errors.Add("$CsprojPath has a Newtonsoft.Json PackageReference with no Version attribute.")
            continue
        }
        $cleanVer = ($verText -split '[-+]')[0]
        $parsed = $null
        if (-not [version]::TryParse($cleanVer, [ref]$parsed)) {
            $errors.Add("$CsprojPath has an unparseable Newtonsoft.Json Version='$verText'. Pin plugin shells to 13.0.3.")
            continue
        }
        if ($parsed -gt $MaxAllowedVersion) {
            $errors.Add(
                "$CsprojPath references Newtonsoft.Json $verText (max allowed for Revit plugin shells: $MaxAllowedVersion). " +
                "Note (2026-12-09): Revit 2022-2027 preload older Newtonsoft.Json (11.0.2 / 13.0.1) without " +
                "JToken.ToString(Formatting) (added in 13.0.4). Upgrading plugin shells to 13.0.4+ causes " +
                "MissingMethodException at Revit startup. Keep src/plugin-r* pinned to 13.0.3."
            )
        }
    }
    return @($errors)
}

function Test-PluginAssemblyMetadata([string]$DllPath) {
    if (-not (Test-Path -LiteralPath $DllPath -PathType Leaf)) {
        return @("Compiled plugin assembly not found: $DllPath")
    }

    $errors = New-Object System.Collections.Generic.List[string]
    $resolvedDllPath = (Resolve-Path -LiteralPath $DllPath).Path
    $stream = [System.IO.File]::OpenRead($resolvedDllPath)
    try {
        $peReader = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            if (-not $peReader.HasMetadata) {
                return @("$DllPath has no CLI metadata.")
            }
            $reader = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($peReader)
            foreach ($handle in $reader.MemberReferences) {
                $memberRef = $reader.GetMemberReference($handle)
                if ($memberRef.GetKind() -ne [System.Reflection.Metadata.MemberReferenceKind]::Method) {
                    continue
                }
                $memberName = $reader.GetString($memberRef.Name)
                if ($memberName -ne 'ToString') { continue }

                $parent = $memberRef.Parent
                if ($parent.Kind -ne [System.Reflection.Metadata.HandleKind]::TypeReference) { continue }
                $typeRef = $reader.GetTypeReference([System.Reflection.Metadata.TypeReferenceHandle]$parent)
                $ns = $reader.GetString($typeRef.Namespace)
                $typeName = $reader.GetString($typeRef.Name)
                if ($ns -ne 'Newtonsoft.Json.Linq' -or ($TrackedJTokenTypes -notcontains $typeName)) {
                    continue
                }

                $sigReader = $reader.GetBlobReader($memberRef.Signature)
                $header = $sigReader.ReadSignatureHeader()
                if ($header.IsGeneric) {
                    $null = $sigReader.ReadCompressedInteger()
                }
                $paramCount = $sigReader.ReadCompressedInteger()
                if ($paramCount -eq 1) {
                    $errors.Add(
                        "$DllPath emits a MemberRef to $ns.$typeName.ToString(Formatting) (1-argument overload added in Newtonsoft.Json 13.0.4). " +
                        "Note (2026-12-09): Revit 2022-2027 preload older Newtonsoft.Json (11.0.2 / 13.0.1) which only provide " +
                        "ToString() and ToString(Formatting, params JsonConverter[]). This throws MissingMethodException at runtime. " +
                        "Pin the plugin shell to Newtonsoft.Json 13.0.3 (or pass Array.Empty<JsonConverter>() explicitly)."
                    )
                }
            }
        } finally {
            $peReader.Dispose()
        }
    } finally {
        $stream.Dispose()
    }
    return @($errors)
}

$violations = New-Object System.Collections.Generic.List[string]

if ($ProjectPath) {
    foreach ($err in (Test-PluginCsprojPin $ProjectPath)) {
        $violations.Add($err)
    }
} elseif (-not $AssemblyPath -or $RepoRoot) {
    if (-not $RepoRoot) { $RepoRoot = Split-Path -Parent $PSScriptRoot }
    $RepoRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
    $pluginProjects = @(Get-ChildItem -Path (Join-Path $RepoRoot 'src\plugin-r*\*.csproj') -File | Sort-Object FullName)
    if ($pluginProjects.Count -eq 0) {
        throw "No plugin shell .csproj files found under $(Join-Path $RepoRoot 'src\plugin-r*')."
    }
    foreach ($proj in $pluginProjects) {
        foreach ($err in (Test-PluginCsprojPin $proj.FullName)) {
            $violations.Add($err)
        }
    }
}

if ($AssemblyPath) {
    foreach ($err in (Test-PluginAssemblyMetadata $AssemblyPath)) {
        $violations.Add($err)
    }
}

if ($violations.Count -gt 0) {
    foreach ($v in $violations) {
        Emit-CiError $v
        Write-Error -Message $v -ErrorAction Continue
    }
    exit 1
}

if ($AssemblyPath) {
    Write-Host "Newtonsoft.Json ABI guard passed for $ProjectPath and $AssemblyPath (max plugin pin: $MaxAllowedVersion, no JToken.ToString(Formatting) MemberRef)."
} else {
    Write-Host "Newtonsoft.Json ABI guard passed for plugin shell project pin(s) (max plugin pin: $MaxAllowedVersion)."
}
