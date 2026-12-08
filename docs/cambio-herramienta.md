# Un solo G-code con cambio de herramienta y toque automático de Z

Desde la versión 1.2.0 el programa puede generar **un solo archivo** con el aislamiento y todos los barrenos, y la máquina hace el cambio de herramienta casi sola: sube, espera a que cambies la broca, vuelve a X0 Y0, **toca el cobre con la sonda y fija Z0 sola** (la misma pinza que usa la calibración de altura). Ya no hay que volver a tocar Z0 a mano con cada broca.

> **Estado:** probado **solo contra los simuladores** de la Wegstr y de GRBL (pruebas automáticas en `tests/Tostatronic.Cnc.Tests/ToolChangeTests.cs`). **Nunca se ha corrido en una máquina real.** La primera vez hazlo en el aire, sin broca o con la placa quitada, y con la mano en el paro de la máquina. Ver [Avisos de seguridad](#avisos-de-seguridad).

## Qué cambia

| | Antes (1.1.0) | Ahora (1.2.0) |
|---|---|---|
| Archivos | uno por herramienta: `_1_aislamiento.nc`, un `_2_barrenos_…mm.nc` por broca y `_3_contorno.nc` | opcional: `<placa>_completo.nc` (aislamiento + todas las brocas) y, aparte, `_3_contorno.nc` |
| Cambio de broca | terminabas un archivo, cambiabas la broca, tocabas Z0 y cargabas el siguiente | un bloque `M6` por broca dentro del mismo archivo |
| Z0 de la broca nueva | a mano, con el jog | la máquina lo toca en X0 Y0 (o a mano, si apagas el toque automático) |

El archivo único es **opcional** y por una sola cara. Los archivos separados siguen existiendo; el asistente de dos caras siempre usa archivos separados.

## Preparación

1. **Genera el archivo único.** En *PCB desde Gerber* marca **«Un solo archivo con cambios de herramienta»** (en las opciones del preset) y pulsa **GENERAR**: el cambio no se aplica hasta volver a generar. Por línea de comandos: `tostatronic-cnc gerber placa.zip --un-archivo`.
2. **Revisa el reporte.** Dice cuántos cambios de herramienta trae el archivo (uno por cada diámetro de broca) y los archivos que salieron.
3. **Elige el modo en la ventana principal.** La casilla **«Cambio de herramienta con toque automático de Z»** viene **activada** de fábrica. Al lado está **«Altura de cambio (mm)»** (25 por defecto; acepta de 1 a 80). Revisa que tu máquina tenga ese recorrido en Z.
4. **Conecta la pinza de la sonda al cobre** antes de empezar. Debe haber cobre debajo de la punta en X0 Y0, como en la calibración de altura (la referencia se toma ahí); si en esa esquina no hay cobre, la sonda no toca.
5. **Fija X0 Y0 y Z0** como siempre (Z0 en la superficie del cobre, con la primera herramienta, el V-bit) y pulsa **INICIO**.

El orden de las herramientas es: `T1` V-bit (aislamiento) y luego una broca por cada diámetro del archivo de taladro, **de la más fina a la más gruesa** (`T2`, `T3`…). El encabezado del archivo lo lista, por ejemplo:

```
( Herramientas: 1 V-bit 0.2 mm, 2 broca 0.9 mm, 3 broca 1.0 mm )
```

El aislamiento corre con la herramienta que ya tienes puesta; el primer `M6` llega **después** del aislamiento.

## Qué hace el archivo en cada cambio

Antes de cada broca, el generador escribe este bloque:

```
M5
G0 Z15.000
( CAMBIO DE HERRAMIENTA: broca 0.9 mm - 10 barrenos )
T2 M6
M0
G0 Z15.000
M3 S10000
G4 P3
```

**Cada `M6` del archivo lleva un `M0` justo después.** El `M0` está para que **también pause el programa original de Wegstr**, que solo se pausa en un `M0`. Este programa **no pausa dos veces**: con el toque automático salta ese `M0` (en la consola dice «M0 tras el M6: el cambio de herramienta ya se hizo; se continúa.») y en modo manual es el `M0` el que da el aviso.

## Secuencia con el toque automático (`AutoToolChange` activado)

| # | Qué pasa | Quién | Detalle |
|---|---|---|---|
| 1 | La máquina **termina lo que ya tenía en cola** | máquina | Se vacía el buffer de movimientos antes de tocar el husillo. |
| 2 | **Apaga el husillo** y espera a que pare | máquina | La espera es `GrblSpindleSpinUpS` (2 s por defecto), aunque el nombre diga GRBL: la usan las dos máquinas. |
| 3 | **Sube solo Z a 25 mm** sobre el Z0 vigente | máquina | Si Z ya estaba más arriba, no baja. X y Y no se mueven. |
| 4 | **Espera**: el estado cambia a «cambio de herramienta» y aparece el aviso | tú | Ver el texto abajo. Con la máquina quieta puedes mover el jog, subir Z más o apagar lo que haga falta. |
| 5 | Cambias la broca, **conectas la pinza de la sonda** y pulsas **INICIO** | tú | |
| 6 | Si bajaste Z durante la espera, **sube primero** a la altura de cambio | máquina | Siempre se traslada con la herramienta arriba. |
| 7 | **Va a X0 Y0**, sin bajar | máquina | |
| 8 | **Baja con la sonda** hasta tocar el cobre | máquina | Como máximo hasta **5 mm por debajo del Z0 anterior** (`ToolChangeProbeExtraMm`). Con GRBL baja rápido con `G38.3`, sube 1 mm y vuelve a bajar lento (como la calibración). |
| 9 | **Al tocar, fija Z0 en el contacto** | máquina | Mismo criterio que la referencia de la calibración. En la consola: «Herramienta nueva: Z0 fijado al tocar el cobre en X0 Y0.» |
| 10 | **Sube 2 mm** (`ToolChangeRetractMm`) | máquina | Nunca menos de 0.5 mm. |
| 11 | **Enciende el husillo** y espera a que tome velocidad | máquina | Otra vez `GrblSpindleSpinUpS`. |
| 12 | **Sigue con la línea siguiente** | máquina | No regresa a donde estaba: la referencia de Z cambió. Salta el `M0`, sube a Z de traslado y barrena. |

Si hiciste la **calibración de altura**, sigue valiendo: su referencia es justo el toque en X0 Y0 y, al fijar Z0 de nuevo, el mapa se aplica desde cero a partir de ahí.

### Los mensajes

Aviso mientras espera (el texto entre paréntesis sale del comentario del G-code; si el archivo no lo trae, dice «Cambio de herramienta (M6)»):

> CAMBIO DE HERRAMIENTA: broca 0.9 mm - 10 barrenos. Cambia la herramienta, conecta la pinza de la sonda y pulsa INICIO: la máquina irá a X0 Y0 y tocará el cobre para fijar Z0.

En la consola, además:

- «CAMBIO DE HERRAMIENTA: broca 0.9 mm - 10 barrenos: se apaga el husillo y Z sube a 25 mm.» (en GRBL: «…: husillo apagado; Z sube a 25 mm.»)
- «Buscando el cobre en X0 Y0 con la sonda (baja hasta … mm).» El número es el límite de la bajada: con la Wegstr, la Z final (-5 mm); con GRBL, la distancia máxima de bajada desde donde está (30 mm si Z está a 25).
- «Herramienta nueva: Z0 fijado al tocar el cobre en X0 Y0.»

## Si no toca

Si la sonda **no toca** dentro de la bajada máxima, el programa **no sigue**: vuelve a subir a la altura de cambio y avisa:

> La sonda no tocó el cobre en X0 Y0: revisa la pinza y pulsa INICIO para reintentar (PARADA o PARO DE EMERGENCIA para no seguir).

(Con GRBL el paréntesis dice solo «PARADA para terminar el trabajo».) Revisa lo siguiente y pulsa **INICIO** para repetir el toque:

1. La **pinza** de la sonda está en el cobre y con buen contacto (limpia el óxido).
2. La **broca** hace contacto eléctrico con la pinza a través del husillo (la misma conexión que usa la calibración).
3. Hay **cobre bajo la punta en X0 Y0**.
4. La broca nueva no es mucho más corta que la anterior: si quedó más de 5 mm más abajo del alcance, la bajada máxima no llega. Súbela en el mandril o ajusta `ToolChangeProbeExtraMm`.

Otras situaciones:

| Situación | Con la Wegstr | Con GRBL |
|---|---|---|
| **PARADA** durante el cambio | queda en «Detenido»; INICIO retoma el cambio | termina el trabajo; INICIO lo empieza de nuevo |
| **PARO DE EMERGENCIA** | cancela el cambio | cancela el trabajo |
| La sonda ya estaba cerrada (pinza tocando la broca) o GRBL en **alarma** | — | el aviso lo dice y pide **Desbloquear**; después, INICIO repite el toque |
| Botón físico de la máquina, sobrecarga del husillo o falta de señal durante el cambio | no sigue; vuelve a esperar con el aviso | — (no se probó este caso) |

## Modo manual (`AutoToolChange` desactivado)

Desmarca **«Cambio de herramienta con toque automático de Z»**. En cada `M6` el programa **solo se pausa**, como un `M0`: con el archivo único, la máquina apaga el husillo y sube a Z de traslado (15 mm) por el propio G-code, y el aviso dice:

> CAMBIO DE HERRAMIENTA: broca 0.9 mm - 10 barrenos. Cambia la herramienta y presiona INICIO para continuar.

Cambias la broca, **fijas Z0 a mano** como antes y pulsas **INICIO**. Un `M6` suelto, sin `M0` detrás, dice «Cambia la herramienta, fija Z0 a mano y presiona INICIO para continuar.»

> ⚠️ **Ojo con tus G-code de siempre.** El toque automático viene **activado** de fábrica y se aplica a **cualquier `M6`** de cualquier programa que cargues, no solo a los de esta app. Si tienes un G-code propio con `M6` y quieres el comportamiento de antes, desactiva la casilla antes de pulsar INICIO.

## Ajustes

La casilla y la altura de cambio están en la ventana principal. Los demás se editan en `%AppData%\TostatronicCnc\settings.json` (con el programa cerrado).

| Ajuste | Por defecto | Para qué |
|---|---|---|
| `AutoToolChange` | `true` | `true`: toque automático. `false`: el `M6` solo pausa y Z0 se fija a mano. |
| `ToolChangeZMm` | 25 | Cuánto sube Z sobre el Z0 vigente para cambiar la herramienta. Si ya está más arriba, no baja. En la ventana acepta de 1 a 80 mm. |
| `ToolChangeProbeExtraMm` | 5 | Cuánto puede bajar la herramienta nueva por debajo del Z0 anterior buscando el cobre. |
| `ToolChangeRetractMm` | 2 | Cuánto sube sobre el Z0 recién tocado antes de seguir (mínimo 0.5). |
| `GrblSpindleSpinUpS` | 2 | Espera con el husillo parado (antes de subir) y con el husillo encendido (antes de seguir). |
| `GrblProbeFeedMmMin` | 60 | Solo GRBL: avance de la bajada lenta de la sonda. |

## Avisos de seguridad

> ⚠️ **Probado solo en simulador, nunca en una máquina real.** Trátalo como una función nueva y sin validar.

- **Primera prueba en el aire.** Sin broca (o con la placa quitada), con Z alto, la mano en el paro de la máquina y mirando cada paso: que suba, que vaya a X0 Y0, que baje, que se detenga al tocar. Prueba también el caso de «no toca».
- **Si la pinza no está conectada, la herramienta no se detiene al contacto**: baja hasta **5 mm por debajo del Z0 anterior** (la bajada máxima), o sea, hacia dentro de la placa y la base. Conecta la pinza **antes** de pulsar INICIO en cada cambio y no la quites durante el toque.
- **25 mm pueden ser más de lo que sube tu Z.** La altura de cambio se suma al Z0 vigente. Si tu máquina tiene menos recorrido útil hacia arriba, baja el valor en la ventana.
- **Brocas de largo muy distinto.** La altura de cambio y la bajada máxima se miden desde el Z0 de la herramienta anterior. Una broca mucho más corta puede no alcanzar el cobre (no toca y vuelve a esperar); una más larga que la anterior por más que la altura de cambio puede quedar por debajo del cobre al trasladarse a X0 Y0.
- **Cambia la broca con el husillo parado.** El programa lo apaga antes de subir; no confíes en eso para meter la mano: espera a que pare.
- **Con GRBL**, además, todo lo de [`docs/grbl.md`](grbl.md) sigue aplicando: tampoco se ha probado GRBL en una máquina real.
- **El paro físico de la máquina sigue siendo el paro duro.**

## Para quien mantiene el código

- Wegstr: `src/Tostatronic.Cnc.Core/Machine/JobRunner.cs` (`AutoToolChangeAsync`, `WaitForToolAsync`, `ProbeNewToolAsync`). La bajada usa la cabecera de sonda `0x3F` y, al tocar, `MachineController.SetZZeroAtProbeContact()` pone Z0 en el contacto; `LevelingCompensator.Fresh()` reinicia el compensador.
- GRBL: `src/Tostatronic.Cnc.Core/Machine/GrblJob.cs` (mismos nombres). Usa `G38.3`, `G53 G0` al contacto y `G10 L20 P0 Z0`.
- G-code: `GCodeEmitter.Combined` (`src/Tostatronic.Cnc.Cam/Jobs/GCodeEmitter.cs`); el comentario `( CAMBIO DE HERRAMIENTA: … )` lo lee `ToolChangeText` para el aviso, porque el parser quita los comentarios.
- Pruebas: `tests/Tostatronic.Cnc.Tests/ToolChangeTests.cs` (contra `SimulatedMachine` y `SimulatedGrbl`).
