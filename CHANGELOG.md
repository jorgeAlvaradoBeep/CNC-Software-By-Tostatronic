# Historial de cambios

Lo que cambia en cada versión de **Tostatronic PCB CNC**, de la más reciente a la más antigua. Para quien publica una versión, o retoma el proyecto, hay más detalle en [`docs/handoff/`](docs/handoff/README.md).

## 1.3.0 (10 de diciembre de 2026)

**Nuevo**

- **Girar 90° el G-code cargado, desde la ventana principal.** El botón «⟳ Girar 90°» (junto a «Cargar G-code…») gira todo el programa cargado para acomodar la placa en la mesa como convenga: coordenadas X/Y, centros de los arcos y barrenos; la Z, los avances y los cambios de herramienta quedan igual. Gira en el mismo sentido que «Girada 90°» de PCB desde Gerber y la esquina inferior izquierda del trabajo se queda en su lugar, así que X0 Y0 sigue siendo la misma esquina. Cada clic gira 90° más y al cuarto vuelve al original; la línea de información del archivo dice «girado 90°/180°/270°» y la vista previa se redibuja. Al girar se descarta el mapa de alturas (hay que volver a calibrar). No deja girar con un trabajo iniciado o en pausa, ni durante una calibración. Solo cambia el programa en memoria: el `.nc` en disco no se toca. Wegstr y GRBL. Probado con pruebas automáticas (299 en verde) y en la ventana el 10 de diciembre de 2026; todavía no fresando en una máquina real.

## 1.2.0 (10 de diciembre de 2026)

> **Estado:** el código está hecho y probado con 296 pruebas automáticas y simuladores. **No se han probado en una situación real:** el cambio de herramienta con toque automático de Z (nunca corrió en una máquina real), la ventana «Producción…» con un trabajo real de punta a punta en la máquina, y el modo de servidor remoto (solo contra un servidor falso). Más detalle en [`docs/handoff/1.2.0.md`](docs/handoff/1.2.0.md).

**Nuevo**

- **Un solo G-code con cambio de herramienta y toque automático de Z.** Opción «Un solo archivo con cambios de herramienta» (en la línea de comandos, `--un-archivo`): `<placa>_completo.nc` trae el aislamiento y todas las brocas, con un `M6` por broca; el contorno sigue en su propio archivo. En cada `M6` la máquina apaga el husillo, sube Z a 25 mm y espera; con **INICIO** va a X0 Y0, baja con la sonda hasta tocar el cobre, fija Z0 y sigue. Funciona con la Wegstr y con GRBL. Guía: [`docs/cambio-herramienta.md`](docs/cambio-herramienta.md).
- **Módulo Producción** (mini ERP del taller): valida si una placa se puede fabricar (con los códigos de hallazgo y cómo resolverlos), estima el tiempo, calcula el costo y sugiere un precio, lleva la cola de trabajos, el aviso al cliente por WhatsApp, las finanzas y el desgaste de las brocas. Ventana «Producción…» (pestañas Cola, Nuevo trabajo, Historial, Finanzas y Configuración; también `--produccion [zip|carpeta]`), biblioteca `Tostatronic.Cnc.Produccion` y comando `tostatronic-cnc cotizar`. Guía: [`docs/produccion.md`](docs/produccion.md).
- **Modo de datos «Servidor remoto» (opcional, varias sucursales).** Por omisión todo sigue Local y no se hace ninguna petición de red. Con él activado (Producción → Configuración → «Dónde se guardan los datos»), la copia local se sincroniza con un servidor: cola, folios, gastos, configuración compartida y desgaste de brocas son comunes a todas las sucursales; sin conexión todo queda pendiente y sube al volver. **El proyecto no incluye un servidor**: hay que implementar el contrato HTTP documentado en [`docs/servidor-remoto.md`](docs/servidor-remoto.md). La contraseña o llave se guarda cifrada para el usuario de Windows; con `http://` los datos viajan sin cifrar.
- **Profundidad extra desde la ventana principal.** Si después de calibrar la altura ves que no marca bien el cobre, «▼ Bajar 0.01» baja el corte de 0.01 en 0.01 mm, también con el trabajo corriendo o en pausa (se aplica desde los siguientes movimientos); «▲ Subir 0.01» lo sube, también por encima de lo calibrado si la calibración quedó cortando de más (se muestra «▲ 0.02 mm»), y «Quitar» lo regresa a 0. Mueve toda la Z del trabajo, como si Z0 estuviera más abajo o más arriba. Avisa al bajar más de 0.05 mm (el V-bit corta más ancho entre más baja) pero deja seguir; el tope es 0.30 mm hacia cada lado. No se guarda: cada sesión empieza en 0. Wegstr y GRBL; **probado solo en simulador**.
- **Acomodar la cola de Producción con el teclado.** Con un trabajo seleccionado en la Cola, Ctrl+↑ y Ctrl+↓ lo mueven un lugar, y Ctrl+Inicio y Ctrl+Fin lo mandan al principio o al final (también hay botones «⤒» y «⤓» junto a «▲ Subir» y «▼ Bajar»). La selección sigue al trabajo, así que se puede pulsar varias veces seguidas. La tabla de la cola ya no se ordena al hacer clic en los encabezados: siempre muestra el orden real. Las teclas y el foco no tienen prueba automática.
- **Trabajos de Producción con solo los programas de CNC.** En «Nuevo trabajo» (y en `tostatronic-cnc cotizar`) ya se puede elegir o arrastrar una carpeta, o un ZIP, que traiga únicamente los `.nc` ya hechos (también `.ngc`, `.gcode`, `.gc`, `.tap`, `.cnc`), sin Gerber. Los programas se registran tal cual, en orden aislamiento → barrenos → contorno; la medida, los barrenos y el tiempo para cotizar salen de su recorrido. La placa no se puede validar, así que el veredicto siempre lleva el aviso `SOLO_PROGRAMAS`; se cotiza a una cara. Si la carpeta también trae el cobre en Gerber, se analiza como placa normal. Probado en la ventana el 9 de diciembre de 2026.
- **Girar la placa 90° desde el asistente de dos caras.** En el paso 1 hay un selector «Orientación de la placa» (Automática, Sin girar, Girada 90°) y debajo dice cómo queda sobre la CNC y si cabe en el recorrido. Antes la orientación solo se podía elegir entrando por «PCB desde Gerber»; un trabajo de dos caras abierto desde Producción con «FABRICAR» siempre iba en Automática. Al retomar una sesión guardada se respeta la orientación con la que ya se fresó la cara 1. Probado en la ventana el 9 de diciembre de 2026.
- **Ajustes nuevos de la máquina:** `AutoToolChange` (activado), `ToolChangeZMm` (25), `ToolChangeProbeExtraMm` (5) y `ToolChangeRetractMm` (2). Casilla y altura de cambio en la ventana principal.

**Cambia**

- **Cada barreno sale con la broca de su diámetro real.** Antes se agrupaban a 0.8 / 1.0 / 1.2 mm (menos de 1.0 → 0.8, menos de 1.2 → 1.0, el resto → 1.2). Ahora cada diámetro del archivo de taladro sale con su propia broca y su propio archivo (por ejemplo `_2_barrenos_0_889mm.nc`), redondeado a milésimas. Se muestra así en la ventana «PCB desde Gerber», en el encabezado del G-code y en el reporte. «Broca única» sigue existiendo.
- **Preset «V-bit ancho efectivo 0.3»:** las pasadas ahora van cada 0.15 mm (antes 0.25). Con 0.25 las dos pasadas apenas se tocaban y, como el corte real a 0.10 mm de profundidad es más angosto que 0.3, quedaba un hilo de cobre sin fresar entre ellas. Solo cambia el preset de fábrica: si ya guardaste tus presets, edita el paso a mano.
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
