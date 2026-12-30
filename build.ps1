# Builds bin\TMN.exe with the compiler that ships inside Windows. Nothing to install.
$ErrorActionPreference = 'Stop'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"; if (-not (Test-Path $fw)) { $fw = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319" }
# The two warnings are expected without the developer pack: Windows' own copies of the libraries are used as references.
& "$fw\MSBuild.exe" "$PSScriptRoot\TMN.csproj" /nologo /v:q /t:Rebuild | Where-Object { $_ -notmatch 'MSB3644|MSB3270' }
if ($LASTEXITCODE) { exit 1 }
Get-Item "$PSScriptRoot\bin\TMN.exe" | Select-Object FullName, Length
