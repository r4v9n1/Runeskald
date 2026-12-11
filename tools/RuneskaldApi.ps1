# Runeskald public API guard. Dot-source this file.
# Get-RuneskaldPublicApi lists every public type and every public or protected member of a Runeskald.dll as one line each.
# Compare-RuneskaldApi compares two such lists the way the .NET library change rules do: a removed or changed line, or an
# abstract member added to a type others can extend, breaks mods built against the older Runeskald. A break is allowed only
# with a higher MAJOR version (Semantic Versioning rule 8), from 0.x on, because the R4V9N1 mods accept any newer Runeskald.
# Windows PowerShell 5.1 compatible. Needs Mono.Cecil (BepInEx\core\Mono.Cecil.dll).

function Import-RuneskaldCecil([string]$CecilPath) {
    if (-not ('Mono.Cecil.AssemblyDefinition' -as [type])) {
        if (-not $CecilPath -or -not (Test-Path -LiteralPath $CecilPath)) { throw "Mono.Cecil.dll is needed to read the Runeskald API: '$CecilPath'." }
        [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($CecilPath)) | Out-Null
    }
}

function Format-RuneskaldApiDefault($Value) {
    # a default value as C# writes it, so null and "" differ (both printed empty before) and the API reference
    # (tools\RuneskaldDocs.ps1) can show it; enum defaults stay numbers
    if ($null -eq $Value) { return 'null' }
    if ($Value -is [string]) { return '"' + $Value + '"' }
    if ($Value -is [bool]) { return $(if ($Value) { 'true' } else { 'false' }) }
    if ($Value -is [single] -or $Value -is [double]) { return $Value.ToString([Globalization.CultureInfo]::InvariantCulture) }
    return [string]$Value
}

function Get-RuneskaldPublicApi([string]$DllPath, [string]$CecilPath) {
    Import-RuneskaldCecil $CecilPath
    $lines = New-Object 'System.Collections.Generic.List[string]'
    $assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($DllPath)
    try {
        $pending = New-Object 'System.Collections.Generic.Queue[object]'
        foreach ($t in $assembly.MainModule.Types) { if ($t.IsPublic) { $pending.Enqueue($t) } }
        while ($pending.Count -gt 0) {
            $t = $pending.Dequeue()
            if ($t.Name.Contains('<')) { continue }
            $visibleCtor = @($t.Methods | Where-Object { $_.IsConstructor -and -not $_.IsStatic -and ($_.IsPublic -or $_.IsFamily -or $_.IsFamilyOrAssembly) }).Count -gt 0
            $kind = if ($t.IsInterface) { 'interface' } elseif ($t.IsEnum) { 'enum' } elseif ($t.IsValueType) { 'struct' } elseif ($t.BaseType -and $t.BaseType.FullName -eq 'System.MulticastDelegate') { 'delegate' } else { 'class' }
            $flags = @($kind)
            if ($t.IsAbstract -and $t.IsSealed) { $flags += 'static' } elseif ($t.IsSealed) { $flags += 'sealed' } elseif ($t.IsAbstract -and -not $t.IsInterface) { $flags += 'abstract' }
            if (-not $t.IsSealed -and ($t.IsInterface -or $visibleCtor)) { $flags += 'extensible' }
            $base = if ($t.BaseType) { $t.BaseType.FullName } else { '' }
            $ifaces = @($t.Interfaces | ForEach-Object { $_.InterfaceType.FullName } | Sort-Object) -join ','
            $lines.Add("type $($t.FullName) [$($flags -join ' ')] : $base$(if ($ifaces) { " ; $ifaces" })")
            $protectedSeen = -not $t.IsSealed
            foreach ($m in $t.Methods) {
                if ($m.Name.Contains('<')) { continue }
                $access = if ($m.IsPublic) { 'public' } elseif ($protectedSeen -and ($m.IsFamily -or $m.IsFamilyOrAssembly)) { 'protected' } else { $null }
                if (-not $access) { continue }
                $params = @($m.Parameters | ForEach-Object {
                    $p = "$($_.ParameterType.FullName) $($_.Name)"
                    if ($_.IsOptional -and $_.HasConstant) { $p += ' = ' + (Format-RuneskaldApiDefault $_.Constant) }
                    $p
                }) -join ', '
                $generic = if ($m.HasGenericParameters) { '<' + (@($m.GenericParameters | ForEach-Object { $_.Name }) -join ',') + '>' } else { '' }
                $mflags = @($access)
                if ($m.IsStatic) { $mflags += 'static' }
                if ($m.IsAbstract) { $mflags += 'abstract' } elseif ($m.IsVirtual -and -not $m.IsFinal -and -not $t.IsSealed) { $mflags += 'virtual' }
                $lines.Add("method $($t.FullName)::$($m.Name)$generic($params) : $($m.ReturnType.FullName) [$($mflags -join ' ')]")
            }
            foreach ($f in $t.Fields) {
                if ($f.Name.Contains('<') -or $f.IsSpecialName) { continue }
                $access = if ($f.IsPublic) { 'public' } elseif ($protectedSeen -and ($f.IsFamily -or $f.IsFamilyOrAssembly)) { 'protected' } else { $null }
                if (-not $access) { continue }
                $fflags = @($access)
                if ($f.IsStatic -and -not $f.HasConstant) { $fflags += 'static' }
                if ($f.IsInitOnly) { $fflags += 'readonly' }
                if ($f.HasConstant) { $fflags += "const=$([string]$f.Constant)" }
                $lines.Add("field $($t.FullName)::$($f.Name) : $($f.FieldType.FullName) [$($fflags -join ' ')]")
            }
            foreach ($n in $t.NestedTypes) {
                if ($n.IsNestedPublic -or ($protectedSeen -and ($n.IsNestedFamily -or $n.IsNestedFamilyOrAssembly))) { $pending.Enqueue($n) }
            }
        }
    } finally { $assembly.Dispose() }
    return @($lines | Sort-Object -Unique -CaseSensitive)
}

# The plugin's own version constants change on every release by design: they are compared without their value.
$RuneskaldVersionConstant = '^(field Runeskald\.RuneskaldPlugin::(?:Plugin)?Version : System\.String \[[^\]]*?)const=[^\]]*\]$'

function Compare-RuneskaldApi([string[]]$Baseline, [string]$BaselineVersion, [string[]]$Current, [string]$CurrentVersion) {
    $Baseline = @($Baseline | ForEach-Object { $_ -replace $RuneskaldVersionConstant, '$1const=<version>]' })
    $Current = @($Current | ForEach-Object { $_ -replace $RuneskaldVersionConstant, '$1const=<version>]' })
    $base = New-Object 'System.Collections.Generic.HashSet[string]' (, [string[]]@($Baseline))
    $now = New-Object 'System.Collections.Generic.HashSet[string]' (, [string[]]@($Current))
    $removed = @($Baseline | Where-Object { -not $now.Contains($_) })
    $added = @($Current | Where-Object { -not $base.Contains($_) })
    # A type others can extend in the baseline (unsealed with a visible constructor, or an interface) breaks them when it gains an abstract member.
    $extensible = @{}
    foreach ($line in $Baseline) { if ($line -match '^type (\S+) \[[^\]]*\bextensible\b') { $extensible[$Matches[1]] = $true } }
    $addedAbstract = @($added | Where-Object { $_ -match '^method (\S+?)::.*\[[^\]]*\babstract\b' -and $extensible.ContainsKey($Matches[1]) })
    $breaks = @($removed) + @($addedAbstract)
    $majorUp = ([version]$CurrentVersion).Major -gt ([version]$BaselineVersion).Major
    [pscustomobject]@{
        Removed       = $removed
        AddedAbstract = $addedAbstract
        Added         = $added
        Breaking      = $breaks.Count -gt 0
        Allowed       = ($breaks.Count -eq 0) -or $majorUp
        Summary       = "Runeskald API $BaselineVersion -> ${CurrentVersion}: $($removed.Count) removed or changed, $($addedAbstract.Count) abstract added to extensible types, $($added.Count) added; " +
                        $(if ($breaks.Count -eq 0) { 'no break' } elseif ($majorUp) { 'breaks allowed by the MAJOR version bump' } else { 'BREAKS without a MAJOR version bump' })
    }
}

# The newest release at or below the given version: releases\<version>\R4V9N1-Runeskald-<version>.zip. Returns $null when there is none.
function Find-RuneskaldBaselineRelease([string]$ReleasesRoot, [string]$Version, [string]$PackageId = 'R4V9N1-Runeskald') {
    if (-not (Test-Path -LiteralPath $ReleasesRoot)) { return $null }
    $best = $null
    foreach ($dir in Get-ChildItem -LiteralPath $ReleasesRoot -Directory) {
        $v = $null
        if (-not [version]::TryParse($dir.Name, [ref]$v)) { continue }
        if ($v -gt [version]$Version) { continue }
        $zip = Join-Path $dir.FullName "$PackageId-$($dir.Name).zip"
        if (-not (Test-Path -LiteralPath $zip)) { continue }
        if ($null -eq $best -or $v -gt $best.Version) { $best = [pscustomobject]@{ Version = $v; Zip = $zip } }
    }
    return $best
}
