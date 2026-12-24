# Minishoot Coop

Coop online de 2 a 4 jugadores para Minishoot' Adventures, por invitación de Steam o por LAN.

## Instalar (todos los jugadores)

1. Steam → clic derecho en el juego → Administrar → Ver archivos locales, y entrar en la carpeta `Windows`.
2. Bajar `MinishootCoop.zip` de la [última versión](../../releases/latest) y descomprimirlo ahí. Tiene que quedar `winhttp.dll` al lado de `Minishoot.exe`.
3. Abrir el juego desde Steam. En el título aparece el botón "F8 Jugar en coop".

Todos necesitan la misma versión del mod y del juego. Para desinstalar, borrar `winhttp.dll`.

## Jugar

El que crea la partida (host) carga su partida y aprieta **F8**.

- **Steam:** "Invitar por Steam" y elegir a los amigos (hasta 3). Cada uno acepta la invitación. "Invitar" sigue disponible en F8 durante la partida.
- **LAN:** "Crear en LAN". Los otros, en el título, aprietan F8, escriben la IP que ve el host y tocan "Unirse por LAN" (Ctrl+V pega).
  Si Windows pregunta por el firewall, permitirlo en el host (puerto TCP 47777). También sirve con Radmin VPN, Hamachi, etc.

Los invitados juegan sobre una copia de la partida del host. Sus propias partidas no se tocan, y el progreso queda guardado en la del host.

| Tecla | Qué hace |
|---|---|
| F8 | Menú de coop |
| Tab | Si estás caído: mirar a los demás, uno por vez. Al moverte, la cámara vuelve a tu nave |
| F9 | Ir con otro jugador; cada vez, con el siguiente (en F8 se elige). Si estás caído: rendirte y volver al checkpoint |
| G o rueda del mouse (clic) | Marca un lugar para todos, donde apunta el mouse. También sale en el mapa |
| V | Frases; otra vez V, emotes. Se eligen con los números 1 a 0 |
| T | Emote al azar, el del juego: ahora lo ven y escuchan los demás |
| F7 | Resumen de la sesión: daño, bajas, caídas, revividas, monedas y objetos |

Con joystick: cruceta abajo marca adelante de la nave; cruceta arriba abre frases y emotes, izquierda y derecha eligen y abajo confirma.

Las teclas se cambian en `BepInEx\config\gotto.minishoot.coop.cfg`.

## Si te matan

Quedás como espectro: te movés, pero no disparás ni agarrás nada. En el lugar donde caíste aparece una zona.
Cualquiera te revive si pasa **7 segundos adentro**; puede moverse y disparar. Si son varios, los tiempos se suman: entre dos tardan la mitad. Si sale, el progreso va bajando. Volvés con media vida.
Si caen todos, es muerte normal y vuelven al checkpoint.

## Qué se comparte

- Compartido: enemigos, jefes, puertas, llaves, habilidades, módulos, mapas y avance del mundo.
- Botones del piso y las cinemáticas de lo que abren, si están en el mismo mapa.
- Ítems: cuando uno agarra algo, todos ven la escena y lo reciben una sola vez, aunque lo toquen a la vez.
- Jefes: todos ven la entrada completa. En una mazmorra, el que está lejos es llevado a la pelea.
- La calavera del jefe saca a todos de la mazmorra.
- Avisos en pantalla de cada ítem que consigue cualquiera.
- Un marcador en el borde de la pantalla señala a cada compañero, con su color, y a qué distancia está.
- La vida de los demás, chica y tenue, abajo a la izquierda. Se ilumina cuando cambia o les queda poca.
- Los compañeros en el mapa del juego. El que está en una cueva o mazmorra aparece donde entró.
- Tiendas: lo que compra uno lo reciben todos y se paga una sola vez.
- Monedas (cristales): una sola bolsa para todos. Cada moneda cuenta una vez, la agarre quien la agarre.
- Carreras, contra los espíritus o de antorchas: larga uno y los que están cerca van al arranque con él. Con que gane uno, ganan todos.
- Emboscadas, enemigos aturdidos y el derrumbe de la última mazmorra.
- El final verdadero no borra la partida si están en coop.
- De cada uno: experiencia y árbol de habilidades. Lo de cada invitado se guarda en la partida del host y vuelve cuando él vuelve a entrar.
  La primera vez entra con el nivel del host y todos los puntos para repartir.
- Recibir un golpe no pone el juego en cámara lenta mientras hay alguien más en el mapa.
- El poder de cámara lenta: lo viven todos los que están cerca del que lo usa.

## Vida de los enemigos

Sube sola según cuántos jueguen: **x2** con dos, **x2.75** con tres y **x3.5** con cuatro.
El host puede fijarla en el menú (F8): x1, x1.5, x2, x3 o x4, también durante la partida.
Con otros valores: `VidaAutomatica = false` y `VidaEnemigos` en `BepInEx\config\gotto.minishoot.coop.cfg`.

## Tu nave

El menú (F8, o el botón de la pantalla de título) se maneja con el mouse; al abrirlo, la nave queda quieta.
El nombre se elige en el menú (F8), también en plena partida: clic en tu nombre, escribir y Enter. Vacío, es el de Steam.
El color, la estela y el sombrero también se eligen ahí y se pueden cambiar jugando. En automático, cada jugador tiene uno distinto.

## Si se corta la conexión

El invitado vuelve a entrar solo: prueba durante un minuto y medio, y recupera su árbol de habilidades. El host sigue jugando mientras tanto.
No reintenta si alguien salió a propósito.

## Desarrollo

`.\build.ps1` compila e instala; si el juego no está en la carpeta normal de Steam, con `-Game "<carpeta Windows del juego>"`. Hace falta tener [BepInEx 5](https://github.com/BepInEx/BepInEx) instalado en el juego. `.\test\run.ps1` abre dos copias del juego que se prueban solas por LAN (unos 4 minutos).
Con `$env:COOP_ONLY` en `nuevo`, `items`, `jefe`, `tiendas`, `cuevas` (las otras tiendas), `embestida`, `arbol`, `monedas`, `escenas`, `charla` (lo de la 0.6.0), `galas` (lo de la 0.6.1 y la 0.6.2), `fps` (cuánto tarda cada cuadro con y sin el mod), `cuatro` (4 jugadores, dos simulados) o `carreras` (con `$env:COOP_PLACE` en `Cave`, `CaveArena`, `Dungeon3` o `Temple3`) corre solo esa parte; con `-Hidden`, sin abrir ventanas.
`.\package.ps1` arma `dist\MinishootCoop.zip`.

## Créditos

Mod hecho por fans, sin relación con SoulGame Studio. No incluye archivos del juego: hace falta tenerlo.
El zip trae [BepInEx](https://github.com/BepInEx/BepInEx) 5.4.23.6 (LGPL-2.1), que carga el mod.
