# Producción: validar, cotizar y llevar el taller

El módulo **Producción** (desde la versión 1.2.0) es un mini ERP del taller: revisa si una placa **se puede fabricar**, calcula el **tiempo y el costo**, sugiere un **precio**, forma una **cola de trabajos**, avisa al cliente y lleva la cuenta del dinero y del desgaste de las brocas. Las reglas salen de **17 trabajos reales** del taller.

> **Estado.** La parte de cálculo (validación, cotización, almacén, finanzas) está hecha y probada con pruebas automáticas, y se puede usar también desde la línea de comandos con `tostatronic-cnc cotizar`. **La ventana «Producción…» existe y funciona**: su lógica está probada con pruebas automáticas y se recorrió en pantalla con datos de ejemplo. **Todavía no se ha ejercitado con un trabajo real de punta a punta en la máquina**: el aviso de «terminado» que llega de la máquina solo se probó marcando a mano, y el envío real por WhatsApp no se ha probado. Los **tiempos estimados no están contrastados con tiempos reales de máquina** y varios valores de fábrica son supuestos (ver [Qué son supuestos](#qué-son-supuestos)). El modo de datos opcional [«Servidor remoto»](servidor-remoto.md) (varias sucursales) **no se ha probado contra un servidor real**.

## Para quien lo usa

Se abre con **«Producción…»** en la ventana principal (si hay trabajos en la cola, el botón dice «Producción (N)…»), o al arrancar con `Tostatronic.Cnc.App.exe --produccion [zip|carpeta]`. El ZIP o la carpeta son opcionales; si los das, la ventana se abre en **«Nuevo trabajo»** con esa placa ya **analizada**. También puedes **arrastrar un ZIP o una carpeta** sobre la ventana de Producción para lo mismo. Es una ventana aparte: la principal sigue disponible para fresar. Tiene cinco pestañas.

Los datos de las capturas son de ejemplo, inventados («Ana Prueba», «Beto Prueba»).

### Cola

![Cola de trabajos, con el aviso de «manufacturado» y el detalle de un trabajo de dos caras](img/produccion-cola.png)

Los trabajos pendientes (Agendado y EnProceso), en el orden en que se van a fabricar; el primero dice **SIGUIENTE**. Las columnas son #, Folio, Sucursal (solo en modo servidor), Cliente, Placa, Medida mm, Caras, Cant., Min, Total, Estado, Promesa y Avisos. A la derecha, el detalle del trabajo seleccionado: cliente, cotización, hallazgos, **PROGRAMAS (en orden)** con una casilla para marcar cada uno como hecho y un botón **«▶ Cargar en la máquina»**, y **NOTAS** con **«Guardar notas»**.

Los botones de arriba:

| Botón | Qué hace |
|---|---|
| **«▲ Subir»** / **«▼ Bajar»** | Adelanta o atrasa el trabajo un lugar en la cola. Con el teclado: **Ctrl+↑** y **Ctrl+↓** sobre el trabajo seleccionado. |
| **«⤒»** / **«⤓»** | Lo pone como el siguiente a fabricar o lo manda al final de la cola. Con el teclado: **Ctrl+Inicio** y **Ctrl+Fin**. |
| **«▶ FABRICAR»** | Carga en la ventana principal **el siguiente programa pendiente** del trabajo, lo pasa a EnProceso, **minimiza la ventana de Producción y trae al frente la principal** (para volver, pulsa «Producción…»). La máquina **no arranca sola**: pones la herramienta, fijas los ceros y pulsas **INICIO** tú. |
| **«Marcar manufacturado»** | Lo marca a mano (pide confirmación; avisa si aún hay programas sin marcar). |
| **«Abrir carpeta»** | Abre la carpeta del trabajo. |
| **«Cancelar trabajo»** | Lo saca de la cola con un motivo opcional; queda en el historial. |

**Cuando el programa termina en la máquina real**, el archivo se marca como hecho; si quedan más programas del trabajo, carga el siguiente («Ya está cargado: cambia la herramienta y pulsa INICIO»), y al terminar todos los obligatorios el trabajo pasa a **Manufacturado** y aparece arriba una franja verde con **«Avisar al cliente»** y **«Copiar mensaje»**. **En simulación no se marca nada** (solo lo dice en la consola), para que probar no altere la cola. Estado real: este aviso de «terminado» que llega de la máquina **solo se ha probado marcando a mano**, no con un trabajo real.

**Trabajos de dos caras:** «▶ FABRICAR» abre el **asistente de dos caras** (con la placa original del trabajo) en lugar de cargar un programa; el asistente genera sus propios programas en la carpeta `cnc` del trabajo. Los `.nc` que se ven en la lista son de referencia, y **el trabajo se marca manufacturado a mano** con «Marcar manufacturado» cuando termines. Si la placa solo trae cobre en una cara, lo dice y no abre el asistente.

### Nuevo trabajo

![Nuevo trabajo: placa analizada como «FABRICABLE», con la cotización a la derecha](img/produccion-nuevo-trabajo.png)

1. Elige el **ZIP** («Elegir ZIP…») o la carpeta («Elegir carpeta…») de fabricación que mandó el cliente, o arrástralo a la ventana. El selector **Caras** puede ser Automático (lo que traiga la placa), 1 cara o 2 caras (para cotizar a esas caras).
2. Pulsa **«🔍 ANALIZAR»**. Sale el **veredicto** y los hallazgos (en bloques ERRORES, AVISOS y PARA SABER):

   | Veredicto | Significa |
   |---|---|
   | **Fabricable** | Ningún hallazgo de severidad Aviso ni Error. |
   | **Fabricable con avisos** | Se puede fabricar, pero hay algo que revisar o avisar al cliente. |
   | **NO fabricable** | Hay al menos un Error: así no se puede fabricar. |

   Cada hallazgo trae **«cómo resolver»**. Los errores y avisos con lugar concreto dicen dónde está, en **coordenadas de la CNC** (`X12.3 Y45.0`).
3. **«📋 Copiar reporte para el cliente»** copia al portapapeles un reporte de la revisión (veredicto, errores y avisos con cómo resolverlos) para mandárselo al cliente por WhatsApp o correo.
4. Revisa la **cotización** (cantidad, baquelita y **precio final por pieza**, que por omisión es el sugerido; si lo bajas del mínimo, avisa «BAJO EL MÍNIMO» y pide confirmación al registrar) y escribe el **nombre y el teléfono** del cliente (10 dígitos); la fecha promesa y las notas son opcionales.
5. **«✔ REGISTRAR Y AGENDAR»** crea el trabajo, su carpeta y lo forma al final de la cola.

Una placa **NO fabricable** no se puede registrar a menos que marques la casilla **«Registrar de todos modos (no fabricable)»**; entonces se registra y el trabajo queda anotado con que se registró a pesar de los errores.

**Carpeta con solo los programas de CNC.** Si ya tienes los `.nc` hechos y no los Gerber, elige (o arrastra) la carpeta que los trae; también sirve un ZIP, y las extensiones `.ngc`, `.gcode`, `.gc`, `.tap` y `.cnc`. Solo se toman los archivos del primer nivel de la carpeta. Qué cambia respecto a una placa con Gerber:

- **Los programas se registran tal cual**, sin generar nada, en este orden de uso: aislamiento (o «completo»), barrenos, los demás y al final el contorno (por el nombre del archivo; dentro de cada grupo, alfabético). El contorno queda como opcional, igual que siempre.
- **La placa no se puede validar** (separaciones, pistas delgadas, brocas): el veredicto siempre sale «Fabricable con avisos» con el aviso `SOLO_PROGRAMAS`.
- **La medida es la del recorrido de los cortes contando desde el cero de trabajo**, así que es aproximada (sin contorno, llega solo hasta el último corte de aislamiento). Revísala, porque de ella sale la tarifa.
- **Barrenos y tiempo salen del recorrido**, con las mismas fórmulas que una placa normal. El diámetro de cada broca se toma del comentario del programa («broca 0.8 mm») o del nombre del archivo; si no lo dice, sale «diámetro desconocido».
- **Siempre se cotiza a una cara** (el asistente de dos caras necesita los Gerber); si es de dos caras, ajusta el precio a mano.
- **Errores posibles:** `NO_CABE` (el recorrido no cabe en la máquina; un programa ya hecho no se puede girar aquí), `PROGRAMA_INVALIDO` (un archivo no se pudo leer) y `SIN_CORTES` (ningún programa baja de Z0).

Si la carpeta trae además el cobre en Gerber, se analiza como una placa normal y los `.nc` que haya se ignoran.

### Historial

Los trabajos que ya salieron de la cola (manufacturados, entregados, cancelados), con un cuadro de búsqueda por cliente, folio, placa o teléfono. Desde aquí:

- **«Avisar al cliente»**: abre WhatsApp con el mensaje ya escrito (**no se envía solo**; el programa pregunta después si lo mandaste y entonces lo marca como notificado). **«Copiar mensaje»** lo copia, por si prefieres mandarlo a mano.
- **«Marcar entregado»** y la casilla **«Pagado»**.
- **«Abrir carpeta»**.

### Finanzas

![Finanzas: fondo para reponer la máquina, ingresos, gastos y desgaste de las brocas](img/produccion-finanzas.png)

- **Fondo para reponer la máquina**, con barra de progreso (ver [cómo avanza](#el-fondo-de-la-máquina)).
- **Ingresos y gastos.** Las tarjetas de ingresos, por cobrar, gastos, consumibles, utilidad y trabajos por estado. Los gastos se capturan a mano («+ Agregar gasto», «Eliminar seleccionado»; categorías: Brocas, Baquelita, Máquina, Otro).
- **Desgaste de las brocas**: cuánto de la vida de la broca de desbaste (V-bit) y de las de perforación se ha gastado. Al poner una broca nueva se pulsa **«Cambié la broca de desbaste»** o **«Cambié la broca de perforación»** y el contador de esa broca vuelve a cero (ofrece registrar también el gasto de la broca).

### Configuración

Los números del taller: costos, vidas de las brocas, tarifas, tiempos tipo, reglas de validación, la casilla del archivo único, la carpeta de datos, **«Dónde se guardan los datos»** (local o servidor) y el mensaje de aviso. Se aplica con **«💾 Guardar»**; también hay **«Descartar cambios»** y **«Restablecer valores»** (que solo cambia el editor hasta que guardes). No deja guardar con campos que no sean números válidos (usa punto decimal). Ver [Configuración](#configuración).

### Servidor remoto (opcional, varias sucursales)

Por omisión los datos viven **solo en tu computadora** (modo Local) y el programa no hace ninguna petición de red. Para un taller con **varias sucursales** existe un modo opcional, «En un servidor (varias sucursales)», que comparte la cola, los folios, los gastos y la configuración. Hace falta un servidor propio que cumpla un contrato HTTP; **el proyecto no incluye uno**. Cómo activarlo, cómo se comporta, los riesgos de seguridad y el contrato completo: [`servidor-remoto.md`](servidor-remoto.md). **No se ha probado contra un servidor real.**

## Qué revisa: la validación

Para analizar, el programa **carga la placa con el mismo motor de «PCB desde Gerber»**, genera los programas de cada cara, mide tiempos y junta los hallazgos. **Nunca falla por un archivo malo**: en ese caso devuelve un análisis con el error `NO_LEGIBLE`.

Las reglas se aplican con el **preset de maquinado** (por defecto, el V-bit de ancho efectivo 0.2 mm) y con el **recorrido** de la configuración de Producción (100 × 140 mm). La placa se **gira 90° sola** si así cabe.

### Tabla de hallazgos

Orden en la lista: primero los errores, luego los avisos y al final los datos informativos.

**Los que calcula el módulo**

| Código | Severidad | Qué significa | Cómo se resuelve |
|---|---|---|---|
| `NO_LEGIBLE` | Error | El archivo no existe, está dañado o no es un ZIP/carpeta de Gerber, o se leyó pero no se pudieron generar los programas. | Volver a exportar los Gerber (cobre, contorno y taladro) y comprimirlos en un ZIP. |
| `NO_CABE` | Error | La placa no cabe en el recorrido de la máquina (100 × 140 mm), ni girada. | Reducir la placa en el CAD, o partirla en dos. |
| `REDES_PEGADAS` | Error | Hay lugares donde dos redes distintas quedan a **menos de 0.25 mm** (o menos que el ancho efectivo de la fresa, si fuera mayor): la fresa no las separa con seguridad y pueden quedar en corto. Lista hasta 5 lugares. | Subir la separación a ≥ 0.40 mm en el CAD y volver a exportar. |
| `SEPARACION_JUSTA` | Aviso | Lugares con separación **entre 0.25 y 0.40 mm**: la fresa pasa, pero puede quedar un hilo de cobre. | Revisar esos lugares con lupa y continuidad después de fresar; si se puede, subir la separación en el CAD. |
| `PISTA_DELGADA` | Aviso | Tramos de cobre **más delgados que 0.40 mm** (solo los de ≥ 1 mm de largo): la fresa puede comérselos o despegarlos. Una pista de exactamente 0.40 mm no se reporta. | Ensanchar las pistas a ≥ 0.40 mm en el CAD. |
| `DOS_CARAS` | Aviso | La placa trae pistas en las dos caras. Cotizada a dos caras cuesta el doble; cotizada a una, las de la otra cara se tienen que hacer con puentes de alambre. | Cotizar a dos caras, o confirmar con el cliente los puentes de alambre. |
| `BROCA_CHICA` | Aviso | Barrenos más chicos que la broca más chica del taller (0.6 mm). Suelen ser **vías**. | En una cara no hacen falta: omitirlos o abrirlos con la broca más chica que haya. |
| `BROCA_GRANDE` | Aviso | Barrenos más grandes que 3.2 mm. | La máquina solo taladra: abrirlo a mano o con broca de ese diámetro. |
| `MUCHAS_BROCAS` | Aviso | Más de 4 diámetros distintos (contados redondeados a 0.1 mm): muchos cambios de broca. | Unificar diámetros en el CAD (p. ej. todos los de componentes a 0.9 o 1.0 mm). |
| `CARAS_FORZADAS` | Info | Placa de una cara que se cotiza a dos porque así se pidió. | — |
| `GIRADA` | Info | La placa va girada 90° para caber. | — |
| `BROCAS` | Info | Lista de barrenos por diámetro real y total. | — |

**Los avisos del motor, ya clasificados**

El motor de Gerber da sus avisos como texto libre; un solo lugar del código los convierte en códigos estables (y una prueba automática vigila que el texto no cambie). Lo que no reconoce sale como `MOTOR`, con el texto original.

| Código | Severidad | Qué significa | Cómo se resuelve |
|---|---|---|---|
| `SIN_BARRENOS` | Aviso | No se encontró el archivo de taladro. | Exportar también el Excellon (`.DRL`, `PTH.drl`). |
| `SIN_CONTORNO` | Aviso | No hay capa de contorno; se usó el rectángulo del cobre más un margen. | Exportar la capa de contorno (Edge_Cuts, BoardOutline, Mechanical) para que la medida sea la real. |
| `CONTORNO_ABIERTO` | Aviso | El contorno tiene tramos abiertos. | Cerrar el contorno en el CAD. |
| `COBRE_SUELTO` | Aviso | Cobre suelto **fuera** de la placa (se descartó). | Borrar en el CAD el cobre olvidado. |
| `COBRE_FUERA_CONTORNO` | Aviso | Cobre que se sale del contorno. | Mover pistas o pads hacia adentro, o agrandar el contorno. |
| `BARRENO_SIN_COBRE` | Aviso | Barrenos fuera del cobre de la cara a fresar. | Si son de montaje está bien; si no, revisar que las capas estén alineadas. |
| `ANILLO_DELGADO` | Aviso | Pads con anillo de cobre **menor a 0.25 mm** alrededor del barreno. | Agrandar los pads o usar broca más chica. |
| `RANURA` | Aviso | El taladro trae ranuras (slots). | La máquina solo taladra: abrirlas a mano. |
| `CAPA_ILEGIBLE` | Aviso | Una capa no es un Gerber válido o está dañada (se ignoró). | Volver a exportar esa capa como Gerber RS-274X. |
| `CARA_SIN_PISTAS` | Aviso | La cara elegida solo trae pads, sin pistas. | Revisar qué cara se va a fresar. |
| `MOTOR` | Aviso | Cualquier otro aviso del motor, con su texto original. | Revisar el aviso en el reporte. |

El motor también reporta `NO_CABE`, `REDES_PEGADAS` y `DOS_CARAS`; cuando el módulo ya los reportó con datos propios, no se repiten.

### De dónde salen las reglas

De 17 trabajos reales del taller: separación mínima aceptada **0.25 mm** y recomendada **0.40 mm**; pista mínima **0.40 mm**; anillo mínimo **0.25 mm**; recorrido **100 × 140 mm**. Las huellas con paso de 1.0 mm y las vías de 0.3 mm **no son fabricables en una cara** (por eso `BROCA_CHICA` y la separación).

### Validación real (7 de diciembre de 2026)

Se corrió contra las placas del taller:

- Las **9 placas ya fresadas con éxito** salen **Fabricable** o **Fabricable con avisos**.
- Los **originales de cliente que hubo que rediseñar** (separaciones de 0.15 a 0.20 mm) salen **NO fabricable**.

Es una validación de las reglas, no una garantía: un «Fabricable» no asegura que la placa salga bien en la máquina.

## Cómo calcula el costo y el precio

### Tiempo estimado

| Parte | Cómo se calcula |
|---|---|
| Aislamiento | largo de corte ÷ avance de aislamiento (150 mm/min) + una bajada por anillo × 2.5 s |
| Barrenos | por barreno: (espesor 1.6 + 0.2 + 0.5 mm) ÷ avance de barrenos (30 mm/min) + 3 s |
| Cambios de herramienta | uno por cada diámetro de broca (+1 en dos caras, para volver al V-bit) × 120 s |
| Contorno | **no cuenta** |

En dos caras el aislamiento suma las dos caras y los barrenos se hacen una sola vez.

### Costo por pieza

| Concepto | Fórmula |
|---|---|
| Desgaste de la broca de desbaste | área (cm²) × caras ÷ 728 × $15 |
| Brocas de perforación | barrenos ÷ 1000 × $8.50 |
| Máquina (amortizada) | minutos × $5,000 ÷ (300 h × 60) |
| **Costo total** | la suma de los tres |

El **contorno no se cobra ni se costea** (decisión del taller: casi siempre se corta a mano). El archivo del contorno se marca como **opcional**.

### Precio

- **Precio mínimo** = costo total × 1.30 (costo + 30 %).
- **Precio de tarifa** = el de la tabla de abajo, ×2 si la placa es de dos caras.
- **Precio sugerido** = el **mayor** entre la tarifa y el mínimo, **redondeado hacia arriba a múltiplos de $5**.
- **Total** = sugerido × cantidad + **baquelita**. La baquelita se cobra aparte, se captura como monto y **no entra al margen**.

### Tarifas por medida (una cara)

| Medida | Precio |
|---|---|
| 5 × 5 cm | $30 |
| 10 × 5 cm | $50 |
| 10 × 10 cm | $80 |
| 10 × 15 cm | $100 |

Se aplica **la más barata en la que cabe la placa**, probando las dos orientaciones (con 0.1 mm de tolerancia). Una placa de 8 × 5.5 cm no cabe en 10 × 5 (le sobran 0.5 cm de alto), así que paga 10 × 10 = $80. Las medidas son las de la placa **ya sobre la CNC**. Si no cupiera en ninguna (solo pasa si subes el recorrido de la máquina), se cobra proporcional al área, con el precio por cm² de la tarifa más grande.

### Ejemplo hecho a mano

Una placa de **8 × 5 cm** (40 cm²), una cara, con 20 barrenos en 3 diámetros y 1 pieza. Supón que el motor da 800 mm de aislamiento en 120 anillos.

| Paso | Cuenta | Resultado |
|---|---|---|
| Aislamiento | 800 ÷ 150 = 5.33 min, más 120 × 2.5 s = 5.00 min | 10.33 min |
| Barrenos | (1.6 + 0.2 + 0.5) ÷ 30 = 0.0767 min, más 3 s = 0.05 min; × 20 | 2.53 min |
| Cambios | 3 diámetros × 120 s | 6.00 min |
| **Tiempo total** | | **18.87 min** |
| Desbaste | 40 × 1 ÷ 728 × $15 | $0.82 |
| Perforación | 20 ÷ 1000 × $8.50 | $0.17 |
| Máquina | 18.87 × $5,000 ÷ 18,000 | $5.24 |
| **Costo total** | | **$6.23** |
| Mínimo | $6.23 × 1.30 | $8.11 |
| Tarifa | cabe en 10 × 5 cm | $50 |
| **Sugerido** | mayor(50, 8.11) = 50, ya es múltiplo de 5 | **$50** |
| Margen sobre el costo | (50 − 6.23) ÷ 6.23 | 702 % |

Con dos caras, la tarifa pasa a $100. Como la tarifa casi siempre pesa más que el costo, el **precio mínimo** funciona sobre todo como **piso**: avisa si alguien baja el precio por debajo de costo + 30 %. Al final cuenta el precio final que cobres (que por defecto es el sugerido).

## El fondo de la máquina

La meta es juntar lo que cuesta una máquina nueva ($5,000). Avanza **solo con trabajos pagados** (y no cancelados), así:

> aporte de cada trabajo = (precio final × cantidad − brocas estimadas × cantidad) × % al fondo

- **% al fondo**: 100 % por defecto, o sea, todo lo cobrado menos las brocas. La baquelita no entra (no forma parte del precio por pieza).
- **No se descuenta la amortización de la máquina**: para eso es justamente el fondo.
- En el ejemplo, un trabajo pagado aporta $50 − $0.99 = **$49.01**. Si todos fueran así, harían falta **103 trabajos** para llegar a $5,000. La ventana da ese «faltan N trabajos» con el aporte promedio real.
- La barra puede pasar de 100 %.

El resto de las finanzas: **ingresos** = lo cobrado en trabajos pagados (precio × cantidad + baquelita); **utilidad** = ingresos − gastos registrados a mano; **por cobrar** = trabajos manufacturados o entregados que no están pagados.

### Desgaste de brocas

Cuando un trabajo pasa a **Manufacturado** se suman al contador: área × caras × cantidad (cm²) para el V-bit y barrenos × cantidad para las brocas de perforación (una sola vez por trabajo). Se muestra como porcentaje de la vida configurada (728 cm² y 1,000 orificios) y se reinicia al registrar el cambio de broca.

## Estados de un trabajo

| Estado | Cuándo |
|---|---|
| **Agendado** | Recién registrado, en la cola. |
| **EnProceso** | Se empezó a fresar: se inició el trabajo o se terminó el primer programa. |
| **Manufacturado** | Terminó en la máquina: todos los programas obligatorios están hechos (el contorno es opcional) o se marcó a mano. |
| **Entregado** | Se le dio la placa al cliente. Si no estaba manufacturado, también lo marca. |
| **Cancelado** | Sale de la cola y queda en el historial con el motivo en las notas. |

**Pagado** y **Notificado** (se avisó al cliente) son marcas aparte, con su fecha, que se pueden poner o quitar. Una cola solo muestra Agendado y EnProceso.

## Dónde se guarda todo

| Qué | Dónde |
|---|---|
| Configuración | `%AppData%\TostatronicCnc\produccion.json` |
| Datos (carpeta configurable) | `Documentos\Tostatronic CNC\Produccion` por defecto |

Con la variable de entorno **`TOSTATRONIC_CNC_PRODUCCION_DIR`** apuntando a una carpeta, la configuración se lee y se guarda en `<carpeta>\produccion.json`, los datos van por defecto a `<carpeta>\Produccion` y los secretos del servidor remoto también quedan ahí. Sirve para **pruebas**: tener un taller «de práctica» sin tocar los datos reales.

**Por omisión los datos son locales**: están solo en tu computadora y el programa no hace ninguna petición de red. En el modo opcional [«Servidor remoto»](servidor-remoto.md) (Configuración → «Dónde se guardan los datos») esa misma carpeta pasa a ser la **copia de trabajo** que se sincroniza con un servidor, y se añade `sincronizacion.json`. Ese modo **no se ha probado contra un servidor real**: empieza con datos de práctica.

Dentro de la carpeta de datos:

```
trabajos.json              todos los trabajos, el siguiente folio y los contadores de desgaste
gastos.json                los gastos capturados a mano
sincronizacion.json        solo en modo servidor: lo que se sabe del servidor (ver servidor-remoto.md)
T-0001 - <placa>/          una carpeta por trabajo
  original/                copia del ZIP o la carpeta que mandó el cliente
  cnc/                     los .nc del trabajo y <placa>_reporte.txt
                           (en dos caras: cnc/inferior/ y cnc/superior/)
```

- Cada cambio se **guarda al momento**, escribiendo primero un temporal y reemplazando después, para que un apagón no deje el archivo a medias.
- El **folio** (`T-0001`, `T-0002`…) es consecutivo y **no se reutiliza**, ni aunque se pierda `trabajos.json`: también cuentan los nombres de las carpetas.
- Si `trabajos.json` o `gastos.json` están **dañados**, se aparta una copia como `.corrupto` (o `.corrupto-<fecha>`) y se empieza vacío, con un aviso. Nunca se borra nada sin avisar.
- Si `produccion.json` está dañado o no existe, el programa usa **los valores de fábrica** (sin aviso): revisa la configuración si de pronto ves tarifas distintas.
- En **dos caras**, los `.nc` de `cnc\` son de **referencia**: los programas reales los genera el asistente de dos caras.
- Es buena idea **respaldar** la carpeta de datos (copiarla a otro disco o a la nube): en modo local no hay otra copia.

## Configuración

Todo es editable (en la pestaña **Configuración**, con «💾 Guardar», o a mano en `produccion.json` con el programa cerrado).

| Ajuste | Por defecto | Para qué |
|---|---|---|
| `CostoMaquina` | $5,000 | Meta del fondo y base de la amortización. |
| `VidaUtilMaquinaHoras` | 300 h | Horas que se espera que dure la máquina. **Supuesto.** |
| `CostoBrocaDesbaste` | $15 | Un V-bit. |
| `VidaBrocaDesbasteCm2` | 728 cm² | Lo que aguanta un V-bit: unos 4 trabajos de 14 × 13 cm. **Supuesto.** |
| `CostoBrocaPerforacion` | $8.50 | Una broca (caja de 10 por $85). |
| `VidaBrocaPerforacionOrificios` | 1,000 | Orificios que aguanta una broca. **Supuesto.** |
| `MargenMinimoPct` | 30 % | Precio mínimo = costo + este margen. |
| `Tarifas` | tabla de arriba | Una por medida. |
| `FactorDobleCara` | 2 | Multiplica la tarifa en dos caras. |
| `PorcentajeUtilidadAlFondo` | 100 % | Qué parte de (cobrado − brocas) va al fondo. |
| `SegundosPorCambioHerramienta` | 120 s | Tiempo por cambio de broca. **Supuesto.** |
| `SegundosExtraPorBarreno` | 3 s | Tiempo extra por barreno. **Supuesto.** |
| `SegundosPorBajadaAislamiento` | 2.5 s | Tiempo por anillo de aislamiento. **Supuesto.** |
| `RecorridoXMm` / `RecorridoYMm` | 100 / 140 mm | Lo que cabe en la máquina. |
| `SeparacionMinimaMm` | 0.25 mm | Por debajo, `REDES_PEGADAS` (no se acepta). |
| `SeparacionRecomendadaMm` | 0.40 mm | Por debajo, `SEPARACION_JUSTA` (aviso). |
| `PistaMinimaMm` | 0.40 mm | Por debajo, `PISTA_DELGADA`. |
| `BrocaMinimaMm` / `BrocaMaximaMm` | 0.6 / 3.2 mm | Fuera de ese rango, `BROCA_CHICA` / `BROCA_GRANDE`. |
| `MaxDiametrosDistintos` | 4 | Más que esto, `MUCHAS_BROCAS`. |
| `UnSoloArchivo` | `true` | Los trabajos se generan con el [archivo único con cambios de herramienta](cambio-herramienta.md); `false` = un archivo por herramienta. El contorno siempre va aparte. |
| `CarpetaDatos` | `Documentos\Tostatronic CNC\Produccion` | Dónde se guardan los trabajos. |
| `PlantillaMensaje` | «Hola {cliente}, tu placa {placa} (folio {folio}) ya está lista para recoger. Total: {total}. ¡Gracias! — Tostatronic» | Mensaje de WhatsApp. Marcadores: `{cliente}`, `{folio}`, `{placa}`, `{total}`. |
| `PrefijoPais` | `52` | Prefijo para armar el enlace de WhatsApp. |

El teléfono debe tener 10 dígitos (también se acepta con el prefijo `52` o `521` delante). Si no es válido, el programa lo dice y no arma el enlace.

### Qué son supuestos

Los **costos de compra** (máquina, brocas) y las **tarifas** son los del taller. En cambio, son **supuestos que conviene ajustar** con la experiencia: la vida útil de la máquina (300 h), la vida de las brocas (728 cm² y 1,000 orificios) y todos los **tiempos** (120 s por cambio de herramienta, 3 s por barreno, 2.5 s por anillo). **Los tiempos estimados no se han contrastado con tiempos reales de la máquina.** Cuando midas varios trabajos, ajusta estos valores: el costo de máquina y el tiempo prometido salen de ellos.

## Desde la línea de comandos

```powershell
tostatronic-cnc cotizar "C:\ruta\PCB_MiPlaca.zip" --caras 2 --cantidad 5 --baquelita 40
```

Valida y cotiza **sin escribir archivos**, con la `produccion.json` guardada y el primer preset de maquinado.

| Opción | Para qué |
|---|---|
| `--caras 1\|2` | Cotizar a esa cantidad de caras aunque la placa traiga otra. Sin ella, 2 si la placa trae pistas en las dos capas. |
| `--cantidad N` | Piezas (entero desde 1; por defecto 1). |
| `--baquelita $` | Monto de la baquelita, aparte (por defecto 0). |

Imprime, en orden: el **veredicto**, los datos de la placa (CAD, caras, medidas, si cabe), los hallazgos (**ERRORES**, **AVISOS**, **INFO**, cada uno con su «Cómo resolver»), las **brocas** por diámetro, el **tiempo estimado**, el **costo por pieza**, el **precio por pieza** (mínimo, tarifa y sugerido) y, si hay más de una pieza o baquelita, el **total**.

**Código de salida:** `0` fabricable (con o sin avisos), `2` NO fabricable (o no legible), `1` error de uso (ruta inexistente, opción inválida).

## Preguntas frecuentes

**¿Puedo registrar una placa NO fabricable?** Sí, pero solo marcando la casilla **«Registrar de todos modos (no fabricable)»** en «Nuevo trabajo»: se registra y queda anotado en el trabajo que se hizo a pesar de los errores.

**¿Por qué el contorno no se cobra?** Porque en el taller casi siempre se corta a mano. Su archivo se genera igual, pero queda como opcional y no cuenta en el tiempo ni en el costo. Si algún día se cobra, hay que añadirlo a la fórmula.

**¿El mensaje de WhatsApp se envía solo?** No. Se abre un enlace de WhatsApp con el mensaje escrito y tú lo mandas.

**¿Por qué el precio sugerido casi siempre es la tarifa?** Porque con los valores de fábrica el costo de una placa es de unos pocos pesos. El mínimo es un piso, no el precio normal.

**¿Funciona con una CNC GRBL?** El módulo no depende de la máquina: valida y cotiza igual. Fabricar sí depende de la máquina que uses (la Wegstr está probada; GRBL, solo en simulador).

**¿Los datos van a la nube?** No, a menos que actives tú el modo opcional de [servidor remoto](servidor-remoto.md). Por omisión todo queda en tu PC, en la carpeta de datos.

**Cambié las tarifas y no se actualizó un trabajo ya registrado.** Correcto: cada trabajo guarda la cotización del momento en que se registró. Puedes cambiar su precio final a mano.

**¿Qué tan confiables son los tiempos?** Son una estimación con tiempos supuestos, aún sin contrastar con tiempos reales. Úsalos como orden de magnitud.
