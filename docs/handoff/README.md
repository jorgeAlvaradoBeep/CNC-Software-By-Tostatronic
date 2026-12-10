# Notas de entrega por versión

Aquí hay **un archivo por versión** (`1.2.0.md`, `1.3.0.md`…). Sirve para dos personas:

- **Quien publica la release:** qué cambió, qué rompe, qué se probó y qué no, y los pasos exactos para publicarla, con el texto de las notas del release y un mensaje de commit ya propuestos.
- **Quien retoma el proyecto:** en qué quedó cada cosa, qué archivos se tocaron y qué sigue pendiente.

## Cómo se escribe uno

Cada archivo lleva, en este orden: resumen corto, cambios (con «qué cambia para quien lo usa»), cambios que rompen compatibilidad, archivos tocados por área, estado de pruebas, lo que **no** se ha probado en una máquina real, pasos para publicar y pendientes.

Reglas:

- **Estado real, sin suavizar.** Si algo se probó solo en simulador, se dice. Si nunca corrió en una máquina real, se dice.
- Se escribe **antes** de publicar, con la versión «en preparación», y se corrige al publicar (fecha, número de pruebas).
- El historial resumido para quien usa el programa está en [`CHANGELOG.md`](../../CHANGELOG.md); aquí va el detalle para quien mantiene el código.
- Los pasos de publicación siguen [`docs/instalador.md`](../instalador.md); si esa guía cambia, se actualiza también aquí.

## Versiones

| Versión | Estado | Archivo |
|---|---|---|
| 1.3.0 | publicada (2026-12-10) | [`1.3.0.md`](1.3.0.md) |
| 1.2.0 | publicada (2026-12-10) | [`1.2.0.md`](1.2.0.md) |
