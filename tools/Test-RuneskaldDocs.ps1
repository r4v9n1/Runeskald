# Tests for tools\RuneskaldDocs.ps1. Windows PowerShell 5.1:
#   powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\Test-RuneskaldDocs.ps1 [-ApiPath <api-public.txt> -XmlPath <Runeskald.xml>]
# With -ApiPath and -XmlPath the real files are also read: every XML summary of a public type or member must reach the page,
# and every Runeskald Type.Member named in the README's C# examples must exist in the API, and docs\runs-where.json must
# have an entry for every public type and none for a type that is gone.
param([string]$ApiPath, [string]$XmlPath, [string]$ReadmePath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'README.md'),
      [string]$RunsWherePath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'docs\runs-where.json'))
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'RuneskaldDocs.ps1')
$failed = 0; $passed = 0
function Check([string]$Name, [bool]$Ok) {
    if ($Ok) { $script:passed++; Write-Host "ok   $Name" } else { $script:failed++; Write-Host "BAD  $Name" }
}

$api = @(
    'type Runeskald.Net.Box [class sealed] : System.Object',
    'method Runeskald.Net.Box::.ctor() : System.Void [public]',
    'method Runeskald.Net.Box::get_Size() : System.Int32 [public static]',
    'method Runeskald.Net.Box::set_Size(System.Int32 value) : System.Void [public static]',
    'method Runeskald.Net.Box::add_Opened(System.Action`1<Runeskald.Net.Box> value) : System.Void [public]',
    'method Runeskald.Net.Box::remove_Opened(System.Action`1<Runeskald.Net.Box> value) : System.Void [public]',
    'method Runeskald.Net.Box::Put(System.String name) : System.Void [public]',
    'method Runeskald.Net.Box::Put(System.String name, System.Collections.Generic.IDictionary`2<System.String,System.Int32> extra = ) : System.Void [public]',
    'method Runeskald.Net.Box::Get<T>(System.String name) : T [public static]',
    'method Runeskald.Net.Box::Copy(System.String sourceName, System.String newName) : Runeskald.Net.Box [public static]',
    'method Runeskald.Net.Box::Copy(Runeskald.Net.Box source, System.String newName) : Runeskald.Net.Box [public static]',
    'method Runeskald.Net.Box::Arg(System.Int32 index, System.String fallback = "", System.Boolean trim = true, System.Object tag = null) : System.String [public]',
    'method Runeskald.Net.Box::TryRead(System.Byte[] data, System.String& error) : System.Boolean [public static]',
    'field Runeskald.Net.Box::Color : System.Nullable`1<UnityEngine.Color> [public]',
    'field Runeskald.Net.Box::Id : System.String [public const=box]',
    'type Runeskald.Net.Box/Part [class sealed] : System.Object',
    'field Runeskald.Net.Box/Part::Weight : System.Single [public]',
    'type Runeskald.Pure.Mode [enum sealed] : System.Enum',
    'field Runeskald.Pure.Mode::Off : Runeskald.Pure.Mode [public const=0]',
    'field Runeskald.Pure.Mode::On : Runeskald.Pure.Mode [public const=1]'
)
$xml = @'
<?xml version="1.0"?>
<doc><assembly><name>Runeskald</name></assembly><members>
<member name="T:Runeskald.Net.Box"><summary>A box. See <see cref="M:Runeskald.Net.Box.Put(System.String)"/>.</summary></member>
<member name="P:Runeskald.Net.Box.Size"><summary>How big.</summary></member>
<member name="E:Runeskald.Net.Box.Opened"><summary>Fired when opened.</summary></member>
<member name="M:Runeskald.Net.Box.Put(System.String)"><summary>Puts one.</summary></member>
<member name="M:Runeskald.Net.Box.Put(System.String,System.Collections.Generic.IDictionary{System.String,System.Int32})"><summary>Puts one with <paramref name="extra"/>.</summary></member>
<member name="M:Runeskald.Net.Box.Get``1(System.String)"><summary>Gets one as <c>T</c>.</summary><returns>The item.</returns></member>
<member name="M:Runeskald.Net.Box.Copy(Runeskald.Net.Box,System.String)"><summary>Copies a box.</summary></member>
<member name="M:Runeskald.Net.Box.Copy(System.String,System.String)"><summary>Copies the box named <paramref name="sourceName"/>.</summary></member>
<member name="F:Runeskald.Net.Box.Color"><summary>Tint.</summary></member>
<member name="T:Runeskald.Net.Box.Part"><summary>One part.</summary></member>
<member name="F:Runeskald.Net.Box.Part.Weight"><summary>Mass in kg.</summary></member>
<member name="T:Runeskald.Pure.Mode"><summary>On or off.</summary></member>
</members></doc>
'@
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('runeskald-docs-test-' + [Guid]::NewGuid().ToString('N') + '.xml')
[IO.File]::WriteAllText($tmp, $xml)
try { $md = ConvertTo-RuneskaldApiReference $api $tmp } finally { Remove-Item -LiteralPath $tmp -Force }
$lines = $md -split "`n"
function Has([string]$Text) { return @($lines | Where-Object { $_ -ceq $Text }).Count -eq 1 }

Check 'type summary with see cref' (Has 'A box. See `Box.Put`.')
Check 'constructor' (Has '- `new Box()`')
Check 'property folded from get_/set_ with its summary' (Has '- `static int Size { get; set; }` - How big.')
Check 'event folded from add_/remove_ with its summary' (Has '- `event Action<Box> Opened` - Fired when opened.')
Check 'overload 1 matched by parameter count' (Has '- `void Put(string name)` - Puts one.')
Check 'overload 2 with generic parameter, default and paramref' (Has '- `void Put(string name, IDictionary<string, int> extra = null)` - Puts one with `extra`.')
Check 'generic method matched to its ``1 ID, with returns' (Has '- `static T Get<T>(string name)` - Gets one as `T`. Returns: The item.')
Check 'same-count overloads matched by parameter types' ((Has '- `static Box Copy(Box source, string newName)` - Copies a box.') -and (Has '- `static Box Copy(string sourceName, string newName)` - Copies the box named `sourceName`.'))
Check 'defaults written as C# literals' (Has '- `string Arg(int index, string fallback = "", bool trim = true, object tag = null)`')
Check 'by-ref parameter and array' (Has '- `static bool TryRead(byte[] data, ref string error)`')
Check 'Nullable shown as T?' (Has '- `Color? Color` - Tint.')
Check 'string constant quoted' (Has '- `const string Id = "box"`')
Check 'nested type named Outer.Inner with its member' ((Has '### Box.Part') -and (Has '- `float Weight` - Mass in kg.'))
Check 'enum values with numbers' ((Has '- `Off = 0`') -and (Has '- `On = 1`'))
Check 'Pure namespace listed last' ($md.IndexOf('## Runeskald.Pure') -gt $md.IndexOf('## Runeskald.Net'))
Check 'same input gives the same page' ($md -ceq (& { $t2 = Join-Path ([IO.Path]::GetTempPath()) ('runeskald-docs-test-' + [Guid]::NewGuid().ToString('N') + '.xml'); [IO.File]::WriteAllText($t2, $xml); try { ConvertTo-RuneskaldApiReference $api $t2 } finally { Remove-Item -LiteralPath $t2 -Force } }))
$threw = $false; try { [void](ConvertTo-RuneskaldApiReference @('nonsense line') (Join-Path $PSScriptRoot 'RuneskaldDocs.ps1')) } catch { $threw = $true }
Check 'unreadable API line is refused' $threw

# Runs-where manifest: one quoted line under each type, nested types use their outer type, Namespace.* covers
# a namespace, and missing or stale entries are listed.
$rwJson = '{"types":{"Runeskald.Net.Box":{"runs":"the server","needs":"the server only","vanillaSafe":true,"why":"Nothing is sent.","source":"src/Box.cs:1"},"Runeskald.Pure.*":{"runs":"any","needs":"the calling machine only","vanillaSafe":false,"why":"test entry","source":"src/Pure"}}}'
$rwTmp = Join-Path ([IO.Path]::GetTempPath()) ('runeskald-rw-test-' + [Guid]::NewGuid().ToString('N') + '.json')
[IO.File]::WriteAllText($rwTmp, $rwJson)
try { $rw = Read-RuneskaldRunsWhere $rwTmp } finally { Remove-Item -LiteralPath $rwTmp -Force }
$t3 = Join-Path ([IO.Path]::GetTempPath()) ('runeskald-docs-test-' + [Guid]::NewGuid().ToString('N') + '.xml')
[IO.File]::WriteAllText($t3, $xml)
try { $mdRw = ConvertTo-RuneskaldApiReference $api $t3 $rw } finally { Remove-Item -LiteralPath $t3 -Force }
$rwLines = @($mdRw -split "`n")
$boxLine = '> Runs on: the server. Needs Runeskald on: the server only. Vanilla-safe: yes, Nothing is sent.'
Check 'runs-where line under a type, after its summary' (($rwLines | Where-Object { $_ -ceq $boxLine }).Count -eq 2 -and $mdRw.IndexOf($boxLine) -gt $mdRw.IndexOf('A box. See'))
Check 'nested type uses its outer type entry, Namespace.* covers a namespace' (($rwLines | Where-Object { $_ -ceq '> Runs on: any. Needs Runeskald on: the calling machine only. Vanilla-safe: no, test entry.' }).Count -eq 1)
Check 'no manifest, no runs-where lines' (-not ($md -match '(?m)^> Runs on:'))
$rwCheck = Test-RuneskaldRunsWhere $api $rw
Check 'complete manifest: nothing missing, nothing stale' ($rwCheck.Missing.Count -eq 0 -and $rwCheck.Stale.Count -eq 0)
$rw2 = @{}; foreach ($k in $rw.Keys) { $rw2[$k] = $rw[$k] }; $rw2.Remove('Runeskald.Net.Box'); $rw2['Runeskald.Net.Gone'] = $rw['Runeskald.Net.Box']
$rwCheck2 = Test-RuneskaldRunsWhere $api $rw2
Check 'missing type and its nested type listed, stale entry listed' ((($rwCheck2.Missing -join ',') -ceq 'Runeskald.Net.Box,Runeskald.Net.Box/Part') -and (($rwCheck2.Stale -join ',') -ceq 'Runeskald.Net.Gone'))
$bad = Join-Path ([IO.Path]::GetTempPath()) ('runeskald-rw-test-' + [Guid]::NewGuid().ToString('N') + '.json')
[IO.File]::WriteAllText($bad, '{"types":{"Runeskald.Net.Box":{"runs":"x","needs":"y","vanillaSafe":"yes","why":"z","source":"s"}}}')
$threw = $false; try { [void](Read-RuneskaldRunsWhere $bad) } catch { $threw = $_.Exception.Message -match 'vanillaSafe' } finally { Remove-Item -LiteralPath $bad -Force }
Check 'entry without a true/false vanillaSafe is refused' $threw

if ($ApiPath -and $XmlPath) {
    $realApi = [IO.File]::ReadAllLines($ApiPath)
    $page = ConvertTo-RuneskaldApiReference $realApi $XmlPath
    $apiText = ($realApi -join "`n")
    $doc = New-Object System.Xml.XmlDocument; $doc.PreserveWhitespace = $true; $doc.Load($XmlPath)
    $public = 0; $lost = New-Object System.Collections.Generic.List[string]
    foreach ($m in $doc.SelectNodes('/doc/members/member')) {
        $id = $m.GetAttribute('name'); $summary = Get-RuneskaldDocsText $m.SelectSingleNode('summary')
        if (-not $summary) { continue }
        $key = $id.Substring(2); $p = $key.IndexOf('('); if ($p -ge 0) { $key = $key.Substring(0, $p) }
        $key = $key -replace '``\d+$', ''
        if ($id.StartsWith('T:')) { $isPublic = $apiText -match ('(?m)^type ' + [regex]::Escape($key) + ' ') -or $apiText -match ('(?m)^type ' + [regex]::Escape(($key -replace '\.([^.]+)$', '/$1')) + ' ') }
        else {
            $dot = $key.LastIndexOf('.'); $owner = $key.Substring(0, $dot); $name = $key.Substring($dot + 1).Replace('#ctor', '.ctor')
            $owners = @([regex]::Escape($owner), [regex]::Escape(($owner -replace '\.([^.]+)$', '/$1')))
            $isPublic = $false
            foreach ($o in $owners) { if ($apiText -match ('(?m)^(field|method) ' + $o + '::(get_|set_|add_|remove_)?' + [regex]::Escape($name) + '(<[^>]+>)?[ (]')) { $isPublic = $true } }
        }
        if (-not $isPublic) { continue }
        $public++
        if ($page.IndexOf($summary, [StringComparison]::Ordinal) -lt 0) { $lost.Add($id) }
    }
    Check "real files: $public public summaries, all on the page" ($public -gt 150 -and $lost.Count -eq 0)
    $lost | Select-Object -First 10 | ForEach-Object { Write-Host "     missing: $_" }
    $typeCount = @($realApi | Where-Object { $_ -match '^\W?type ' }).Count
    Check "real files: all $typeCount public types have a heading" (([regex]::Matches($page, '(?m)^### ')).Count -eq $typeCount)
    if (Test-Path -LiteralPath $RunsWherePath) {
        $realRw = Read-RuneskaldRunsWhere $RunsWherePath
        $realCheck = Test-RuneskaldRunsWhere $realApi $realRw
        Check "runs-where: every one of $typeCount public types has an entry" ($realCheck.Missing.Count -eq 0)
        $realCheck.Missing | ForEach-Object { Write-Host "     no entry: $_" }
        Check "runs-where: no entry names a type that is gone" ($realCheck.Stale.Count -eq 0)
        $realCheck.Stale | ForEach-Object { Write-Host "     stale entry: $_" }
        $pageRw = ConvertTo-RuneskaldApiReference $realApi $XmlPath $realRw
        Check "runs-where: one line under each of the $typeCount types" (([regex]::Matches($pageRw, '(?m)^> Runs on: ')).Count -eq $typeCount)
        foreach ($name in 'Runeskald.Worldgen.Spawns', 'Runeskald.Worldgen.Vegetation', 'Runeskald.Content.Items', 'Runeskald.Content.Recipes', 'Runeskald.Content.Pieces', 'Runeskald.Content.StatusEffects') {
            Check "runs-where: $name is marked not vanilla-safe" ($realRw.ContainsKey($name) -and -not $realRw[$name].vanillaSafe)
        }
    }
    else { Check "runs-where: $RunsWherePath exists" $false }

    # README examples: Type.Member where Type is a Runeskald type must name a public member (or enum value) of it
    $shortTypes = @{}
    foreach ($l in $realApi) { $tm = [regex]::Match($l, '^\W?type (\S+) '); if ($tm.Success) { $full = $tm.Groups[1].Value; $shortTypes[($full -replace '^.*[./]', '')] = $full } }
    $readme = [IO.File]::ReadAllText($ReadmePath)
    $code = (@([regex]::Matches($readme, '(?s)```csharp(.*?)```') | ForEach-Object { $_.Groups[1].Value }) -join "`n")
    $named = 0; $unknown = New-Object System.Collections.Generic.List[string]
    foreach ($ref in @([regex]::Matches($code, '\b([A-Z]\w+)\.([A-Z]\w+)\b') | ForEach-Object { $_.Value } | Sort-Object -Unique)) {
        $typeName, $member = $ref.Split('.')
        if (-not $shortTypes.ContainsKey($typeName)) { continue }
        $named++
        $o = [regex]::Escape($shortTypes[$typeName])
        if ($apiText -notmatch ('(?m)^(field|method) ' + $o + '::(get_|add_)?' + [regex]::Escape($member) + '(<[^>]+>)?[ (]')) { $unknown.Add($ref) }
    }
    Check "README examples: $named Runeskald names, all in the API" ($named -ge 15 -and $unknown.Count -eq 0)
    $unknown | ForEach-Object { Write-Host "     not in the API: $_" }
}

Write-Host "Runeskald docs tests: $passed passed, $failed failed."
if ($failed -gt 0) { exit 1 }
