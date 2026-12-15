// Audio del browser: registrazione dal microfono in WAV 16 kHz mono (come la CLI) e voce della recruiter.
import { api, ApiError } from "./api.js";

export const SAMPLE_RATE = 16000;
export const MAX_SECONDS = 5 * 60;

/** Registra dal microfono; onLevel riceve il picco (0-1) circa 20 volte al secondo. */
export class Recorder {
  constructor({ onLevel, onLimit } = {}) {
    this.onLevel = onLevel;
    this.onLimit = onLimit;
    this.chunks = [];
    this.length = 0;
  }

  async start() {
    if (!navigator.mediaDevices?.getUserMedia)
      throw new Error("Questo browser non permette di usare il microfono: rispondi scrivendo.");
    try {
      this.stream = await navigator.mediaDevices.getUserMedia({
        audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true, autoGainControl: true },
      });
    } catch (error) {
      throw new Error(error?.name === "NotAllowedError"
        ? "Il browser non ha il permesso di usare il microfono: consentilo dall'icona nella barra degli indirizzi, oppure rispondi scrivendo."
        : "Nessun microfono disponibile: controlla che sia collegato, oppure rispondi scrivendo.");
    }
    this.context = new AudioContext();
    await this.context.audioWorklet.addModule("js/recorder-worklet.js");
    this.source = this.context.createMediaStreamSource(this.stream);
    this.node = new AudioWorkletNode(this.context, "capture-processor");
    let lastLevel = 0;
    this.node.port.onmessage = ({ data }) => {
      if (!this.context) return; // messaggi arrivati dopo lo stop
      this.chunks.push(data);
      this.length += data.length;
      let peak = 0;
      for (let i = 0; i < data.length; i++) peak = Math.max(peak, Math.abs(data[i]));
      const now = performance.now();
      if (now - lastLevel > 50) { lastLevel = now; this.onLevel?.(peak); }
      if (this.length / this.context.sampleRate >= MAX_SECONDS) this.onLimit?.();
    };
    this.source.connect(this.node);
    this.startedAt = performance.now();
  }

  get seconds() {
    return this.startedAt ? (performance.now() - this.startedAt) / 1000 : 0;
  }

  /** Ferma la registrazione e restituisce il WAV (Blob) a 16 kHz mono. */
  async stop() {
    const rate = this.context?.sampleRate || SAMPLE_RATE;
    this.release();
    const samples = new Float32Array(this.length);
    let offset = 0;
    for (const chunk of this.chunks) { samples.set(chunk, offset); offset += chunk.length; }
    return encodeWav(downsample(samples, rate, SAMPLE_RATE), SAMPLE_RATE);
  }

  release() {
    if (this.node) this.node.port.onmessage = null;
    try { this.source?.disconnect(); this.node?.disconnect(); } catch { /* già scollegati */ }
    this.stream?.getTracks().forEach((track) => track.stop());
    this.context?.close().catch(() => {});
    this.stream = this.context = null;
  }
}

/** Ricampiona con la media dei campioni di ogni intervallo (basta per la voce). */
export function downsample(samples, from, to) {
  if (from === to) return samples;
  const ratio = from / to;
  const result = new Float32Array(Math.floor(samples.length / ratio));
  for (let i = 0; i < result.length; i++) {
    const start = Math.floor(i * ratio), end = Math.min(samples.length, Math.floor((i + 1) * ratio));
    let sum = 0;
    for (let j = start; j < end; j++) sum += samples[j];
    result[i] = end > start ? sum / (end - start) : 0;
  }
  return result;
}

/** WAV PCM 16 bit, stessa intestazione di Wav.FromPcm16 nella harness. */
export function encodeWav(samples, rate) {
  const buffer = new ArrayBuffer(44 + samples.length * 2);
  const view = new DataView(buffer);
  const text = (offset, value) => { for (let i = 0; i < value.length; i++) view.setUint8(offset + i, value.charCodeAt(i)); };
  text(0, "RIFF"); view.setUint32(4, 36 + samples.length * 2, true); text(8, "WAVE");
  text(12, "fmt "); view.setUint32(16, 16, true); view.setUint16(20, 1, true); view.setUint16(22, 1, true);
  view.setUint32(24, rate, true); view.setUint32(28, rate * 2, true); view.setUint16(32, 2, true); view.setUint16(34, 16, true);
  text(36, "data"); view.setUint32(40, samples.length * 2, true);
  for (let i = 0; i < samples.length; i++) {
    const s = Math.max(-1, Math.min(1, samples[i]));
    view.setInt16(44 + i * 2, s < 0 ? s * 0x8000 : s * 0x7fff, true);
  }
  return new Blob([buffer], { type: "audio/wav" });
}

/**
 * Voce della recruiter: Gemini (dal server, con la rotazione dei modelli), poi la sintesi vocale
 * del browser in italiano, poi solo testo. Ogni passaggio alla riserva si annuncia una volta sola.
 */
export class Speaker {
  /** browserVoice false (modalità demo): mai la sintesi vocale del browser, nessun suono udibile. */
  constructor({ onNotice, onState, browserVoice = true } = {}) {
    this.onNotice = onNotice;
    this.onState = onState;
    this.browserVoice = browserVoice;
    this.mode = "gemini"; // gemini | browser | testo
    this.audio = null;
    this.speaking = false;
    this.token = 0;
  }

  async say({ turno, prova = false, text }) {
    this.stop();
    const token = ++this.token;
    this.setSpeaking(true, "loading");
    try {
      if (this.mode === "gemini") {
        try {
          const response = await api("/voce/sintesi", { method: "POST", body: { turno: turno ?? 0, prova }, raw: true });
          if (token !== this.token) return;
          // audio/wav = la voce; JSON {riserva: true} = Gemini non disponibile (risposta 200, non un errore).
          if ((response.headers.get("Content-Type") || "").includes("json")) {
            const body = await response.json();
            (body.avvisi || []).forEach((n) => this.onNotice?.(n, "warn"));
            this.fallBack(body.motivo);
          } else {
            const notices = response.headers.get("X-Tts-Avvisi");
            if (notices) decodeURIComponent(notices).split("\n").forEach((n) => this.onNotice?.(n, "info"));
            await this.playBlob(await response.blob(), token);
            return;
          }
        } catch (error) {
          if (token !== this.token) return;
          if (error instanceof ApiError) {
            this.onNotice?.(error.message, "bad");
            return;
          } else {
            this.onNotice?.(`Riproduzione della voce non riuscita (${error.message}).`, "warn");
            this.fallBack();
          }
        }
      }
      if (token !== this.token) return;
      if (this.mode === "browser" && text) await this.speakBrowser(text, token);
    } finally {
      if (token === this.token) this.setSpeaking(false);
    }
  }

  fallBack(reason) {
    if (this.mode !== "gemini") return;
    const voice = this.browserVoice ? italianVoice() : null;
    if (voice) {
      this.mode = "browser";
      this.onNotice?.(`La voce Gemini non è disponibile${reason ? ` (${reason})` : ""}: legge la voce del browser (${voice.name}).`, "warn");
    } else {
      this.mode = "testo";
      this.onNotice?.(this.browserVoice
        ? "Nessuna voce disponibile: le battute della recruiter restano solo scritte."
        : "Modalità demo: la voce del browser è disattivata, le battute restano solo scritte.", "warn");
    }
  }

  playBlob(blob, token) {
    return new Promise((resolve, reject) => {
      const url = URL.createObjectURL(blob);
      const audio = new Audio(url);
      this.audio = audio;
      this.setSpeaking(true, "playing");
      const done = () => { URL.revokeObjectURL(url); if (this.audio === audio) this.audio = null; resolve(); };
      audio.addEventListener("ended", done);
      audio.addEventListener("pause", done);
      audio.addEventListener("error", () => { URL.revokeObjectURL(url); reject(new Error("audio non leggibile")); });
      if (token !== this.token) return done();
      audio.play().catch((error) => {
        URL.revokeObjectURL(url);
        // Il browser blocca l'audio prima di un clic sulla pagina: non è un guasto della voce.
        if (error?.name === "NotAllowedError") { this.onNotice?.("Il browser ha bloccato l'audio: clicca sulla pagina e usa «Riascolta».", "info"); resolve(); }
        else reject(error);
      });
    });
  }

  speakBrowser(text, token) {
    return new Promise((resolve) => {
      const voice = this.browserVoice ? italianVoice() : null;
      if (!voice || !("speechSynthesis" in window)) { this.mode = "testo"; return resolve(); }
      const utterance = new SpeechSynthesisUtterance(text);
      utterance.voice = voice;
      utterance.lang = voice.lang;
      utterance.onend = utterance.onerror = () => resolve();
      if (token !== this.token) return resolve();
      this.setSpeaking(true, "playing");
      speechSynthesis.speak(utterance);
    });
  }

  stop() {
    this.token++;
    if (this.audio) { this.audio.pause(); this.audio = null; }
    if ("speechSynthesis" in window) speechSynthesis.cancel();
    this.setSpeaking(false);
  }

  setSpeaking(value, phase) {
    this.speaking = value;
    this.onState?.(value ? phase : "idle");
  }
}

function italianVoice() {
  if (!("speechSynthesis" in window)) return null;
  const voices = speechSynthesis.getVoices();
  return voices.find((v) => v.lang?.toLowerCase().startsWith("it")) || null;
}
// Alcuni browser caricano le voci in ritardo.
if ("speechSynthesis" in window) speechSynthesis.getVoices();
