# Diseño visual

## Requisitos aprobados de fase 3

La interfaz Windows actual es provisional. La definitiva será moderna, profesional y visualmente propia, con el lobo oficial, tema oscuro cian, barra de título integrada en el tema, ventanas redimensionables y distribución adaptable. El editor permitirá arrastrar y soltar botones y ofrecerá biblioteca de acciones, perfiles, páginas y propiedades con iconografía consistente. Android se adaptará a móviles y tablets y conservará los ajustes de pantalla activa, modo inmersivo, orientación y atenuación OLED.

Cada botón admitirá PNG, JPG, WebP, SVG, GIF animado y vídeo MP4 o WebM sujeto a compatibilidad verificada. Se podrán ajustar fondo, colores, degradados y transparencia, además de texto, tipografía, tamaño y posición. El editor permitirá recortar, escalar y desplazar imágenes, configurar apariencias por estado y reproducir animaciones y vídeos en bucle. El diseño priorizará almacenamiento local, caché de recursos, sincronización incremental, reproducción solo en botones visibles, vídeos sin audio y un límite de FPS configurable.

La interfaz funcional Android corresponde a la fase 3. La configuración, el acabado visual y las integraciones se agrupan en la fase 4. Las pantallas de fase 2 sirven para emparejamiento y verificación de comunicaciones.

Estética oscura y tecnológica, con superficies legibles y una interfaz propia. Las pantallas iniciales adoptan esta paleta.

| Uso | Color |
|---|---|
| Fondo | `#0B111C` |
| Panel | `#1B293B` |
| Principal | `#0891B2` |
| Acento | `#22D3EE` |
| Borde neutro | `#334155` |
| Texto principal | `#F1F5F9` |
| Texto secundario | `#94A3B8` |

Verificar contraste y accesibilidad al incorporar controles interactivos. El logotipo oficial es el lobo abstracto azul cian. El original adjunto, el trazado maestro SVG, el PNG transparente y el ICO se conservan en `assets/brand/`. Android usa un vector derivado del mismo trazado y un icono adaptativo con fondo oscuro.

## Sesión de botonera Android

En Ajustes, mostrar un control de pantalla activa habilitado por defecto, controles de modo inmersivo y orientación, y un tiempo y nivel de atenuación ajustables, incluida la opción de desactivarla. La atenuación afecta solo a la ventana de WolfDeck. Al tocar, recuperar el brillo previo. Probar que el primer toque de recuperación no dispare una acción por accidente y que al salir del primer plano se restablezcan los ajustes de ventana.
