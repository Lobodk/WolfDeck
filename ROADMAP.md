# Hoja de ruta

**Español.** Tras la beta, la prioridad de la 1.0 es validar OBS y Star Citizen en ejecución, más modelos Android, temperaturas en hardware compatible y previsualización WebM en Windows. Después de la 1.0 quedan USB, plugins externos, control de Android y varios ordenadores.

**English.** After the beta, 1.0 priorities include validation with live OBS and Star Citizen, more Android models, temperature readings on compatible hardware, and WebM preview on Windows. Post-1.0 plans include USB, external plugins, Android device control, and multiple PCs.

| Fase | Criterio de aceptación |
|---|---|
| 0 · Planificación | Inventario y plan revisados en solo lectura. |
| 1 · Fundamentos e identidad visual | Git local, documentación base, identidad oficial y esqueletos compilados. |
| 2 · Comunicaciones y seguridad | Identidad, emparejamiento, credenciales, revocación, sesiones simultáneas, reconexión, descubrimiento y LAN privada. Las acciones se prueban mediante simulación. |
| 3 · Desarrollo funcional completo | Botonera, editor drag & drop, perfiles, páginas y carpetas, motor de acciones, macros acotadas, estados dinámicos e importación y exportación seguras. Superar la revisión de seguridad antes de habilitar efectos reales. |
| 4 · Integraciones y acabado | OBS, audio y volumen por aplicación, monitorización, integración local oficial de Star Citizen, configuración y perfeccionamiento visual. |
| 5 · Validación y lanzamiento | Pruebas reales, auditoría, mediciones y optimización, empaquetado, documentación de usuario y lanzamiento. |

**Ampliaciones posteriores a 1.0:** USB, plugins externos, control del propio Android y varios ordenadores. La telemetría oficial de Star Citizen se adelantó a fase 4 por autorización expresa.

## Historial de tareas de la fase 2

Se conserva 2A como diseño y modelo de amenazas, y 2B como implementación. Las tareas 1 a 3 se entregaron en 2B.1, 2B.2 y 2B.3. Las restantes se agruparon en el bloque final de la fase 2. La validación física se registra en [STATUS.md](STATUS.md).

| Tarea | Comprobación para cerrar |
|---|---|
| 1. Transporte y contrato | Seleccionar y validar el cliente Android, documentar JSON v1 y ejecutar el diagnóstico WSS en loopback. |
| 2. Identidad TLS por instalación | Probar SAN DNS estable, resolución por red y vigencia. Probar rotación de hoja con la identidad persistente y el almacén protegido. |
| 3. Emparejamiento y persistencia | Validar primero con invitaciones de prueba, luego con QR y confirmación de Windows. Verificar expiración, reserva única, clic de aprobación, desconexión y almacenamiento protegido. |
| 4. Sesiones y autorización | Conectar varios clientes al catálogo simulado. Verificar permisos, revocación, renovación de credenciales, reconexión, deduplicación, límites y liberación simulada de entradas. |
| 5. Conectividad en LAN | Validar interfaz privada, IP cambiada y modo manual. Evaluar mDNS con las APIs del sistema y probar casos donde falle. Los cambios de cortafuegos se tramitan por separado. |
| 6. Cierre del prototipo | Ejecutar la matriz de [SECURITY.md](SECURITY.md), registrar la línea base de rendimiento y revisar riesgos residuales y los requisitos que bloquean efectos reales. |

Cada fase requiere autorización. Mantener cada tarea acotada a su criterio y registrar sus pruebas en STATUS.md.

## Validación pendiente de fase 3

- Completar la prueba conjunta del editor, la sincronización, las acciones locales y el cambio de perfil según la aplicación activa. Las teclas sostenidas requieren resolver los escenarios de liberación de [SECURITY.md](SECURITY.md).
- Verificar vídeo, GIF y la vista previa con distintos códecs y pantallas. Medir los recursos durante la reproducción de una botonera real.
- Verificar en móvil y tablet, con ambas orientaciones y al pasar a segundo plano, la pantalla activa de primer plano, el modo inmersivo, el bloqueo de orientación y la atenuación con restauración al tocar. Los resultados parciales están en [STATUS.md](STATUS.md).
