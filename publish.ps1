# Publishes bin\TMN.exe: to this repository, and to tmn-downloads, which TMN updates itself from. Run verify.ps1 first.
# -Notes is the one line people see inside TMN. -NotesFile is the longer text on the release page.
param([Parameter(Mandatory)][string]$Notes, [Parameter(Mandatory)][string]$NotesFile, [string]$Public = 'aljaztajhman/tmn-downloads')
$ErrorActionPreference = 'Stop'
$exe = "$PSScriptRoot\bin\TMN.exe"; $v = ([version](Get-Item $exe).VersionInfo.FileVersion).ToString(3); $tag = "v$v"
$source = [regex]::Match((Get-Content "$PSScriptRoot\src\AssemblyInfo.cs" -Raw), 'FileVersion\("(\d+\.\d+\.\d+)').Groups[1].Value
if ($v -ne $source) { throw "bin\TMN.exe is $v but the source says $source. Build first." }
if (([Reflection.AssemblyName]::GetAssemblyName($exe).Version).ToString(3) -ne $v) { throw 'AssemblyVersion and AssemblyFileVersion differ. Every update to this build would undo itself.' }
if (git -C $PSScriptRoot status --porcelain) { throw 'There are changes that are not committed.' }
git -C $PSScriptRoot fetch -q origin main; if ((git -C $PSScriptRoot rev-parse HEAD) -ne (git -C $PSScriptRoot rev-parse origin/main)) { throw 'Push first.' }
$list = "$PSScriptRoot\build\latest.txt"
[IO.File]::WriteAllText($list, "version=$v`nsha256=$((Get-FileHash $exe).Hash.ToLower())`nsize=$((Get-Item $exe).Length)`nnotes=$Notes`n", (New-Object Text.UTF8Encoding $false))
gh release create $tag $exe --title "Task Manager Next $v" --notes-file $NotesFile --target main; if ($LASTEXITCODE) { throw 'The release here failed.' }
# A draft first, so nobody can see a version whose file isn't there yet.
gh release create $tag $exe $list -R $Public --title "Task Manager Next $v" --notes-file $NotesFile --draft; if ($LASTEXITCODE) { throw 'The release in tmn-downloads failed.' }
gh release edit $tag -R $Public --draft=false --latest; if ($LASTEXITCODE) { throw 'The release in tmn-downloads is still a draft.' }
