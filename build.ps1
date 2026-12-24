# Compila el mod y lo instala en el juego. Uso: .\build.ps1 [-Game <carpeta Windows del juego>]
param([string]$Game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Minishoot' Adventures\Windows")
$ErrorActionPreference = 'Stop'
$managed = "$Game\Minishoot_Data\Managed"
$core = "$Game\BepInEx\core"
$out = "$PSScriptRoot\dist"
New-Item -ItemType Directory -Force $out, "$Game\BepInEx\plugins" | Out-Null
$refs = 'mscorlib','System','System.Core','netstandard','UnityEngine','UnityEngine.CoreModule','UnityEngine.IMGUIModule',
    'UnityEngine.TextRenderingModule','Unity.InputSystem','UnityEngine.UI','UnityEngine.UIModule','UnityEngine.AudioModule','Unity.TextMeshPro','UnityEngine.Physics2DModule','UnityEngine.ParticleSystemModule','UnityEngine.AnimationModule',
    'Assembly-CSharp','Assembly-CSharp-firstpass','DOTween','Sirenix.Serialization','TypeSafe.Runtime','com.rlabrecque.steamworks.net' | ForEach-Object { "/r:$managed\$_.dll" }
$refs += "/r:$core\BepInEx.dll", "/r:$core\0Harmony.dll"
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /noconfig /nostdlib /target:library /optimize /warn:3 `
    "/out:$out\MinishootCoop.dll" $refs "$PSScriptRoot\src\*.cs"
if ($LASTEXITCODE) { throw 'No compila' }
Copy-Item "$out\MinishootCoop.dll" "$Game\BepInEx\plugins\"
Write-Host "Instalado en $Game\BepInEx\plugins"
