# Tests for tools\RuneskaldApi.ps1. Windows PowerShell 5.1:
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\Test-RuneskaldApi.ps1 [-DllPath <Runeskald.dll> -CecilPath <Mono.Cecil.dll>]
# With -DllPath the real DLL is also read: its API must be non-empty, stable between two reads, and equal to itself.
param([string]$DllPath, [string]$CecilPath)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RuneskaldApi.ps1')
$failed = 0; $passed = 0
function Check([string]$Name, [bool]$Ok) {
    if ($Ok) { $script:passed++; Write-Host "ok   $Name" } else { $script:failed++; Write-Host "BAD  $Name" }
}

$base = @(
    'type Runeskald.A [class sealed] : System.Object',
    'method Runeskald.A::Get(System.String name) : System.Int32 [public]',
    'field Runeskald.Kind::Fast : Runeskald.Kind [public const=1]',
    'type Runeskald.B [class abstract extensible] : System.Object',
    'method Runeskald.B::Run() : System.Void [public virtual]',
    'type Runeskald.C [class sealed] : System.Object'
)

$r = Compare-RuneskaldApi $base '0.2.4' $base '0.2.5'
Check 'same API: no break' (-not $r.Breaking -and $r.Allowed)

$r = Compare-RuneskaldApi $base '0.2.4' ($base + 'method Runeskald.A::Put(System.String name) : System.Void [public]') '0.2.5'
Check 'added member: allowed, listed as added' ($r.Allowed -and -not $r.Breaking -and $r.Added.Count -eq 1)

$r = Compare-RuneskaldApi $base '0.2.4' @($base | Where-Object { $_ -notmatch '::Get\(' }) '0.3.0'
Check 'removed member on a minor bump: refused' ($r.Breaking -and -not $r.Allowed -and $r.Removed.Count -eq 1)

$r = Compare-RuneskaldApi $base '0.2.4' @($base | Where-Object { $_ -notmatch '::Get\(' }) '1.0.0'
Check 'removed member on a MAJOR bump: allowed' ($r.Breaking -and $r.Allowed)

$renamed = @($base | ForEach-Object { $_ -replace 'System.String name', 'System.String key' })
$r = Compare-RuneskaldApi $base '0.2.4' $renamed '0.2.5'
Check 'renamed parameter: refused' (-not $r.Allowed -and $r.Removed.Count -eq 1)

$retyped = @($base | ForEach-Object { $_ -replace ': System.Int32 \[public\]', ': System.Int64 [public]' })
$r = Compare-RuneskaldApi $base '0.2.4' $retyped '0.2.5'
Check 'changed return type: refused' (-not $r.Allowed)

$revalued = @($base | ForEach-Object { $_ -replace 'const=1', 'const=2' })
$r = Compare-RuneskaldApi $base '0.2.4' $revalued '0.2.5'
Check 'changed enum or constant value: refused' (-not $r.Allowed)

$plugin = @('field Runeskald.RuneskaldPlugin::PluginVersion : System.String [public const=0.2.4]', 'field Runeskald.RuneskaldPlugin::Version : System.String [public const=0.2.4]', 'field Runeskald.RuneskaldPlugin::Guid : System.String [public const=r4v9n1.runeskald]')
$bumped = @($plugin | ForEach-Object { $_ -replace 'const=0\.2\.4', 'const=0.2.5' })
$r = Compare-RuneskaldApi ($base + $plugin) '0.2.4' ($base + $bumped) '0.2.5'
Check 'new value of the plugin version constants (version bump): allowed, no change listed' ($r.Allowed -and $r.Removed.Count -eq 0 -and $r.Added.Count -eq 0)
$r = Compare-RuneskaldApi ($base + $plugin) '0.2.4' ($base + @($plugin | ForEach-Object { $_ -replace 'const=r4v9n1.runeskald', 'const=other.guid' })) '0.2.5'
Check 'changed Guid constant of the plugin: refused' (-not $r.Allowed)
$r = Compare-RuneskaldApi ($base + $plugin) '0.2.4' ($base + @($plugin | Where-Object { $_ -notmatch '::Version ' })) '0.2.5'
Check 'removed plugin Version constant: refused' (-not $r.Allowed)

$r = Compare-RuneskaldApi $base '0.2.4' @($base | Where-Object { $_ -notmatch '^type Runeskald.C ' }) '0.2.5'
Check 'removed type: refused' (-not $r.Allowed)

$r = Compare-RuneskaldApi $base '0.2.4' ($base + 'method Runeskald.B::Stop() : System.Void [public abstract]') '0.2.5'
Check 'abstract member added to an extensible type: refused' (-not $r.Allowed -and $r.AddedAbstract.Count -eq 1)

$r = Compare-RuneskaldApi $base '0.2.4' ($base + 'method Runeskald.A::Stop() : System.Void [public abstract]') '0.2.5'
Check 'abstract member on a sealed type is not counted as a break' ($r.Allowed -and $r.AddedAbstract.Count -eq 0)

$r = Compare-RuneskaldApi $base '0.2.4' @($base | ForEach-Object { $_ -replace '\[public virtual\]', '[public]' }) '0.2.5'
Check 'virtual made non-virtual: refused' (-not $r.Allowed)

# Baseline selection from a releases folder.
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("rk-api-test-" + [guid]::NewGuid().ToString('N'))
try {
    foreach ($v in '0.2.4', '0.2.10', '0.3.0', 'notes') {
        New-Item -ItemType Directory -Force -Path (Join-Path $tmp $v) | Out-Null
        if ($v -ne 'notes') { Set-Content -LiteralPath (Join-Path $tmp "$v\R4V9N1-Runeskald-$v.zip") -Value 'x' }
    }
    New-Item -ItemType Directory -Force -Path (Join-Path $tmp '0.2.11') | Out-Null   # no zip: skipped
    Check 'baseline: newest release at or below 0.2.11 is 0.2.10 (numeric, not text order)' ((Find-RuneskaldBaselineRelease $tmp '0.2.11').Version -eq [version]'0.2.10')
    Check 'baseline: the same version counts' ((Find-RuneskaldBaselineRelease $tmp '0.3.0').Version -eq [version]'0.3.0')
    Check 'baseline: none below the first release' ($null -eq (Find-RuneskaldBaselineRelease $tmp '0.1.0'))
    Check 'baseline: missing releases folder gives none' ($null -eq (Find-RuneskaldBaselineRelease (Join-Path $tmp 'nope') '1.0.0'))
} finally { Remove-Item -LiteralPath $tmp -Recurse -Force }

if ($DllPath) {
    $a = Get-RuneskaldPublicApi $DllPath $CecilPath
    $b = Get-RuneskaldPublicApi $DllPath $CecilPath
    Check "real DLL: $($a.Count) API lines read" ($a.Count -gt 100)
    Check 'real DLL: two reads give the same lines' ((@(Compare-Object $a $b -CaseSensitive)).Count -eq 0)
    Check 'real DLL: no compiler-generated names' (@($a | Where-Object { $_ -match '<.*>' -and $_ -notmatch '`\d<' -and $_ -notmatch '::\w+<\w' }).Count -eq 0)
    Check 'real DLL: equal to itself' ((Compare-RuneskaldApi $a '0.2.4' $b '0.2.4').Allowed)
}

Write-Host "Runeskald API tests: $passed passed, $failed failed."
if ($failed -gt 0) { exit 1 }
