# Tests for templates\RuneskaldMod and examples\RuneskaldExample. Windows PowerShell 5.1:
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\Test-RuneskaldTemplate.ps1 -GameManagedDir <valheim_Data\Managed>
#       -BepInExCoreDir <BepInEx\core> -RuneskaldDll <Runeskald.dll> [-PrivacyScript <optional script defining Find-PersonalInformation>] [-ValheimDir <install>]
# The template is installed into its own template folder (dotnet new --debug:custom-hive), so the user's dotnet new list is
# never changed. A mod is made from it and built with the given paths; when -ValheimDir holds an install with BepInEx and
# Runeskald, it is also built with no settings at all (the "no edits" case). The example is built from a copy and its DLL must
# use every main Runeskald namespace. Everything is built in a temporary folder that is removed at the end.
param(
    [Parameter(Mandatory = $true)][string]$GameManagedDir,
    [Parameter(Mandatory = $true)][string]$BepInExCoreDir,
    [Parameter(Mandatory = $true)][string]$RuneskaldDll,
    [string]$PrivacyScript,
    [string]$ValheimDir = 'C:\Program Files (x86)\Steam\steamapps\common\Valheim'
)
$ErrorActionPreference = 'Stop'
$failed = 0; $passed = 0
function Check([string]$Name, [bool]$Ok) {
    if ($Ok) { $script:passed++; Write-Host "ok   $Name" } else { $script:failed++; Write-Host "BAD  $Name" }
}
$root = Split-Path -Parent $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
$work = Join-Path ([IO.Path]::GetTempPath()) ('runeskald-template-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null

function Invoke-Dotnet([string[]]$Arguments, [string]$Log) {
    # dotnet writes progress to stderr; keep all of it in a log and return the exit code
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { & dotnet @Arguments *> $Log } finally { $ErrorActionPreference = $old }
    return $LASTEXITCODE
}
function Show-Log([string]$Log) { Get-Content -LiteralPath $Log | Where-Object { $_ -match 'error|warning' } | Select-Object -First 8 | ForEach-Object { Write-Host "     $_" } }

. (Join-Path $PSScriptRoot 'RuneskaldApi.ps1')
Import-RuneskaldCecil (Join-Path $BepInExCoreDir 'Mono.Cecil.dll')

try {
    $paths = @("-p:GameManagedDir=$GameManagedDir", "-p:BepInExCoreDir=$BepInExCoreDir", "-p:RuneskaldDll=$RuneskaldDll")
    $hive = Join-Path $work 'hive'

    # ---- template ----
    $rc = Invoke-Dotnet @('new', 'install', (Join-Path $root 'templates\RuneskaldMod'), '--debug:custom-hive', $hive) (Join-Path $work 'install.log')
    Check 'template installs into its own template folder' ($rc -eq 0)
    $mod = Join-Path $work 'HelloRune'
    $rc = Invoke-Dotnet @('new', 'runeskald-mod', '-n', 'HelloRune', '-o', $mod, '--debug:custom-hive', $hive) (Join-Path $work 'new.log')
    Check 'dotnet new runeskald-mod -n HelloRune makes a project' ($rc -eq 0 -and (Test-Path (Join-Path $mod 'HelloRune.csproj')))
    $left = @(Get-ChildItem -LiteralPath $mod -Recurse -File | Where-Object { (Get-Content -LiteralPath $_.FullName -Raw) -match '(?i)RuneskaldModTemplate' -or $_.Name -match '(?i)RuneskaldModTemplate' })
    Check 'every RuneskaldModTemplate name (also lower case) is replaced by HelloRune' ($left.Count -eq 0)
    Check 'command name in lower case follows the mod name' ((Get-Content -LiteralPath (Join-Path $mod 'README.md') -Raw) -match 'hellorune_greeting')
    $manifest = Get-Content -LiteralPath (Join-Path $mod 'thunderstore\manifest.json') -Raw | ConvertFrom-Json
    Check 'manifest: name HelloRune and the Runeskald 1.0.1 dependency' ($manifest.name -eq 'HelloRune' -and @($manifest.dependencies) -contains 'R4V9N1-Runeskald-1.0.1')

    $rc = Invoke-Dotnet (@('build', $mod, '-c', 'Release', '-nologo', '-v', 'q', '-warnaserror') + $paths) (Join-Path $work 'build-mod.log')
    $modDll = Join-Path $mod 'bin\Release\net472\HelloRune.dll'
    Check 'made project builds with no warnings (paths given)' ($rc -eq 0 -and (Test-Path $modDll))
    if ($rc -ne 0) { Show-Log (Join-Path $work 'build-mod.log') }
    if (Test-Path $modDll) {
        $asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($modDll)
        try {
            $plugin = @($asm.MainModule.Types | ForEach-Object { $_.CustomAttributes } | Where-Object { $_.AttributeType.FullName -eq 'BepInEx.BepInPlugin' })
            Check 'made DLL carries BepInPlugin yourname.HelloRune' ($plugin.Count -eq 1 -and [string]$plugin[0].ConstructorArguments[0].Value -eq 'yourname.HelloRune')
            $dep = @($asm.MainModule.Types | ForEach-Object { $_.CustomAttributes } | Where-Object { $_.AttributeType.FullName -eq 'BepInEx.BepInDependency' })
            Check 'made DLL depends on r4v9n1.runeskald 1.0.1' ($dep.Count -eq 1 -and [string]$dep[0].ConstructorArguments[0].Value -eq 'r4v9n1.runeskald' -and [string]$dep[0].ConstructorArguments[1].Value -eq '1.0.1')
        } finally { $asm.Dispose() }
        if ($PrivacyScript -and (Test-Path $PrivacyScript)) {
            . $PrivacyScript
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $zip = Join-Path $work 'HelloRune.zip'
            [IO.Compression.ZipFile]::CreateFromDirectory((Split-Path -Parent $modDll), $zip)
            $found = @((Find-PersonalInformation $zip) | ForEach-Object { $_ })
            Check 'made DLL and pdb hold no personal paths (privacy scan)' ($found.Count -eq 0)
            $found | Select-Object -First 5 | ForEach-Object { Write-Host "     found: $($_.Kind) in $($_.File)" }
        }
    }

    $installed = (Test-Path (Join-Path $ValheimDir 'valheim_Data\Managed\assembly_valheim.dll')) -and (Test-Path (Join-Path $ValheimDir 'BepInEx\core\BepInEx.dll')) -and (Test-Path (Join-Path $ValheimDir 'BepInEx\plugins\Runeskald\Runeskald.dll'))
    if ($installed) {
        $plain = Join-Path $work 'HelloPlain'
        [void](Invoke-Dotnet @('new', 'runeskald-mod', '-n', 'HelloPlain', '-o', $plain, '--debug:custom-hive', $hive) (Join-Path $work 'new-plain.log'))
        $buildArgs = @('build', $plain, '-c', 'Release', '-nologo', '-v', 'q')
        $env:VALHEIM_INSTALL = $ValheimDir
        try { $rc = Invoke-Dotnet $buildArgs (Join-Path $work 'build-plain.log') } finally { Remove-Item Env:VALHEIM_INSTALL -ErrorAction SilentlyContinue }
        Check "made project builds with only VALHEIM_INSTALL set, against the install at $ValheimDir" ($rc -eq 0)
        if ($rc -ne 0) { Show-Log (Join-Path $work 'build-plain.log') }
    } else { Write-Host "skip no-settings build: no Valheim with BepInEx and Runeskald at $ValheimDir" }

    $bad = Join-Path $work 'HelloBad'
    [void](Invoke-Dotnet @('new', 'runeskald-mod', '-n', 'HelloBad', '-o', $bad, '--debug:custom-hive', $hive) (Join-Path $work 'new-bad.log'))
    $rc = Invoke-Dotnet @('build', $bad, '-c', 'Release', '-nologo', '-v', 'q', ('-p:ValheimDir=' + (Join-Path $work 'no-valheim-here'))) (Join-Path $work 'build-bad.log')
    Check 'a wrong ValheimDir stops with one clear message' ($rc -ne 0 -and (Select-String -LiteralPath (Join-Path $work 'build-bad.log') -SimpleMatch 'Valheim not found' -Quiet))
    $savedInstall = $env:VALHEIM_INSTALL; Remove-Item Env:VALHEIM_INSTALL -ErrorAction SilentlyContinue
    try { $rc = Invoke-Dotnet @('build', $bad, '-c', 'Release', '-nologo', '-v', 'q') (Join-Path $work 'build-unset.log') } finally { if ($savedInstall) { $env:VALHEIM_INSTALL = $savedInstall } }
    Check 'no Valheim folder set stops with one message naming VALHEIM_INSTALL' ($rc -ne 0 -and (Select-String -LiteralPath (Join-Path $work 'build-unset.log') -SimpleMatch 'VALHEIM_INSTALL' -Quiet))
    Check 'template and example csproj name no Steam folder' (-not (Select-String -LiteralPath (Join-Path $root 'templates\RuneskaldMod\RuneskaldModTemplate.csproj'), (Join-Path $root 'examples\RuneskaldExample\RuneskaldExample.csproj') -Pattern 'steamapps' -Quiet))

    # ---- example ----
    $example = Join-Path $work 'example'
    Copy-Item -LiteralPath (Join-Path $root 'examples\RuneskaldExample') -Destination $example -Recurse
    $rc = Invoke-Dotnet (@('build', $example, '-c', 'Release', '-nologo', '-v', 'q', '-warnaserror') + $paths) (Join-Path $work 'build-example.log')
    $exDll = Join-Path $example 'bin\Release\net472\RuneskaldExample.dll'
    Check 'example builds with no warnings' ($rc -eq 0 -and (Test-Path $exDll))
    if ($rc -ne 0) { Show-Log (Join-Path $work 'build-example.log') }
    if (Test-Path $exDll) {
        $asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($exDll)
        try {
            $used = @{}
            foreach ($t in $asm.MainModule.GetTypeReferences()) { if ($t.Scope.Name -eq 'Runeskald') { $used[$t.Namespace] = $true } }
            foreach ($m in $asm.MainModule.GetMemberReferences()) { $d = $m.DeclaringType; if ($d.Scope.Name -eq 'Runeskald') { $used[$d.Namespace] = $true } }
            $main = @('Runeskald', 'Runeskald.Admin', 'Runeskald.Commands', 'Runeskald.Compat', 'Runeskald.Content', 'Runeskald.Data', 'Runeskald.Input', 'Runeskald.Localization', 'Runeskald.Map', 'Runeskald.Net', 'Runeskald.Shared', 'Runeskald.State', 'Runeskald.Sync', 'Runeskald.UI')
            $missing = @($main | Where-Object { -not $used.ContainsKey($_) })
            Check "example uses all $($main.Count) main Runeskald namespaces" ($missing.Count -eq 0)
            if ($missing.Count) { Write-Host "     not used: $($missing -join ', ')" }
            $api = Get-RuneskaldPublicApi $RuneskaldDll (Join-Path $BepInExCoreDir 'Mono.Cecil.dll')
            $apiText = $api -join "`n"
            $unknown = @($asm.MainModule.GetMemberReferences() | Where-Object { $_.DeclaringType.Scope.Name -eq 'Runeskald' } | ForEach-Object { $_.DeclaringType.FullName + '::' + $_.Name } | Sort-Object -Unique | Where-Object { $apiText.IndexOf($_ + '(', [StringComparison]::Ordinal) -lt 0 -and $apiText.IndexOf($_ + ' :', [StringComparison]::Ordinal) -lt 0 -and $apiText.IndexOf($_ + '<', [StringComparison]::Ordinal) -lt 0 })
            Check 'every Runeskald member the example calls is public API (kept by the API guard)' ($unknown.Count -eq 0)
            $unknown | Select-Object -First 5 | ForEach-Object { Write-Host "     not public API: $_" }
        } finally { $asm.Dispose() }
    }
    Check 'source tree unchanged by the test (no bin or obj in templates or examples)' (@(Get-ChildItem -LiteralPath (Join-Path $root 'templates'), (Join-Path $root 'examples') -Recurse -Directory | Where-Object { $_.Name -in 'bin', 'obj' }).Count -eq 0)
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "Runeskald template tests: $passed passed, $failed failed."
if ($failed -gt 0) { exit 1 }
