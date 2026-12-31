[Español](README.md) | **English**

![WolfDeck logo](assets/brand/wolfdeck.png)

# WolfDeck · v0.12.4b

Version 0.11.2 improves tray restore, reorganizes Settings and adds a dedicated Updates tab with a blue progress bar. The revised inspector gives quick access to 82 original vector icons shared with Android. The action library includes a Ko-fi link.

WolfDeck v0.11.1 supports local networks classified as public or private by Windows. The setup wizard detects the interface and subnet and offers an optional scoped firewall rule.

Turn an Android phone or tablet into a control deck for your Windows PC over a private local network. WolfDeck is an independent alternative to Stream Deck-style controllers. Elgato, OBS, and Cloud Imperium Games are projects and brands independent of WolfDeck.

## Downloads and requirements

| Platform | Requirements | File |
|---|---|---|
| Windows | Windows 11 x64 or Windows 10 x64 22H2. .NET runtime included. | [Installer](https://github.com/Lobodk/WolfDeck/releases/download/v0.12.4b/WolfDeck-Setup-x64.exe) · [Portable ZIP](https://github.com/Lobodk/WolfDeck/releases/download/v0.12.4b/WolfDeck-Portable-x64.zip) |
| Android | Android 10 (API 29) or later. Camera for QR scanning. | [Signed Release APK](https://github.com/Lobodk/WolfDeck/releases/download/v0.12.4b/WolfDeck-Android.apk) |

[Release notes](docs/releases/v0.12.4b.md) · [SHA-256 checksums](https://github.com/Lobodk/WolfDeck/releases/download/v0.12.4b/SHA256SUMS.txt)

The Windows editor and Android deck share a local vector icon library. To update an installed copy from v0.9.1, select **Stable** in **Settings → Updates**. Setup keeps existing installed data and carries no Authenticode signature. WolfDeck verifies Ed25519, size, and SHA-256 before installing an update.

From v0.10.0, Android also offers **Settings → Updates**. After verifying the APK, WolfDeck opens the Android installer for confirmation. If Android asks, allow WolfDeck to install from this source.

1. Verify the downloads by comparing their SHA-256 hashes with the published values. In PowerShell, use `Get-FileHash -Algorithm SHA256 <file>`.
2. Run `WolfDeck-Setup-x64.exe` to install for your account. Windows SmartScreen may show a warning. Use **Settings → Updates** to check for new versions. For the portable edition, extract the ZIP to a user folder, run `WolfDeck.exe`, and update by extracting the new ZIP to a separate folder.
3. Open the APK on Android. If Android prompts you, allow installation from the app that opened the file. A Debug build signed with a different key may prevent an in-place install. Preserve any data you need before removing a previous build.
4. Connect your PC and Android device to the same trusted local subnet. Open **Add device** in Windows. Starting with v0.11.1 you can authorize a network that Windows classifies as public. In Android, tap **Scan QR**, grant camera permission, and point at the Windows QR code.
5. Check that both devices show the same code and confirm in Windows. Android opens the deck and reconnects automatically. Use **Devices** to assign profiles and revoke pairings.

## Features

- Drag-and-drop editor, profiles, pages, folders, and grids of up to 48 keys. Per-device configuration and profile import and export without credentials.
- Text, colors and gradients, automatic icons, images, GIFs, and looping muted video. Local caching and incremental synchronization.
- Open apps, files, folders, and links, record keyboard shortcuts, use media controls, and run macros configured and approved in Windows.
- Portrait and landscape layouts, landscape immersive mode, optional keep-awake and idle dimming on Android. Windows system tray and optional launch on sign-in.
- OBS through WebSocket 5, per-app volume and mute, CPU, GPU and RAM indicators, and local Star Citizen integration through the official API. See the validation limits below.
- Applications and documentation in Spanish and English.

## Screenshots

![Windows editor and button inspector](docs/screenshots/v012-editor.png)
![Android deck in landscape mode](docs/screenshots/v012-movil-20-9.png)

[Settings](docs/screenshots/v0112-ajustes.png) · [Updates](docs/screenshots/v0112-actualizaciones.png) · [Icon gallery](docs/screenshots/v0112-galeria.png)

| Customization | Local integrations |
|---|---|
| ![Color picker](docs/screenshots/color.png) | ![OBS and Star Citizen settings](docs/screenshots/integrations.png) |

## Security and FAQ

**Does it need Internet access?** The device session runs over a private LAN using WSS, with TLS identity verified from the QR code and revocable per-device credentials. Optional website icons are requested directly from the site. Keep WolfDeck ports off the public Internet.

**Why can't it connect?** Check that both devices share a subnet and that Wi-Fi clients can communicate. In **Advanced network**, review WolfDeck's network authorization and, starting with v0.11.1, allow a firewall rule limited to the selected executable and subnet.

**Does it require administrator access?** The executable uses `asInvoker` and ships without an Authenticode signature. SmartScreen may show a warning. Windows restrictions may prevent sending shortcuts to elevated applications. [Security policy](SECURITY.md)

**What still needs testing?** OBS and Star Citizen with the real applications running, temperature readings on compatible hardware, and more physical Android devices. WebM preview on Windows failed in the tested environment. MP4 worked in the native player, and the user confirmed WebM playback on Android. See the [release notes](docs/releases/v0.11.1.md) and [roadmap](ROADMAP.md).

## Get involved

Use [GitHub Issues](https://github.com/Lobodk/WolfDeck/issues) for bugs and suggestions and see the [contribution guide](CONTRIBUTING.md). Original code is [MIT-licensed](LICENSE). The brand and third-party components are covered by the [license notices](THIRD_PARTY_NOTICES.md).
