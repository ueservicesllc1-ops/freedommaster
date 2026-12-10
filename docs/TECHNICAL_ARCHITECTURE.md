# Freedom Mastering — Arquitectura técnica

## Principio de diseño

**La IA recomienda; el motor DSP procesa y mide.** La aplicación debe producir audio válido incluso si el servicio de IA no está disponible. Cada render usa parámetros explícitos y se puede repetir.

## Componentes

1. **Aplicación Windows**
   - Sesiones, importación, canales, transporte, análisis, mezcla, master y exportación.
   - Diferencia visual entre original, sugerencia IA y edición del ingeniero.

2. **Modelo de sesión versionado**
   - Archivos fuente, metadatos, roles, ruteo, cadena por stem, cadena master, referencias, cambios y renders.
   - Guardar rutas y parámetros sin modificar fuentes.

3. **Audio I/O y análisis**
   - Validar códec, canales, frecuencia, profundidad, duración y alineación de stems.
   - Medir pico de muestra, true peak, loudness integrado/corto plazo, crest factor, balance por bandas, correlación y mono-compatibilidad.
   - Asegurar que las mediciones indiquen método y condiciones.

4. **Motor de mezcla**
   - Grafo offline determinista por canal y bus.
   - Ganancia, paneo, filtros/EQ, dinámica y envíos a efectos en una cadena editable.
   - Manejo de latencia, automatización, headroom y protección contra clipping.

5. **Motor de master**
   - Cadena independiente de la mezcla.
   - Procesadores con bypass, orden visible y ajustes modificables.
   - Limitación true-peak con sobremuestreo, dither según formato y nueva medición del archivo exportado.

6. **Planificador IA**
   - Interfaz de proveedor intercambiable.
   - Entrada: objetivo musical, etiquetas de canal y mediciones necesarias.
   - Salida: JSON validado y versionado; no audio ni código ejecutable.
   - Guardar prompt, proveedor/modelo, plan, validación y resultado.
   - Fallo o timeout conserva la mezcla actual y avisa; nunca cambia de motor silenciosamente.

7. **Render y exportación**
   - Trabajos en segundo plano, progreso y cancelación segura.
   - Render a temporal; finalizar sólo si el archivo se escribió y verificó correctamente.
   - Entregar informe asociado a cada exportación.

## Separación de etapas

- **MVP A:** stems ya separados -> mezcla -> master opcional.
- **MVP B:** mezcla estéreo externa -> master independiente.
- **Fase posterior:** separación de fuentes y estimación de stems a partir de mezcla estéreo, con aviso sobre sus artefactos.

## Dependencias por evaluar antes de elegir

- Framework de UI de Windows y SDK disponible.
- Motor DSP y codecs, rendimiento y licencias para distribución comercial.
- Medición loudness/true-peak conforme a estándares aplicables.
- Formatos y frecuencias de muestreo requeridos.
- Proveedor IA, costos, privacidad, modo sin conexión y validación de respuestas.
