# WolfDeck

## Alcance visual y multimedia de fase 3

Windows tendrá una interfaz moderna y propia con el logotipo oficial, estética oscura cian, barra de título integrada, ventanas redimensionables y distribución adaptable. El editor incluirá arrastrar y soltar, biblioteca de acciones, perfiles, páginas y propiedades, con iconografía consistente. Android será adaptable a móviles y tablets y conservará los requisitos de pantalla activa, modo inmersivo, orientación y atenuación OLED.

La personalización por botón incluirá imágenes PNG, JPG, WebP y SVG, GIF animado y vídeo MP4/WebM sujeto a pruebas de compatibilidad. Incluirá colores, degradados, transparencia, texto con tipografía, tamaño y posición ajustables, recorte, escala y posición de imágenes, apariencias por estado y reproducción en bucle. Se priorizarán los recursos locales, la caché y la sincronización incremental. Animaciones y vídeos solo se reproducirán en botones visibles, con vídeo sin audio y un límite de FPS configurable. El editor y el motor multimedia quedan para fase 3.

La [hoja de ruta](ROADMAP.md) organiza la versión 1.0 en comunicaciones y seguridad, desarrollo funcional, integraciones y acabado, y validación y lanzamiento. Las ampliaciones posteriores se conservan en el plan.

WolfDeck convierte móviles y tablets Android en botoneras táctiles para controlar un PC Windows en LAN privada. Cada cliente tendrá perfil y credenciales propios. Windows alojará el editor visual y el motor de acciones. Android mostrará la cuadrícula en vertical y horizontal.

El MVP incluirá perfiles, páginas, carpetas de acciones, iconos propios, aplicaciones, carpetas, enlaces, atajos, controles multimedia y volumen general. La interfaz se ofrece en español por defecto y en inglés.

La identidad oficial de WolfDeck usa el lobo abstracto azul cian documentado en DESIGN.md.

WolfDeck se ejecuta localmente. La beta pública distribuye el código propio bajo MIT, con [avisos separados](THIRD_PARTY_NOTICES.md) para marca y terceros.

## Pantalla Android

Mientras WolfDeck esté en primer plano, mantener la pantalla activa de forma predeterminada mediante `FLAG_KEEP_SCREEN_ON` o su equivalente. Permitir desactivarlo en Ajustes y respetar el reposo del sistema fuera del primer plano. La fase de interfaz incorporará pantalla completa inmersiva, bloqueo de orientación y atenuación configurable tras inactividad para reducir el riesgo de quemado OLED, con restauración del brillo al tocar.
