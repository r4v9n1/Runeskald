<#
.SYNOPSIS
  Offline check, without starting the game: every game method Runeskald patches and every private member it reads by
  reflection exists, with the exact parameter types, in the given game assemblies. Run it after every Valheim update.
  Exit code 0 = all found.
#>
param(
    [Parameter(Mandatory = $true)][string]$ManagedDir,
    # Optional: the built Runeskald.dll, to check its hash formula against the game's own.
    [string]$RuneskaldDll
)

$ErrorActionPreference = "Stop"
if (!(Test-Path -LiteralPath (Join-Path $ManagedDir "assembly_valheim.dll"))) { throw "assembly_valheim.dll not found in $ManagedDir" }

# Resolve the game's own dependencies from the same folder. Loaded from bytes: .NET Framework refuses LoadFrom on a network or cloud drive.
$resolver = [System.ResolveEventHandler] {
    param($s, $e)
    $name = (New-Object System.Reflection.AssemblyName($e.Name)).Name
    $p = Join-Path $ManagedDir "$name.dll"
    if (Test-Path -LiteralPath $p) { return [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($p)) }
    return $null
}
[System.AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)

$asm = [ordered]@{}
foreach ($n in "assembly_valheim", "assembly_guiutils", "assembly_utils", "UnityEngine.CoreModule") { $asm[$n] = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes((Join-Path $ManagedDir "$n.dll"))) }

function T([string]$name) {
    # Game assemblies first; an assembly that cannot list a name (Unity's, under .NET Framework) is skipped.
    foreach ($a in $asm.Values) { try { $t = $a.GetType($name, $false); if ($t) { return $t } } catch { } }
    throw "type $name not found"
}

$all = [System.Reflection.BindingFlags]"Public,NonPublic,Instance,Static,DeclaredOnly"

# Fallback when reflection cannot load a type (the game uses interface methods with bodies, which .NET Framework
# refuses, and PowerShell 7 cannot bind some Unity types): read the metadata tables directly and match the member by
# name and argument count. Needs System.Reflection.Metadata, which PowerShell 7 has.
$meta = @{}
$metaOk = $false
try { Add-Type -AssemblyName System.Reflection.Metadata -ErrorAction Stop; $metaOk = $true } catch { }
if ($metaOk) {
    foreach ($n in "assembly_valheim", "assembly_guiutils", "assembly_utils") {
        $bytes = [System.IO.File]::ReadAllBytes((Join-Path $ManagedDir "$n.dll"))
        $pe = New-Object System.Reflection.PortableExecutable.PEReader -ArgumentList (,[System.Collections.Immutable.ImmutableArray]::Create([byte[]]$bytes))
        $meta[$n] = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    }
}

function MetaHas([string]$typeName, [string]$member, $sig) {
    if (!$metaOk) { return $false }
    foreach ($r in $meta.Values) {
        foreach ($th in $r.TypeDefinitions) {
            $td = $r.GetTypeDefinition($th)
            if ($r.GetString($td.Name) -ne $typeName -or !$td.GetDeclaringType().IsNil) { continue }
            if ($sig -eq "field") {
                foreach ($fh in $td.GetFields()) { if ($r.GetString($r.GetFieldDefinition($fh).Name) -eq $member) { return $true } }
                foreach ($eh in $td.GetEvents()) { if ($r.GetString($r.GetEventDefinition($eh).Name) -eq $member) { return $true } }
                return $false
            }
            foreach ($mh in $td.GetMethods()) {
                $md = $r.GetMethodDefinition($mh)
                if ($r.GetString($md.Name) -ne $member) { continue }
                $br = $r.GetBlobReader($md.Signature)
                [void]$br.ReadSignatureHeader()
                if ($br.ReadCompressedInteger() -eq @($sig).Count) { return $true }
            }
            return $false
        }
    }
    return $false
}
$checks = @(
    # module, type, member, parameter types (null = any overload, field when 'field')
    @("Net",          "ZNet",            "OnNewConnection",    @("ZNetPeer")),
    @("Net",          "ZNet",            "Disconnect",         @("ZNetPeer")),
    @("Net",          "ZNet",            "OnDestroy",          @()),
    @("Net",          "ZNetPeer",        "IsReady",            @()),
    @("Compat",       "ZNet",            "RPC_PeerInfo",       @("ZRpc", "ZPackage")),
    @("Compat",       "FejdStartup",     "ShowConnectError",   @("ZNet+ConnectionStatus")),
    @("Compat",       "ZNet",            "m_connectionStatus", "field"),
    @("Compat",       "FejdStartup",     "OnConnectionFailedOk", @()),
    @("Compat",       "FejdStartup",     "m_connectionFailedPanel", "field"),
    @("Content",      "ObjectDB",        "Awake",              @()),
    @("Content",      "ObjectDB",        "CopyOtherDB",        @("ObjectDB")),
    @("Content",      "ObjectDB",        "UpdateRegisters",    @()),
    @("Content",      "ZNetScene",       "Awake",              @()),
    @("Content",      "ZNetScene",       "m_namedPrefabs",     "field"),
    @("Localization", "Localization",    "SetupLanguage",      @("System.String")),
    @("Localization", "Localization",    "m_instance",         "field"),
    @("Localization", "Localization",    "m_translations",     "field"),
    @("Localization", "Localization",    "m_cache",            "field"),
    @("UI",           "InventoryGui",    "Awake",              @()),
    @("UI",           "InventoryGui",    "Show",               @("Container", "System.Int32")),
    @("UI",           "InventoryGui",    "Hide",               @()),
    @("UI",           "PlayerController","TakeInput",          @("System.Boolean")),
    @("UI",           "Player",          "TakeInput",          @()),
    @("UI",           "InventoryGui",    "IsVisible",          @()),
    @("UI",           "GameCamera",      "UpdateMouseCapture", @()),
    @("Session",      "ZNet",            "Awake",              @()),
    @("Session",      "ZNet",            "IsOpenServer",       @()),
    @("Session",      "Game",            "m_playerInitialSpawn", "field"),
    @("Skills",       "Skills",          "Awake",              @()),
    @("Skills",       "Skills",          "IsSkillValid",       @("Skills+SkillType")),
    @("Skills",       "Skills",          "CheatRaiseSkill",    @("System.String", "System.Single", "System.Boolean")),
    @("Skills",       "Skills",          "CheatResetSkill",    @("System.String")),
    @("Skills",       "Skills",          "GetSkill",           @("Skills+SkillType")),
    @("Skills",       "Skills",          "ResetSkill",         @("Skills+SkillType")),
    @("Input",        "ZInput",          "GetKeyDown",         @("UnityEngine.KeyCode", "System.Boolean")),
    @("Input",        "ZInput",          "GetKey",             @("UnityEngine.KeyCode", "System.Boolean")),
    @("Input",        "ZInput",          "GetKeyUp",           @("UnityEngine.KeyCode", "System.Boolean")),
    @("Input",        "ZInput",          "GetButtonDown",      @("System.String")),
    @("Input",        "Chat",            "HasFocus",           @()),
    @("Input",        "Minimap",         "InTextInput",        @()),
    @("Input",        "TextInput",       "IsVisible",          @()),
    @("Commands",     "Terminal",        "AddString",          @("System.String")),
    @("Commands",     "Terminal",        "commands",           "field"),
    @("Commands",     "Terminal",        "InitTerminal",       @()),
    @("Commands",     "Terminal",        "m_terminalInitialized", "field"),
    @("Map",          "Minimap",         "LoadMapData",        @()),
    @("Map",          "Minimap",         "OnDestroy",          @()),
    @("Map",          "Minimap",         "m_hasGenerated",     "field"),
    @("PlayerData",   "Player",          "Load",               @("ZPackage")),
    @("PlayerData",   "Player",          "Save",               @("ZPackage")),
    @("PlayerData",   "Player",          "m_customData",       "field"),
    @("ItemValues",   "ItemDrop+ItemData", "m_customData",     "field"),
    @("ItemValues",   "ItemDrop+ItemData", "m_shared",         "field"),
    @("ItemValues",   "ItemDrop+ItemData+SharedData", "m_maxStackSize", "field"),
    @("ItemValues",   "ItemDrop+ItemData+SharedData", "m_name", "field"),
    @("WorldData",    "ZNet",            "WorldSaveStarted",   "field"),
    @("Spawns",       "SpawnSystem",     "Awake",              @()),
    @("Spawns",       "SpawnSystem",     "m_spawnLists",       "field"),
    @("Vegetation",   "ZoneSystem",      "SetupLocations",     @()),
    @("Vegetation",   "ZoneSystem",      "m_vegetation",       "field"),
    @("UIEscape",     "Menu",            "Show",               @()),
    @("UIEscape",     "ZInput",          "GetKeyDown",         @("UnityEngine.KeyCode", "System.Boolean")),
    @("UIEscape",     "ZInput",          "GetButtonDown",      @("System.String")),
    @("Admin",        "ZNet",            "GetNetStats",        @("System.Single&", "System.Single&", "System.Int32&", "System.Single&", "System.Single&")),
    @("Admin",        "TextInput",       "m_inputField",       "field"),
    @("Admin",        "InventoryGui",    "m_pvp",              "field"),
    @("Admin",        "InventoryGui",    "m_recipeListScroll", "field")
)

$bad = 0
foreach ($c in $checks) {
    $module, $typeName, $member, $sig = $c
    try {
        $type = T $typeName
        if ($sig -eq "field") {
            $ok = $null -ne $type.GetField($member, $all)
        }
        else {
            $types = [System.Type[]]@($sig | ForEach-Object { if ($_ -like "System.*") { [System.Type]::GetType($_) } else { T $_ } })
            $ok = $null -ne $type.GetMethod($member, $all, $null, $types, $null)
        }
    }
    catch { $ok = $false; $why = $_.Exception.Message }
    $how = ""
    if (!$ok -and $typeName -notlike "*+*" -and (MetaHas $typeName $member $sig)) { $ok = $true; $how = "  (metadata: name and argument count)" }
    elseif (!$ok -and $why) { $member = "$member ($why)" }
    $why = $null
    $label = if ($sig -eq "field") { "$typeName.$member (field)" } else { "$typeName.$member(" + ($sig -join ", ") + ")" }
    if ($ok) { Write-Host ("[ok]   {0,-13} {1}{2}" -f $module, $label, $how) }
    else { Write-Host ("[bad]  {0,-13} {1}" -f $module, $label) -ForegroundColor Red; $bad++ }
}

$total = $checks.Count
if ($RuneskaldDll) {
    # Skill ids and channel hashes must match the game's own GetStableHashCode, or saved skills and old mods break.
    $rs = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($RuneskaldDll))
    $ours = $rs.GetType("Runeskald.Pure.GameHash", $true).GetMethod("Of")
    $game = (T "StringExtensionMethods").GetMethod("GetStableHashCode", [System.Type[]]@([string]))
    foreach ($w in @("", "a", "ab", "abc", "Runecraft", "MyMod.Runecraft", "runeskald/command", "Ærøskøbing ÆØÅ", ("x" * 257))) {
        $total++
        $a = $ours.Invoke($null, @($w)); $b = $game.Invoke($null, @($w))
        $label = "GameHash.Of('" + $(if ($w.Length -gt 20) { $w.Substring(0, 20) + "..." } else { $w }) + "') = $a, game = $b"
        if ($a -eq $b) { Write-Host ("[ok]   {0,-13} {1}" -f "Hash", $label) }
        else { Write-Host ("[bad]  {0,-13} {1}" -f "Hash", $label) -ForegroundColor Red; $bad++ }
    }
}

Write-Host ""
Write-Host ("Game member check: {0} of {1} found." -f ($total - $bad), $total)
exit $(if ($bad -eq 0) { 0 } else { 1 })
