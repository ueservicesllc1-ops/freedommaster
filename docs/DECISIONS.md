# Decisiones técnicas — Freedom Mastering

## Confirmado e implementado
- Aplicación de escritorio nativa para Windows en **.NET 10 + WPF** (`net10.0-windows`).
- Audio I/O y codecs: **NAudio 3.3** (WASAPI) + **Windows Media Foundation** (decodificación WAV/AIFF/FLAC/MP3/M4A y codificación MP3 320 kbps sin binarios externos).
- Medición y DSP propios en C#: BS.1770-4 / EBU R128 (48 kHz), true-peak 4×, FFT, motor de mezcla por stem y master bus determinista.
- IA híbrida: **motor integrado 100% offline** + **LLM opcional BYO API Key** (OpenAI, Anthropic, Gemini, Ollama/OpenAI-Compatible) cifrada con **Windows DPAPI**; solo salen resúmenes numéricos en texto, nunca audio.
- Formatos de salida verificados: WAV 24-bit (dither TPDF), WAV 32-bit float, MP3 320 kbps, Stems y entregas con informe `.delivery-report.txt`.

## Pendiente para Fase 11 (Distribución)
- Empaquetado de instalador firmado (MSIX o Inno Setup) y mecanismo de actualizaciones.
- Modelo comercial / licenciamiento (si se distribuye al público).
