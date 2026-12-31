# Registro de cambios

## v0.12.5

- Los menús Perfil y Modos de Android permiten elegir un perfil de Windows y alternar entre Stream Deck y Modo Cabina cuando el perfil ofrece ambos diseños.
- Android now has Profile and Modes menus to select a Windows profile and switch between Stream Deck and Cockpit Mode when both layouts are available.

## v0.12.4b

- La cabina muestra el modelo y el fabricante cuando la telemetría oficial los entrega. El velocímetro conserva su escala de 1.700 m/s.
- «Restablecer» restaura solo la cabina de la página seleccionada. Los mandos de serie ya presentes pueden incorporar cambios de plantilla conservando los ajustes personalizados.
- The cockpit shows the model and manufacturer when available from official telemetry. The speedometer retains its 1,700 m/s scale.
- Reset restores only the selected page’s cockpit. Existing default controls can receive template changes while keeping custom settings.

## v0.12.4

- El mando inferior «Cuántico» de la cabina cambia a «Master Mode» y utiliza `v_master_mode_cycle`. Se actualizan los mandos originales de cabinas existentes y se conservan los personalizados.
- The cockpit’s bottom Quantum control becomes Master Mode and uses `v_master_mode_cycle`. Existing default controls are updated and custom controls are preserved.

## v0.12.3

- Los botones con un único atajo pueden mantener la combinación hasta soltar el botón. Windows libera las teclas si el dispositivo pierde la conexión o deja de renovar la pulsación.
- El actualizador de Windows puede consultar la última versión estable por la vía oficial de GitHub cuando la API limita las consultas. Conserva la verificación criptográfica.
- Buttons with a single keyboard shortcut can hold the combination until released. Windows releases the keys if the device disconnects or stops renewing the hold.
- When GitHub rate-limits its API, the Windows updater can check the official latest stable release and still verifies its signature.

## v0.12.2

- Las acciones configuradas en Windows se activan al crearlas. Al abrir el editor se activan las acciones locales que quedaron desmarcadas en versiones anteriores. Se retiran la casilla de autorización y el botón general de la cabina. Los perfiles importados siguen requiriendo activación local.
- Actions configured in Windows are enabled when created. Opening the editor enables previously unchecked local actions. The authorization checkbox and cockpit-wide approval button have been removed. Imported profiles still require local activation.

## v0.12.1

- Corregida la lectura de fechas firmadas en el actualizador Android. Diagnósticos específicos y progreso azul. La cabina amplía la escala a 1.700 m/s y habilita por defecto las acciones nuevas configuradas localmente.
- Fixed signed timestamp parsing in the Android updater, added specific diagnostics and a blue progress bar. The cockpit now reads up to 1,700 m/s and enables new locally configured actions by default.

## v0.12.0 · En preparación / In development

- El editor permite alternar entre la botonera clásica y el modo cabina por página. La plantilla Cabina Star Citizen incorpora 19 componentes configurables, instrumentos de vuelo y 11 mandos que requieren autorización local. Android reorganiza los paneles según el espacio disponible. Los diseños se guardan y se exportan con el perfil sin transmitir autorizaciones.
- Switch between the classic deck and cockpit mode per page. The Star Citizen cockpit template includes 19 configurable widgets, flight instruments and 11 controls requiring local approval. Android rearranges the panels to fit the available space. Profile exports include the layouts and omit action approvals.

## v0.11.3

- El parche visual de Windows se puede instalar desde el actualizador de v0.11.2. Ambos actualizadores reconocen revisiones numéricas y sufijos como `0.11.3A`.
- The Windows visual patch can be installed from the v0.11.2 updater. Both updaters recognize numeric revisions and suffixes such as `0.11.3A`.

## v0.11.2.1

- Actualizaciones queda alineada con Ajustes en Windows y utiliza un icono circular. El actualizador de Windows admite cuatro componentes de versión. El APK firmado de Android v0.11.2 se conserva.
- The Windows Updates tab aligns with Settings and uses a circular icon. The Windows updater accepts four-part versions. The signed Android v0.11.2 APK is reused.

## v0.11.2

- La bandeja recupera el estado normal o maximizado. El editor incorpora un acceso discreto a «Apoyar WolfDeck».
- Ajustes compactos, pestaña independiente de Actualizaciones con progreso cian e inspector con vista previa y nombres localizados junto a los IDs técnicos de Star Citizen.
- Galería bilingüe con los 82 SVG originales de WolfDeck, compartidos por Windows y Android. Se conservan los iconos asignados, los favoritos, las imágenes personalizadas y las autorizaciones.
- Tray restore preserves the normal or maximized window state. This version also adds compact settings, a dedicated Updates tab, a revised button inspector and 82 shared original SVG icons.

## v0.11.1

- Conexión en redes locales que Windows clasifica como públicas o privadas. Las redes públicas requieren autorización expresa y se suspende el servicio si cambia el alcance autorizado.
- Asistente de red con detección de interfaz, IP y subred y una opción de cortafuegos limitada al ejecutable, la interfaz y los puertos de WolfDeck. Se conserva la compatibilidad con los APK anteriores.
- Validación física de la conexión en red pública superada en dos equipos, según el mantenedor y otro usuario.
- Local connections work on Windows Public and Private networks with explicit approval. The setup wizard detects the interface, IP address, and subnet, and offers a scoped firewall rule. Existing APKs remain compatible. The maintainer and another user confirmed connections on Windows Public networks on two PCs.

## v0.11.0 · Candidata visual

- Pulidos el inspector, la biblioteca y los controles en Windows. En Android se redujo la cabecera y se añadió respuesta visual al tocar. La telemetría prioriza el valor y distingue el estado mediante símbolos además del color.

- Paleta azul compartida, iconos espaciales originales y colores de estado personalizables. La lectura porcentual puede mostrar una barra de progreso.
- Distribución automática sin huecos en la botonera, con modo manual disponible.
- Android inicia en horizontal en instalaciones nuevas. La orientación se guarda y la botonera inmersiva incorpora acceso directo a la navegación.

## v0.10.1

- El editor aplica el perfil directamente al dispositivo elegido. La botonera se actualiza sin reconectar y conserva las asignaciones individuales.
- El arranque en bandeja inicializa los servicios con la ventana oculta. Las aperturas posteriores reutilizan la instancia activa.
- The editor applies profile changes to the chosen device without reconnecting. Tray startup keeps the window hidden, and subsequent launches reuse the running instance.

## v0.10.0 · Primera versión estable / First stable release

### Español

- Actualizaciones integradas en Windows y Android con verificación Ed25519 y SHA-256. Android también verifica el certificado del APK y solicita confirmación antes de instalar.

- Rediseñados el editor de Windows y la botonera Android. Añadidos paneles ajustables, cuadrículas cuadradas y rectangulares, y etiquetas que se ajustan a dos líneas.
- Añadida biblioteca local de iconos vectoriales con búsqueda, categorías, favoritos, color y tamaño por estado. Se conservan multimedia, perfiles y permisos.
- Incorporado el selector bilingüe de Star Citizen con 191 acciones, búsqueda global y pestañas. Consulta las [notas bilingües](docs/releases/v0.10.0.md).
- Integraciones locales con OBS Studio y Star Citizen.

### English

- Integrated updates on Windows and Android with Ed25519 and SHA-256 verification. Android also checks the APK signing certificate and prompts before installing.
- Redesigned Windows editor and Android deck with configurable panels, adaptive square or rectangular buttons, and labels fitted to two lines.
- Built-in icon library with search, categories, favorites, and per-state color and size. Existing media, profiles, and action permissions carry over.
- Local OBS Studio and Star Citizen integrations, including a bilingual picker for 191 Star Citizen actions with global search and tabs. See the [release notes](docs/releases/v0.10.0.md).

## v0.9.1 Beta

- Añadidos el instalador Windows por cuenta y la actualización desde GitHub con firma Ed25519, control de versión y recuperación de los archivos anteriores. La primera instalación usa datos independientes de la versión portable. Consulta las [notas bilingües](docs/releases/v0.9.1-beta.md).
- El grabador de Windows conserva las teclas físicas, los modificadores de cada lado y el orden de pulsación y liberación. Admite Ñ, AltGr, teclado numérico y combinaciones de varias teclas. Los atajos anteriores siguen funcionando.
- Los botones de Android siguen enviando el identificador de la acción autorizada. Windows interpreta y ejecuta el atajo según la distribución activa de la aplicación de destino.
- Windows reserva combinaciones como Ctrl + Alt + Supr y puede interceptar atajos del sistema antes de entregarlos al editor. Fn depende del teclado. El envío de teclas a aplicaciones elevadas está sujeto a las restricciones de Windows.

## v0.9.0 Beta

- Preparada la distribución portable Windows x64 autocontenida con .NET 10.0.11 y el APK Android Release firmado con `versionCode 900`.
- Añadidas documentación bilingüe, capturas reales revisadas y licencia MIT para el código propio. Los componentes de terceros tienen avisos separados.
- Verificado el fallo de WebM en el reproductor WPF nativo del entorno probado. MP4 H.264 funcionó en la prueba controlada. Consulte las [notas de lanzamiento en español e inglés](docs/releases/v0.9.0-beta.md).

## Fase 4 · Integraciones locales y acabado

- La botonera Android ajusta todas las filas y columnas a la superficie disponible con teclas cuadradas, centradas y cabecera horizontal compacta.
- Añadidas acciones y estados de OBS WebSocket 5, volumen y silencio por sesión de aplicación, y lecturas de CPU, RAM, GPU y temperatura disponible.
- Añadido el módulo local de Star Citizen con telemetría oficial y acciones individuales iniciadas por el usuario. Las credenciales de las integraciones se protegen por usuario con DPAPI.
- Añadidos bandeja de Windows, inicio automático optativo y categorías bilingües en la biblioteca de acciones. Las pruebas reales y pendientes figuran en STATUS.md.

## Fase 3 · Iconos, atajos y colores

- Añadidos iconos automáticos de ejecutables, accesos directos y páginas web, con caché, sincronización y restauración frente a imágenes personalizadas.
- Los enlaces HTTP y HTTPS se abren mediante la asociación de Windows. Añadida grabación de atajos desde el campo activo y autorización persistente por acción.
- Añadido selector circular con luminosidad, opacidad, paleta, colores recientes, RGB y HEX para fondo, degradado y texto.
- Verificados iconos de YouTube y Twitch, iconos transparentes de accesos directos, edición de atajos y colores, y apertura de enlaces y pulsaciones desde Android emulado.

## Fase 3 · Rediseño solicitado y conexión simplificada

- Sustituida la primera interfaz por un editor oscuro con biblioteca de acciones filtrable, arrastre a teclas cuadradas, propiedades por secciones y tarjetas de dispositivos.
- Añadidos el acceso principal al QR LAN y la autorización persistente de la red privada, con arranque automático y diagnóstico avanzado separado. Los permisos del sistema se conservan.
- Separados la previsualización Camera2 y el análisis ZXing. Se descartan fotogramas atrasados y el lector queda abierto durante la rotación.
- Validados en ejecución el arrastre de acciones, la edición de destinos, la reproducción GIF y MP4, la pulsación nativa y un lanzamiento local de prueba. El QR de Windows abrió una sesión TLS autenticada en LAN desde un cliente JVM. En el emulador se verificaron QR, botonera autenticada, navegación, reconexión y previsualización a 30 FPS. Los resultados y pendientes están en STATUS.md.

## Fase 3 · Editor, botonera y acciones locales

- Añadidos el editor WPF oscuro con barra integrada, cuadrícula configurable, perfiles, navegación entre páginas y carpetas y preferencias por dispositivo.
- Añadidas la botonera Android autenticada, la sincronización incremental y las opciones de pantalla activa, inmersión, orientación y atenuación.
- Añadidos estilos por botón, recursos en una caché local, descarga HTTPS autenticada y paquetes de perfil sin credenciales que requieren habilitar las acciones importadas en Windows.
- Añadidos macros acotadas, pulsos de teclado, multimedia y volumen, lanzamiento local, navegación y selección de perfil por aplicación activa.
- Compilaron Windows y Android. Pasó el arnés de protocolos y estado local. El emulador abrió la botonera autenticada, navegó a una carpeta, volvió a conectar tras reiniciar la app y tras interrumpir el Wi-Fi emulado, y reprodujo las muestras de vídeo MP4 y WebM.

## Cierre de fase 2

- Validación física confirmada por el usuario en su teléfono: QR LAN, emparejamiento, sesión autenticada, acción simulada y reconexión.

## En desarrollo · QR compacto para la validación final de fase 2

- El QR LAN usa Base45 con la CA pública completa y conserva el secreto de 256 bits y la caducidad. Android sigue leyendo los formatos anteriores y Windows ofrece un QR LAN alternativo para clientes anteriores.
- Validado en emulador el flujo de cámara, confirmación, primera sesión autenticada, persistencia tras reiniciar la aplicación y reconexión automática tras interrumpir Wi-Fi.

## En desarrollo · Correcciones para la validación física de fase 2

- Sustituida la fotografía del QR por un escáner integrado Camera2 y ZXing en directo. Los fotogramas se procesan en memoria.
- Añadidos diagnósticos de emparejamiento en español e inglés y apertura automática de la sesión del dispositivo recién autorizado.
- Documentados los requisitos visuales y multimedia aprobados para la fase 3.
- Separados el análisis de luminancia Camera2 y la vista proporcional. Añadidos el marco de encuadre, el ajuste del tamaño del QR de Windows y las pruebas con fotogramas transformados.

## En desarrollo · Bloque final de fase 2

- Añadidos el registro de dispositivos con caducidad, la revocación individual y las sesiones persistentes con acciones simuladas, confirmaciones, deduplicación y límites de frecuencia.
- Añadidas la selección explícita de LAN privada, la reconexión, el anuncio local de candidato y la conexión manual. Las pruebas LAN y de cámara física siguen pendientes.
- Actualizada la hoja de ruta oficial y preparado el procedimiento de primer emparejamiento físico.

## En desarrollo · Fase 2B.3

- Añadidos el QR local de emparejamiento, la lectura en Android, la confirmación en Windows y los registros de dispositivo protegidos mediante DPAPI y Android Keystore.
- Verificadas en loopback la validez del QR, caducidad, consumo único, concurrencia, rechazo manual, identidad TLS incorrecta y limitación de intentos.
- Activada la auditoría NuGet directa y transitiva. Documentado el incidente de Defender y las reglas preventivas de edición y dependencias.

## En desarrollo · Fase 2B.2

- Añadida identidad TLS persistente en Windows, con CA de instalación, SAN DNS estable y renovación de hoja bajo la misma CA. Claves protegidas mediante DPAPI del usuario y ACL privadas.
- Verificadas la persistencia entre procesos, renovación, recuperación de hoja caducada, error de escritura y fallo seguro ante pérdida o corrupción de archivos.
- Verificados el cambio de IP en loopback sin cambiar la identidad, el rechazo de CA y nombre incorrectos y los límites fragmentados de 16 KiB y 64 KiB.

## En desarrollo · Fase 2B.1

- Añadidos el contrato JSON v1 y el diagnóstico WSS en loopback, con módulos separados para Windows y Android.
- Seleccionado Java-WebSocket 1.6.1. Verificados ping/pong, rechazo de certificados incorrectos y límites de mensajes fragmentados antes del fragmento final.
- Añadidos a la planificación de interfaz Android los controles de pantalla activa, modo inmersivo, orientación y atenuación.

## 0.1.0 · Base de desarrollo

- Añadidos los esqueletos Windows WPF y Android Compose, con paleta oscura cian y recursos en español e inglés.
- Creada la documentación base e inicializado Git local.
- Incorporado el lobo oficial. Añadidos el SVG maestro, PNG transparente, ICO multirresolución e icono adaptativo Android.
- Compilaciones Debug de Windows y Android verificadas. Android mantiene API 29 como mínimo y API 36 como objetivo.
