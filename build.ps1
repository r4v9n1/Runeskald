param(
    [string]$Configuration = "Release",
    [switch]$SkipTests,
    # The game's valheim_Data\Managed folder and BepInEx\core folder (see README "Building").
    [string]$ManagedDir = $env:RUNESKALD_MANAGED_DIR,
    [string]$BepInExDir = $env:RUNESKALD_BEPINEX_DIR,
    # Where build output goes (never inside the source tree).
    [string]$OutDir = $(if ($env:RUNESKALD_OUT_DIR) { $env:RUNESKALD_OUT_DIR } else { Join-Path $env:LOCALAPPDATA "Runeskald-build" })
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$WorkspaceRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrEmpty($ManagedDir)) { throw "Give -ManagedDir (valheim_Data\Managed) or set RUNESKALD_MANAGED_DIR." }
if ([string]::IsNullOrEmpty($BepInExDir)) { throw "Give -BepInExDir (BepInEx\core) or set RUNESKALD_BEPINEX_DIR." }
$LocalRoot = $OutDir
$ObjDir = Join-Path $LocalRoot "obj"
$DistDir = Join-Path $LocalRoot "dist"
$TestObjDir = Join-Path $LocalRoot "tests-obj"
$TestDir = Join-Path $LocalRoot "tests"
$ProjectFile = Join-Path $WorkspaceRoot "Runeskald.csproj"
$TestProject = Join-Path $WorkspaceRoot "tests\Runeskald.Tests.csproj"
$DllPath = Join-Path $DistDir "Runeskald.dll"

function Require-File([string]$Path, [string]$Label) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "$Label missing: $Path" }
}

foreach ($Name in @("assembly_valheim", "assembly_utils", "assembly_guiutils", "Newtonsoft.Json", "SoftReferenceableAssets", "Splatform", "com.rlabrecque.steamworks.net",
        "UnityEngine", "UnityEngine.CoreModule", "UnityEngine.AssetBundleModule", "UnityEngine.ImageConversionModule",
        "UnityEngine.UI", "UnityEngine.UIModule", "UnityEngine.IMGUIModule", "UnityEngine.TextRenderingModule", "Unity.TextMeshPro",
        "netstandard")) {
    Require-File (Join-Path $ManagedDir "$Name.dll") "Game reference"
}
Require-File (Join-Path $BepInExDir "BepInEx.dll") "BepInEx reference"
Require-File (Join-Path $BepInExDir "0Harmony.dll") "Harmony reference"
Require-File $ProjectFile "Project file"

if (!(Get-Command dotnet -ErrorAction SilentlyContinue)) { throw "dotnet SDK is required." }

New-Item -ItemType Directory -Force -Path $ObjDir, $DistDir, $TestObjDir, $TestDir | Out-Null

# Pure tests first: wire format, limits, compatibility rules and codecs. No game needed.
if (!$SkipTests) {
    $TestExe = Join-Path $TestDir "Runeskald.Tests.exe"
    if (Test-Path -LiteralPath $TestExe) { Remove-Item -LiteralPath $TestExe -Force }
    & dotnet build $TestProject -c $Configuration -p:BaseIntermediateOutputPath="$TestObjDir\" -p:OutputPath="$TestDir\" --no-incremental
    if ($LASTEXITCODE -ne 0) { throw "Runeskald tests build failed with exit code $LASTEXITCODE." }
    Require-File $TestExe "Fresh test build"
    & $TestExe
    if ($LASTEXITCODE -ne 0) { throw "Runeskald tests failed (exit code $LASTEXITCODE)." }
}

# The xml help and pdb symbols ship with the DLL: remove all three so none can be left from an older build.
$XmlPath = [IO.Path]::ChangeExtension($DllPath, ".xml")
$PdbPath = [IO.Path]::ChangeExtension($DllPath, ".pdb")
foreach ($old in $DllPath, $XmlPath, $PdbPath) { if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force } }

& dotnet build $ProjectFile `
    -c $Configuration `
    -p:GameManagedDir="$ManagedDir" `
    -p:BepInExCoreDir="$BepInExDir" `
    -p:BaseIntermediateOutputPath="$ObjDir\" `
    -p:GenerateTargetFrameworkAttribute=false `
    -p:OutputPath="$DistDir\" `
    --no-incremental

if ($LASTEXITCODE -ne 0) { throw "Runeskald build failed with exit code $LASTEXITCODE." }

Require-File $DllPath "Fresh Runeskald build output"
Require-File $XmlPath "Fresh Runeskald API documentation"
Require-File $PdbPath "Fresh Runeskald debug symbols"
if ((Get-Item -LiteralPath $DllPath).Length -le 0) { throw "Runeskald build output is empty." }

# ---- Runeskald Preloader (part of Runeskald since 1.2.0) ----
# One version for both: the preloader's Names.Version must equal the package version in thunderstore\manifest.json.
$PreloaderRoot = Join-Path $WorkspaceRoot "preloader"
$PackageVersion = [string](Get-Content -LiteralPath (Join-Path $WorkspaceRoot "thunderstore\manifest.json") -Raw | ConvertFrom-Json).version_number
$sharedText = Get-Content -LiteralPath (Join-Path $PreloaderRoot "src\Shared\Shared.cs") -Raw
$preloaderVersion = [regex]::Match($sharedText, 'public const string Version = "([^"]+)"').Groups[1].Value
if ($preloaderVersion -ne $PackageVersion) { throw "Runeskald Preloader version '$preloaderVersion' (preloader\src\Shared\Shared.cs) must equal the Runeskald version '$PackageVersion'." }
$preloaderArgs = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", (Join-Path $PreloaderRoot "build.ps1"), "-Configuration", $Configuration, "-ManagedDir", $ManagedDir, "-BepInExDir", $BepInExDir, "-OutDir", (Join-Path $LocalRoot "preloader"))
if ($SkipTests) { $preloaderArgs += "-SkipTests" }
& (Get-Process -Id $PID).Path @preloaderArgs
if ($LASTEXITCODE -ne 0) { throw "Runeskald Preloader build failed with exit code $LASTEXITCODE." }

Write-Host "[PASS] Runeskald build succeeded." -ForegroundColor Green
Write-Host ("DLL: " + $DllPath)
Get-FileHash -Algorithm SHA256 -LiteralPath $DllPath | ForEach-Object { Write-Host ("SHA256: " + $_.Hash) }
