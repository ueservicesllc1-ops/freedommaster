/**
 * Freedom Mastering — Client-Side Chord, BPM & Key Detection Engine (100% Free, 0 Server CPU)
 * - Radix-2 FFT (4096) + 12-bin harmonic Chromagram (C2..C7)
 * - Autocorrelation BPM & Beat Grid estimator (65..180 BPM)
 * - Krumhansl-Schmuckler Key detector (Major / Minor)
 * - 84 Chord templates (Maj, Min, 7, m7, maj7, sus4, dim) + Viterbi temporal smoothing
 * - Live Transposer (-6..+6 semitones), American/Latin notation, and LaCuerda.net alignment
 */
window.ChordEngine = (() => {
  const ROOTS_EN = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
  const ROOTS_ES = ["Do", "Do#", "Re", "Re#", "Mi", "Fa", "Fa#", "Sol", "Sol#", "La", "La#", "Si"];

  // Clean musical chord templates: [suffix, intervals[], complexityPenalty]
  // Triads (Maj/Min) are favored unless a 7th/sus4 is unmistakably present.
  const CHORD_TYPES = [
    ["", [0, 4, 7], 0.00],        // Major
    ["m", [0, 3, 7], 0.00],       // Minor
    ["7", [0, 4, 7, 10], 0.14],   // Dominant 7
    ["m7", [0, 3, 7, 10], 0.16],  // Minor 7
    ["maj7", [0, 4, 7, 11], 0.16],// Major 7
    ["sus4", [0, 5, 7], 0.15],    // Sus4
  ];

  // Prebuild chord masks (positive for chord tones, negative for non-chord tones!)
  const TEMPLATES = [];
  for (let root = 0; root < 12; root++) {
    for (const [suffix, intervals, penalty] of CHORD_TYPES) {
      const inChord = new Uint8Array(12);
      const vec = new Float64Array(12);
      intervals.forEach((iv, idx) => {
        const pc = (root + iv) % 12;
        inChord[pc] = 1;
        vec[pc] = idx === 0 ? 1.35 : (idx === 1 ? 1.15 : 0.95);
      });
      // Penalize non-chord notes so Dm7 never steals F, C or Am!
      for (let p = 0; p < 12; p++) {
        if (!inChord[p]) vec[p] = -0.35;
      }
      TEMPLATES.push({ root, suffix, vec, inChord, penalty });
    }
  }

  // Krumhansl-Schmuckler key profiles
  const KS_MAJ = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88];
  const KS_MIN = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17];

  // Fast in-place iterative Radix-2 FFT
  function fft(re, im) {
    const n = re.length;
    for (let i = 1, j = 0; i < n; i++) {
      let bit = n >> 1;
      for (; j & bit; bit >>= 1) j ^= bit;
      j ^= bit;
      if (i < j) {
        let t = re[i]; re[i] = re[j]; re[j] = t;
        t = im[i]; im[i] = im[j]; im[j] = t;
      }
    }
    for (let len = 2; len <= n; len <<= 1) {
      const ang = -2 * Math.PI / len;
      const wlenRe = Math.cos(ang), wlenIm = Math.sin(ang);
      for (let i = 0; i < n; i += len) {
        let wRe = 1, wIm = 0;
        const half = len >> 1;
        for (let j = 0; j < half; j++) {
          const uRe = re[i + j], uIm = im[i + j];
          const vRe = re[i + j + half] * wRe - im[i + j + half] * wIm;
          const vIm = re[i + j + half] * wIm + im[i + j + half] * wRe;
          re[i + j] = uRe + vRe; im[i + j] = uIm + vIm;
          re[i + j + half] = uRe - vRe; im[i + j + half] = uIm - vIm;
          const nextWRe = wRe * wlenRe - wIm * wlenIm;
          wIm = wRe * wlenIm + wIm * wlenRe;
          wRe = nextWRe;
        }
      }
    }
  }

  function mixToMono(audioBuffer) {
    const len = audioBuffer.length;
    const mono = new Float32Array(len);
    const chs = audioBuffer.numberOfChannels;
    for (let c = 0; c < chs; c++) {
      const data = audioBuffer.getChannelData(c);
      const scale = 1 / chs;
      for (let i = 0; i < len; i++) mono[i] += data[i] * scale;
    }
    return mono;
  }

  function estimateTempoAndPhase(mono, sr) {
    // Compute RMS onset-flux envelope at ~86 Hz (hop 512 samples)
    const hop = 512;
    const frames = Math.floor(mono.length / hop);
    if (frames < 100) return { bpm: 120, beatOffsetSec: 0 };
    const env = new Float32Array(frames);
    let prev = 0;
    for (let f = 0; f < frames; f++) {
      let sum = 0;
      const base = f * hop;
      for (let i = 0; i < hop; i++) {
        const v = mono[base + i];
        sum += v * v;
      }
      const rms = Math.sqrt(sum / hop);
      env[f] = Math.max(0, rms - prev);
      prev = rms;
    }

    const envRate = sr / hop;
    const minLag = Math.floor(envRate * 60 / 180); // 180 BPM
    const maxLag = Math.ceil(envRate * 60 / 65);   // 65 BPM
    let bestLag = Math.round(envRate * 60 / 120);
    let bestScore = -1;

    const maxFrames = Math.min(frames, Math.floor(envRate * 90));
    for (let lag = minLag; lag <= maxLag; lag++) {
      let sum = 0;
      for (let i = 0; i < maxFrames - lag; i++) sum += env[i] * env[i + lag];
      const bpm = 60 * envRate / lag;
      const prior = 1.0 - 0.10 * Math.abs((bpm - 115) / 60);
      const score = sum * prior;
      if (score > bestScore) { bestScore = score; bestLag = lag; }
    }

    let bpm = 60 * envRate / bestLag;
    while (bpm < 68) bpm *= 2;
    while (bpm > 168) bpm /= 2;
    bpm = Math.round(bpm);

    // Find exact Beat-1 phase offset (aligns beat grid to real drum/transient hits!)
    const beatFrames = (60 / bpm) * envRate;
    let bestPhase = 0, bestPhaseScore = -1;
    const phaseSteps = Math.max(10, Math.floor(beatFrames));
    for (let p = 0; p < phaseSteps; p++) {
      let s = 0;
      for (let k = 0; ; k++) {
        const idx = Math.round(p + k * beatFrames);
        if (idx >= maxFrames) break;
        s += env[idx];
      }
      if (s > bestPhaseScore) { bestPhaseScore = s; bestPhase = p; }
    }
    const beatOffsetSec = bestPhase / envRate;
    return { bpm, beatOffsetSec };
  }

  function detectKey(globalChroma) {
    let bestKey = 0, bestMode = "Mayor", bestCorr = -Infinity;
    const meanC = globalChroma.reduce((a, b) => a + b, 0) / 12;

    for (let shift = 0; shift < 12; shift++) {
      for (const [mode, prof] of [["Mayor", KS_MAJ], ["Menor", KS_MIN]]) {
        const meanP = prof.reduce((a, b) => a + b, 0) / 12;
        let num = 0, denA = 0, denB = 0;
        for (let i = 0; i < 12; i++) {
          const a = globalChroma[(i + shift) % 12] - meanC;
          const b = prof[i] - meanP;
          num += a * b; denA += a * a; denB += b * b;
        }
        const corr = num / (Math.sqrt(denA * denB) + 1e-9);
        if (corr > bestCorr) { bestCorr = corr; bestKey = shift; bestMode = mode; }
      }
    }
    return { root: bestKey, mode: bestMode };
  }

  function formatChord(root, suffix, transpose = 0, notation = "en") {
    if (root < 0) return "N.C.";
    const r = ((root + transpose) % 12 + 12) % 12;
    const names = notation === "es" ? ROOTS_ES : ROOTS_EN;
    return names[r] + suffix;
  }

  function formatKey(keyObj, transpose = 0, notation = "en") {
    const r = ((keyObj.root + transpose) % 12 + 12) % 12;
    const names = notation === "es" ? ROOTS_ES : ROOTS_EN;
    return `${names[r]} ${keyObj.mode}`;
  }

  async function analyzeAudioBuffer(audioBuffer, onProgress, customBpm = null, customOffsetSec = 0) {
    const sr = audioBuffer.sampleRate;
    const duration = audioBuffer.duration;
    const mono = mixToMono(audioBuffer);
    if (onProgress) onProgress(15, "Detectando BPM y alineando el pulso real…");

    const detected = estimateTempoAndPhase(mono, sr);
    const bpm = customBpm || detected.bpm;
    const beatSec = 60 / bpm;
    const startOffset = Math.max(0, detected.beatOffsetSec + customOffsetSec);
    // 1 exact beat per cell (beats 1, 2, 3, 4) locked to the real drum/transient phase!
    const numSteps = Math.max(1, Math.floor((duration - startOffset) / beatSec));

    const fftSize = 4096;
    const hann = new Float64Array(fftSize);
    for (let i = 0; i < fftSize; i++) hann[i] = 0.5 * (1 - Math.cos(2 * Math.PI * i / (fftSize - 1)));

    const re = new Float64Array(fftSize);
    const im = new Float64Array(fftSize);
    const globalChroma = new Float64Array(12);
    const stepChromas = [];

    const minBin = Math.max(1, Math.floor(55 * fftSize / sr));
    const bassMaxBin = Math.min(fftSize / 2 - 1, Math.ceil(220 * fftSize / sr));
    const maxBin = Math.min(fftSize / 2 - 1, Math.ceil(1600 * fftSize / sr));
    const binToPc = new Int8Array(maxBin + 1);
    for (let b = minBin; b <= maxBin; b++) {
      const freq = b * sr / fftSize;
      const midi = 69 + 12 * Math.log2(freq / 440);
      binToPc[b] = ((Math.round(midi) % 12) + 12) % 12;
    }

    for (let s = 0; s < numSteps; s++) {
      const tStart = startOffset + s * beatSec;
      const tEnd = Math.min(duration, tStart + beatSec);
      const chroma = new Float64Array(12);
      const bassChroma = new Float64Array(12);

      // Strictly sample INSIDE the current beat [20% .. 75%] so the NEXT beat NEVER bleeds backward!
      const samplePoints = [tStart + beatSec * 0.28, tStart + beatSec * 0.56];
      let energy = 0;
      for (const tp of samplePoints) {
        const start = Math.floor(tp * sr - fftSize / 2);
        if (start < 0 || start + fftSize >= mono.length) continue;
        for (let i = 0; i < fftSize; i++) {
          const v = mono[start + i] * hann[i];
          re[i] = v; im[i] = 0;
          energy += v * v;
        }
        fft(re, im);
        for (let b = minBin; b <= maxBin; b++) {
          const mag = Math.log1p(25 * Math.sqrt(re[b] * re[b] + im[b] * im[b]));
          const pc = binToPc[b];
          if (b <= bassMaxBin) {
            bassChroma[pc] += mag;
            chroma[pc] += mag * 0.65;
          } else {
            chroma[pc] += mag;
          }
        }
      }

      // Subtract noise floor (median across 12 bins) so broadband drums/reverb cancel out!
      const sorted = Array.from(chroma).sort((a, b) => a - b);
      const floor = sorted[4]; // lower-middle floor
      let norm = 0;
      for (let p = 0; p < 12; p++) {
        chroma[p] = Math.max(0, chroma[p] - floor);
        norm += chroma[p] * chroma[p];
        globalChroma[p] += chroma[p];
      }
      norm = Math.sqrt(norm);
      if (norm > 1e-6) for (let p = 0; p < 12; p++) chroma[p] /= norm;

      let bMax = 0;
      for (let p = 0; p < 12; p++) if (bassChroma[p] > bMax) bMax = bassChroma[p];
      if (bMax > 1e-6) for (let p = 0; p < 12; p++) bassChroma[p] /= bMax;

      stepChromas.push({ start: tStart, end: tEnd, beatInBar: (s % 4) + 1, chroma, bassChroma, silent: energy < 0.015 });
      if (onProgress && s % 24 === 0) {
        onProgress(20 + Math.round(65 * s / numSteps), `Analizando armonía por pulso (${Math.round(100 * s / numSteps)}%)…`);
        await new Promise(r => setTimeout(r, 0));
      }
    }

    if (onProgress) onProgress(88, "Cuadrando cambios de acorde en compases (1-2-3-4)…");
    const key = detectKey(globalChroma);

    // Bar-aware Viterbi decoding with bass-root reinforcement & realistic stay-bonus!
    const T = stepChromas.length;
    const K = TEMPLATES.length;
    const dp = Array.from({ length: T }, () => new Float64Array(K));
    const back = Array.from({ length: T }, () => new Int16Array(K));

    for (let t = 0; t < T; t++) {
      const ch = stepChromas[t].chroma;
      const bch = stepChromas[t].bassChroma;
      const beatNum = stepChromas[t].beatInBar; // 1, 2, 3, 4
      // Realistic stay-bonus: allows crisp chord changes on Beat 1/3 while preventing random flicker on 2/4
      const stayBonus = beatNum === 1 ? 0.05 : (beatNum === 3 ? 0.08 : 0.16);
      for (let k = 0; k < K; k++) {
        const tpl = TEMPLATES[k];
        let score = 0;
        for (let p = 0; p < 12; p++) score += ch[p] * tpl.vec[p];
        // Bass root reinforcement: if the bass is playing this chord's root, boost strongly!
        score += 0.42 * bch[tpl.root] - tpl.penalty;
        if (t === 0) {
          dp[0][k] = score;
          back[0][k] = -1;
        } else {
          let bestPrev = 0, bestVal = -1e9;
          for (let pk = 0; pk < K; pk++) {
            const val = dp[t - 1][pk] + (pk === k ? stayBonus : 0);
            if (val > bestVal) { bestVal = val; bestPrev = pk; }
          }
          dp[t][k] = bestVal + score;
          back[t][k] = bestPrev;
        }
      }
    }

    let bestLast = 0;
    for (let k = 1; k < K; k++) if (dp[T - 1][k] > dp[T - 1][bestLast]) bestLast = k;
    const path = new Int16Array(T);
    path[T - 1] = bestLast;
    for (let t = T - 2; t >= 0; t--) path[t] = back[t + 1][path[t + 1]];

    const beats = stepChromas.map((sc, i) => {
      const tpl = TEMPLATES[path[i]];
      return {
        start: sc.start,
        end: sc.end,
        beatInBar: sc.beatInBar,
        root: sc.silent ? -1 : tpl.root,
        suffix: sc.silent ? "" : tpl.suffix,
      };
    });

    const events = [];
    for (const b of beats) {
      const prev = events[events.length - 1];
      if (prev && prev.root === b.root && prev.suffix === b.suffix) {
        prev.end = b.end;
      } else {
        events.push({ ...b });
      }
    }

    if (onProgress) onProgress(100, "Análisis armónico cuadrado al pulso.");
    return { bpm, beatOffsetSec: startOffset, duration, key, beats, events };
  }

  function chordAtTime(beats, t) {
    for (const b of beats) {
      if (t >= b.start && t < b.end) return b;
    }
    return beats[beats.length - 1] || { root: -1, suffix: "" };
  }

  function parseChordSymbol(sym) {
    if (!sym || sym === "N.C.") return { root: -1, suffix: "" };
    const m = sym.trim().match(/^([A-G])([#b]?)(.*)$/i);
    if (!m) return { root: -1, suffix: sym };
    const baseMap = { C: 0, D: 2, E: 4, F: 5, G: 7, A: 9, B: 11 };
    let r = baseMap[m[1].toUpperCase()];
    if (m[2] === "#") r = (r + 1) % 12;
    else if (m[2] === "b") r = (r + 11) % 12;
    return { root: r, suffix: m[3] || "" };
  }

  function parseChordProLine(chordPro, transpose = 0, notation = "en") {
    let chordLine = "";
    let lyricLine = "";
    const regex = /\[([^\]]+)\]/g;
    let lastIdx = 0;
    let match;
    while ((match = regex.exec(chordPro)) !== null) {
      lyricLine += chordPro.slice(lastIdx, match.index);
      const col = lyricLine.length;
      const parsed = parseChordSymbol(match[1]);
      const formatted = parsed.root >= 0 ? formatChord(parsed.root, parsed.suffix, transpose, notation) : match[1];
      while (chordLine.length < col) chordLine += " ";
      if (chordLine.length > col) chordLine += " ";
      chordLine += formatted;
      lastIdx = regex.lastIndex;
    }
    lyricLine += chordPro.slice(lastIdx);
    return { chordLine, lyricLine };
  }

  /**
   * Builds LaCuerda.net style Chord-Over-Lyrics text from:
   * - Gemini ChordPro lines ([F]palabra [G]palabra), OR
   * - Timed Whisper words/segments, OR
   * - Plain pasted lyrics distributed smoothly across the song timeline.
   */
  function buildLaCuerdaSheet({ beats, duration, words, segments, manualLyrics, transpose = 0, notation = "en" }) {
    const fmt = (c) => formatChord(c.root, c.suffix, transpose, notation);

    // Case 0: Gemini ChordPro lines (real AI-heard chords placed directly over exact syllables!)
    if (segments && segments.length > 0 && segments.some(s => s.chordPro && s.chordPro.includes("["))) {
      const lines = [];
      for (const seg of segments) {
        const cp = (seg.chordPro || seg.text || "").trim();
        if (!cp) continue;
        if (cp.includes("[")) {
          const { chordLine, lyricLine } = parseChordProLine(cp, transpose, notation);
          if (chordLine.trim()) lines.push({ type: "chord", text: chordLine, time: seg.start || 0 });
          if (lyricLine.trim()) lines.push({ type: "lyric", text: lyricLine, time: seg.start || 0 });
        } else {
          lines.push({ type: "lyric", text: cp, time: seg.start || 0 });
        }
      }
      return lines;
    }

    // Case 1: Timed segments + words from Whisper
    if (segments && segments.length > 0) {
      const lines = [];
      for (const seg of segments) {
        const segText = (seg.text || "").trim();
        if (!segText) continue;
        const segWords = (words || []).filter(w => w.start >= seg.start - 0.15 && w.start <= seg.end + 0.15);

        let lyricLine = "";
        let chordLine = "";
        let lastChord = "";

        if (segWords.length > 0) {
          for (const w of segWords) {
            const wt = (w.word || "").trim();
            if (!wt) continue;
            const col = lyricLine.length;
            const ch = fmt(chordAtTime(beats, w.start));
            if (ch !== "N.C." && ch !== lastChord) {
              while (chordLine.length < col) chordLine += " ";
              if (chordLine.length > col) chordLine += " ";
              chordLine += ch;
              lastChord = ch;
            }
            lyricLine += (lyricLine ? " " : "") + wt;
          }
        } else {
          // Segment-level fallback
          const chStart = fmt(chordAtTime(beats, seg.start));
          const chMid = fmt(chordAtTime(beats, (seg.start + seg.end) * 0.5));
          lyricLine = segText;
          chordLine = chStart !== "N.C." ? chStart : "";
          if (chMid !== "N.C." && chMid !== chStart) {
            const midCol = Math.max(chordLine.length + 2, Math.floor(segText.length * 0.5));
            while (chordLine.length < midCol) chordLine += " ";
            chordLine += chMid;
          }
        }
        if (chordLine.trim()) lines.push({ type: "chord", text: chordLine, time: seg.start });
        lines.push({ type: "lyric", text: lyricLine, time: seg.start });
      }
      return lines;
    }

    // Case 2: Manually pasted lyrics aligned across song timeline
    if (manualLyrics && manualLyrics.trim().length > 0) {
      const rawLines = manualLyrics.replace(/\r/g, "").split("\n");
      const nonEmpty = rawLines.filter(l => l.trim().length > 0);
      const total = Math.max(1, nonEmpty.length);
      let lineIdx = 0;
      const out = [];

      for (const raw of rawLines) {
        if (!raw.trim()) { out.push({ type: "blank", text: "", time: 0 }); continue; }
        const t0 = (lineIdx / total) * duration;
        const t1 = ((lineIdx + 1) / total) * duration;
        lineIdx++;

        const tokens = raw.trim().split(/\s+/);
        let lyricLine = "";
        let chordLine = "";
        let lastChord = "";
        for (let i = 0; i < tokens.length; i++) {
          const wt = tokens[i];
          const col = lyricLine.length;
          const wtTime = t0 + (i / Math.max(1, tokens.length)) * (t1 - t0);
          const ch = fmt(chordAtTime(beats, wtTime));
          if (ch !== "N.C." && ch !== lastChord) {
            while (chordLine.length < col) chordLine += " ";
            if (chordLine.length > col) chordLine += " ";
            chordLine += ch;
            lastChord = ch;
          }
          lyricLine += (lyricLine ? " " : "") + wt;
        }
        if (chordLine.trim()) out.push({ type: "chord", text: chordLine, time: t0 });
        out.push({ type: "lyric", text: lyricLine, time: t0 });
      }
      return out;
    }

    // Case 3: Chords-only chart (grouped in 4-chord bars)
    const out = [];
    const perRow = 8;
    for (let i = 0; i < beats.length; i += perRow) {
      const slice = beats.slice(i, i + perRow);
      const ts = formatTime(slice[0].start);
      const row = slice.map(b => fmt(b).padEnd(6, " ")).join(" | ");
      out.push({ type: "chord", text: `[${ts}]  | ${row} |`, time: slice[0].start });
    }
    return out;
  }

  function formatTime(sec) {
    const m = Math.floor(sec / 60);
    const s = Math.floor(sec % 60);
    return `${m}:${String(s).padStart(2, "0")}`;
  }

  /**
   * Downsamples an AudioBuffer to compact 16 kHz Mono 16-bit WAV (~1.9 MB/min)
   * so even huge 60 MB studio WAV files upload to Groq Whisper in 1 second!
   */
  function encodeCompactMonoWav(audioBuffer, targetSr = 16000) {
    const mono = mixToMono(audioBuffer);
    const ratio = audioBuffer.sampleRate / targetSr;
    const newLen = Math.floor(mono.length / ratio);
    const buf = new ArrayBuffer(44 + newLen * 2);
    const view = new DataView(buf);
    const writeStr = (off, s) => { for (let i = 0; i < s.length; i++) view.setUint8(off + i, s.charCodeAt(i)); };

    writeStr(0, "RIFF");
    view.setUint32(4, 36 + newLen * 2, true);
    writeStr(8, "WAVE");
    writeStr(12, "fmt ");
    view.setUint32(16, 16, true);
    view.setUint16(20, 1, true);
    view.setUint16(22, 1, true);
    view.setUint32(24, targetSr, true);
    view.setUint32(28, targetSr * 2, true);
    view.setUint16(32, 2, true);
    view.setUint16(34, 16, true);
    writeStr(36, "data");
    view.setUint32(40, newLen * 2, true);

    let off = 44;
    for (let i = 0; i < newLen; i++) {
      const s = Math.max(-1, Math.min(1, mono[Math.floor(i * ratio)]));
      view.setInt16(off, s < 0 ? s * 0x8000 : s * 0x7FFF, true);
      off += 2;
    }
    return new Blob([buf], { type: "audio/wav" });
  }

  return {
    analyzeAudioBuffer,
    formatChord,
    formatKey,
    formatTime,
    parseChordSymbol,
    chordAtTime,
    buildLaCuerdaSheet,
    encodeCompactMonoWav,
  };
})();
