# Photographs states the tests don't: expanded rows, narrow window, settings, 32-bit.
param([string]$Out)
. "$PSScriptRoot\Ui.ps1"
$a = Start-Tmn; $b = Start-Tmn 'Light' -W 820 -H 560
foreach ($i in 1..60) { Start-Sleep -Milliseconds 250; $row = Find-Ui $a 'Show processes'; if ($row) { break } }
Start-Sleep 3; Invoke-Ui (Find-Ui $a 'Show processes'); Start-Sleep 1
Invoke-Ui (Find-Ui $a 'Google Chrome'); Start-Sleep 2; Save-Shot $a "$Out\look-expanded.png"; Save-Shot $b "$Out\look-narrow.png"
foreach ($p in $a, $b) { [void]$p.CloseMainWindow(); [void]$p.WaitForExit(3000) }
