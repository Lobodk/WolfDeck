# Decisiones técnicas

## Cierre de implementación de comunicaciones y seguridad

- Se mantiene la numeración histórica de 2A y 2B. La hoja de ruta oficial agrupa después de la fase 2 el desarrollo funcional en fase 3, las integraciones y acabado en fase 4, y la validación y lanzamiento en fase 5. USB, plugins, telemetría de Star Citizen, control Android y múltiples ordenadores se evalúan después de 1.0.
- La LAN requiere autorización de una interfaz y perfil privados. La recuperación de IP se limita a ese adaptador, perfil y prefijo, y conserva la identidad TLS. Se eligió un anuncio multicast pequeño y sin autenticación propia para evitar dependencias y reglas de entrada de descubrimiento. El anuncio solo aporta la dirección candidata. Android mantiene el nombre y la CA emparejados, también cuando se indica la dirección manualmente.
- Los registros nuevos incluyen caducidad de 180 días y revocación persistente. Los registros sin fecha autenticada de 2B.3 se vuelven a emparejar. La fase usa estado simulado, sin integrar aún inyección de teclas, macros ni adaptadores de aplicaciones.

## Emparejamiento QR en 2B.3

- QRCoder 1.7.0 genera un PNG con corrección M y ZXing Core 3.5.4 decodifica una fotografía tomada mediante la cámara local. Se conserva la CA pública completa en el QR para mantener la confianza fuera de banda. La entrega solo admite loopback en esta fase.
- La auditoría NuGet quedó habilitada para todo el grafo, incluidos QRCoder, System.Drawing.Common 6.0.0 y Microsoft.Win32.SystemEvents 6.0.0. La configuración conserva advertencias de seguridad y usa NuGet.org como fuente de avisos. La consulta OSV para ZXing Core 3.5.4, Java-WebSocket 1.6.1 y SLF4J API 2.0.16 no devolvió avisos para esas versiones.
- La credencial se genera en Android. Windows conserva exclusivamente su verificador y el ID del dispositivo que asigna después de la confirmación. Los registros Android de resultado incierto quedan pendientes y cifrados. No se sustituye un registro pendiente al escanear de nuevo la misma invitación. La reconciliación se difiere hasta disponer de autenticación operativa.

## Base de fase 1

- Windows usa C#, .NET 10 y WPF en `windows/`. Android usa Kotlin integrado en AGP y Jetpack Compose en `android/`.
- La configuración Android usa `minSdk 29` para incluir Android 10 y `compileSdk 36` y `targetSdk 36` para usar la plataforma ya instalada y el objetivo acordado.
- Combinación Android validada por compilación Debug: JBR 25.0.4.1, Gradle 9.5.0, AGP 9.3.1, Kotlin y compilador Compose 2.3.20, Compose BOM 2025.10.01 y Activity Compose 1.11.0.
- El lobo abstracto azul cian adjunto sustituye al husky de Wolf MC Panel. Los recursos comunes viven en `assets/brand/`.

Referencias: [Gradle y Java](https://docs.gradle.org/current/userguide/compatibility.html) · [AGP 9.3](https://developer.android.com/build/releases/agp-9-3-0-release-notes) · [Compose y Kotlin](https://developer.android.com/develop/ui/compose/setup-compose-dependencies-and-compiler).

## Arquitectura propuesta en fase 2A

| Decisión | Justificación |
|---|---|
| WSS con subprotocolo y JSON versionados. Windows es la autoridad. | Usa un transporte estándar bidireccional y un contrato explícito que admite validación por estado y control local de permisos. |
| CA privada por instalación, ancla transferida por QR y SAN DNS estable. | El primer contacto queda autenticado antes de enviar secretos. Una hoja se puede renovar y una IP puede cambiar conservando la identidad. El alcance de confianza es un solo PC. |
| Credencial portadora aleatoria por dispositivo, verificador en Windows y protección de secretos en ambas plataformas. | Permite caducar, rotar y revocar cada dispositivo en un registro local. Se pospone mTLS porque añadiría emisión y gestión de certificados de cliente. La posibilidad de reutilizar un token extraído queda reflejada en el modelo de amenazas. |
| Red privada, endpoint manual desde el principio y descubrimiento opcional con APIs del sistema. | El flujo manual permite probar cambios de IP y operar en redes que bloquean multicast. El descubrimiento mejora la localización del host sin intervenir en la confianza. |
| Generaciones de sesión, deduplicación y plazos de entradas. | Aíslan reconexiones y clientes concurrentes. El adaptador simulado permite comprobar estas propiedades antes de causar efectos en Windows. |
| Preferir Kestrel y WebSockets de ASP.NET Core, `System.Text.Json`, X.509 y DPAPI del entorno .NET. En Android, reutilizar la pila TLS, Keystore y un cliente WSS mantenido. | Reduce dependencias y reutiliza bibliotecas de plataforma. Se debe verificar la disponibilidad local de las referencias .NET y comprobar el comportamiento de cada biblioteca antes de adoptarla. |

## Pendientes antes de adoptar el diseño en código

- Verificar la resolución del SAN DNS estable por interfaz, la política de confianza en dispositivos Android API 29 y 36, y la validación del JSON recibido antes de conectar el módulo a la interfaz.
- Elegir captura y generación de QR sin servicios externos. Probar legibilidad del DER completo y rendimiento en una pantalla y un teléfono reales antes de fijar formato, tamaño máximo y biblioteca. Cualquier alternativa debe conservar el ancla transferida fuera de banda.
- Validar en dispositivos Android 10 y 16 el perfil X.509 comprobado en JVM y Windows. Definir el aviso de vencimiento de CA y el proceso de recuperación y reemparejamiento.
- Elegir puerto y confirmar selección de interfaz, restricciones de subred y posibilidad de mDNS. La regla de cortafuegos y cualquier permiso adicional requieren su propia autorización. Mantener API 29 como mínimo y 36 como objetivo inicial.
- Fijar esquemas, límites de carga y presupuestos de rendimiento a partir de las primeras pruebas. Resolver recuperación tras cierre forzado e interacción con entradas físicas antes de conectar un adaptador real.

El modelo de amenazas, el flujo detallado y los criterios verificables residen en [SECURITY.md](SECURITY.md).


## Selección del cliente en 2B.1

Se seleccionó Java-WebSocket 1.6.1 (MIT) con SLF4J API 2.0.16 como única dependencia transitiva directa del cliente, sin proveedor de logs añadido. La publicación 1.6.1 mantiene el proyecto e incluye la corrección del límite acumulado de fragmentos. Se comprobó el código etiquetado y se probó el límite de 64 KiB antes del fragmento final. La API ofrece un almacén TLS dedicado mediante una fábrica de sockets y un resolvedor configurable para la fase de LAN. La selección de la red concreta queda pendiente. [Publicaciones](https://github.com/TooTallNate/Java-WebSocket/releases/tag/v1.6.1) · [Implementación de fragmentación](https://github.com/TooTallNate/Java-WebSocket/blob/v1.6.1/src/main/java/org/java_websocket/drafts/Draft_6455.java) · [Maven Central](https://central.sonatype.com/artifact/org.java-websocket/Java-WebSocket/1.6.1)

Los JAR suman 213 769 bytes antes de DEX. El cliente usa una conexión y trabajo separado de lectura y escritura. El tope de tamaño acota cada mensaje, aunque la biblioteca conserva buffers y puede copiar al ensamblar. Una ejecución de diagnóstico en JVM usó 9 696 200 bytes de heap en el instante medido, incluyendo la JVM, TLS y el arnés de prueba. Este dato no mide el consumo incremental del cliente. El APK compiló con API mínima 29 y objetivo 36. La memoria, CPU, batería y comportamiento de la pila TLS en dispositivos Android quedan pendientes de medición.

El diagnóstico usa un SAN IP de loopback y una CA efímera. Para la identidad por instalación se conserva el diseño de SAN DNS estable y ancla dedicada de fase 2A. El [contrato JSON v1](PROTOCOL.md) deja explícita la separación entre la ruta de diagnóstico y las futuras rutas operativas.


## Identidad persistente y renovación en 2B.2

- La identidad comprende un nombre DNS aleatorio y una CA privada por instalación bajo el usuario Windows. Los tres archivos protegidos se separan por propósito de DPAPI y su carpeta restringe el acceso al usuario. Se conserva la CA para las renovaciones normales y el archivo de bloqueo permite detectar pérdida del conjunto de archivos mientras siga presente.
- Elegimos una CA con vigencia de tres años y hojas de 90 días renovables cuando quedan 30 días o menos. La hoja nunca vence después de su CA. Antes de guardar una renovación se verifica su SAN y se construye su cadena contra la CA de esa instalación. La escritura fallida conserva el archivo anterior y aborta la carga.
- La conexión de prueba mantiene el DNS SAN y cambia solo el destino TCP. El cliente Android exige el SAN DNS exacto además de verificar HTTPS y la cadena PKIX. Se usan APIs existentes de Windows, .NET y Java-WebSocket. No se añadieron dependencias ni se incorporó la CA a los almacenes de confianza globales.
- Se ratificaron 16 KiB para solicitudes hacia Windows y 64 KiB para respuestas y futuros estados hacia Android. El arnés validó el límite exacto y el rechazo de un byte adicional con fragmentación, sin cambiar el [contrato JSON v1](PROTOCOL.md).
