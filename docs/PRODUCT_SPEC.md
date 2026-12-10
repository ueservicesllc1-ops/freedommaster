# Freedom Mastering — Requisitos del producto

## Propósito

Crear una aplicación seria de producción de audio para Windows que ayude a mezclar stems y masterizar, manteniendo el criterio del ingeniero y haciendo visible el proceso.

## Flujos principales

### 1. Mezcla de stems
- Importar stems de audio y organizarlos en canales editables.
- Mostrar nombre, rol, nivel, paneo, mute, solo y medición por canal.
- Analizar cada stem y la suma para fundamentar las recomendaciones.
- Proponer una mezcla inicial; permitir revisar, editar, comparar y guardar cada decisión.
- Conservar los archivos fuente sin modificaciones.

### 2. Masterización
- Masterizar el bus de una sesión o abrir directamente una mezcla estéreo terminada.
- Analizar antes y después: loudness, true peak, rango dinámico, respuesta tonal y correlación estéreo.
- Elegir y guardar objetivos de entrega; hacer A/B con sonoridad igualada.
- Exportar WAV con profundidad de bits y dither apropiados; MP3 como entrega opcional.

## Requisitos de calidad profesional
- Render offline reproducible con margen interno en coma flotante.
- Cadena de mezcla por canal claramente separada de la cadena de master.
- Medición con unidades, ventanas y convenciones documentadas; ninguna lectura estimada se presenta como medición certificada.
- Control de true peak después de la conversión/limitación y verificación del archivo renderizado.
- Session recall, historial de cambios, undo/redo y registro de ajustes del usuario y de la IA.
- Operaciones de importación y render no destructivas, cancelables y con errores visibles.
- A/B nivelado para que la diferencia de volumen no sesgue la escucha.
- La interfaz no habilita controles hasta que su función real esté implementada.

## IA
- Analiza una descripción del objetivo musical y un resumen de mediciones, no una petición abierta para alterar muestras sin límites.
- Devuelve decisiones en un esquema versionado y con rangos acotados.
- La aplicación valida cada parámetro antes de enviarlo al DSP.
- Explica la diferencia entre hechos medidos y sugerencias estéticas.
- Todas las decisiones se pueden editar o desactivar.
- Definir consentimiento, proveedor, retención y datos enviados antes de integrar servicios. La preferencia inicial es procesar audio localmente y enviar sólo mediciones necesarias, sin nombres de archivo privados.

## No incluir en la primera versión
- Separación automática de una mezcla estéreo en stems.
- Entrenamiento desde cero de un modelo generativo o de mezcla.
- Reemplazar una DAW completa o mezclar en vivo a baja latencia.

## Validación antes de declarar un hito listo
- Sesiones y exportaciones con música real de varios estilos y conteos de stems.
- Comparaciones ciegas y niveladas junto a decisiones de un ingeniero.
- Mediciones posteriores al render y revisión de artefactos, transitorios, fase y traducción entre sistemas.
- Resultados documentados; no se promete calidad profesional sin esa validación.

## Alcance funcional inspirado en las capturas

Las imágenes sirven como referencia de flujo y densidad de información, no como permiso para copiar su interfaz, marca o recursos gráficos. Freedom Mastering tendrá su propio sistema visual.

### Flujo principal
- Crear/abrir/guardar sesiones y abrir proyectos recientes.
- Añadir stems y ofrecer un conjunto de pistas de inicio opcional.
- Autoetiquetar los stems con opción de corregir el rol manualmente.
- Analizar y normalizar niveles de origen como operación explícita y reversible.
- Mezclar con canales editables, forma de onda, transporte y controles de escucha.
- Permitir dirección musical en lenguaje natural, previsualizar el plan IA y ajustar cuánto se aplica.
- Comparar original, mezcla sin master y master; opción de A/B nivelado.
- Cargar una pista de referencia para comparación tonal y de loudness.
- Mostrar notas del motor basadas en los cambios realmente aplicados y en mediciones verificables.
- Exportar master, mezcla sin master o stems; preparar entregables por perfil.

### Perfiles iniciales de loudness
Ofrecer puntos de partida configurables para Streaming (-14 LUFS), Apple Music (-16 LUFS), Club (-9 LUFS), CD (-8 LUFS), EBU R128 (-23 LUFS) y ATSC A/85 (-24 LUFS). Cada perfil también guarda un límite true-peak validado; los valores sugeridos no se presentan como obligación universal y el usuario puede editarlos.

### Funciones avanzadas en la hoja de ruta
- Limpieza de stems y tratamiento de ruido.
- Informe de afinación y corrección vocal no destructiva.
- Perfiles propios, empaquetado de entregables y exportación en lote.
- Vista compacta, detalles por stem, vista general de mezcla, temas, idiomas y preferencias de audio.

La limpieza y corrección vocal requieren módulos DSP/modelos independientes y pruebas auditivas específicas; no se simularán con controles visuales.
