# Estado

## Fase 5 · v0.9.0 Beta

- Windows Release x64 publicado como ZIP portable con los tres runtimes oficiales .NET 10.0.11. El ejecutable `WolfDeck.exe` usa `asInvoker`, conserva el almacenamiento de usuario y carece de firma Authenticode. La ventana principal abrió desde el paquete autocontenido.
- Android Release conserva `com.wolfdeck.app`, API mínima 29, objetivo 36 y `versionCode 900`. Se verificaron la firma v3, la alineación, la instalación y el arranque en el emulador. La clave y su contraseña se protegen fuera del repositorio.
- El usuario verificó físicamente el QR, emparejamiento, conexión autenticada, acción simulada y reconexión en su teléfono. También confirmó la importación, sincronización y reproducción de WebM en Android. En la prueba local, el decodificador WPF reprodujo MP4 H.264 y devolvió `0x80070002` con error interno `0xC00D0FEA` al abrir un WebM VP9 existente, que un segundo decodificador sí pudo procesar. El fallo observado está en la ruta nativa de Windows. La previsualización WebM permanece como limitación.
- Las comprobaciones de NuGet para dependencias directas y transitivas y de OSV para 91 artefactos Android de lanzamiento no devolvieron avisos en las fuentes consultadas. Se verificaron las firmas de los tres paquetes de runtime de Microsoft y se incluyen sus licencias y avisos. Defender no mostró nuevas amenazas activas.
- La publicación usa una instantánea raíz revisada. Se preserva todo el historial anterior en local. Las capturas son de la interfaz en ejecución con datos de prueba. El SDK de CIG y las claves de firma quedan fuera de los archivos públicos.
- Pendientes de validación física ampliada: OBS y Star Citizen en ejecución, temperaturas en hardware compatible y más modelos Android.

## Cierre de implementación de fase 3 y validación interna de fase 4

- La cuadrícula Android calcula teclas cuadradas y centradas con el ancho y la altura disponibles en píxeles. La cabecera se compacta en horizontal. El APK mostró las 48 teclas y lecturas actualizadas de CPU y RAM en ambas orientaciones del emulador, incluido el modo inmersivo horizontal.
- OBS usa WebSocket oficial v5 y una conexión local configurable. Un servidor de prueba verificó autenticación, escena, inicio y parada de grabación y emisión, silenciamiento, visibilidad de fuentes y estados. Las operaciones de OBS real quedan pendientes de comprobar.
- El mezclador enumera sesiones de reproducción del dispositivo multimedia predeterminado con Windows Core Audio. La prueba nativa detectó una sesión silenciosa aislada de WolfDeck QA, cambió volumen y silencio y restauró ambos valores. Android ofrece teclas de ajuste del 5 % y mute con el estado de cada aplicación.
- Windows devolvió mediciones nativas de CPU, RAM y GPU. La zona térmica no produjo datos en este equipo durante la prueba. Los FPS proceden de la información de depuración de Star Citizen cuando está disponible. Los indicadores conservan la personalización visual del botón.
- Star Citizen usa la API local oficial 5.0.4. Las pruebas gRPC en loopback verificaron la frase de acceso, combustible, escudos, velocidad, salud, FPS, rechazo de nombres ajenos al catálogo y un toque autorizado. Queda pendiente comprobarlo con el juego. El ZIP oficial se descargó con autorización y permanece en un directorio ignorado por Git. No se ejecutó el contenido del ZIP.
- En Windows se verificaron las categorías de la biblioteca, el diálogo de integraciones, el control de inicio opcional y la transición a la bandeja. La prueba mantuvo la configuración de inicio existente. Se conservaron los ajustes de pantalla activa, modo inmersivo y atenuación de Android.
- La prueba física del rediseño, el rendimiento del escáner, la pantalla activa y la atenuación en más dispositivos físicos quedan pendientes. WebM VP9 se verificó en Android y MP4 H.264 en Windows. Defender no registró detecciones nuevas.

## Fase 3 · Iconos, atajos y edición de color

- Los iconos de ejecutables y accesos directos se guardan como PNG y se sincronizan con Android mediante la transferencia existente. El icono automático queda detrás de cualquier imagen personalizada. Los accesos directos apuntan al ejecutable local y sus argumentos se omiten.
- Windows obtiene favicons directamente del sitio con caché, límites de respuesta y tiempo, sin proxy ni credenciales. Comprueba las redirecciones y se conecta únicamente a IP públicas verificadas. Si falta un icono válido usa uno genérico. Se verificaron los iconos de YouTube y Twitch y un icono personalizado de acceso directo de 256×256 con transparencia.
- El editor grabó Alt+4, Ctrl+Shift+S y F8, y verificó el borrado del atajo. El selector circular sincronizó HEX y RGB en ambas direcciones y conservó el canal alfa al guardar. Añadir una acción mantuvo el permiso de la anterior, y cambiar el atajo reinició solo su aprobación. Las pruebas de modelo cubrieron la eliminación de permisos importados y la prioridad de las imágenes personalizadas.
- Desde el emulador Android, el botón web abrió una URL de prueba en el navegador predeterminado de Windows. El botón de teclado entregó Ctrl+Shift+S en una ventana aislada de prueba y se comprobó que las tres teclas quedaron liberadas. El emulador también descargó el PNG del icono.
- Windows compiló sin errores ni advertencias. Android reutilizó el APK Debug de fase 3 porque el protocolo y el código Android no cambiaron. No se descargaron dependencias ni se modificaron las protecciones de Windows.

## Fase 3 · Rediseño y validación interna

- Se sustituyó la primera interfaz visual por un editor WPF oscuro de tres paneles con biblioteca filtrable por categorías, teclas cuadradas y panel de acciones, apariencia y multimedia. El flujo de dispositivos tiene tarjetas con alias, sesión, perfil y revocación. Se verificaron búsqueda, plegado de categorías, arrastre real de una acción, edición y guardado de su destino, copiar, pegar, duplicar, eliminar y navegación en ventana normal y maximizada. El arnés utiliza datos independientes del perfil personal. Un control de texto de prueba recibió una pulsación nativa y se inició un ejecutable local del sistema sin argumentos.
- **Añadir dispositivo** abrió el asistente de autorización inicial y generó el QR LAN. Un cliente JVM leyó el QR mostrado, validó TLS en la IPv4 privada, mostró el código que se confirmó en Windows y abrió una sesión autenticada. La tarjeta mostró el estado conectado. Al reiniciar WolfDeck con el almacén de prueba, el listener arrancó automáticamente en la misma IPv4 autorizada. La versión anterior no guardaba la selección de red. La primera autorización en esta versión es por aplicación y se protege con DPAPI.
- Android ahora presenta la cámara mediante una superficie de previsualización independiente. En el emulador, el patrón de cuadrícula conservó sus proporciones, el escáner mantuvo 30 FPS en dos ventanas de 2,5 s de la compilación final y permaneció abierto al rotar a horizontal. El APK final leyó el QR de prueba en cámara, abrió la botonera autenticada tras la confirmación, sincronizó la navegación a una carpeta y reconectó tras una interrupción de Wi‑Fi. El host del emulador estuvo en loopback. La prueba de arranque y apertura de QR LAN en Windows se hizo por separado.
- Pasaron el arnés de WSS/TLS y sesiones en .NET y JVM y los 13 fotogramas YUV transformados. El editor Windows mostró la imagen de prueba, los dos fotogramas del GIF seleccionado y el vídeo MP4 H.264. WebM VP9 sigue funcionando en Android. La muestra WebM no mostró vídeo en el reproductor nativo de este Windows.
- Quedan pendientes una medición en el teléfono del usuario y una vinculación física de extremo a extremo con el nuevo asistente. Las capturas internas se generaron a partir de las interfaces en ejecución. La fase 4 sigue pendiente de autorización.

## Fase 3 · Primera entrega compilada

- Windows tiene editor visual, barra de título integrada y navegación por editor, perfiles, dispositivos y ajustes. Permite arrastrar, mover, copiar, pegar, duplicar y eliminar botones, configurar la cuadrícula, crear páginas y carpetas, asignar un perfil a cada dispositivo e importar o exportar perfiles. Windows y Android tienen recursos en español e inglés.
- Android abre la botonera al autenticar la sesión, recibe cambios incrementales y valida los recursos de la transferencia HTTPS. Los ajustes incluyen pantalla activa en primer plano, modo inmersivo, orientación y atenuación por inactividad. El primer toque tras atenuar recupera el brillo.
- Compilaron Windows WPF con cero advertencias y errores y Android Debug con Gradle en modo offline. En Windows se comprobó la navegación por las cuatro secciones en español. El APK final, con cámara emulada y host de prueba en loopback, completó el QR, la confirmación, la apertura directa de la botonera y el acceso a una carpeta desde un botón. Volvió a la carpeta tras reiniciar la app y tras interrumpir y restablecer el Wi-Fi emulado. Descargó los siete tipos de recurso de prueba, mostró vídeo MP4 H.264 y WebM VP9 a 24 FPS y abrió los ajustes de pantalla.
- Pasaron el arnés de guardado y reapertura, sincronización incremental, rechazo de revisiones obsoletas, navegación, importación sin acciones habilitadas y rechazo de rutas de ZIP inesperadas. Se probó la liberación de teclas con un adaptador simulado en éxito, fallo parcial y cancelación. También pasó la regresión de TLS, límites de mensajes, emparejamiento, revocación y sesiones con .NET y JVM.
- Pendientes de validar: ejecución real de acciones y compatibilidad de vista previa multimedia de Windows, arrastre y cambios de perfil en un flujo conjunto, reproducción GIF aislada, más códecs y pantallas físicas. Windows muestra GIF estático en la miniatura y el SVG se renderiza en Android. La pulsación larga selecciona una acción propia. La inyección de teclas sostenidas sigue pendiente. La fase 3 continúa abierta.

## Fase 2 cerrada · Prueba física confirmada

El usuario confirmó en su teléfono la lectura del QR LAN, el emparejamiento, la conexión autenticada, la ejecución de una acción simulada y la reconexión. Esta comprobación física se registra como confirmación del usuario. La fase 3 agrupada queda autorizada. [Hoja de ruta](ROADMAP.md)

## Fase 2 · Compilaciones finales y QR compacto

- El QR LAN Base45 de la muestra ocupa 89 módulos por lado, frente a los 105 de la muestra anterior. Mantiene la CA DER completa, la vigencia de dos minutos y el secreto de 256 bits. Pasaron la lectura del formato nuevo y el formato LAN anterior, el rechazo de invitaciones caducadas o alteradas y la matriz de 13 fotogramas YUV transformados para el QR compacto.
- Pasó la regresión local de emparejamiento, autenticación, revocación y TLS. Se generó una compilación final por plataforma, en `windows/bin/phase2-final/` y `android/app/build/outputs/apk/debug/`.
- El emulador leyó el QR Base45 mediante Camera2, mostró el mismo código que el host de pruebas y conectó automáticamente al confirmarlo. Se confirmó una acción simulada. Tras cerrar y reabrir el proceso Android, la credencial recuperada de Keystore abrió otra sesión sin volver a escanear. Al interrumpir y restablecer el Wi-Fi emulado, el host registró una tercera autenticación y Android confirmó otra acción simulada. El host de prueba escuchó solo en loopback.
- En ese punto faltaba la prueba de cámara real en LAN. Su resultado posterior consta en el cierre de fase 2.

## Fase 2 · Diagnóstico y pruebas internas de cámara

- El escáner obtiene luminancia directamente de Camera2 `YUV_420_888`. Usa resolución nativa para ZXing y una vista proporcional sin recorte para encuadrar. Reconstruye los planos respetando paso de fila y píxel, recorte declarado y orientación. El visor dibuja una guía y activa el enfoque continuo cuando está disponible.
- Pasaron 52 fotogramas YUV sintéticos sobre cuatro QR reales de prueba, de 101 y 105 módulos. La matriz cubrió 640×480, 1280×720 y 1920×1080, cuatro giros, distancia simulada, perspectiva, iluminación y escalados de monitor de 100 a 200 %. Unas combinaciones exploratorias con mayor inclinación y menor tamaño quedaron fuera del alcance de lectura reproducible. Se verificaron también fotogramas vacíos y truncados.
- Pasó la regresión local de emparejamiento, autenticación, revocación y TLS. Windows distingue el diagnóstico de loopback y el emparejamiento LAN, con QR negro sobre blanco, margen de cuatro módulos y tamaño ajustado al número de módulos. Compilaron Windows y el APK Debug. La compilación Windows se colocó en `windows/bin/scanner-validation` porque la aplicación anterior estaba abierta.
- En el emulador existente, con cámara alimentada por una imagen de prueba, WolfDeck abrió el visor, leyó automáticamente el QR a través de Camera2, mostró el aviso de diagnóstico local y liberó la cámara. No se conectó desde el emulador a una LAN ni se validó Keystore en un teléfono.
- El modelo de codificación binaria en Base45 estimó un QR de 89 módulos conservando la CA pública completa, la entropía y la caducidad. Se mantiene el formato vigente en esta corrección para preservar compatibilidad. Quedan pendientes sus pruebas de interoperabilidad si se adopta el modelo.
- La validación LAN física continúa pendiente. No se inició fase 3.

## Fase 2 · Segunda prueba física pendiente

- Se generó un APK Debug nuevo con Camera2 y ZXing en directo, sin descargas ni recompilación de Windows. La prueba JVM leyó un QR sintético rotado de 105 módulos e ignoró un fotograma vacío. La cámara, la sesión automática y Keystore aún deben probarse en el dispositivo.
- Android distingue QR inválido, caducado o de loopback, red incorrecta, fallo de conexión, rechazo TLS, respuesta de protocolo y errores de persistencia. Tras la confirmación, intenta abrir la sesión autenticada con el UUID recién guardado.
- La revisión encontró la interfaz doméstica en perfil Público, con los listeners LAN inactivos. Ese perfil bloqueaba la selección LAN. El cortafuegos quedó intacto durante el diagnóstico.
- La validación física y el cierre de fase 2 siguen pendientes. No se inició fase 3.

## Fase 2 · Implementación del bloque final, validación física pendiente

- Implementados registro persistente con vigencia y revocación por UUID, sesiones simultáneas, confirmaciones, deduplicación, cuota de mensajes y acciones virtuales con expiración. Windows permite seleccionar la interfaz y administrar la revocación. Android puede conectar manualmente o buscar la IP del PC, reintentar tras una desconexión y volver a autenticar la identidad TLS.
- El arnés de Windows verificó persistencia, credenciales incorrectas, caducadas y revocadas, dos clientes simultáneos, sustitución de sesión, deduplicación entre reconexiones, rechazo por secuencia y frecuencia, expiración del estado simulado y restricciones de subred. La prueba digital decodificó los QR de loopback y LAN con ZXing. Las muestras LAN fueron de 716 a 718 bytes y 105 módulos. No se ejecutaron teclas ni acciones de Windows.
- El cliente Java usado por Android abrió una sesión autenticada en JVM con el socket preparado para enlace explícito y rechazó una credencial incorrecta. Compilaron Windows WPF y el APK Debug de Android usando las dependencias ya disponibles.
- En este entorno Windows solo anunció un perfil público y no se detectó un Android conectado por USB. El selector no ofreció una interfaz privada. Quedan pendientes las pruebas de LAN real, anuncio multicast, DHCP, lectura con cámara física, Keystore y TLS en Android real, ambas interfaces en ejecución y medición de rendimiento con dispositivos.
- No se modificaron el cortafuegos ni los perfiles de red. El procedimiento y los datos necesarios si se requiere solicitar una regla están en [SECURITY.md](SECURITY.md). La fase 3 requiere autorización expresa.

## Fase 2B.3 completada en loopback

- Se verificó que Defender no registraba detecciones nuevas ni amenazas activas al retomar. El incidente y las medidas preventivas quedaron documentados en SECURITY.md y AGENTS.md.
- WPF y el APK Debug compilaron. NuGet no informó dependencias vulnerables en el grafo directo y transitivo consultado, y la consulta OSV para las versiones Maven utilizadas no devolvió avisos. Las compilaciones finales reutilizaron la caché existente.
- Windows genera el QR y permite confirmar o rechazar comparando el código. Android decodifica fotografías localmente, valida la identidad TLS antes de enviar la solicitud y guarda la credencial mediante Android Keystore.
- El arnés verificó en loopback QR válido, alterado y caducado, rechazo por CA o nombre incorrectos, consumo único, intento simultáneo rechazado, rechazo local, desconexión, límite de intentos y dos registros DPAPI de dispositivos independientes.
- El PNG de 705 bytes de contenido y 101 módulos por lado se decodificó con ZXing en JVM sin exponer el secreto en la salida. La lectura con cámara física bajo condiciones reales, Keystore en dispositivo y las pruebas de interfaz en ejecución siguen pendientes.
- Siguiente fase sujeta a autorización: autenticación operativa, revocación y sesiones. LAN y ejecución real quedan fuera de esta fase.

## Fase 2B.2 completada

- Windows comprueba y renueva la identidad TLS en el arranque. Los datos se guardan bajo el usuario local con DPAPI CurrentUser y ACL privadas. Se verificó la misma identidad tras cerrar y abrir un proceso de prueba independiente. El arranque WPF compiló y su interfaz aún no se ha probado en ejecución.
- El arnés comprobó una hoja renovada con clave nueva bajo la misma CA y nombre DNS, y la renovación de una hoja ya caducada. Se comprobó fallo seguro ante escritura bloqueada, CA caducada o aún no válida, permisos amplios y archivos corruptos o ausentes. Los datos de prueba se separan del perfil real.
- .NET y el cliente de Android en JVM aceptaron la CA original y el mismo nombre tras cambiar de `127.0.0.1` a `127.0.0.2` con una hoja renovada. Ambos rechazaron una CA distinta y un nombre incorrecto. Se aceptaron 16 KiB exactos en Windows y 64 KiB exactos en el decodificador Android, con rechazo al superar el máximo por un byte antes de FIN.
- Compilaron Windows WPF y el APK Debug Android sin descargar dependencias. Las comprobaciones TLS de Android fueron en JVM. Las pruebas de ambas interfaces en ejecución y las de Android en dispositivo siguen pendientes.
- Siguiente tarea tras autorización: emparejamiento QR temporal con confirmación local. LAN y acciones reales quedan fuera de esta fase.

## Fase 2B.1 completada

- Seleccionado Java-WebSocket 1.6.1 y documentado el [contrato JSON v1](PROTOCOL.md). Diagnóstico aislado en `127.0.0.1` con puerto efímero, CA exclusiva por prueba y validación de SAN y cadena. Sin cambios de cortafuegos ni instalaciones de confianza global.
- El arnés .NET y el cliente de Android ejecutado en JVM intercambiaron ping/pong real por WSS. Ambos rechazaron una CA distinta y un SAN incorrecto. Windows rechazó JSON malformado, duplicados, versión y tipo desconocidos, y campos extra en la carga. Windows cerró con 1009 antes del fragmento final. La biblioteca cliente rechazó una secuencia por encima de 64 KiB antes del fragmento final en su decodificador.
- Pasaron `:app:assembleDebug --offline` y la compilación WPF Debug (cero errores y advertencias en Windows). La advertencia del arnés JVM sobre SLF4J refleja que el prototipo no instala proveedor de logs.
- Sin pruebas en un dispositivo Android. Continúan pendientes las pruebas de interfaz en ejecución de Windows y Android. Los requisitos de pantalla quedan documentados para la fase de interfaz.
- El diagnóstico se mantuvo separado de las acciones del PC.

Reproducción: compilar `windows/transport-check` con .NET 10. En `android/`, ejecutar `gradlew.bat --offline -q :transport:probeClasspath` con el JDK de Android Studio escogido para el proceso. Ejecutar `dotnet run --project windows/transport-check -- <java.exe> <classpath> <ruta a ProbeCheck.java>` desde la raíz para incluir el cliente JVM. Sin argumentos se ejecuta la comprobación .NET.

## Fase 2A completada

- Documentados el modelo de amenazas LAN, la confianza TLS inicial, el emparejamiento QR, el ciclo de credenciales, WSS/JSON y el comportamiento ante reconexiones y varios clientes. [Diseño y criterios](SECURITY.md)
- Registradas las decisiones propuestas y pendientes, incluida la selección del cliente WSS Android con límite de recepción y del mecanismo QR. [Decisiones](DECISIONS.md)
- Definidas las tareas de 2B. La primera es comprobar la viabilidad del transporte y acotar el contrato v1. [Hoja de ruta](ROADMAP.md)
- El diseño se revisó documentalmente. Las comprobaciones de protocolo, seguridad y rendimiento están pendientes de implementación y pruebas. Siguen pendientes las pruebas de interfaz en ejecución y selección del idioma, tanto en Windows como en Android.
- Cada tarea posterior de fase 2B requiere autorización expresa. Cualquier descarga, instalación o cambio de cortafuegos sigue sujeto a su propia autorización.

## Base verificada en fase 1

- Windows Debug compiló con el SDK .NET 10.0.400, cero errores y cero advertencias. El ejecutable incluye el ICO y se generó el ensamblado de recursos en inglés.
- Android `:app:assembleDebug` generó `android/app/build/outputs/apk/debug/app-debug.apk` con API mínima 29, objetivo 36 e icono y recursos localizados. Entorno validado en [DECISIONS.md](DECISIONS.md).
- El original del logotipo y sus derivados están documentados en [DESIGN.md](DESIGN.md). Commit inicial local `d17619f`.
