# Contrato de comunicación v1

## Transporte

WSS sin compresión. El cliente solicita y verifica el subprotocolo `wolfdeck.v1`. Cada mensaje de aplicación es un objeto JSON UTF-8. La longitud máxima acumulada de todos sus fragmentos es 16 384 bytes hacia Windows y 65 536 bytes hacia Android. El límite se aplica durante la recepción, antes de entregar el mensaje ensamblado. El tope de 16 KiB cubre solicitudes compactas y limita el coste por cliente en Windows. El de 64 KiB deja margen para futuras instantáneas del host. El tamaño se cuenta sobre el JSON completo en bytes UTF-8 y no cambia su esquema ni los tipos permitidos. Profundidad máxima 12 para el JSON. No se admiten propiedades duplicadas, desconocidas o ausentes, valores fuera de rango ni tipos distintos a su esquema. Campos y tipos distinguen mayúsculas.

## Sobre y mensajes de diagnóstico

| Campo | Tipo y validación |
|---|---|
| `v` | Entero JSON. Versión admitida: 1. |
| `type` | Cadena enumerada por dirección y ruta. |
| `id` | UUID de correlación en formato canónico hexadecimal minúsculo con guiones, distinto de cero. Solo los errores sin correlación fiable pueden poner `null`. |
| `payload` | Objeto JSON con campos definidos por el tipo. |

| Tipo | Dirección y carga |
|---|---|
| `probe.ping` | Android a Windows. Objeto vacío. |
| `probe.pong` | Windows a Android. Objeto vacío y el mismo `id`. |
| `error` | Windows a Android en el prototipo. Carga con el único campo `code`. |

El diagnóstico usa exclusivamente `/v1/probe` en loopback, con puerto efímero y CA de instalación de prueba acotada al cliente. La URL WSS conserva el nombre DNS autenticado aunque el socket se conecte a otra IP de loopback. El laboratorio limita a ocho conexiones concurrentes, treinta mensajes por conexión y diez segundos de vida tras la actualización WSS. Estos límites son de diagnóstico.

## Errores

| Resultado | Significado |
|---|---|
| TLS abortado | Falló la autenticación criptográfica, antes de enviar JSON. |
| HTTP 400 | Actualización WebSocket inválida, subprotocolo ausente o `Origin` presente. |
| `invalid_message` | JSON o esquema inválido. `id` es nulo. UTF-8 inválido puede cerrarse antes en la capa WebSocket con 1007. |
| `unsupported_version` | Sobre válido con versión distinta. Devuelve el `id`. |
| `unsupported_type` | Sobre válido con un tipo no permitido. Devuelve el `id`. |
| Cierre 1003 | Se requiere texto. |
| Cierre 1008 | Se alcanzó la cuota de mensajes de diagnóstico. |
| Cierre 1009 | El mensaje supera el límite acumulado. |

Los códigos son estables y se localizan en el cliente. No se devuelve el texto recibido ni se incluyen secretos en diagnósticos. Un cierre HTTP/TLS o WebSocket tiene prioridad sobre una respuesta JSON.

## Sesiones de dispositivo con acciones simuladas

`/v1/session` requiere `X-WolfDeck-Device` con el UUID de dispositivo y `Authorization: Bearer` con la credencial Base64url de 32 bytes. Las cabeceras viajan después de la validación TLS. Una credencial incorrecta, caducada o revocada recibe HTTP 401.

El servidor emite `session.ready` con `sessionId`, `seq: 1`, `id: null` y estado simulado. Los mensajes cliente llevan `v`, `type`, `id`, `sessionId`, `seq`, `operationId` y `payload`. Cada dirección mantiene su propia secuencia desde 1. La sesión anterior, una repetición o un salto producen cierre 1008. La carga de los tipos iniciales es un objeto vacío. `session.ping` y `sim.renew` llevan `operationId: null`. `sim.pulse`, `sim.hold` y `sim.release` llevan un UUID independiente para deduplicar por dispositivo durante 120 s. El servidor responde `session.ack` con el `id` correlacionado y `payload` con `status` y el indicador `held`. Los estados son `ok`, `duplicate`, `conflict`, `busy` y `stale`. Una simulación sostenida vence a los 3 s sin renovación y se invalida con la desconexión o sustitución de sesión.

## Botonera autenticada

Cuando `session.ready.payload.board` vale `true`, el cliente puede usar la botonera del protocolo v1. Se aplican la autenticación, las secuencias y los límites de la sesión existente.

| Tipo | Carga y resultado |
|---|---|
| `board.get` | `operationId: null`, carga `{revision}`. Una cadena vacía solicita la vista inicial. `session.ack` devuelve `status: "unchanged"` o `status: "board"` con revisión, nombres de perfil y página, filas, columnas, separación, `reset`, `cells` y `removed`. Los cambios contienen las celdas que se deben actualizar y los UUID que se deben quitar. |
| `board.press` | `operationId` UUID único, carga `{revision, button, gesture}` con UUID de botón y gesto `tap` o `hold`. La revisión debe coincidir con la vista vigente del dispositivo. El host devuelve `ok`, `denied`, `ignored` o `failed`, además de los estados existentes de deduplicación. |
| `board.navigate` | `operationId` UUID único y carga `{revision, direction}` con `previous` o `next`. El host comprueba la revisión y los límites del perfil activo de ese dispositivo. Devuelve `ok` o `denied`. No ejecuta acciones de Windows. |
| `board.select` | `operationId` UUID único y carga `{revision, kind, value}`. Para `profile`, `value` es un UUID de perfil. Para `mode`, es `classic` o `cabin`. El host valida la revisión y la disponibilidad, y devuelve `ok`, `denied` o `failed`. |

La respuesta `board` anuncia los selectores con `profileId`, `profiles` (hasta 16 pares `{id, name}`), `canShowClassic` y `canShowCabin`. El perfil elegido queda asignado al dispositivo autenticado. El modo modifica su vista durante la ejecución del anfitrión, seleccionando la variante de la misma página cuando existe. Si la página no dispone de ese modo, se muestra la primera página compatible del perfil.

El servidor resuelve las acciones desde la configuración local. La botonera transmite apariencia e identificadores de recursos y mantiene las acciones y sus rutas en Windows.

Cada celda puede incluir `reading` con `available`, `value`, `unit` y `active`. Una lectura actualizada se envía en el delta aunque la revisión del diseño siga igual. Las credenciales y los destinos de las integraciones permanecen en Windows.

Desde v0.11.0, las respuestas incluyen `automatic`, `previousPage` y `nextPage`. El cliente activa la navegación directa solo cuando el servidor anuncia una dirección disponible. En modo automático, el servidor publica una cuadrícula compatible de 6 × 8 para clientes anteriores. Los clientes nuevos ordenan las celdas por su posición y ajustan filas y tamaños al espacio disponible.

`GET /v1/assets/{sha256.extension}` utiliza HTTPS, las mismas cabeceras de dispositivo y el mismo puerto de sesiones. El servidor comprueba que el recurso pertenece a la última vista enviada al dispositivo. La respuesta lleva `Content-Length` y bytes binarios, con 8 MiB como máximo por archivo, cuatro descargas simultáneas y 30 s por transferencia. Android comprueba SHA-256 antes de publicar el archivo en la caché. Los límites WSS permanecen en 16 KiB hacia Windows y 64 KiB hacia Android.

## Emparejamiento

Ruta exclusiva `/v1/pair` con límite de 4096 bytes por mensaje y hasta cinco segundos para la primera solicitud. El texto QR en loopback tiene formato `WD1.<host-id>.<puerto>.<caducidad-unix>.<invitation-id>.<secreto>.<CA-DER>`. Los dos UUID del QR usan 32 hexadecimales minúsculos. El secreto de 256 bits y la CA pública DER se codifican con Base64url sin relleno. El nombre TLS se deriva del identificador del host.

`WD1` sigue reservado para loopback. `WD2` conserva los campos y añade la IPv4 privada con guiones al final. `WD3:` es el formato LAN predeterminado. Usa Base45 alfanumérico para el bloque binario en este orden: identificador de host (16 bytes), puerto (2 bytes), caducidad Unix (8 bytes), identificador de invitación (16 bytes), secreto (32 bytes), IPv4 (4 bytes) y CA DER hasta el final. Puerto y caducidad usan orden big-endian. Se mantienen los mismos controles de seguridad y el lector acepta los tres formatos. Windows puede mostrar `WD2` para clientes anteriores. LAN usa TCP 47440 para emparejar y TCP 47439 para sesiones. El anuncio multicast `WD-LAN1 <nombre-TLS>` se emite a `239.255.47.41:47441/UDP` con TTL 1. La dirección del emisor es una sugerencia. Android valida subred e identidad TLS antes de usar la credencial.

| Tipo | Identificador y carga |
|---|---|
| `pair.request` | `id` es el UUID canónico de la invitación. La carga contiene `secret` y `verifier`, ambos Base64url. El verificador es SHA-256 de la credencial aleatoria que Android mantiene localmente. |
| `pair.confirm` | `id` es el UUID generado por Windows para el intento reservado. La carga contiene `code`, una cadena de seis dígitos. |
| `pair.result` | Para una reserva, `id` es el mismo UUID del intento y la carga lleva `status` y `deviceId`, este último nulo salvo en `approved`. Una solicitud no admitida recibe `id: null` y solo `status: "unavailable"`. |

El cliente envía una única solicitud después de validar TLS. El host reserva e invalida el secreto antes de mostrar la confirmación. Solo la decisión local del intento reservado puede autorizar la escritura DPAPI. Si se pierde la respuesta tras enviar la solicitud, Android conserva el registro pendiente cifrado, que no habilita una sesión. La resolución de ese estado queda para la autenticación operativa posterior.
