# Freedom Mastering

Aplicación profesional de escritorio para Windows: mezcla asistida de stems y masterización independiente o posterior a la mezcla.

## Principios

- El motor DSP procesa el audio; la IA propone decisiones acotadas y explicables.
- Los originales se preservan. Las sesiones guardan parámetros, versiones y mediciones.
- Cada recomendación se puede revisar, modificar, desactivar y comparar a volumen igualado.
- No se presentará una interfaz simulada como si el procesamiento ya funcionara.

## Modos de trabajo

1. **Stem Mix**: importar pistas separadas, analizar y mezclar en canales editables.
2. **Master**: masterizar la salida de una sesión o importar una mezcla estéreo independiente.

## Documentos

- `docs/PRODUCT_SPEC.md`: propósito, flujos y requisitos de calidad.
- `docs/TECHNICAL_ARCHITECTURE.md`: componentes y límites entre audio e IA.
- `docs/DECISIONS.md`: decisiones técnicas y preguntas que requieren verificación.

## Estado

Implementadas las fases 0 a 10 en Windows nativo (.NET 10 / WPF):
- Consola multipista oscura con reproducción sincronizada (WASAPI), forma de onda interactiva, VU y espectro FFT en vivo.
- Medición ITU-R BS.1770-4 / EBU R128 (LUFS integrado/corto plazo/momentáneo, LRA), True Peak 4×, crest factor y correlación estéreo.
- Auto-etiquetado por audio (fingerprint), mezcla automática por stem (EQ, compresión, NY parallel, spectral unmasking, Vocal Rider, reverbs Room/Plate/Hall, automatización por secciones) y override manual con re-render automático.
- Master bus determinista (M/S EQ, mono-bass <120 Hz, glue, saturación/soft-clip, limitador true-peak con lazo cerrado y reference track matching).
- Motor LLM opcional (OpenAI, Anthropic, Gemini, Ollama/OpenAI-Compatible) con clave cifrada vía Windows DPAPI (solo envía mediciones en texto, nunca audio).
- Exportación atómica y verificada (WAV 24-bit con dither TPDF, WAV 32-bit float, MP3 320 kbps, Stems, entregas Instrumental/A cappella/TV Mix con informe `.delivery-report.txt`), sesiones `.fmsession`, Clean Stems, Pitch Report y Undo/Redo.
