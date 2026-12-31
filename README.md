**Español** | [English](README.en.md)

![Logotipo de WolfDeck](assets/brand/wolfdeck.png)

# WolfDeck · v0.12.4b

**Convierte tu móvil o tablet Android en una botonera táctil personalizable para Windows.** WolfDeck es una alternativa independiente a las botoneras tipo Stream Deck para controlar tu escritorio, hacer streaming y tener tus atajos a mano.

Organiza tus teclas desde el editor de Windows y usa tus perfiles en Android. Puedes abrir aplicaciones, ejecutar atajos, controlar el audio y cambiar escenas de OBS desde la misma botonera.

![Editor visual de WolfDeck con una botonera de escritorio](docs/screenshots/deck-windows.png)

![Botonera Android con controles de streaming, audio y reproducción](docs/screenshots/deck-android.png)

## Descargas y requisitos

| Plataforma | Requisitos | Archivo |
|---|---|---|
| Windows | Windows 11 x64 o Windows 10 x64 22H2. Runtime .NET incluido. | [Instalador](https://github.com/Lobodk/WolfDeck/releases/download/v0.12.4b/WolfDeck-Setup-x64.exe) · [ZIP portable](https://github.com/Lobodk/WolfDeck/releases/download/v0.12.4b/WolfDeck-Portable-x64.zip) |
| Android | Android 10 (API 29) o posterior. Cámara para leer el QR. | [APK Release firmado](https://github.com/Lobodk/WolfDeck/releases/download/v0.12.4b/WolfDeck-Android.apk) |

[Notas de lanzamiento](docs/releases/v0.12.4b.md) · [Sumas SHA-256](https://github.com/Lobodk/WolfDeck/releases/download/v0.12.4b/SHA256SUMS.txt)

El editor Windows y la botonera Android comparten una biblioteca local de iconos vectoriales. Para buscar actualizaciones, selecciona **Estable** en **Ajustes → Actualizaciones**. WolfDeck comprueba Ed25519, tamaño y SHA-256 antes de instalar una actualización.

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
- OBS mediante WebSocket 5, volumen y silencio por aplicación e indicadores de CPU, GPU y RAM.
- Aplicaciones y documentación en español e inglés.

## Integración opcional con Star Citizen

Puedes añadir acciones y lecturas de Star Citizen a cualquier botonera clásica o elegir **Modo Cabina** para una página concreta. La plantilla incluye instrumentos de vuelo, 19 componentes personalizables y mandos que usan la API oficial del juego.

![Modo Cabina de Star Citizen en Android horizontal](docs/screenshots/v012-movil-20-9.png)

[Cabina en el editor de Windows](docs/screenshots/v012-editor.png) · [Móvil en vertical](docs/screenshots/v012-movil-vertical.png) · [Tablet](docs/screenshots/v012-tablet-16-10.png)

## Más capturas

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

WolfDeck es un proyecto independiente. Stream Deck, OBS Studio y Star Citizen pertenecen a sus respectivos titulares.
