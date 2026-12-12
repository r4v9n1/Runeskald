# Runeskald API reference. Dot-source this file.
# ConvertTo-RuneskaldApiReference turns the public API list (Get-RuneskaldPublicApi in tools\RuneskaldApi.ps1) and the
# compiler's Runeskald.xml into one Markdown page, docs\API.md. Nothing in the page is written by hand, so it always matches
# the code: package.ps1 rebuilds it on every package run and refuses the package when the committed page differs.
# XML ID strings (T:, F:, P:, M:, E:, constructors as #ctor) follow the C# compiler's rules (Microsoft Learn, "XML
# documentation comments", ID strings). Overloads are matched by their parameter ID string, by count only when that is unique. Windows PowerShell 5.1 compatible.

$script:RuneskaldDocsAliases = @{
    'System.String' = 'string'; 'System.Int32' = 'int'; 'System.Int64' = 'long'; 'System.UInt32' = 'uint'; 'System.UInt64' = 'ulong'
    'System.Int16' = 'short'; 'System.UInt16' = 'ushort'; 'System.Byte' = 'byte'; 'System.SByte' = 'sbyte'; 'System.Boolean' = 'bool'
    'System.Single' = 'float'; 'System.Double' = 'double'; 'System.Object' = 'object'; 'System.Void' = 'void'; 'System.Char' = 'char'
}

function Format-RuneskaldDocsType([string]$Name) {
    # 'System.Collections.Generic.IDictionary`2<System.String,System.Object>' -> 'IDictionary<string, object>'
    $sb = New-Object System.Text.StringBuilder
    $token = New-Object System.Text.StringBuilder
    $flush = {
        if ($token.Length -gt 0) {
            $t = $token.ToString(); [void]$token.Clear()
            $suffix = ''; $prefix = ''
            if ($t.EndsWith('&')) { $prefix = 'ref '; $t = $t.Substring(0, $t.Length - 1) }
            while ($t.EndsWith('[]')) { $suffix = '[]' + $suffix; $t = $t.Substring(0, $t.Length - 2) }
            if ($script:RuneskaldDocsAliases.ContainsKey($t)) { $t = $script:RuneskaldDocsAliases[$t] }
            else {
                $tick = $t.IndexOf('`'); if ($tick -ge 0) { $t = $t.Substring(0, $tick) }
                $t = $t.Replace('/', '+')
                $dot = $t.LastIndexOf('.'); if ($dot -ge 0) { $t = $t.Substring($dot + 1) }
                $t = $t.Replace('+', '.')
            }
            [void]$sb.Append($prefix + $t + $suffix)
        }
    }
    foreach ($ch in $Name.ToCharArray()) {
        if ($ch -eq '<' -or $ch -eq '>' -or $ch -eq ',') {
            & $flush
            if ($ch -eq ',') { [void]$sb.Append(', ') } else { [void]$sb.Append($ch) }
        } else { [void]$token.Append($ch) }
    }
    & $flush
    $s = $sb.ToString()
    # Nullable<T> -> T?
    $m = [regex]::Match($s, '^Nullable<(.+)>$'); if ($m.Success) { $s = $m.Groups[1].Value + '?' }
    return $s
}

function Split-RuneskaldDocsParams([string]$Text) {
    # split 'A a, IDictionary`2<B,C> d = x' on commas outside <...>
    $parts = New-Object System.Collections.Generic.List[string]
    if (-not $Text.Trim()) { return ,$parts }
    $depth = 0; $start = 0
    for ($i = 0; $i -lt $Text.Length; $i++) {
        $c = $Text[$i]
        if ($c -eq '<') { $depth++ } elseif ($c -eq '>') { $depth-- }
        elseif ($c -eq ',' -and $depth -eq 0) { $parts.Add($Text.Substring($start, $i - $start).Trim()); $start = $i + 1 }
    }
    $parts.Add($Text.Substring($start).Trim())
    return ,$parts
}

function Format-RuneskaldDocsParam([string]$Param) {
    # 'Type name = value'; an empty default (null) arrives as 'Type name =' after the list split trims it
    $default = $null
    $dm = [regex]::Match($Param, '^(.*?) =(?: (.*))?$')
    if ($dm.Success) { $default = $dm.Groups[2].Value; $Param = $dm.Groups[1].Value }
    $sp = $Param.LastIndexOf(' ')
    $out = (Format-RuneskaldDocsType $Param.Substring(0, $sp)) + ' ' + $Param.Substring($sp + 1)
    if ($null -ne $default) { $out += ' = ' + $(if ($default -eq '') { 'null' } else { $default }) }
    return $out
}

function Get-RuneskaldDocsText([System.Xml.XmlNode]$Node) {
    if ($null -eq $Node) { return '' }
    $sb = New-Object System.Text.StringBuilder
    foreach ($child in $Node.ChildNodes) {
        if ($child.NodeType -eq [System.Xml.XmlNodeType]::Text -or $child.NodeType -eq [System.Xml.XmlNodeType]::CDATA) { [void]$sb.Append($child.Value); continue }
        if ($child.NodeType -ne [System.Xml.XmlNodeType]::Element) { continue }
        switch ($child.LocalName) {   # LocalName: PowerShell maps a name attribute onto .Name
            'see' {
                $ref = $child.GetAttribute('cref'); if (-not $ref) { $ref = $child.GetAttribute('langword') }
                if ($child.InnerText) { $ref = $child.InnerText }
                $ref = [regex]::Replace($ref, '^[A-Z]:', ''); $ref = [regex]::Replace($ref, '\(.*$', '')
                $parts = $ref.Split('.'); $short = if ($parts.Count -ge 2 -and $ref -match '^[A-Z]') { $parts[$parts.Count - 2] + '.' + $parts[$parts.Count - 1] } else { $parts[$parts.Count - 1] }
                if ($ref -cmatch '^[a-z]+$') { $short = $ref }
                [void]$sb.Append('`' + $short.Replace('#ctor', 'new') + '`')
            }
            'paramref' { [void]$sb.Append('`' + $child.GetAttribute('name') + '`') }
            'typeparamref' { [void]$sb.Append('`' + $child.GetAttribute('name') + '`') }
            'c' { [void]$sb.Append('`' + $child.InnerText + '`') }
            'para' { [void]$sb.Append(' ' + (Get-RuneskaldDocsText $child) + ' ') }
            default { [void]$sb.Append((Get-RuneskaldDocsText $child)) }
        }
    }
    return ([regex]::Replace($sb.ToString(), '\s+', ' ')).Trim()
}

function Read-RuneskaldDocsXml([string]$XmlPath) {
    # key 'M:Ns.Type.Name' -> list of @{ Count; Summary; Params (name -> text) }
    $doc = New-Object System.Xml.XmlDocument
    $doc.PreserveWhitespace = $true
    $doc.Load($XmlPath)
    $map = @{}
    foreach ($m in $doc.SelectNodes('/doc/members/member')) {
        $id = $m.GetAttribute('name')
        $paren = $id.IndexOf('(')
        $key = if ($paren -ge 0) { $id.Substring(0, $paren) } else { $id }
        $count = 0; $idParams = ''
        if ($paren -ge 0) {
            $inner = $id.Substring($paren + 1, $id.LastIndexOf(')') - $paren - 1)
            $idParams = $inner
            $depth = 0; $count = 1
            foreach ($c in $inner.ToCharArray()) { if ($c -eq '{') { $depth++ } elseif ($c -eq '}') { $depth-- } elseif ($c -eq ',' -and $depth -eq 0) { $count++ } }
        }
        $params = [ordered]@{}
        foreach ($p in $m.SelectNodes('param')) { $params[$p.GetAttribute('name')] = Get-RuneskaldDocsText $p }
        $entry = @{ Count = $count; IdParams = $idParams; Summary = (Get-RuneskaldDocsText $m.SelectSingleNode('summary')); Returns = (Get-RuneskaldDocsText $m.SelectSingleNode('returns')); Params = $params }
        if (-not $map.ContainsKey($key)) { $map[$key] = New-Object System.Collections.Generic.List[object] }
        $map[$key].Add($entry)
    }
    return $map
}

function ConvertTo-RuneskaldDocsIdType([string]$Name, [string[]]$MethodGenerics) {
    # Cecil full name -> XML ID form: 'IDictionary`2<A,B>' -> 'IDictionary{A,B}', nested '/' -> '.', by-ref '&' -> '@',
    # a method's own type parameter -> ``index
    $s = [regex]::Replace($Name, '`\d+<', '{').Replace('>', '}').Replace('/', '.').Replace('&', '@')
    for ($i = 0; $i -lt $MethodGenerics.Count; $i++) {
        $s = [regex]::Replace($s, '(?<![\w.`])' + [regex]::Escape($MethodGenerics[$i]) + '(?![\w.])', '``' + $i)
    }
    return $s
}

function Find-RuneskaldDocsEntry($Map, [string]$Key, [int]$Count, [string]$IdParams = $null) {
    # exact parameter ID string first; by count only when one documented overload has that count
    if (-not $Map.ContainsKey($Key)) { return $null }
    $list = $Map[$Key]
    if ($null -ne $IdParams) { foreach ($e in $list) { if ($e.IdParams -ceq $IdParams) { return $e } } }
    $same = @($list | Where-Object { $_.Count -eq $Count })
    if ($same.Count -eq 1) { return $same[0] }
    return $null
}

# ---- Runs-where manifest ----
# docs\runs-where.json says, for every public type, who runs it, who must have Runeskald, and whether a player without
# Runeskald is safe. Keys are type names as the page heads them (nested types Outer.Inner, generics Name`1). A nested type
# without its own entry uses its outer type's; "Namespace.*" covers every type of that namespace without its own entry.
function Read-RuneskaldRunsWhere([string]$Path) {
    $json = [IO.File]::ReadAllText($Path) | ConvertFrom-Json
    if ($null -eq $json.types) { throw "runs-where: $Path has no 'types' object." }
    $map = @{}
    foreach ($p in $json.types.PSObject.Properties) {
        $e = $p.Value
        foreach ($f in 'runs', 'needs', 'why', 'source') {
            if (-not ($e.$f -is [string]) -or -not $e.$f.Trim()) { throw "runs-where: entry '$($p.Name)' has no '$f' text." }
        }
        if (-not ($e.vanillaSafe -is [bool])) { throw "runs-where: entry '$($p.Name)' has no true/false 'vanillaSafe'." }
        $map[$p.Name] = $e
    }
    return $map
}

function Find-RuneskaldRunsWhere($Map, [string]$TypeName) {
    $name = $TypeName.Replace('/', '.')
    if ($Map.ContainsKey($name)) { return $Map[$name] }
    $slash = $TypeName.IndexOf('/')
    if ($slash -ge 0) { $outer = $TypeName.Substring(0, $slash); if ($Map.ContainsKey($outer)) { return $Map[$outer] } }
    $ns = $TypeName.Substring(0, $TypeName.LastIndexOf('.', $(if ($slash -ge 0) { $slash } else { $TypeName.Length - 1 })))
    if ($Map.ContainsKey($ns + '.*')) { return $Map[$ns + '.*'] }
    return $null
}

function Format-RuneskaldRunsWhere($Entry) {
    $safe = if ($Entry.vanillaSafe) { 'yes' } else { 'no' }
    return 'Runs on: ' + $Entry.runs.Trim().TrimEnd('.') + '. Needs Runeskald on: ' + $Entry.needs.Trim().TrimEnd('.') + '. Vanilla-safe: ' + $safe + ', ' + $Entry.why.Trim().TrimEnd('.') + '.'
}

# The public types (API list lines) with no entry, and the entries that name no public type (stale after a rename).
function Test-RuneskaldRunsWhere([string[]]$ApiLines, $Map) {
    $types = @($ApiLines | ForEach-Object { $m = [regex]::Match($_.TrimStart([char]0xFEFF).Trim(), '^type (\S+) '); if ($m.Success) { $m.Groups[1].Value } })
    $missing = @($types | Where-Object { $null -eq (Find-RuneskaldRunsWhere $Map $_) })
    $names = @{}; foreach ($t in $types) { $names[$t.Replace('/', '.')] = $true; $i = $t.LastIndexOf('.'); $names[$t.Substring(0, $i) + '.*'] = $true }
    $stale = @($Map.Keys | Where-Object { -not $names.ContainsKey($_) } | Sort-Object)
    return @{ Missing = $missing; Stale = $stale }
}

function ConvertTo-RuneskaldApiReference([string[]]$ApiLines, [string]$XmlPath, $RunsWhere = $null) {
    $docs = Read-RuneskaldDocsXml $XmlPath
    $types = [ordered]@{}
    $members = @{}
    foreach ($raw in $ApiLines) {
        $line = $raw.TrimStart([char]0xFEFF).Trim()
        if (-not $line) { continue }
        $m = [regex]::Match($line, '^type (\S+) \[([^\]]*)\] : (.*)$')
        if ($m.Success) {
            $types[$m.Groups[1].Value] = @{ Name = $m.Groups[1].Value; Flags = $m.Groups[2].Value; Base = $m.Groups[3].Value }
            if (-not $members.ContainsKey($m.Groups[1].Value)) { $members[$m.Groups[1].Value] = New-Object System.Collections.Generic.List[object] }
            continue
        }
        $m = [regex]::Match($line, '^(field|method) ([^:]+)::(.*) : (.*?) \[([^\]]*)\]$')
        if (-not $m.Success) { throw "API reference: unreadable API line: $line" }
        $owner = $m.Groups[2].Value
        if (-not $members.ContainsKey($owner)) { $members[$owner] = New-Object System.Collections.Generic.List[object] }
        $members[$owner].Add(@{ Kind = $m.Groups[1].Value; Sig = $m.Groups[3].Value; Type = $m.Groups[4].Value; Mods = $m.Groups[5].Value })
    }

    $nl = "`n"
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('# Runeskald API reference' + $nl + $nl)
    [void]$sb.Append('Generated by `tools\RuneskaldDocs.ps1` from the built `Runeskald.dll` and `Runeskald.xml`; do not edit by hand.' + $nl)
    [void]$sb.Append('`package.ps1` rebuilds this page on every package run and refuses a release whose committed page differs, so it always' + $nl)
    [void]$sb.Append('matches the code of the release beside it. Start with the Getting started section of README.md.' + $nl)
    if ($RunsWhere) {
        [void]$sb.Append('The quoted line under each type comes from `docs/runs-where.json`: where the type runs, which machines need' + $nl)
        [void]$sb.Append('Runeskald, and whether players without Runeskald stay safe. See docs/SERVER-ONLY.md for server-only and crossplay mods.' + $nl)
    }
    [void]$sb.Append($nl)

    $namespaces = @($types.Keys | ForEach-Object { $i = $_.LastIndexOf('.'); $n = $_.Substring(0, $i); $slash = $n.IndexOf('/'); if ($slash -ge 0) { $n = $n.Substring(0, $slash) }; $n } | Sort-Object -Unique)
    $namespaces = @($namespaces | Where-Object { $_ -ne 'Runeskald.Pure' }) + @($namespaces | Where-Object { $_ -eq 'Runeskald.Pure' })
    [void]$sb.Append('## Namespaces' + $nl + $nl)
    foreach ($ns in $namespaces) { [void]$sb.Append('- [' + $ns + '](#' + ($ns.ToLowerInvariant().Replace('.', '')) + ')' + $nl) }

    foreach ($ns in $namespaces) {
        [void]$sb.Append($nl + '## ' + $ns + $nl)
        if ($ns -eq 'Runeskald.Pure') {
            [void]$sb.Append($nl + 'Game-free rules the modules use (limits, parsing, version checks). They are public so the tests can run them' + $nl)
            [void]$sb.Append('without the game; most mods never need them, except the enums named by other modules.' + $nl)
        }
        $nsTypes = @($types.Keys | Where-Object { $tn = $_; $i = $tn.LastIndexOf('.'); $n = $tn.Substring(0, $i); $slash = $n.IndexOf('/'); if ($slash -ge 0) { $n = $n.Substring(0, $slash) }; $n -eq $ns } | Sort-Object { $_.Replace('/', '.') })
        foreach ($tn in $nsTypes) {
            $t = $types[$tn]
            $docName = $tn.Replace('/', '.')
            $short = $docName.Substring($ns.Length + 1)
            $kindWords = @($t.Flags.Split(' ') | Where-Object { $_ -and $_ -ne 'extensible' -and -not ($_ -eq 'sealed' -and ($t.Flags -match '^(enum|struct|delegate)')) })
            [void]$sb.Append($nl + '### ' + $short + $nl + $nl)
            $base = $t.Base.Split(';')[0].Trim()
            $baseText = if ($base -and $base -notmatch '^System\.(Object|Enum|ValueType|MulticastDelegate)$') { ', based on `' + (Format-RuneskaldDocsType $base) + '`' } else { '' }
            [void]$sb.Append('*' + ($kindWords -join ' ') + '*' + $baseText + $nl)
            $tdoc = Find-RuneskaldDocsEntry $docs ('T:' + $docName) 0
            if ($tdoc -and $tdoc.Summary) { [void]$sb.Append($nl + $tdoc.Summary + $nl) }
            if ($RunsWhere) { $rw = Find-RuneskaldRunsWhere $RunsWhere $tn; if ($rw) { [void]$sb.Append($nl + '> ' + (Format-RuneskaldRunsWhere $rw) + $nl) } }

            $list = $members[$tn]
            if ($null -eq $list) { continue }
            $rows = New-Object System.Collections.Generic.List[object]
            $seenProps = @{}; $seenEvents = @{}
            $isEnum = $t.Flags -match '^enum'
            $isDelegate = $t.Flags -match '^delegate'
            foreach ($mem in $list) {
                $static = if ($mem.Mods -match '\bstatic\b' -and -not $isEnum) { 'static ' } else { '' }
                if ($mem.Kind -eq 'field') {
                    $const = [regex]::Match($mem.Mods, 'const=(.*)$')
                    if ($isEnum) { $sig = $mem.Sig + $(if ($const.Success) { ' = ' + $const.Groups[1].Value } else { '' }) }
                    elseif ($const.Success) { $sig = 'const ' + (Format-RuneskaldDocsType $mem.Type) + ' ' + $mem.Sig + ' = ' + $(if ($mem.Type -eq 'System.String') { '"' + $const.Groups[1].Value + '"' } else { $const.Groups[1].Value }) }
                    else { $sig = $static + $(if ($mem.Mods -match 'readonly') { 'readonly ' } else { '' }) + (Format-RuneskaldDocsType $mem.Type) + ' ' + $mem.Sig }
                    $d = Find-RuneskaldDocsEntry $docs ('F:' + $docName + '.' + $mem.Sig) 0
                    $rows.Add(@{ Sig = $sig; Doc = $(if ($d) { $d.Summary } else { '' }) })
                    continue
                }
                $pm = [regex]::Match($mem.Sig, '^([^(]+)\((.*)\)$')
                $name = $pm.Groups[1].Value
                $params = Split-RuneskaldDocsParams $pm.Groups[2].Value
                if ($isDelegate -and $name -ne 'Invoke') { continue }
                if ($name -match '^(get|set)_(.+)$') {
                    $prop = $Matches[2]
                    if ($seenProps.ContainsKey($prop)) { continue }
                    $hasGet = @($list | Where-Object { $_.Kind -eq 'method' -and $_.Sig.StartsWith('get_' + $prop + '(') }).Count -gt 0
                    $hasSet = @($list | Where-Object { $_.Kind -eq 'method' -and $_.Sig.StartsWith('set_' + $prop + '(') }).Count -gt 0
                    $ptype = if ($name.StartsWith('get_')) { $mem.Type } else { ([regex]::Match($params[$params.Count - 1], '^(.*) \S+$')).Groups[1].Value }
                    $seenProps[$prop] = $true
                    $acc = @(); if ($hasGet) { $acc += 'get;' }; if ($hasSet) { $acc += 'set;' }
                    $d = Find-RuneskaldDocsEntry $docs ('P:' + $docName + '.' + $prop) 0
                    $rows.Add(@{ Sig = $static + (Format-RuneskaldDocsType $ptype) + ' ' + $prop + ' { ' + ($acc -join ' ') + ' }'; Doc = $(if ($d) { $d.Summary } else { '' }) })
                    continue
                }
                if ($name -match '^(add|remove)_(.+)$') {
                    $ev = $Matches[2]
                    if ($seenEvents.ContainsKey($ev)) { continue }
                    $seenEvents[$ev] = $true
                    $etype = ([regex]::Match($params[0], '^(.*) \S+$')).Groups[1].Value
                    $d = Find-RuneskaldDocsEntry $docs ('E:' + $docName + '.' + $ev) 0
                    $rows.Add(@{ Sig = $static + 'event ' + (Format-RuneskaldDocsType $etype) + ' ' + $ev; Doc = $(if ($d) { $d.Summary } else { '' }) })
                    continue
                }
                $plist = @($params | ForEach-Object { Format-RuneskaldDocsParam $_ }) -join ', '
                $gm = [regex]::Match($name, '^(.+)<([^<>]+)>$')
                $generics = if ($gm.Success) { @($gm.Groups[2].Value.Split(',') | ForEach-Object { $_.Trim() }) } else { @() }
                $idParams = @($params | ForEach-Object {
                    $pt = $_ -replace ' =(?: .*)?$', ''
                    ConvertTo-RuneskaldDocsIdType $pt.Substring(0, $pt.LastIndexOf(' ')) $generics }) -join ','
                if ($name -eq '.ctor') {
                    $sig = 'new ' + $short + '(' + $plist + ')'
                    $d = Find-RuneskaldDocsEntry $docs ('M:' + $docName + '.#ctor') $params.Count $idParams
                } elseif ($isDelegate) {
                    $sig = 'delegate ' + (Format-RuneskaldDocsType $mem.Type) + ' ' + $short + '(' + $plist + ')'
                    $d = $null
                } else {
                    $idName = $name
                    if ($gm.Success) { $idName = $gm.Groups[1].Value + '``' + $generics.Count }
                    $sig = $static + (Format-RuneskaldDocsType $mem.Type) + ' ' + $name + '(' + $plist + ')'
                    $d = Find-RuneskaldDocsEntry $docs ('M:' + $docName + '.' + $idName) $params.Count $idParams
                }
                $text = if ($d) { $d.Summary } else { '' }
                if ($d -and $d.Returns) { $text = ($text + ' Returns: ' + $d.Returns).Trim() }
                $rows.Add(@{ Sig = $sig; Doc = $text })
            }
            if ($rows.Count -eq 0) { continue }
            [void]$sb.Append($nl)
            foreach ($r in ($rows | Sort-Object { $_.Sig })) {
                [void]$sb.Append('- `' + $r.Sig + '`' + $(if ($r.Doc) { ' - ' + $r.Doc } else { '' }) + $nl)
            }
        }
    }
    return $sb.ToString()
}
