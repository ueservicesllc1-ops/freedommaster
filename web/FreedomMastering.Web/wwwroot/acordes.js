(() => {
  const dropZone = document.getElementById("dropZone");
  const fileInput = document.getElementById("fileInput");
  const progTrack = document.getElementById("progTrack");
  const progFill = document.getElementById("progFill");
  const statusMsg = document.getElementById("statusMsg");
  const workspace = document.getElementById("workspace");

  const songTitle = document.getElementById("songTitle");
  const keyBadge = document.getElementById("keyBadge");
  const bpmBadge = document.getElementById("bpmBadge");
  const trVal = document.getElementById("trVal");
  const notationBtn = document.getElementById("notationBtn");

  const playBtn = document.getElementById("playBtn");
  const seekBar = document.getElementById("seekBar");
  const timeDisplay = document.getElementById("timeDisplay");
  const curChordEl = document.getElementById("curChord");
  const nextChordEl = document.getElementById("nextChord");
  const beatGrid = document.getElementById("beatGrid");
  const sheetBox = document.getElementById("sheetBox");

  const transcribeBtn = document.getElementById("transcribeBtn");
  const langSelect = document.getElementById("langSelect");
  const lyricsStatus = document.getElementById("lyricsStatus");
  const manualLyrics = document.getElementById("manualLyrics");
  const alignBtn = document.getElementById("alignBtn");

  const audio = new Audio();
  let audioUrl = null;
  let decodedBuffer = null;
  let analysis = null;
  let whisperWords = null;
  let whisperSegments = null;
  let transpose = 0;
  let notation = "en"; // "en" (C, G) or "es" (Do, Sol)
  let currentFileName = "";
  let customBpm = null;
  let customOffsetSec = 0;
  let rafId = null;

  function setProgress(pct, msg) {
    progTrack.style.display = "block";
    progFill.style.width = `${pct}%`;
    statusMsg.className = "status-msg";
    statusMsg.textContent = msg;
  }

  async function handleFile(file) {
    if (!file) return;
    currentFileName = file.name.replace(/\.[^.]+$/, "");
    whisperWords = null;
    whisperSegments = null;
    transpose = 0;
    customBpm = null;
    customOffsetSec = 0;
    lyricsStatus.textContent = "";

    if (audioUrl) URL.revokeObjectURL(audioUrl);
    audioUrl = URL.createObjectURL(file);
    audio.src = audioUrl;
    audio.pause();
    playBtn.textContent = "▶ Play";

    try {
      setProgress(5, `Decodificando ${file.name}…`);
      const arrBuf = await file.arrayBuffer();
      const ctx = new (window.AudioContext || window.webkitAudioContext)();
      decodedBuffer = await ctx.decodeAudioData(arrBuf);
      await ctx.close();

      analysis = await ChordEngine.analyzeAudioBuffer(decodedBuffer, (p, m) => setProgress(p, m));
      workspace.style.display = "block";
      songTitle.textContent = currentFileName;
      bpmBadge.textContent = `${analysis.bpm} BPM`;
      renderAll();
      setProgress(100, `✓ Listo: ${analysis.events.length} cambios de acorde detectados en ${ChordEngine.formatKey(analysis.key, transpose, notation)} (${analysis.bpm} BPM).`);
    } catch (err) {
      statusMsg.className = "status-msg status-err";
      statusMsg.textContent = `No se pudo analizar el audio: ${err.message}`;
    }
  }

  function renderAll() {
    if (!analysis) return;
    keyBadge.textContent = ChordEngine.formatKey(analysis.key, transpose, notation);
    trVal.textContent = `${transpose > 0 ? "+" : ""}${transpose} st`;
    notationBtn.textContent = notation === "en" ? "Cifrado: Americano (C, G)" : "Cifrado: Latino (Do, Sol)";

    // Render Chordify beat grid
    beatGrid.innerHTML = "";
    analysis.beats.forEach((b, i) => {
      const cell = document.createElement("div");
      cell.className = "beat-cell";
      cell.dataset.idx = String(i);
      const label = ChordEngine.formatChord(b.root, b.suffix, transpose, notation);
      const isDownbeat = b.beatInBar === 1;
      if (isDownbeat) cell.style.borderLeft = "3px solid var(--accent)";
      cell.innerHTML = `${label}<small>${b.beatInBar || 1} · ${ChordEngine.formatTime(b.start)}</small>`;
      cell.onclick = () => {
        audio.currentTime = b.start;
        if (audio.paused) { audio.play(); playBtn.textContent = "❚❚ Pause"; }
      };
      beatGrid.appendChild(cell);
    });

    renderSheet();
    updatePlaybackHighlight();
  }

  function renderSheet() {
    if (!analysis) return;
    const lines = ChordEngine.buildLaCuerdaSheet({
      beats: analysis.beats,
      duration: analysis.duration,
      words: whisperWords,
      segments: whisperSegments,
      manualLyrics: manualLyrics.value,
      transpose,
      notation,
    });

    sheetBox.innerHTML = "";
    const header = document.createElement("div");
    header.style.cssText = "color:#8f9bb0;margin-bottom:14px;border-bottom:1px solid #232a36;padding-bottom:10px;";
    header.textContent = `${currentFileName}  |  Tonalidad: ${ChordEngine.formatKey(analysis.key, transpose, notation)}  |  Tempo: ${analysis.bpm} BPM`;
    sheetBox.appendChild(header);

    for (const ln of lines) {
      const div = document.createElement("div");
      if (ln.type === "blank") {
        div.className = "line-blank";
      } else {
        div.className = ln.type === "chord" ? "line-chord" : "line-lyric";
        div.dataset.time = String(ln.time);
        div.textContent = ln.text;
        div.onclick = () => {
          audio.currentTime = ln.time;
          if (audio.paused) { audio.play(); playBtn.textContent = "❚❚ Pause"; }
        };
      }
      sheetBox.appendChild(div);
    }
  }

  function exportPlainText() {
    if (!analysis) return "";
    const lines = ChordEngine.buildLaCuerdaSheet({
      beats: analysis.beats,
      duration: analysis.duration,
      words: whisperWords,
      segments: whisperSegments,
      manualLyrics: manualLyrics.value,
      transpose,
      notation,
    });
    const head = `${currentFileName}\nTonalidad: ${ChordEngine.formatKey(analysis.key, transpose, notation)} | Tempo: ${analysis.bpm} BPM\nGenerado con Freedom Mastering\n========================================\n\n`;
    return head + lines.map(l => l.text).join("\n");
  }

  function updatePlaybackHighlight() {
    if (!analysis) return;
    const t = audio.currentTime || 0;
    const dur = analysis.duration || 1;
    seekBar.value = String(Math.floor((t / dur) * 1000));
    timeDisplay.textContent = `${ChordEngine.formatTime(t)} / ${ChordEngine.formatTime(dur)}`;

    let activeBeatIdx = 0;
    for (let i = 0; i < analysis.beats.length; i++) {
      if (t >= analysis.beats[i].start && t < analysis.beats[i].end) { activeBeatIdx = i; break; }
    }
    const cur = analysis.beats[activeBeatIdx];
    const nxt = analysis.beats[Math.min(analysis.beats.length - 1, activeBeatIdx + 1)];
    curChordEl.textContent = cur ? ChordEngine.formatChord(cur.root, cur.suffix, transpose, notation) : "—";
    nextChordEl.textContent = nxt ? ChordEngine.formatChord(nxt.root, nxt.suffix, transpose, notation) : "—";

    const cells = beatGrid.children;
    for (let i = 0; i < cells.length; i++) {
      const isAct = i === activeBeatIdx;
      cells[i].classList.toggle("active", isAct);
      if (isAct && !audio.paused) cells[i].scrollIntoView({ block: "nearest", inline: "nearest" });
    }

    const lyricLines = sheetBox.querySelectorAll(".line-lyric");
    let activeLyric = null;
    lyricLines.forEach(el => {
      const lt = parseFloat(el.dataset.time || "0");
      if (lt <= t + 0.25) activeLyric = el;
      el.classList.remove("active");
    });
    if (activeLyric) activeLyric.classList.add("active");
  }

  function tick() {
    updatePlaybackHighlight();
    if (!audio.paused) rafId = requestAnimationFrame(tick);
  }

  // Events
  dropZone.addEventListener("click", () => fileInput.click());
  fileInput.addEventListener("change", e => handleFile(e.target.files?.[0]));
  dropZone.addEventListener("dragover", e => { e.preventDefault(); dropZone.classList.add("dragover"); });
  dropZone.addEventListener("dragleave", () => dropZone.classList.remove("dragover"));
  dropZone.addEventListener("drop", e => {
    e.preventDefault(); dropZone.classList.remove("dragover");
    handleFile(e.dataTransfer?.files?.[0]);
  });

  playBtn.addEventListener("click", () => {
    if (audio.paused) { audio.play(); playBtn.textContent = "❚❚ Pause"; tick(); }
    else { audio.pause(); playBtn.textContent = "▶ Play"; cancelAnimationFrame(rafId); }
  });
  audio.addEventListener("play", tick);
  audio.addEventListener("ended", () => { playBtn.textContent = "▶ Play"; });
  seekBar.addEventListener("input", () => {
    if (!analysis) return;
    audio.currentTime = (Number(seekBar.value) / 1000) * analysis.duration;
    updatePlaybackHighlight();
  });

  document.getElementById("trDown").addEventListener("click", () => { transpose = Math.max(-6, transpose - 1); renderAll(); });
  document.getElementById("trUp").addEventListener("click", () => { transpose = Math.min(6, transpose + 1); renderAll(); });
  notationBtn.addEventListener("click", () => { notation = notation === "en" ? "es" : "en"; renderAll(); });

  async function reanalyzeGrid() {
    if (!decodedBuffer) return;
    analysis = await ChordEngine.analyzeAudioBuffer(decodedBuffer, (p, m) => setProgress(p, m), customBpm, customOffsetSec);
    bpmBadge.textContent = `${analysis.bpm} BPM`;
    renderAll();
    setProgress(100, `✓ Grilla re-cuadrada (${analysis.bpm} BPM, ajuste ${Math.round(customOffsetSec * 1000)} ms).`);
  }
  document.getElementById("bpmHalf").addEventListener("click", () => { if (!analysis) return; customBpm = Math.max(55, Math.round(analysis.bpm / 2)); reanalyzeGrid(); });
  document.getElementById("bpmDouble").addEventListener("click", () => { if (!analysis) return; customBpm = Math.min(200, Math.round(analysis.bpm * 2)); reanalyzeGrid(); });
  document.getElementById("offMinus").addEventListener("click", () => { customOffsetSec -= 0.05; reanalyzeGrid(); });
  document.getElementById("offPlus").addEventListener("click", () => { customOffsetSec += 0.05; reanalyzeGrid(); });

  document.getElementById("copyBtn").addEventListener("click", async () => {
    await navigator.clipboard.writeText(exportPlainText());
    statusMsg.textContent = "✓ Hoja de acordes y letra copiada al portapapeles.";
  });
  document.getElementById("txtBtn").addEventListener("click", () => {
    const blob = new Blob([exportPlainText()], { type: "text/plain;charset=utf-8" });
    const a = document.createElement("a");
    a.href = URL.createObjectURL(blob);
    a.download = `${currentFileName || "acordes"}_FreedomMaster.txt`;
    a.click();
  });
  document.getElementById("printBtn").addEventListener("click", () => window.print());

  alignBtn.addEventListener("click", () => {
    whisperWords = null;
    whisperSegments = null;
    renderSheet();
    lyricsStatus.className = "status-msg";
    lyricsStatus.textContent = "✓ Acordes alineados encima de tu letra.";
  });

  // Free Groq Whisper Transcription
  transcribeBtn.addEventListener("click", async () => {
    if (!decodedBuffer) return;
    transcribeBtn.disabled = true;
    lyricsStatus.className = "status-msg";
    lyricsStatus.textContent = "Preparando audio compacto (16 kHz) y transcribiendo letra…";
    try {
      const compactWav = ChordEngine.encodeCompactMonoWav(decodedBuffer, 16000);
      const fd = new FormData();
      fd.append("file", compactWav, `${currentFileName || "song"}.wav`);
      fd.append("language", langSelect.value);

      const res = await fetch("/api/chords/transcribe", { method: "POST", body: fd });
      const data = await res.json();
      if (!data.configured) {
        lyricsStatus.className = "status-msg status-err";
        lyricsStatus.textContent = data.error;
        return;
      }
      if (!res.ok) throw new Error(data.error || "Error al transcribir");

      whisperWords = data.words || [];
      whisperSegments = data.segments || [];
      manualLyrics.value = (data.segments || []).map(s => (s.text || "").trim()).join("\n");
      renderSheet();
      lyricsStatus.textContent = `✓ Letra sincronizada con ${data.provider} (${whisperSegments.length} líneas).`;
    } catch (err) {
      lyricsStatus.className = "status-msg status-err";
      lyricsStatus.textContent = err.message;
    } finally {
      transcribeBtn.disabled = false;
    }
  });
})();
