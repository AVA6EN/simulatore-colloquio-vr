// Colloquio in corso: conversazione, risposta scritta o a voce, monitor della battuta (emozione,
// gesto, intensità, riserva, JSON per Unity), voce della recruiter, fine e feedback.
// Il compositore (textarea e microfono) si crea una volta sola: selezionare una battuta o cambiare
// un interruttore aggiorna solo monitor e conversazione, così la bozza e la registrazione restano.
import { api } from "../api.js";
import { el, clear, icon, notice, formatSeconds, plural, EMOTIONS, GESTURES } from "../dom.js";
import { Recorder, Speaker, MAX_SECONDS } from "../audio.js";
import { renderFeedback } from "./feedback.js";

let speaker = null;
let recorder = null;
let timer = null;

const SPOKEN_KEY = "harness.letti";

/** Turni già letti ad alta voce, solo se appartengono a questo colloquio (altrimenti un insieme vuoto). */
function loadSpoken(interviewId) {
  try {
    const saved = JSON.parse(sessionStorage.getItem(SPOKEN_KEY) || "null");
    if (interviewId && saved?.colloquio === interviewId && Array.isArray(saved.turni)) return new Set(saved.turni);
  } catch { /* valore vecchio o rovinato: si ricomincia */ }
  return new Set();
}

export function unmount() {
  speaker?.stop();
  recorder?.release();
  clearInterval(timer);
  recorder = null;
}

export async function mount(page, app) {
  let state = await api("/colloquio");
  if (app.isStale(page)) return;

  let selectedTurn = null;
  let busy = false;
  let showJson = false;
  let rendered = Infinity; // all'apertura nessun messaggio si anima; dopo, solo i nuovi
  let lastAnnounced = null;
  // Turni già letti, legati all'identità del colloquio: un colloquio nuovo (id diversi che ripartono da 1)
  // non eredita mai i turni del precedente, da qualunque percorso ci si arrivi.
  const spoken = loadSpoken(state.id);

  speaker = new Speaker({
    browserVoice: !app.status?.demo,
    onNotice: (text, kind) => app.toast(text, { kind: kind === "bad" ? "bad" : "info", timeout: 9000 }),
    onState: (phase) => updateVoiceState(phase),
  });

  // ---- regioni stabili della pagina
  const headBox = el("div");
  const phasesBox = el("div");
  const conversationBox = el("div", { class: "conversation", id: "conversazione" });
  const announcer = el("div", { class: "visually-hidden", "aria-live": "polite", role: "status" });
  const composerBox = el("div", { class: "composer", id: "composer" });
  const monitorBox = el("aside", { class: "monitor", "aria-label": "Monitor della battuta" });
  const resultBox = el("div");
  const workspace = el("div", {},
    headBox, phasesBox,
    el("div", { class: "interview" },
      el("section", { class: "card", "aria-label": "Conversazione" }, conversationBox, composerBox),
      monitorBox),
    announcer);
  page.append(workspace, resultBox);

  // ---- compositore, creato una volta
  const area = el("textarea", { id: "risposta" });
  const send = el("button", { type: "submit", class: "btn btn-primary" }, icon("send"), "Invia");
  const mic = el("button", { type: "button", class: "mic", "aria-label": "Registra la risposta a voce" }, icon("mic"));
  const status = el("div", { class: "grow", "aria-live": "polite" });
  const form = el("form", { class: "stack-s" },
    el("label", { for: "risposta", class: "visually-hidden" }, "La tua risposta"), area,
    el("div", { class: "composer-row" }, mic, status, el("span", { class: "hint" }, "Ctrl+Invio per inviare"), send));
  form.addEventListener("submit", (e) => { e.preventDefault(); answer(area.value, area.dataset.channel || "scritta"); });
  area.addEventListener("keydown", (e) => { if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) { e.preventDefault(); form.requestSubmit(); } });
  area.addEventListener("input", () => { if (!area.value.trim()) delete area.dataset.channel; });
  mic.addEventListener("click", () => (recorder ? stopRecording() : startRecording()));
  const finishBox = el("div", { class: "stack-s" });

  refresh();

  // ---- aggiornamenti

  function refresh() {
    app.setInterviewActive(state.attivo && !state.feedback && !state.annullato);
    if (!state.attivo) return showEmpty();
    if (state.feedback) return showResult();
    workspace.hidden = false;
    clear(resultBox);
    renderHead();
    renderPhases();
    renderConversation();
    renderComposer();
    renderMonitor();
  }

  function showEmpty() {
    workspace.hidden = true;
    clear(resultBox).append(el("div", { class: "page-head" }, el("h1", {}, "Colloquio in corso")),
      el("div", { class: "card empty" },
        el("h3", {}, "Nessun colloquio in corso"),
        el("p", {}, "Scegli il percorso e il candidato per iniziare."),
        el("a", { class: "btn btn-primary", href: "#/nuovo" }, icon("nuovo"), "Nuovo colloquio")));
  }

  function renderHead() {
    clear(headBox).append(el("div", { class: "interview-head" },
      el("div", { class: "who" },
        el("div", { class: "avatar", "aria-hidden": "true" }, initials(state.recruiter.nome)),
        el("div", { class: "grow" },
          el("h1", { class: "who-name" }, `Colloquio con ${state.recruiter.nome}`),
          el("p", { class: "who-sub" }, `${state.candidato} · ${state.percorso.titolo} · ${state.percorso.azienda}`))),
      el("div", { class: "page-actions" },
        el("button", { type: "button", class: "btn btn-secondary", onclick: finish, disabled: !hasAnswers() || busy }, "Termina e valuta"),
        el("button", { type: "button", class: "btn btn-danger", onclick: cancel }, "Annulla"))));
  }

  function renderPhases() {
    clear(phasesBox).append(el("ol", { class: "phases", "aria-label": "Fasi del colloquio" }, state.fasi.map((f, i) =>
      el("li", { class: `phase ${f.stato}`, "aria-current": f.stato === "corrente" ? "step" : null, title: f.obiettivo },
        el("div", { class: "phase-bar" }),
        el("span", { class: "phase-name" }, `${i + 1}. ${f.nome}`),
        el("span", { class: "phase-count" }, `${plural(f.domande, "domanda", "domande")} · ${f.min}–${f.max}`)))));
  }

  function renderConversation() {
    const firstNew = Math.min(rendered, state.messaggi.length);
    rendered = state.messaggi.length;
    clear(conversationBox);
    for (const [index, m] of state.messaggi.entries()) {
      const fresh = index >= firstNew ? " is-new" : "";
      if (m.chi === "recruiter") {
        const t = m.turno;
        const selected = currentTurnId() === t.id;
        conversationBox.append(el("div", { class: `msg msg-recruiter${selected ? " is-selected" : ""}${fresh}`, dataset: { turn: t.id } },
          el("div", { class: "msg-meta" },
            state.recruiter.nome,
            el("span", { class: "pill" }, phaseName(m.fase)),
            t.riserva ? el("span", { class: "pill pill-warn" }, icon("warn"), "battuta di riserva") : null,
            t.rigenerazioni > 0 ? el("span", { class: "pill pill-warn" }, `rigenerata ${t.rigenerazioni}×`) : null),
          el("button", {
            type: "button", class: "msg-select", "aria-pressed": String(selected),
            "aria-label": `Battuta ${t.id}: mostra i dettagli nel monitor`,
            onclick: () => selectTurn(t.id),
          }, el("span", { class: "bubble" }, m.testo))));
      } else {
        conversationBox.append(el("div", { class: `msg msg-candidate${fresh}` },
          el("div", { class: "msg-meta" }, m.canale === "voce" ? "a voce" : "scritta", " · ", state.candidato),
          el("div", { class: "bubble" }, m.testo)));
      }
    }
    if (busy) conversationBox.append(el("div", { class: "typing" }, el("span", { class: "spinner" }), `${state.recruiter.nome} sta pensando…`));
    if (state.concluso) conversationBox.append(notice("ok",
      el("strong", {}, "Il colloquio è concluso. "), "Genera il feedback per vedere voto e consigli."));

    // Annuncia ai lettori di schermo solo la battuta nuova, non tutta la conversazione.
    const last = lastTurnMessage();
    if (last && last.turno.id !== lastAnnounced) {
      if (lastAnnounced !== null) announcer.textContent = `${state.recruiter.nome}: ${last.testo}`;
      lastAnnounced = last.turno.id;
    }
  }

  /** Aggiorna stato e testi del compositore senza ricrearlo (la bozza resta). */
  function renderComposer() {
    if (state.concluso) {
      form.remove();
      clear(finishBox).append(state.erroreFeedback ? notice("bad", state.erroreFeedback) : null,
        el("div", { class: "composer-row" },
          el("button", { type: "button", class: "btn btn-primary", onclick: finish, disabled: busy },
            busy ? el("span", { class: "spinner" }) : icon("check"),
            busy ? "Genero il feedback…" : state.erroreFeedback ? "Riprova a generare il feedback" : "Genera il feedback")));
      if (!finishBox.isConnected) composerBox.append(finishBox);
      return;
    }
    finishBox.remove();
    if (!form.isConnected) composerBox.append(form);
    area.disabled = busy;
    area.placeholder = app.prefs.microfono ? "Scrivi la risposta, oppure premi il microfono e parla" : "Scrivi la risposta";
    send.disabled = busy || !!recorder;
    mic.disabled = busy || (!app.prefs.microfono && !recorder);
    mic.title = app.prefs.microfono ? "Registra la risposta a voce" : "Microfono disattivato";
  }

  function renderMonitor() {
    const turn = turns().find((t) => t.id === currentTurnId());
    const voiceSwitch = el("input", { type: "checkbox", checked: app.prefs.voce, onchange: (e) => { app.prefs.voce = e.target.checked; app.savePrefs(); if (!e.target.checked) speaker.stop(); } });
    const micSwitch = el("input", { type: "checkbox", checked: app.prefs.microfono, onchange: (e) => { app.prefs.microfono = e.target.checked; app.savePrefs(); renderComposer(); } });
    const jsonSwitch = el("input", { type: "checkbox", checked: showJson, onchange: (e) => { showJson = e.target.checked; renderMonitor(); monitorBox.querySelector(".json-switch input")?.focus(); } });

    const value = (main, id) => el("dd", {}, el("span", { class: "dd-main" }, main), el("span", { class: "dd-id" }, id));
    const details = turn ? el("dl", { class: "monitor-grid" },
      el("div", {}, el("dt", {}, "Emozione"), value(EMOTIONS[turn.emozione] || turn.emozione, turn.emozione)),
      el("div", {}, el("dt", {}, "Gesto"), value(GESTURES[turn.gesto] || turn.gesto, turn.gesto)),
      el("div", {}, el("dt", {}, "Intensità"), el("dd", {}, turn.intensita.toLocaleString("it-IT", { maximumFractionDigits: 2 }), meter(turn.intensita))),
      el("div", {}, el("dt", {}, "Tempo di risposta"), el("dd", {}, formatSeconds(turn.millisecondi)))) : el("p", { class: "muted" }, "Nessuna battuta ancora.");

    const flags = turn ? el("div", { class: "flags" },
      turn.riserva ? el("span", { class: "pill pill-warn" }, icon("warn"), "Battuta di riserva") : null,
      turn.rigenerazioni > 0 ? el("span", { class: "pill pill-warn wrap" }, `Rigenerata ${turn.rigenerazioni}×: ${turn.violazioni.join(", ")}`) : null,
      turn.erroreGenerazione ? el("span", { class: "pill pill-bad wrap" }, turn.erroreGenerazione) : null,
      turn.fine ? el("span", { class: "pill pill-accent" }, "Ultima battuta") : null,
      !turn.riserva && !turn.rigenerazioni && !turn.erroreGenerazione ? el("span", { class: "pill pill-ok" }, icon("check"), "Generata al primo tentativo") : null) : null;

    clear(monitorBox).append(
      el("section", { class: "card stack" },
        el("div", { class: "card-head" }, el("h2", {}, "Battuta"), turn ? el("span", { class: "muted small" }, `n. ${turn.id}`) : null),
        details, flags,
        el("label", { class: "switch json-switch" }, jsonSwitch, "Vista Unity (JSON recruiter_turn)"),
        showJson && turn ? el("pre", { class: "code", tabindex: "0", "aria-label": "JSON della battuta per Unity" }, turn.json) : null),
      el("section", { class: "card stack-s" },
        el("h2", {}, "Voce"),
        el("label", { class: "switch" }, voiceSwitch, "Voce della recruiter"),
        el("label", { class: "switch" }, micSwitch, "Microfono"),
        el("p", { class: "hint", id: "voce-stato", "aria-live": "polite" }, speaker.speaking ? "Sta parlando…" : "In silenzio."),
        el("div", { class: "row" },
          el("button", { type: "button", class: "btn btn-secondary btn-small", id: "voce-stop", onclick: () => speaker.stop(), disabled: !speaker.speaking }, icon("mute"), "Interrompi voce"),
          el("button", { type: "button", class: "btn btn-ghost btn-small", onclick: () => speakTurn(turn, true), disabled: !turn || !app.prefs.voce }, icon("play"), "Riascolta"))),
      state.erroreSalvataggio ? notice("warn", state.erroreSalvataggio) : null);
  }

  function selectTurn(id) {
    selectedTurn = id;
    for (const node of conversationBox.querySelectorAll(".msg-recruiter")) {
      const on = Number(node.dataset.turn) === id;
      node.classList.toggle("is-selected", on);
      node.querySelector(".msg-select")?.setAttribute("aria-pressed", String(on));
    }
    renderMonitor();
  }

  function updateVoiceState(phase) {
    const label = monitorBox.querySelector("#voce-stato");
    if (label) label.textContent = phase === "loading" ? "Preparo la voce…" : phase === "playing" ? "Sta parlando…" : "In silenzio.";
    const stop = monitorBox.querySelector("#voce-stop");
    if (stop) stop.disabled = phase === "idle";
  }

  function meter(value) {
    const bar = el("div", { class: "meter-fill" });
    bar.style.width = `${Math.round(Math.max(0, Math.min(1, value)) * 100)}%`;
    return el("div", { class: "meter", "aria-hidden": "true" }, bar);
  }

  // ---- azioni

  async function answer(text, channel) {
    if (!text.trim() || busy || recorder) return;
    speaker.stop();
    busy = true;
    const pending = { chi: "candidato", testo: text.trim(), canale: channel };
    state = { ...state, messaggi: [...state.messaggi, pending] };
    area.value = "";
    delete area.dataset.channel;
    clear(status);
    refresh();
    scrollToEnd();
    try {
      state = await api("/colloquio/rispondi", { method: "POST", body: { text, channel } });
      selectedTurn = null;
      busy = false;
      refresh();
      scrollToEnd();
      speakTurn(lastTurnMessage()?.turno);
      if (!state.concluso) area.focus();
    } catch (error) {
      busy = false;
      state = { ...state, messaggi: state.messaggi.filter((m) => m !== pending) };
      refresh();
      area.value = text;
      area.dataset.channel = channel;
      area.focus();
      app.toast(error.message, { kind: "bad", timeout: 10000 });
    }
  }

  async function finish() {
    if (busy) return;
    if (!state.concluso && !await app.confirm({
      title: "Terminare il colloquio adesso?",
      text: "La recruiter non farà altre domande e il feedback valuterà solo le risposte date finora.",
      ok: "Termina e valuta",
    })) return;
    speaker.stop();
    if (recorder) discardRecording();
    busy = true;
    refresh();
    try {
      state = await api("/colloquio/feedback", { method: "POST" });
    } catch (error) {
      app.toast(error.message, { kind: "bad", timeout: 10000 });
    }
    busy = false;
    refresh();
    if (state.feedback) app.refreshStatus();
  }

  async function cancel() {
    if (!await app.confirm({
      title: "Annullare il colloquio?",
      text: "La trascrizione resta in cronologia segnata come annullata, ma non ci sarà feedback.",
      ok: "Annulla il colloquio",
    })) return;
    speaker.stop();
    if (recorder) discardRecording();
    await api("/colloquio/annulla", { method: "POST" });
    sessionStorage.removeItem(SPOKEN_KEY);
    app.setInterviewActive(false);
    app.go("nuovo");
  }

  function speakTurn(turn, again = false) {
    if (!turn || !app.prefs.voce || app.isStale(page)) return;
    if (spoken.has(turn.id) && !again) return;
    spoken.add(turn.id);
    sessionStorage.setItem(SPOKEN_KEY, JSON.stringify({ colloquio: state.id, turni: [...spoken] }));
    const message = state.messaggi.find((m) => m.chi === "recruiter" && m.turno.id === turn.id);
    speaker.say({ turno: turn.id, text: message?.testo });
  }

  async function startRecording() {
    speaker.stop();
    const level = el("div", { class: "level-fill" });
    const time = el("span", {}, "0:00");
    const current = new Recorder({
      onLevel: (peak) => { level.style.transform = `scaleX(${Math.min(1, peak * 3)})`; },
      onLimit: () => { if (recorder) stopRecording(true); },
    });
    try {
      await current.start();
    } catch (error) {
      clear(status).append(el("span", { class: "field-error" }, error.message));
      return;
    }
    if (app.isStale(page)) return current.release();
    recorder = current;
    mic.classList.add("is-recording");
    mic.setAttribute("aria-label", "Ferma la registrazione e trascrivi");
    mic.replaceChildren(icon("stop"));
    send.disabled = true;
    clear(status).append(el("div", { class: "rec-status" }, el("span", {}, "Registro"), time, el("div", { class: "level", "aria-hidden": "true" }, level),
      el("button", { type: "button", class: "btn btn-ghost btn-small", onclick: discardRecording }, "Scarta")));
    timer = setInterval(() => {
      const s = Math.floor(recorder?.seconds || 0);
      time.textContent = `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")} / ${MAX_SECONDS / 60}:00`;
    }, 250);
  }

  function resetMic() {
    clearInterval(timer);
    mic.classList.remove("is-recording");
    mic.setAttribute("aria-label", "Registra la risposta a voce");
    mic.replaceChildren(icon("mic"));
    renderComposer();
  }

  function discardRecording() {
    recorder?.release();
    recorder = null;
    resetMic();
    clear(status).append(el("span", { class: "hint" }, "Registrazione scartata."));
    if (mic.isConnected) mic.focus();
  }

  async function stopRecording(limit = false) {
    const current = recorder;
    recorder = null;
    resetMic();
    const wav = await current.stop();
    mic.disabled = true;
    clear(status).append(el("div", { class: "typing" }, el("span", { class: "spinner" }), limit ? "Limite di 5 minuti raggiunto: trascrivo…" : "Trascrivo la risposta…"));
    try {
      const result = await api("/voce/trascrivi", { method: "POST", body: wav });
      area.value = (area.value.trim() ? area.value.trim() + " " : "") + result.testo;
      area.dataset.channel = "voce";
      clear(status).append(el("span", { class: "hint" }, "Controlla la trascrizione, correggila se serve e premi Invia."));
      area.focus();
    } catch (error) {
      clear(status).append(el("span", { class: "field-error" }, error.message));
    } finally {
      renderComposer();
    }
  }

  // ---- risultato

  function showResult() {
    workspace.hidden = true;
    const files = [state.fileFeedback, state.fileTrascrizione].filter(Boolean);
    const title = el("h1", { tabindex: "-1", class: "result-title" }, `Feedback per ${state.candidato}`);
    clear(resultBox).append(
      el("div", { class: "page-head" },
        el("div", {},
          title,
          el("p", {}, `${state.percorso.titolo} · ${state.recruiter.nome} · ${plural(state.messaggi.filter((m) => m.chi === "candidato").length, "risposta", "risposte")}`)),
        el("div", { class: "page-actions" },
          files.map((name) => el("a", { class: "btn btn-secondary", href: `/api/cronologia/file/${encodeURIComponent(name)}`, download: name },
            icon("download"), name.endsWith(".md") ? "Scarica il feedback (.md)" : "Scarica la trascrizione (.json)")),
          el("button", { type: "button", class: "btn btn-primary", onclick: newInterview }, icon("nuovo"), "Nuovo colloquio"))),
      renderFeedback(state.feedback));
    // In cima alla pagina con il titolo intero (anche sotto la barra della demo), e il fuoco sul titolo.
    requestAnimationFrame(() => {
      window.scrollTo({ top: 0, left: 0, behavior: "instant" });
      title.focus({ preventScroll: true });
    });
  }

  async function newInterview() {
    await api("/colloquio/annulla", { method: "POST" });
    sessionStorage.removeItem(SPOKEN_KEY);
    app.go("nuovo");
  }

  // ---- utilità

  function turns() { return state.messaggi?.filter((m) => m.chi === "recruiter").map((m) => m.turno) || []; }
  function lastTurnMessage() {
    const recruiter = state.messaggi?.filter((m) => m.chi === "recruiter") || [];
    return recruiter.length ? recruiter[recruiter.length - 1] : null;
  }
  function currentTurnId() { return selectedTurn ?? lastTurnMessage()?.turno.id; }
  function hasAnswers() { return state.messaggi?.some((m) => m.chi === "candidato"); }
  function phaseName(id) { return state.fasi.find((f) => f.id === id)?.nome || id; }
  function scrollToEnd() {
    conversationBox.lastElementChild?.scrollIntoView({ block: "nearest", behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth" });
  }

  // Prima battuta (appena avviato) o battuta non ancora letta.
  if (state.attivo && !state.feedback && !state.concluso) speakTurn(lastTurnMessage()?.turno);
}

function initials(name) {
  return name.split(/\s+/).map((p) => p[0]).join("").slice(0, 2).toUpperCase();
}
