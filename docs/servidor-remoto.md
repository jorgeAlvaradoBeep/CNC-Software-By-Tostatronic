# Servidor remoto: Producción en varias sucursales

Desde la versión 1.2.0 el módulo [Producción](produccion.md) puede guardar sus datos en **un servidor** en vez de solo en la computadora, para que **varias sucursales** de un mismo taller vean la misma cola de trabajos, los mismos folios, los mismos gastos y la misma configuración de costos. Este documento explica cómo se activa, cómo se comporta y, sobre todo, **qué contrato HTTP tiene que cumplir un servidor** para funcionar con el programa.

> **Estado:** probado con **22 pruebas automáticas** contra un servidor falso en memoria (`tests/Tostatronic.Cnc.Tests/SincronizacionRemotaTests.cs` y `ServidorFalso.cs`) y con una prueba de humo de la aplicación contra un servidor falso local. **Todavía NO se ha probado contra un servidor real.** Tampoco se han ejercitado a mano con un servidor los flujos de la interfaz «registrar un trabajo en remoto», «fabricar un trabajo que registró otra sucursal (descarga y regeneración de programas)» ni el aviso de conflictos. Los trabajos de dos caras no tienen prueba de regeneración de programas en otra sucursal. Si lo vas a usar de verdad, empieza con datos de práctica (ver [Probarlo sin riesgo](#probarlo-sin-riesgo)).
>
> **El proyecto no incluye un servidor.** El autor usa uno propio, dentro de la API privada de su negocio; no se publica. Cualquiera puede implementar el contrato de [más abajo](#el-contrato-http) con la tecnología que prefiera.

![Configuración de Producción con «En un servidor (varias sucursales)» elegido y «Probar conexión»](img/produccion-servidor.png)

*Captura de la aplicación contra un servidor falso local de pruebas (por eso la dirección es `http://127.0.0.1:5197/api/`), con el acceso por «Llave». Los datos son de prueba.*

## Para quién es

- **Por omisión todo es Local.** Si no activas nada, el programa **no hace ninguna petición de red** (hay una prueba automática que lo comprueba) y los datos viven solo en tu computadora, como siempre. La mayoría de los talleres no necesita esto.
- El modo servidor es **opcional** y sirve a un taller con **varias sucursales o varias computadoras** que deben compartir la cola, los folios y las finanzas.
- Hace falta **un servidor que tú pongas** (ver [El contrato HTTP](#el-contrato-http)).

## Cómo activarlo

1. Abre **Producción…** → pestaña **Configuración** → bloque **«Dónde se guardan los datos»**.
2. Elige **«En un servidor (varias sucursales)»** y llena:

   | Campo | Qué poner |
   |---|---|
   | **Dirección del servidor** | La dirección base de la API, por ejemplo `http://192.168.1.50:5100/api` (con `http://` o `https://`; el `/` final es opcional). A partir de ella se arman `{base}/Auth/login` y `{base}/Cnc/…`. |
   | **Clave de esta sucursal** | **Obligatoria.** Un nombre corto de esta computadora o sucursal, por ejemplo `centro`. Se manda en la cabecera `X-Sucursal-Id` y queda anotada en los trabajos que se registran aquí. |
   | **Tipo de acceso** | **«Usuario y contraseña»** (el programa inicia sesión con `POST {base}/Auth/login` y usa el token) o **«Llave»** (una llave fija que va en la cabecera `X-Api-Key`, sin inicio de sesión). |
   | **Usuario** | Solo con «Usuario y contraseña». |
   | **Contraseña o llave** | Se escribe una vez; después la caja queda vacía y dice «Hay una contraseña guardada… Déjalo vacío para conservarla». |

3. Pulsa **«Probar conexión»** (usa lo escrito, aunque aún no lo hayas guardado). Contesta, por ejemplo, «Conectado: servidor en rev 42 (versión …).», «Usuario o contraseña incorrectos.», «Llave incorrecta: el servidor no la aceptó.», o «No se pudo conectar: en esa dirección no está el servidor de producción (404). Revisa la dirección (suele terminar en /api).».
4. Pulsa **«💾 Guardar»**. Si es la primera vez que activas el servidor, pregunta antes de subir los trabajos de esta computadora (ver [Primera activación](#primera-activación-con-trabajos-locales)); luego sincroniza enseguida y muestra un resumen.

El programa no deja guardar si falta la dirección, la clave de sucursal, el usuario (en acceso por usuario) o la contraseña/llave. Con `http://` (sin `s`) aparece en naranja el aviso de que **los datos viajan sin cifrar** (ver [Seguridad](#seguridad)).

La dirección, la sucursal, el tipo de acceso, el usuario y la carpeta de datos son **solo de esta computadora**. Para volver a Local, elige «En esta computadora (local)» y guarda; los datos locales se conservan.

Cuando está activo, la ventana de Producción muestra abajo a la derecha un indicador (`Local`, `☁ Sincronizado 14:32`, `☁ Sin conexión · 3 cambio(s) por subir`…) y el botón **«Sincronizar ahora»**; la cola gana una columna **Sucursal**; y el botón «Producción…» de la ventana principal añade `☁N` cuando hay N cambios por subir.

## Cómo se comporta

### Local primero

La carpeta de datos de la computadora **sigue siendo la copia de trabajo**: todo lo que ves y haces (cola, historial, finanzas, FABRICAR) se lee y se escribe ahí, con o sin red. El servidor es el punto de encuentro: el programa **baja** lo que otras sucursales cambiaron y **sube** lo que cambió aquí. Sin conexión no pierdes nada: se sigue trabajando y se sube después.

### Cuándo sincroniza

Todo esto ocurre en segundo plano, sin congelar la ventana:

| Cuándo | Detalle |
|---|---|
| Al abrir el programa (o al guardar la configuración) | Enseguida, o a los 2 s. |
| **Cada 45 segundos** | Mientras el programa esté abierto (aunque la ventana de Producción esté cerrada). |
| Al **activar** la ventana de Producción | Si la última sincronización fue hace más de 15 s. |
| **A los ~2 segundos de cada cambio** hecho aquí | Se agrupan varios cambios seguidos en una sola sincronización. |
| Al **registrar** un trabajo y al **terminar un programa** en la máquina | Enseguida, para que la otra sucursal lo vea ya. |
| Al pulsar **«Sincronizar ahora»** | Cuando quieras. |

Nunca corren dos sincronizaciones a la vez: si llega otra mientras hay una en curso, se repite al terminar.

### Sin conexión

- Todo lo que hagas queda **pendiente** y **se sube solo al volver la red** (el indicador dice cuántos cambios faltan).
- **La excepción: registrar un trabajo nuevo.** El **folio lo da el servidor** (para que dos sucursales nunca repitan folio), así que sin conexión «REGISTRAR Y AGENDAR» falla con un mensaje claro y **no crea nada**. Reintenta cuando haya red.
- **Fabricar** un trabajo cuyos programas ya están en esta computadora funciona sin red. Si el trabajo lo registró **otra sucursal** y aquí faltan sus programas, se necesita el servidor para bajar el original (ver [Fabricar un trabajo de otra sucursal](#fabricar-un-trabajo-de-otra-sucursal)).
- Una respuesta `502`, `503` o `504` del servidor se trata igual que «sin conexión»: se reintenta en la siguiente sincronización.

### Conflictos: gana el primero en subir

Cada trabajo, gasto y documento lleva un **número de revisión** que sube con cada cambio. Si dos sucursales cambian **el mismo registro** (aunque sea un campo distinto, porque se compara el registro completo), **gana el primero que sube**: la otra recibe el rechazo del servidor (`409`), **carga la versión del servidor** y **descarta su cambio local**, y la ventana lo avisa con una franja amarilla «☁ OTRA SUCURSAL CAMBIÓ LO MISMO: SE CARGÓ LA VERSIÓN DEL SERVIDOR», con el detalle de qué registro fue. La franja no se pierde hasta que pulsas **✕** («Ya los vi»). Si la otra sucursal eliminó lo que tú cambiaste, también se descarta tu cambio con aviso.

Para no pisarse, conviene que **una sola computadora a la vez** edite un mismo trabajo (por ejemplo, la que lo está fabricando).

Dos excepciones al «gana el servidor»:

- **El desgaste de las brocas se suma**: si dos sucursales fabrican a la vez, los centímetros cuadrados y los orificios de las dos se suman, y si alguien registra «Cambié la broca…», el cambio más reciente reinicia el contador.
- **La configuración compartida** (ver abajo) sí gana el servidor, con aviso.

### Configuración: qué se comparte y qué es de cada computadora

- **Se comparte** (documento `configuracion`): los costos, tarifas, márgenes, tiempos, reglas de validación (separación mínima, pista mínima, rangos de broca…), la opción de archivo único, la plantilla del mensaje al cliente y el prefijo de país. Cuando alguien guarda un cambio, llega a las demás sucursales y se aplica solo («Llegó la configuración compartida…»).
- **Es local de cada computadora** (nunca viaja ni se sobrescribe): `CarpetaDatos`, `ModoDatos`, `ServidorUrl`, `ServidorSucursal`, `ServidorAutenticacion` y `ServidorUsuario`. Esta lista sale de `ConfiguracionProduccion.CamposLocales`.
- **Tampoco se comparte** el *preset de maquinado* (`cam-presets.json`, el de «PCB desde Gerber»): es de cada computadora. Los programas de un trabajo se regeneran con el primer preset de la computadora que fabrica, así que **conviene que todas usen el mismo preset**.
- **Cuidado al sumar una computadora:** en su primera sincronización con un servidor que ya tiene configuración compartida, **esa configuración reemplaza los costos y tarifas que tenía localmente** (se avisa: «Se cargó la configuración compartida del servidor…»).

### Primera activación con trabajos locales

Si venías trabajando en modo local y activas el servidor, los trabajos que ya tenías **se suben**. Como el servidor ya puede tener folios de otras sucursales, el programa pide un folio al servidor para cada trabajo local:

- Si el servidor está vacío o va atrás, **se conservan tus folios** (se adelanta el contador del servidor, hasta 50 lugares).
- Si el folio ya existe en el servidor, **el trabajo recibe un folio nuevo y su carpeta se renombra** (`T-0001 - placa` → `T-0007 - placa`), y se te avisa cuál fue («T-0001 … chocaba con los folios del servidor: ahora es T-0007»). **Si tenías anotado el folio viejo en papeles o mensajes, corrígelo.**
- Antes de empezar, el programa pide confirmación.

### Fabricar un trabajo de otra sucursal

Al registrar un trabajo, el programa **sube el ZIP original** (hasta 15 MB; si es una carpeta, la comprime). Cuando otra sucursal pulsa **«▶ FABRICAR»** (o «▶ Cargar en la máquina») en un trabajo cuyos programas no están en su computadora, el programa **baja el original y regenera el G-code con el mismo motor** («Bajando el original y regenerando los programas…»), con la configuración compartida y el preset local. Si los programas regenerados no salen con los mismos nombres que registró la otra sucursal (porque cambió el preset o la configuración), lo dice y pide revisar la carpeta antes de fabricar. Si el servidor no tiene el original (por ejemplo, pesaba más de 15 MB), lo dice y esa sucursal no puede regenerar.

Los trabajos de **dos caras** abren el asistente de dos caras a partir del original, igual que en modo local; **la regeneración en otra sucursal de un trabajo de dos caras no tiene prueba**.

### Qué se guarda en `sincronizacion.json`

Dentro de la carpeta de datos, junto a `trabajos.json` y `gastos.json`, el programa lleva `sincronizacion.json` con **lo que sabe del servidor**: la dirección del servidor a la que pertenece (si la cambias, empieza de cero sin mezclar), hasta qué revisión global ha visto, y por cada trabajo, gasto y documento su revisión, una huella (SHA-256) de la última versión sincronizada, la sucursal y si tiene original; más la lista de originales pendientes de subir y una descripción de lo que falta por subir. Para gastos y el desgaste guarda además su último JSON sincronizado (para poder borrarlos y mezclarlos). **No guarda la contraseña ni la llave.** Si se daña, se empieza de cero y se vuelve a cotejar con el servidor sin perder lo local. Es un archivo del programa: no lo edites.

En el servidor y en este archivo **nunca viajan rutas absolutas** de tu computadora: la carpeta de un trabajo va solo con su nombre y las rutas de sus programas, relativas.

## Seguridad

Sin suavizar:

- **Con `http://` (sin `s`) todo viaja sin cifrar**: tu usuario, tu contraseña (o tu llave) y los **datos de tus clientes** (nombre, teléfono, placa, precios). Quien pueda ver el tráfico de la red los puede leer. Usa `http://` solo en una red de confianza (por ejemplo, un servidor dentro de tu propia red local). **Para internet usa `https://`**, o una VPN.
- **Todavía no se ha probado con `https://`.** El programa lo acepta y usa el cifrado normal de .NET, pero no se ha ejercitado contra un servidor con certificado.
- **La contraseña o la llave no van en `produccion.json`.** Se guardan **cifradas con DPAPI de Windows para tu usuario** (`servidor-contrasena.secreto` o `servidor-llave.secreto`, en `%AppData%\TostatronicCnc\`): otro usuario de Windows, o el mismo archivo copiado a otra computadora, no puede leerlas (habrá que escribirlas de nuevo). Esto no te protege de un programa malicioso que corra con tu mismo usuario.
- **Sí van en `produccion.json`, en claro:** la dirección, la clave de sucursal, el tipo de acceso y el nombre de usuario.
- El servidor guarda **los datos completos de los trabajos** (incluido el nombre y teléfono de tus clientes). Protégelo y respáldalo como cualquier base de datos con datos personales.
- La clave de sucursal **no es un secreto**: solo identifica de dónde viene un cambio.

## El contrato HTTP

Cualquier servidor que cumpla esto funciona con el programa. La implementación de referencia es el servidor falso de las pruebas, **`tests/Tostatronic.Cnc.Tests/ServidorFalso.cs`** (en memoria, unas 200 líneas): léelo, es la forma más exacta de ver qué espera el cliente. El cliente está en `src/Tostatronic.Cnc.Produccion/ClienteServidor.cs` y el sincronizador en `SincronizadorRemoto.cs`.

### Reglas generales

- **Dirección base** `{base}`, p. ej. `http://host:5100/api`. Todas las rutas cuelgan de ella.
- **JSON en UTF-8**, con nombres de propiedad en **camelCase** en lo que manda el programa (`revBase`, `datos`…). Al leer, el programa no distingue mayúsculas de minúsculas.
- **`id` de trabajos y gastos: GUID en minúsculas con guiones** (`3f2a9c1e-7b4d-4c58-9e0a-1d2b3c4d5e6f`), tanto en la ruta como en los cuerpos. Guárdalos y devuélvelos en minúsculas (el servidor falso rechaza con 400 un id que no lo esté).
- **`datos`** es **un texto que contiene el JSON** del registro (el servidor **no tiene que entenderlo**: lo guarda tal cual y lo devuelve igual). El programa tolera que `datos` regrese como objeto JSON en vez de texto, pero lo que manda siempre es texto.
- **Fechas** (`modificado`, `hora`): ISO 8601 en UTC, como `2026-12-07T20:19:00.000Z`. El programa las trata como texto informativo.
- **Cabeceras en cada petición** (salvo el login):
  - `Authorization: Bearer {token}` (acceso por usuario y contraseña) **o** `X-Api-Key: {llave}` (acceso por llave).
  - `X-Sucursal-Id: {clave de sucursal}` (siempre, y es obligatoria). **El servidor debe exigirla en `PUT` y `POST`** y contestar `400` con `{"message": "…"}` si falta.
- **Errores:** el cuerpo, si lo hay, es `{"message": "texto en español"}`; el programa se lo muestra al usuario. Códigos que distingue:

  | Código | Cómo lo trata el programa |
  |---|---|
  | `200` | Éxito. |
  | `400` | Error con su `message` (p. ej. falta `X-Sucursal-Id`, id inválido). |
  | `401` | Con usuario y contraseña: vuelve a iniciar sesión **una vez** y reintenta; si sigue, «Usuario o contraseña incorrectos». Con llave: «Llave incorrecta». |
  | `403` | «El servidor no permite esta operación a este usuario». |
  | `404` | Registro u original que no existe; en `Cnc/estado-servidor` significa «esa dirección no es el servidor». |
  | `409` | Conflicto de revisión (ver abajo). |
  | `413` | El original pasa de 15 MB. |
  | `502` `503` `504` | «Sin conexión»: se reintenta en la siguiente sincronización. |
  | otros (`500`…) | Error con su mensaje. |

- **Tiempos límite del cliente:** 15 s por petición, 60 s para subir o bajar un original.
- **Una revisión global (`rev`).** El servidor lleva **un solo contador creciente** para todo. Cada vez que se crea o cambia un trabajo, un gasto o un documento, el contador sube y **el registro toma ese número como su `rev`**. Así, «lo que cambió después de la revisión N» es «todo registro con `rev` > N».

### Los endpoints

| Método y ruta | Para qué |
|---|---|
| `POST {base}/Auth/login` | Iniciar sesión (solo acceso por usuario y contraseña). |
| `GET {base}/Cnc/estado-servidor` | «Probar conexión». |
| `GET {base}/Cnc/cambios?desde={rev}` | Todo lo que cambió después de `rev` (0 = todo). |
| `POST {base}/Cnc/folio` | Reservar el siguiente folio. |
| `PUT {base}/Cnc/trabajos/{id}` | Crear o actualizar un trabajo. |
| `PUT {base}/Cnc/gastos/{id}` | Crear, actualizar o borrar un gasto. |
| `PUT {base}/Cnc/documentos/{clave}` | Crear o actualizar un documento compartido. |
| `PUT {base}/Cnc/trabajos/{id}/original` | Subir el ZIP original. |
| `GET {base}/Cnc/trabajos/{id}/original` | Bajar el ZIP original. |

#### `POST Auth/login`

Cuerpo (sin cabeceras de autenticación):

```json
{ "NombreUsuario": "taller", "Contraseña": "secreta" }
```

Respuesta `200` con un token. El programa busca una propiedad llamada `token` (sin distinguir mayúsculas) **en la raíz o un nivel adentro**, así que sirven `{"token":"…"}` y `{"data":{"Token":"…","expira":3600}}`. Credenciales malas: `400`, `401` o `403`. El programa **no usa la caducidad**: guarda el token en memoria y, si un día recibe `401`, vuelve a iniciar sesión y reintenta una vez. Con acceso por llave no se llama.

#### `GET Cnc/estado-servidor`

```json
{ "ok": true, "version": "1.0", "rev": 42, "hora": "2026-12-07T20:19:00.000Z" }
```

`rev` es la revisión global actual; `version` y `hora` son informativos y opcionales.

#### `GET Cnc/cambios?desde={rev}`

Todo lo que tiene `rev` mayor que `desde`, **en una sola respuesta** (el programa no pagina), más la revisión global actual:

```json
{
  "rev": 57,
  "trabajos": [
    { "id": "3f2a9c1e-…", "rev": 55, "eliminado": false, "sucursal": "centro", "usuario": "taller",
      "modificado": "2026-12-07T20:19:00.000Z", "tieneOriginal": true, "nombreOriginal": "PCB_MiPlaca.zip",
      "datos": "{…el JSON del trabajo…}" }
  ],
  "gastos": [
    { "id": "9b1d…", "rev": 56, "eliminado": false, "sucursal": "centro", "usuario": "taller",
      "modificado": "2026-12-07T20:20:00.000Z", "datos": "{…}" }
  ],
  "documentos": [
    { "clave": "configuracion", "rev": 57, "sucursal": "centro", "usuario": "taller",
      "modificado": "2026-12-07T20:21:00.000Z", "datos": "{…}" }
  ]
}
```

- Los registros **eliminados no desaparecen**: se devuelven con `"eliminado": true` para que las demás sucursales se enteren.
- Las listas pueden venir vacías u omitirse.
- El programa recuerda el `rev` de la respuesta y la siguiente vez pide `desde={ese rev}`.
- Las `clave` de documentos que no conoce (hoy solo usa `configuracion` y `desgaste`) las ignora.

#### `POST Cnc/folio`

Cuerpo `{}`. Reserva **de forma atómica** el siguiente número de folio y lo regresa:

```json
{ "numero": 8 }
```

`numero` es un entero mayor que 0 que **no se vuelve a entregar nunca**. El programa lo da formato `T-0008`.

#### `PUT Cnc/trabajos/{id}`

```json
{
  "revBase": 0,
  "datos": "{…el JSON del trabajo…}",
  "eliminado": false,
  "folio": "T-0008", "cliente": "Ana Prueba", "telefono": "5512345678", "placa": "Demo_DIP8",
  "estado": "Agendado", "orden": 3, "total": 30.00
}
```

`folio`, `cliente`, `telefono`, `placa`, `estado`, `orden` y `total` repiten datos que ya vienen en `datos`, **solo para que el servidor pueda indexar o consultar** sin leer el JSON; la fuente de verdad es `datos`. `revBase` es la revisión que el programa conocía (**0 si lo crea**). El programa hoy no borra trabajos (los cancela, que es un estado), pero un trabajo con `"eliminado": true` que llegue en `cambios` sí lo respeta.

#### `PUT Cnc/gastos/{id}`

```json
{ "revBase": 0, "datos": "{…el JSON del gasto…}", "eliminado": false }
```

Un gasto borrado se manda con `"eliminado": true`.

#### `PUT Cnc/documentos/{clave}`

```json
{ "revBase": 0, "datos": "{…}" }
```

`clave` es `configuracion` (costos, tarifas y reglas del negocio; sin los campos locales) o `desgaste` (contadores de las brocas). Va con `Uri.EscapeDataString`.

#### Respuesta de los tres `PUT`

Si `revBase` es igual a la revisión **actual** del registro (o es `0` y el registro no existe), el servidor lo guarda, **sube el contador global**, asigna ese número como la `rev` nueva del registro y contesta:

```json
{ "rev": 58 }
```

Si no coincide, **no guarda nada** y contesta `409` con la versión vigente:

```json
{ "message": "Otra sucursal cambió el registro.", "rev": 58, "datos": "{…}", "eliminado": false }
```

El programa, ante un `409`, carga esos `datos` (ver [Conflictos](#conflictos-gana-el-primero-en-subir)). Si el registro no existe y llega `revBase` distinto de 0, también es conflicto (`rev` 0, sin `datos`).

#### `PUT Cnc/trabajos/{id}/original`

Cuerpo: **los bytes del ZIP**, con `Content-Type: application/zip` y la cabecera `X-Nombre-Archivo: {nombre del ZIP, con Uri.EscapeDataString}`. Máximo **15 MB** (`413` si lo pasa). El trabajo **tiene que existir ya** (`404` si no): el programa sube primero el trabajo y luego el original. Respuesta:

```json
{ "rev": 59, "bytes": 123456 }
```

Subir el original **cuenta como un cambio del trabajo**: sube el contador global y el trabajo toma `rev` nueva, que es la que debe regresar. A partir de ahí, `cambios` debe traer `tieneOriginal: true` y `nombreOriginal` para ese trabajo.

#### `GET Cnc/trabajos/{id}/original`

Responde `200` con los bytes del ZIP y la cabecera `X-Nombre-Archivo` (con `Uri.EscapeDataString`), o `404` si el trabajo no tiene original.

### Una sugerencia de diseño para el servidor

Es solo una sugerencia, no parte del contrato. La implementación del autor (privada, dentro de la API de su negocio) guarda cada registro como **un documento JSON más una revisión global**, en cinco tablas:

| Tabla | Para qué |
|---|---|
| `CncContador` | Los dos contadores atómicos: el del **folio** y el de la **revisión global**. |
| `CncTrabajo` | `Id`, `Folio`, `Sucursal`, `Usuario`, `Cliente`, `Telefono`, `Placa`, `Estado`, `Orden`, `Total` (las columnas redundantes de `PUT`), `Datos` (el JSON, como texto), `Rev`, `Eliminado`, `Modificado`. |
| `CncGasto` | `Id`, `Sucursal`, `Usuario`, `Datos`, `Rev`, `Eliminado`, `Modificado`. |
| `CncDocumento` | `Clave` (`configuracion`, `desgaste`), `Datos`, `Rev`, `Sucursal`, `Usuario`, `Modificado`. |
| `CncArchivo` | El ZIP original de un trabajo (bytes y nombre). |

Cada `PUT` va en **una transacción**: leer el registro, comparar `revBase` con su `Rev`, y solo si coinciden incrementar el contador global, guardar con ese número y confirmar. `GET cambios` es una consulta por `Rev > desde` en las tres tablas más la lectura del contador. Con eso se cumple todo el contrato sin que el servidor tenga que entender el contenido de los trabajos.

## Probarlo sin riesgo

- **Con las pruebas automáticas:** `dotnet test Tostatronic.Cnc.slnx` corre las 22 de sincronización remota, que cubren, entre otras cosas: dos sucursales que convergen con los mismos folios, el conflicto (gana el primero y el otro recibe aviso), sin conexión y reintento, `503` tratado como sin conexión, folios únicos entre sucursales, la renumeración al activar con trabajos locales, la regeneración de programas a partir del original bajado, gastos y su borrado, la configuración compartida sin tocar los campos locales, la suma del desgaste, el token que caduca, el acceso por llave, los ids en minúsculas, el cambio de servidor y que en modo local no se haga ninguna petición.
- **Con datos de práctica:** la variable de entorno **`TOSTATRONIC_CNC_PRODUCCION_DIR`** redirige la configuración (`<carpeta>\produccion.json`), los datos (`<carpeta>\Produccion`) y los secretos cifrados a otra carpeta. Así puedes abrir el programa con un taller «de práctica» y un servidor de prueba sin tocar tus datos reales:

  ```powershell
  $env:TOSTATRONIC_CNC_PRODUCCION_DIR = "C:\Pruebas\TallerPractica"
  .\Tostatronic.Cnc.App.exe --produccion
  ```

## Lo que NO se ha probado

- **Ningún servidor real.** Solo el servidor falso en memoria de las pruebas y una prueba de humo de la aplicación contra un servidor falso local.
- **`https://`.**
- Por la interfaz, a mano, con un servidor: registrar un trabajo en modo remoto, fabricar un trabajo de otra sucursal (descarga del original y regeneración), y el aviso de conflictos.
- La regeneración de programas de un trabajo de **dos caras** en otra sucursal.
- Cuántos trabajos, gastos y originales aguanta antes de volverse lento: el programa pide todos los cambios en una sola respuesta, sin paginar.
