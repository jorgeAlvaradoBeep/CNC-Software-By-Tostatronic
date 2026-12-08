# Historial de cambios

Lo que cambia en cada versión de **Tostatronic PCB CNC**, de la más reciente a la más antigua. Para quien publica una versión, o retoma el proyecto, hay más detalle en [`docs/handoff/`](docs/handoff/README.md).

## 1.2.0 (en preparación, sin fecha de publicación)

> **Estado:** el código está hecho y probado con 282 pruebas automáticas y simuladores. **No se han probado en una situación real:** el cambio de herramienta con toque automático de Z (nunca corrió en una máquina real), la ventana «Producción…» con un trabajo real de punta a punta en la máquina, y el modo de servidor remoto (solo contra un servidor falso). Más detalle en [`docs/handoff/1.2.0.md`](docs/handoff/1.2.0.md).

**Nuevo**

- **Un solo G-code con cambio de herramienta y toque automático de Z.** Opción «Un solo archivo con cambios de herramienta» (en la línea de comandos, `--un-archivo`): `<placa>_completo.nc` trae el aislamiento y todas las brocas, con un `M6` por broca; el contorno sigue en su propio archivo. En cada `M6` la máquina apaga el husillo, sube Z a 25 mm y espera; con **INICIO** va a X0 Y0, baja con la sonda hasta tocar el cobre, fija Z0 y sigue. Funciona con la Wegstr y con GRBL. Guía: [`docs/cambio-herramienta.md`](docs/cambio-herramienta.md).
- **Módulo Producción** (mini ERP del taller): valida si una placa se puede fabricar (con los códigos de hallazgo y cómo resolverlos), estima el tiempo, calcula el costo y sugiere un precio, lleva la cola de trabajos, el aviso al cliente por WhatsApp, las finanzas y el desgaste de las brocas. Ventana «Producción…» (pestañas Cola, Nuevo trabajo, Historial, Finanzas y Configuración; también `--produccion [zip|carpeta]`), biblioteca `Tostatronic.Cnc.Produccion` y comando `tostatronic-cnc cotizar`. Guía: [`docs/produccion.md`](docs/produccion.md).
- **Modo de datos «Servidor remoto» (opcional, varias sucursales).** Por omisión todo sigue Local y no se hace ninguna petición de red. Con él activado (Producción → Configuración → «Dónde se guardan los datos»), la copia local se sincroniza con un servidor: cola, folios, gastos, configuración compartida y desgaste de brocas son comunes a todas las sucursales; sin conexión todo queda pendiente y sube al volver. **El proyecto no incluye un servidor**: hay que implementar el contrato HTTP documentado en [`docs/servidor-remoto.md`](docs/servidor-remoto.md). La contraseña o llave se guarda cifrada para el usuario de Windows; con `http://` los datos viajan sin cifrar.
- **Ajustes nuevos de la máquina:** `AutoToolChange` (activado), `ToolChangeZMm` (25), `ToolChangeProbeExtraMm` (5) y `ToolChangeRetractMm` (2). Casilla y altura de cambio en la ventana principal.

**Cambia**

- **Cada barreno sale con la broca de su diámetro real.** Antes se agrupaban a 0.8 / 1.0 / 1.2 mm (menos de 1.0 → 0.8, menos de 1.2 → 1.0, el resto → 1.2). Ahora cada diámetro del archivo de taladro sale con su propia broca y su propio archivo (por ejemplo `_2_barrenos_0_889mm.nc`), redondeado a milésimas. Se muestra así en la ventana «PCB desde Gerber», en el encabezado del G-code y en el reporte. «Broca única» sigue existiendo.
- El aviso de anillo de cobre delgado ya no habla de «la broca de 0.8», porque ya no hay brocas agrupadas.

**Cambia y puede romper algo tuyo**

- **Nombres de los archivos de barrenos.** Si tienes scripts que buscan `_barrenos_0_8mm.nc`, `_1_0mm.nc` o `_1_2mm.nc`, revísalos: los nombres ahora dependen de los diámetros de cada placa.
- **Un barreno de montaje de 3.2 mm** ya no sale con la broca de 1.2 mm: sale en su propio archivo, que pide una broca de 3.2 mm. Los diseños con muchos diámetros generan muchos archivos y muchos cambios de broca.
- **Un `M6` en cualquier G-code** ahora dispara el toque automático de Z (viene activado). Para el comportamiento de antes (solo pausar), desactiva «Cambio de herramienta con toque automático de Z».

**Pendiente**

- Probar el cambio de herramienta en la Wegstr y en una máquina GRBL reales.
- Contrastar los tiempos estimados de Producción con tiempos reales y probar un trabajo real de punta a punta con la ventana.
- Probar el servidor remoto contra un servidor real y con `https://`.

## 1.1.0 (4 de diciembre de 2026)

**Nuevo**

- **Placas de dos caras con asistente paso a paso**, desde «PCB desde Gerber»: el programa agrega hasta 4 barrenos de calibración en lugares sin cobre, fresa y barrena la cara 1, te guía para voltear la placa de izquierda a derecha, calibra el volteo (giro y desplazamiento por mínimos cuadrados, con aviso si el error pasa de 0.10 mm) y genera la cara 2 ya corregida. Probado en la Wegstr real el 4 de diciembre de 2026 con resultados excelentes; con GRBL, solo en simulador.
- Ejemplo para probarlo en simulación: `Gerber_Demo_DosCaras.zip`.

**Mejora**

- El lector de Gerber/Excellon acepta el Excellon de Altium con `FILE_FORMAT` antes de `INCH` y la capa `.gm` como contorno.
- Un archivo del ZIP que no es Gerber (binario o de otro formato) se ignora con un aviso, en vez de detener la carga.

## 1.0.0 (3 de diciembre de 2026)

Primera versión pública, con instalador.

- **Instalador `TostatronicCNC-Setup.exe`** (Inno Setup): por usuario, autocontenido (no pide .NET), con carpeta de ejemplos. **Actualización por internet** al abrir el programa (AutoUpdater.NET). Guía: [`docs/instalador.md`](docs/instalador.md).
- **Control de la Wegstr** sin su software original: conexión, jog continuo y por pasos, ceros, «Ir a posición», husillo, envío de G-code con pausa y reanudación, paro de emergencia y modo simulación.
- **Calibración de altura** estilo Wegstr, sobre las trayectorias de corte reales, con vista en vivo del G-code.
- **PCB desde Gerber** (CAM integrado): ZIP de EasyEDA, Altium o KiCad → aislamiento, barrenos y contorno, con vista previa, validaciones, giro automático de 90° y reporte; también por línea de comandos (`tostatronic-cnc gerber`).
- **Repaso de pistas** por anillo, sección o zona, en la app y por línea de comandos (`tostatronic-cnc repaso`).
- **CNC genéricas con GRBL 1.1** (3018 y similares), con selector de máquina. Probado solo en simulador. Guía: [`docs/grbl.md`](docs/grbl.md).
- Licencia MIT y guía visual en el README.
