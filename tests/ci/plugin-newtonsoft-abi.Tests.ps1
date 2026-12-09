#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$checker = Join-Path $repoRoot 'scripts/check-plugin-newtonsoft-abi.ps1'

function Invoke-Checker([string[]]$Arguments) {
    $output = & pwsh -NoProfile -File $checker @Arguments 2>&1 | Out-String
    return [pscustomobject]@{
        ExitCode = $LASTEXITCODE
        Output   = $output
    }
}

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "ASSERTION FAILED: $Message" }
}

$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("rvtmcp-newtonsoft-abi-test-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp -Force | Out-Null

try {
    # 1. Valid 13.0.3 plugin csproj passes
    $validCsproj = Join-Path $tmp 'Valid.csproj'
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath $validCsproj -Encoding UTF8

    $res = Invoke-Checker @('-ProjectPath', $validCsproj)
    Assert-True ($res.ExitCode -eq 0) "Expected 13.0.3 csproj to pass. Output:`n$($res.Output)"

    # 2. 13.0.4 plugin csproj fails with clear explanation and dated note
    $badCsproj = Join-Path $tmp 'Bad1304.csproj'
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <ItemGroup>
    <PackageReference Include="Newtonsoft.Json" Version="13.0.4" />
  </ItemGroup>
</Project>
'@ | Set-Content -LiteralPath $badCsproj -Encoding UTF8

    $res = Invoke-Checker @('-ProjectPath', $badCsproj)
    Assert-True ($res.ExitCode -ne 0) "Expected 13.0.4 csproj to fail."
    Assert-True ($res.Output -match '13\.0\.3') "Expected error message to specify max allowed 13.0.3. Output:`n$($res.Output)"
    Assert-True ($res.Output -match 'MissingMethodException') "Expected error message to explain MissingMethodException. Output:`n$($res.Output)"

    # 3. Synthetic PE metadata check: compile a fake Newtonsoft.Json.Linq.JToken stub
    #    and two consumer assemblies — one calling ToString(Formatting) (1 param) and one calling ToString(Formatting, params object[]) (2 params).
    $stubDll = Join-Path $tmp 'FakeNewtonsoft.dll'
    Add-Type -OutputAssembly $stubDll -TypeDefinition @'
namespace Newtonsoft.Json {
    public enum Formatting { None = 0, Indented = 1 }
    public abstract class JsonConverter {}
}
namespace Newtonsoft.Json.Linq {
    public class JToken {
        public string ToString(Newtonsoft.Json.Formatting formatting) => "";
        public string ToString(Newtonsoft.Json.Formatting formatting, params Newtonsoft.Json.JsonConverter[] converters) => "";
    }
}
'@

    $badConsumerDll = Join-Path $tmp 'BadConsumer.dll'
    Add-Type -OutputAssembly $badConsumerDll -ReferencedAssemblies @($stubDll) -TypeDefinition @'
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
public static class BadConsumer {
    public static string Serialize(JToken token) => token.ToString(Formatting.None);
}
'@

    $goodConsumerDll = Join-Path $tmp 'GoodConsumer.dll'
    Add-Type -OutputAssembly $goodConsumerDll -ReferencedAssemblies @($stubDll) -TypeDefinition @'
using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
public static class GoodConsumer {
    public static string Serialize(JToken token) => token.ToString(Formatting.None, Array.Empty<JsonConverter>());
}
'@

    $res = Invoke-Checker @('-AssemblyPath', $badConsumerDll)
    Assert-True ($res.ExitCode -ne 0) "Expected 1-arg JToken.ToString(Formatting) MemberRef to fail."
    Assert-True ($res.Output -match 'Newtonsoft\.Json\.Linq\.JToken\.ToString\(Formatting\)') "Expected exact MemberRef in output. Output:`n$($res.Output)"

    $res = Invoke-Checker @('-AssemblyPath', $goodConsumerDll)
    Assert-True ($res.ExitCode -eq 0) "Expected 2-arg JToken.ToString(Formatting, JsonConverter[]) MemberRef to pass. Output:`n$($res.Output)"

    # 4. Real repository plugin shells pass
    $res = Invoke-Checker @('-RepoRoot', $repoRoot)
    Assert-True ($res.ExitCode -eq 0) "Expected real repository plugin shells to pass. Output:`n$($res.Output)"

    Write-Host 'plugin-newtonsoft-abi.Tests.ps1: all checks passed.'
} finally {
    if (Test-Path -LiteralPath $tmp) {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}
