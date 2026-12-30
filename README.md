**Español** | [English](README.en.md)

![Logotipo de WolfDeck](assets/brand/wolfdeck.png)

# WolfDeck · v0.11.2

La v0.11.2 mejora la restauración desde la bandeja, reorganiza Ajustes y añade una pestaña independiente de Actualizaciones con progreso azul. El inspector renovado da acceso a 82 iconos vectoriales originales compartidos con Android. La biblioteca de acciones incorpora un acceso a Ko-fi.

WolfDeck v0.11.1 admite redes locales clasificadas como públicas o privadas por Windows. El asistente detecta la interfaz y la subred, y permite autorizar una regla limitada de cortafuegos.

Convierte un móvil o una tablet Android en una botonera para controlar tu PC Windows en una red local privada. WolfDeck es una alternativa independiente a las botoneras tipo Stream Deck. Elgato, OBS y Cloud Imperium Games son proyectos y marcas independientes de WolfDeck.

## Descargas y requisitos

| Plataforma | Requisitos | Archivo |
|---|---|---|
| Windows | Windows 11 x64 o Windows 10 x64 22H2. Runtime .NET incluido. | [Instalador](https://github.com/Lobodk/WolfDeck/releases/download/v0.11.2/WolfDeck-Setup-x64.exe) · [ZIP portable](https://github.com/Lobodk/WolfDeck/releases/download/v0.11.2/WolfDeck-Portable-x64.zip) |
| Android | Android 10 (API 29) o posterior. Cámara para leer el QR. | [APK Release firmado](https://github.com/Lobodk/WolfDeck/releases/download/v0.11.2/WolfDeck-Android.apk) |

[Notas de lanzamiento](docs/releases/v0.11.2.md) · [Sumas SHA-256](https://github.com/Lobodk/WolfDeck/releases/download/v0.11.2/SHA256SUMS.txt)

El editor Windows y la botonera Android comparten una biblioteca local de iconos vectoriales. Para actualizar desde v0.9.1 con el instalador, selecciona **Estable** en **Ajustes → Actualizaciones**. El instalador conserva los datos de las instalaciones existentes y carece de firma Authenticode. WolfDeck comprueba Ed25519, tamaño y SHA-256 antes de instalar una actualización.

Desde v0.10.0, Android también ofrece **Ajustes → Actualizaciones**. Tras verificar el APK, WolfDeck abre el instalador de Android para que confirmes la actualización. Si Android lo pide, concede a WolfDeck permiso para instalar desde esta fuente.

1. Verifica las descargas comparando su SHA-256 con el publicado. En PowerShell usa `Get-FileHash -Algorithm SHA256 <archivo>`.
2. Ejecuta `WolfDeck-Setup-x64.exe` para instalar en tu cuenta. Windows SmartScreen puede mostrar una advertencia. Busca nuevas versiones desde **Ajustes → Actualizaciones**. Si prefieres el portable, descomprime el ZIP en una carpeta de usuario y ejecuta `WolfDeck.exe`. Para actualizar el portable, extrae el ZIP nuevo en otra carpeta.
3. Abre el APK en Android. Si Android lo solicita, autoriza la instalación para la aplicación desde la que abriste el archivo. Una compilación Debug con otra firma puede impedir la instalación encima. Conserva los datos que necesites antes de retirar una compilación anterior.
4. Conecta el PC y Android a la misma subred local de confianza. En Windows abre **Añadir dispositivo**. Desde v0.11.1 puedes autorizar la red aunque Windows la clasifique como pública. En Android pulsa **Escanear QR**, concede permiso a la cámara y apunta al QR de Windows.
5. Comprueba que ambos dispositivos muestren el mismo código y confirma en Windows. Android abre la botonera y se vuelve a conectar automáticamente. Desde **Dispositivos** puedes asignar perfiles y revocar un vínculo.

## Funcionalidades

- Editor visual de arrastrar y soltar, perfiles, páginas y carpetas, y cuadrículas de hasta 48 teclas. Configuración por dispositivo e importación y exportación de perfiles sin credenciales.
- Texto, colores y degradados, iconos automáticos, imágenes, GIF y vídeo en bucle sin sonido. Caché local y sincronización incremental.
- Apertura de apps, archivos, carpetas y enlaces, grabación de atajos, controles multimedia y macros configuradas y autorizadas en Windows.
- Orientación vertical y horizontal, modo inmersivo horizontal, pantalla activa opcional y atenuación por inactividad en Android. Bandeja e inicio automático optativo en Windows.
- OBS mediante WebSocket 5, volumen y silencio por aplicación, indicadores de CPU, GPU y RAM, e integración local de Star Citizen mediante la API oficial. Consulta los límites de validación.
- Aplicaciones y documentación en español e inglés.

## Capturas

![Editor e inspector de botón en Windows](docs/screenshots/v0112-editor.png)
![Botonera Android en modo horizontal](docs/screenshots/v0112-android.png)

[Ajustes](docs/screenshots/v0112-ajustes.png) · [Actualizaciones](docs/screenshots/v0112-actualizaciones.png) · [Galería de iconos](docs/screenshots/v0112-galeria.png)

| Personalización | Integraciones locales |
|---|---|
| ![Selector de color](docs/screenshots/color.png) | ![Configuración de OBS y Star Citizen](docs/screenshots/integrations.png) |

## Seguridad y preguntas frecuentes

**¿Necesita Internet?** La sesión entre dispositivos funciona por LAN privada mediante WSS, con identidad TLS verificada desde el QR y credenciales revocables por dispositivo. Los iconos web opcionales se consultan directamente en su sitio. No publiques los puertos de WolfDeck en Internet.

**¿Por qué no conecta?** Comprueba que ambos dispositivos estén en la misma subred y que Wi-Fi permita la comunicación entre clientes. Desde **Red avanzada** puedes revisar la autorización de WolfDeck y, desde v0.11.1, permitir su regla de cortafuegos limitada al ejecutable y la subred seleccionados.

**¿Requiere administrador?** El ejecutable usa `asInvoker` y se distribuye sin firma Authenticode. SmartScreen puede mostrar una advertencia. Las restricciones de Windows pueden impedir enviar atajos a una aplicación elevada. [Política de seguridad](SECURITY.md)

**¿Qué queda por validar?** OBS y Star Citizen con sus aplicaciones reales, temperaturas en hardware compatible y más dispositivos Android físicos. La previsualización WebM en Windows falla en el entorno probado. MP4 funcionó en el reproductor nativo y el usuario confirmó WebM en Android. Consulta las [notas de lanzamiento](docs/releases/v0.11.1.md) y la [hoja de ruta](ROADMAP.md).

## Participar

Usa [GitHub Issues](https://github.com/Lobodk/WolfDeck/issues) para errores y sugerencias, y consulta la [guía de contribución](CONTRIBUTING.md). El código propio se distribuye bajo [MIT](LICENSE). La marca y los componentes de terceros se detallan en [avisos de licencia](THIRD_PARTY_NOTICES.md).
