# Reglas de trabajo

- Limita cada tarea a la fase autorizada y a este repositorio local. Pide permiso antes de instalar o descargar dependencias, cambiar el cortafuegos, importar recursos o habilitar una fase nueva.
- Usa Git local. No publiques, subas datos ni traslades código de otros proyectos sin autorización.
- Para v0.9.0-beta, solo está autorizada la publicación de la instantánea raíz revisada y su etiqueta asociada. Conserva el historial de desarrollo original en local.
- Recomienda el modelo y razonamiento antes de cada tarea. Usa razonamiento medio para el trabajo habitual y alto cuando lo requiera el diseño de seguridad.
- Reutiliza herramientas locales, ejecuta las comprobaciones pertinentes y registra los resultados reales en STATUS.md.
- Sigue los límites de SECURITY.md y mantén los textos visibles en recursos localizados.
- Prioriza las herramientas nativas de edición de archivos de Codex. Evita los scripts de escritura innecesarios y no repitas los comandos de PowerShell que originaron las detecciones descritas en SECURITY.md.
- Mantén activas y sin modificaciones las protecciones de seguridad de Windows. No añadas exclusiones al antivirus.
- Detén inmediatamente el desarrollo ante cualquier nueva detección y verifica con el usuario cómo proceder.
- Revisa las versiones y el grafo de nuevas dependencias directas y transitivas. Solicita autorización para todas ellas antes de descargarlas.
