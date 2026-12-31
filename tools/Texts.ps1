# Lists what a language file still needs: texts that are missing in it, and lines TMN no longer uses.
#   .\tools\Texts.ps1 sl            says what is missing
#   .\tools\Texts.ps1 de -New       writes lang\de.txt with every text, ready to be translated
param([Parameter(Mandatory = $true)][string]$Language, [switch]$New, [switch]$Quiet)
$root = Split-Path $PSScriptRoot; $used = New-Object Collections.Generic.List[string]
$string = '"((?:[^"\\]|\\.)*)"'
function Plain([string]$s) { [regex]::Replace($s, '\\u([0-9a-fA-F]{4})', { param($m) [string][char][Convert]::ToInt32($m.Groups[1].Value, 16) }).Replace('\"', '"').Replace('\\', '\') }
foreach ($f in Get-ChildItem "$root\src" -Recurse -Filter *.cs | Where-Object { $_.Name -ne 'L.cs' }) {
  $code = [IO.File]::ReadAllText($f.FullName)
  # Texts are written as L.T("..."), L.F("... {0}", x), L.N(n, "one", "many"), and also L.T(choice ? "this" : "that").
  foreach ($m in [regex]::Matches($code, "\bL\.[TF]\((?:[^""(),;]|\((?:[^()""]|\([^()""]*\))*\))*?$string(?:\s*:\s*(?:[^""(),;?]*\?\s*)?$string)*")) {
    foreach ($g in $m.Groups[1], $m.Groups[2]) { foreach ($c in $g.Captures) { $used.Add((Plain $c.Value)) } }
  }
  foreach ($m in [regex]::Matches($code, "\bL\.N\((?:[^""]*?),\s*$string,\s*$string\)")) { $used.Add($m.Groups[1].Value + '|' + $m.Groups[2].Value) }
  foreach ($m in [regex]::Matches($code, '\bL\.T\((\w+)\)')) {
    $c = [regex]::Match($code, "\b$($m.Groups[1].Value) = $string"); if ($c.Success) { $used.Add((Plain $c.Groups[1].Value)) }
  }
}
foreach ($f in Get-ChildItem "$root\src\UI" -Filter *.xaml) {
  foreach ($m in [regex]::Matches([IO.File]::ReadAllText($f.FullName), "\{t:Say '((?:[^'\\]|\\.)*)'\}")) { $used.Add([Net.WebUtility]::HtmlDecode($m.Groups[1].Value).Replace("\'", "'").Replace("`n", '\n')) }
}
$used = @($used | Where-Object { $_ -match '[A-Za-z]{2}|d MMMM' } | Select-Object -Unique)
$file = "$root\lang\$Language.txt"
if ($New) {
  if (Test-Path $file) { throw "$file is already there." }
  [IO.File]::WriteAllText($file, "name: the language's own name`r`n`r`n" + (($used | ForEach-Object { "= $_`r`n> `r`n" }) -join "`r`n")); "$($used.Count) texts are in $file"; return
}
$have = @{}; $en = $null
foreach ($line in [IO.File]::ReadAllLines($file)) { if ($line.StartsWith('= ')) { $en = $line.Substring(2) } elseif ($line.StartsWith('> ') -and $null -ne $en) { if ($line.Length -gt 2) { $have[$en] = $line.Substring(2) }; $en = $null } }
$set = New-Object 'Collections.Generic.HashSet[string]' (,[string[]]$used)
$missing = @($used | Where-Object { -not $have.ContainsKey($_) }); $old = @($have.Keys | Where-Object { -not $set.Contains($_) })
# A place for a number or a name that got lost would hide it from the person.
$holes = @($have.Keys | Where-Object { $k = $_; $a = @([regex]::Matches($k, '\{\d\}') | ForEach-Object Value | Sort-Object -Unique) -join ''; $b = @([regex]::Matches($have[$k], '\{\d\}') | ForEach-Object Value | Sort-Object -Unique) -join ''; $a -ne $b })
if (-not $Quiet) { $missing | ForEach-Object { "missing: $_" }; $old | ForEach-Object { "no longer used: $_" }; $holes | ForEach-Object { "other places for {0}: $_" } }
"${Language}: $($used.Count) texts, $($missing.Count) missing, $($old.Count) no longer used, $($holes.Count) with other places"
exit ($missing.Count + $old.Count + $holes.Count)
