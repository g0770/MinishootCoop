# Arma dist\MinishootCoop.zip para pasarle al otro jugador: BepInEx + el mod.
param([string]$Game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Minishoot' Adventures\Windows")
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\build.ps1" -Game $Game
$tmp = "$PSScriptRoot\dist\paquete"
New-Item -ItemType Directory -Force "$tmp\BepInEx\plugins", "$tmp\BepInEx\core" | Out-Null
Copy-Item "$Game\winhttp.dll", "$Game\doorstop_config.ini", "$Game\.doorstop_version" $tmp -Force
Copy-Item "$Game\BepInEx\core\*" "$tmp\BepInEx\core" -Recurse -Force
Copy-Item "$PSScriptRoot\dist\MinishootCoop.dll" "$tmp\BepInEx\plugins" -Force
Copy-Item "$PSScriptRoot\README.md" "$tmp\LEEME Minishoot Coop.md" -Force
Compress-Archive "$tmp\*" "$PSScriptRoot\dist\MinishootCoop.zip" -Force
Write-Host "Listo: $PSScriptRoot\dist\MinishootCoop.zip"
