# Compila la prueba, abre dos copias del juego conectadas por LAN en esta PC y muestra el resultado.
param([string[]]$Roles = @("host","guest"), [string]$Game = "${env:ProgramFiles(x86)}\Steam\steamapps\common\Minishoot' Adventures\Windows", [string]$Shots = "$PSScriptRoot\out", [int]$Timeout = 420, [switch]$Hidden)
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\..\build.ps1" -Game $Game
New-Item -ItemType Directory -Force $Shots | Out-Null
$m = "$Game\Minishoot_Data\Managed"; $dll = "$Game\BepInEx\plugins\CoopSmoke.dll"
$refs = 'mscorlib','System','System.Core','netstandard','UnityEngine','UnityEngine.CoreModule','UnityEngine.AudioModule','UnityEngine.Physics2DModule',
    'UnityEngine.ScreenCaptureModule','UnityEngine.ImageConversionModule','UnityEngine.UIModule','UnityEngine.ParticleSystemModule','UnityEngine.AnimationModule','UnityEngine.CoreModule','UnityEngine.UI','Unity.TextMeshPro','Unity.InputSystem','Assembly-CSharp','Assembly-CSharp-firstpass','Sirenix.Serialization','TypeSafe.Runtime','DOTween','com.rlabrecque.steamworks.net' | ForEach-Object { "/r:$m\$_.dll" }
$refs += "/r:$Game\BepInEx\core\BepInEx.dll", "/r:$Game\BepInEx\core\0Harmony.dll", "/r:$PSScriptRoot\..\dist\MinishootCoop.dll"
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /noconfig /nostdlib /target:library "/out:$dll" $refs "$PSScriptRoot\Smoke.cs"
if ($LASTEXITCODE) { throw 'No compila la prueba' }
$env:COOP_SHOTS = $Shots
$procs = @()
try {
    foreach ($role in $Roles) {
        $env:COOP_TEST = $role
        # Solo la prueba de Steam entra con la cuenta; las de LAN corren sin Steam.
        $env:SteamAppId = if ($role -eq 'steam') { '1634860' } else { $null }
        $procs += Start-Process "$Game\Minishoot.exe" -PassThru -ArgumentList (@(if ($Hidden) { '-batchmode' }) + @('-screen-fullscreen','0','-screen-width','960','-screen-height','540','-logFile',"`"$Shots\$role.log`""))
        Start-Sleep 6
    }
    $procs | Wait-Process -Timeout $Timeout -ErrorAction SilentlyContinue
} finally {
    $env:COOP_TEST = $env:SteamAppId = $null
    $procs | Where-Object { -not $_.HasExited } | Stop-Process -Force -Confirm:$false
    Remove-Item $dll
    Copy-Item "$Game\BepInEx\LogOutput*" $Shots -Force
}
# Sin ventana, el registro del juego no trae los mensajes de la prueba: se leen del de BepInEx.
foreach ($f in Get-ChildItem "$Shots\LogOutput*") { "== $($f.Name)"; Select-String $f -Pattern 'PASS|FAIL|FIN |Exception|Error  :|npc |mejoras en|embestida|mapas:|carreras:' | ForEach-Object Line | Select-Object -First 70 }
Select-String "$Shots\host.log","$Shots\guest.log" -Pattern '(InvalidOperation|Argument|KeyNotFound|IndexOutOfRange)\w*Exception' -Context 0,3 -ErrorAction SilentlyContinue | Select-Object -First 5
