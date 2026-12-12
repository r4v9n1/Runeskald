param(
    [string]$Configuration = "Release",
    [switch]$SkipTests,
    # The game's valheim_Data\Managed folder and BepInEx\core folder.
    [string]$ManagedDir = $env:RUNESKALD_MANAGED_DIR,
    [string]$BepInExDir = $env:RUNESKALD_BEPINEX_DIR,
    # Where build output goes (never inside the source tree).
    [string]$OutDir = $(if ($env:RUNESKALD_PRELOADER_OUT_DIR) { $env:RUNESKALD_PRELOADER_OUT_DIR } else { Join-Path $env:LOCALAPPDATA "RuneskaldPreloader-build" })
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrEmpty($ManagedDir)) { throw "Give -ManagedDir (valheim_Data\Managed) or set RUNESKALD_MANAGED_DIR." }
if ([string]::IsNullOrEmpty($BepInExDir)) { throw "Give -BepInExDir (BepInEx\core) or set RUNESKALD_BEPINEX_DIR." }
foreach ($f in @((Join-Path $ManagedDir "assembly_valheim.dll"), (Join-Path $BepInExDir "BepInEx.dll"), (Join-Path $BepInExDir "Mono.Cecil.dll"))) {
    if (!(Test-Path -LiteralPath $f -PathType Leaf)) { throw "Reference missing: $f" }
}
if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "dotnet SDK is required." }

$Dist = Join-Path $OutDir "dist"
$PatcherOut = Join-Path $Dist "BepInEx\patchers\RuneskaldPreloader"
$PluginOut = Join-Path $Dist "BepInEx\plugins\RuneskaldPreloader"
# The window program is not shipped since 1.2.3: it is built next to dist, only for its tests.
$WindowOut = Join-Path $OutDir "window"
if (Test-Path -LiteralPath $Dist) { Remove-Item -LiteralPath $Dist -Recurse -Force }
New-Item -ItemType Directory -Force -Path $PatcherOut, $PluginOut | Out-Null

function Build-Project([string]$Project, [string]$Name, [string]$Output) {
    $obj = Join-Path $OutDir ("obj\" + $Name)
    & dotnet build (Join-Path $Root $Project) -c $Configuration `
        -p:GameManagedDir="$ManagedDir" -p:BepInExCoreDir="$BepInExDir" `
        -p:BaseIntermediateOutputPath="$obj\" -p:OutputPath="$Output\" `
        -p:GenerateTargetFrameworkAttribute=false --no-incremental -nologo -v:minimal
    if ($LASTEXITCODE -ne 0) { throw "$Name build failed with exit code $LASTEXITCODE." }
}

Build-Project "RuneskaldPreloader.Patcher.csproj" "Patcher" $PatcherOut
Build-Project "RuneskaldPreloader.Guard.csproj" "Guard" $PluginOut

# Only our own files ship: the SDK may copy other files next to them.
foreach ($f in Get-ChildItem -LiteralPath $PatcherOut, $PluginOut -File) {
    if ($f.Name -notmatch '^RuneskaldPreloader\.(Patcher|Guard)\.(dll|pdb)$') { Remove-Item -LiteralPath $f.FullName -Force }
}
$Expected = @(
    (Join-Path $PatcherOut "RuneskaldPreloader.Patcher.dll"),
    (Join-Path $PluginOut "RuneskaldPreloader.Guard.dll"))
foreach ($f in $Expected) { if (!(Test-Path -LiteralPath $f -PathType Leaf)) { throw "Fresh build output missing: $f" } }

if (!$SkipTests) {
    Build-Project "RuneskaldConsole.csproj" "Console" $WindowOut
    $TestDir = Join-Path $OutDir "tests"
    $TestExe = Join-Path $TestDir "RuneskaldPreloader.Tests.exe"
    if (Test-Path -LiteralPath $TestExe) { Remove-Item -LiteralPath $TestExe -Force }
    Build-Project "tests\RuneskaldPreloader.Tests.csproj" "Tests" $TestDir
    & $TestExe --guard (Join-Path $PluginOut "RuneskaldPreloader.Guard.dll") --managed $ManagedDir --core $BepInExDir --console (Join-Path $WindowOut "RuneskaldConsole.exe")
    if ($LASTEXITCODE -ne 0) { throw "RuneskaldPreloader tests failed (exit code $LASTEXITCODE)." }
}

Write-Host "[PASS] Runeskald Preloader build succeeded." -ForegroundColor Green
foreach ($f in $Expected) {
    $h = (Get-FileHash -Algorithm SHA256 -LiteralPath $f).Hash
    Write-Host ("{0}  {1}" -f $h, $f.Substring($Dist.Length + 1))
}
