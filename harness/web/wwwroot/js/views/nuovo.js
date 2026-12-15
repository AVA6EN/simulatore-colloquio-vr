// Nuovo colloquio: percorso, candidato (profilo di esempio o nome e CV), voce e microfono.
import { api } from "../api.js";
import { el, icon, notice, clear } from "../dom.js";

const SAVED_CV = "harness.cvSalvato";
const PII_NAMES = { email: "email", telefono: "numeri di telefono", codice_fiscale: "codice fiscale", iban: "IBAN" };

export async function mount(main, app) {
  const [info, state] = await Promise.all([api("/percorsi"), api("/colloquio")]);
  if (app.isStale(main)) return;
  const status = app.status || {};

  const form = { position: info.percorsi[0]?.id, mode: "esempio", name: "", cv: "", source: "incolla" };
  const saved = readSaved();

  main.append(el("div", { class: "page-head" },
    el("div", {},
      el("h1", {}, "Nuovo colloquio"),
      el("p", {}, `${info.recruiter.nome}, ${info.recruiter.ruolo} · livello ${info.livello} · ${info.fasi.length} fasi`)),
  ));

  if (state.attivo && !state.feedback && !state.annullato)
    main.append(el("div", { class: "card" }, notice("warn",
      el("strong", {}, "C'è già un colloquio in corso. "),
      "Riprendilo, oppure annullalo da quella pagina prima di iniziarne un altro. ",
      el("a", { href: "#/colloquio" }, "Vai al colloquio"))));
  if (!status.modelloDisponibile)
    main.append(el("div", { class: "card" }, notice("bad", el("strong", {}, "Il modello non è raggiungibile. "), status.avvisoChiave || "")));

  // ---- 1. Percorso
  const positionCards = info.percorsi.map((p) => el("label", { class: "choice" },
    el("input", { type: "radio", name: "percorso", value: p.id, checked: p.id === form.position, onchange: () => { form.position = p.id; refreshSummary(); refreshExample(); } }),
    el("span", { class: "choice-title" }, p.titolo),
    el("span", { class: "choice-sub" }, `${p.azienda} · ${p.settore}`)));

  // ---- 2. Candidato
  const exampleBox = el("div", { class: "stack-s" });
  const nameInput = el("input", { type: "text", id: "nome", autocomplete: "given-name", maxlength: "60", "aria-describedby": "nome-errore nome-hint" });
  const nameError = el("p", { class: "field-error", id: "nome-errore", hidden: true });
  const cvArea = el("textarea", { id: "cv", class: "cv-text", spellcheck: "false", "aria-describedby": "cv-conteggio cv-avviso" });
  const counter = el("p", { class: "counter", id: "cv-conteggio", "aria-live": "polite" });
  const cvWarning = el("div", { id: "cv-avviso" });
  const remember = el("input", { type: "checkbox", id: "ricorda" });
  const redactedBox = el("pre", { class: "code", hidden: true, tabindex: "0", "aria-label": "Testo del CV come lo vede il modello" });

  const sourceTabs = ["incolla", "file", "salvato"].map((id) => el("button", {
    type: "button", class: "tab", "aria-pressed": String(id === form.source), dataset: { source: id },
    onclick: () => selectSource(id),
  }, { incolla: "Incolla il testo", file: "Carica un file", salvato: "CV salvato" }[id]));
  const sourceBody = el("div", { class: "stack-s" });

  const fileInput = el("input", { type: "file", accept: ".pdf,.txt,.md,application/pdf,text/plain,text/markdown", class: "visually-hidden", id: "cv-file" });
  const dropzone = el("div", { class: "dropzone" },
    el("p", {}, el("strong", {}, "Trascina qui il CV"), " oppure scegli il file. PDF con testo, .txt o .md, al massimo 5 MB."),
    el("label", { for: "cv-file", class: "btn btn-secondary btn-small" }, icon("upload"), "Scegli il file"),
    fileInput);
  const fileStatus = el("div", { "aria-live": "polite" });

  const cvSection = el("div", { class: "stack", hidden: true },
    el("div", { class: "field" },
      el("label", { for: "nome" }, "Nome del candidato"),
      nameInput,
      el("p", { class: "hint", id: "nome-hint" }, "Solo il nome: la recruiter lo usa nel colloquio."),
      nameError),
    el("div", { class: "field" },
      el("span", { class: "label", id: "cv-fonte" }, "CV"),
      el("div", { class: "tabs", role: "group", "aria-labelledby": "cv-fonte" }, sourceTabs),
      sourceBody),
    el("div", { class: "field" },
      el("div", { class: "row" },
        el("label", { for: "cv", class: "grow" }, "Testo del CV (anteprima, puoi correggerlo)"),
        counter),
      cvArea,
      cvWarning,
      notice("info",
        el("strong", {}, "Prima dell'invio al modello vengono oscurati: "),
        info.oscurati.map((id) => PII_NAMES[id] || id).join(", ") + ". ",
        "Indirizzo, data di nascita e altri dati personali NON vengono oscurati: toglili dal testo se non vuoi inviarli a Gemini."),
      el("div", { class: "row" },
        el("button", { type: "button", class: "btn btn-ghost btn-small", onclick: showRedacted }, "Mostra il testo come lo vede il modello"),
        el("label", { class: "switch" }, remember, "Ricorda questo CV in questo browser")),
      redactedBox));

  const modeCards = [
    ["esempio", "Profilo di esempio", "Il candidato di prova del percorso: utile per una dimostrazione."],
    ["cv", "Il tuo CV", "Nome e CV di chi fa il colloquio: incolla il testo o carica un PDF."],
  ].map(([value, title, sub]) => el("label", { class: "choice" },
    el("input", { type: "radio", name: "modalita", value, checked: value === form.mode, onchange: () => setMode(value) }),
    el("span", { class: "choice-title" }, title),
    el("span", { class: "choice-sub" }, sub)));

  // ---- 3. Voce e microfono
  const voiceSwitch = el("input", { type: "checkbox", checked: app.prefs.voce, onchange: (e) => { app.prefs.voce = e.target.checked; app.savePrefs(); refreshSummary(); } });
  const micSwitch = el("input", { type: "checkbox", checked: app.prefs.microfono, onchange: (e) => { app.prefs.microfono = e.target.checked; app.savePrefs(); refreshSummary(); } });

  const startError = el("div", { "aria-live": "assertive" });
  const startButton = el("button", { type: "submit", class: "btn btn-primary" }, icon("play"), "Inizia il colloquio");
  const summary = el("dl", { class: "summary-list" });

  const formNode = el("form", { class: "setup", novalidate: true, onsubmit: start },
    el("div", { class: "stack" },
      el("section", { class: "card", "aria-labelledby": "passo-1" },
        el("div", { class: "step-title" }, el("span", { class: "step-num" }, "1"), el("h2", { id: "passo-1" }, "Percorso")),
        el("fieldset", { class: "choice-grid", "aria-labelledby": "passo-1" }, positionCards)),
      el("section", { class: "card", "aria-labelledby": "passo-2" },
        el("div", { class: "step-title" }, el("span", { class: "step-num" }, "2"), el("h2", { id: "passo-2" }, "Candidato")),
        el("div", { class: "stack" },
          el("fieldset", { class: "choice-grid", "aria-labelledby": "passo-2" }, modeCards),
          exampleBox,
          cvSection)),
      el("section", { class: "card", "aria-labelledby": "passo-3" },
        el("div", { class: "step-title" }, el("span", { class: "step-num" }, "3"), el("h2", { id: "passo-3" }, "Voce e microfono")),
        el("div", { class: "stack-s" },
          el("label", { class: "switch" }, voiceSwitch, "La recruiter legge le battute ad alta voce"),
          el("label", { class: "switch" }, micSwitch, "Rispondi a voce con il microfono"),
          el("p", { class: "hint" }, "Ogni battuta letta costa una richiesta di sintesi vocale e ogni risposta a voce una di trascrizione. Senza voce e microfono il colloquio è solo scritto.")))),
    el("aside", { class: "setup-aside" },
      el("div", { class: "card stack" },
        el("h2", {}, "Riepilogo"),
        summary,
        startError,
        startButton)));
  main.append(formNode);

  // ---- comportamento
  function selectSource(id) {
    form.source = id;
    for (const tab of sourceTabs) tab.setAttribute("aria-pressed", String(tab.dataset.source === id));
    clear(sourceBody);
    if (id === "file") sourceBody.append(dropzone, fileStatus);
    if (id === "salvato") {
      const current = readSaved();
      sourceBody.append(current
        ? el("div", { class: "row" },
            el("p", { class: "grow small" }, `CV salvato in questo browser il ${new Date(current.data).toLocaleString("it-IT")} (${current.testo.length} caratteri).`),
            el("button", { type: "button", class: "btn btn-secondary btn-small", onclick: () => { setCv(current.testo); if (!nameInput.value && current.nome) nameInput.value = current.nome; } }, "Usa il CV salvato"),
            el("button", { type: "button", class: "btn btn-danger btn-small", onclick: forgetSaved }, "Dimentica"))
        : el("p", { class: "hint" }, "Nessun CV salvato. Spunta «Ricorda questo CV in questo browser» quando inizi un colloquio: resta solo su questo computer, non nel repository."));
    }
  }

  async function forgetSaved() {
    if (!await app.confirm({ title: "Dimenticare il CV salvato?", text: "Il CV viene tolto dalla memoria di questo browser. Non si può annullare.", ok: "Dimentica" })) return;
    localStorage.removeItem(SAVED_CV);
    selectSource("salvato");
    app.toast("CV dimenticato.");
  }

  async function readFile(file) {
    clear(fileStatus).append(el("div", { class: "typing" }, el("span", { class: "spinner" }), `Leggo ${file.name}…`));
    const data = new FormData();
    data.append("file", file);
    try {
      const result = await api("/cv/estrai", { method: "POST", body: data });
      setCv(result.testo);
      clear(fileStatus).append(notice(result.troppoLungo ? "warn" : "ok",
        result.avviso || `Testo estratto da ${file.name}: ${result.caratteri} caratteri. Controllalo nell'anteprima.`));
    } catch (error) {
      clear(fileStatus).append(notice("bad", error.message));
    }
  }

  fileInput.addEventListener("change", () => fileInput.files[0] && readFile(fileInput.files[0]));
  for (const type of ["dragenter", "dragover"])
    dropzone.addEventListener(type, (e) => { e.preventDefault(); dropzone.classList.add("is-over"); });
  for (const type of ["dragleave", "drop"])
    dropzone.addEventListener(type, () => dropzone.classList.remove("is-over"));
  dropzone.addEventListener("drop", (e) => { e.preventDefault(); const file = e.dataTransfer.files[0]; if (file) readFile(file); });

  function setCv(text) {
    cvArea.value = text;
    redactedBox.hidden = true;
    refreshCounter();
    refreshSummary();
  }

  function refreshCounter() {
    const n = cvArea.value.trim().length;
    counter.textContent = `${n.toLocaleString("it-IT")} / ${info.maxCv.toLocaleString("it-IT")} caratteri`;
    counter.classList.toggle("over", n > info.maxCv);
    cvArea.setAttribute("aria-invalid", String(n > info.maxCv));
    clear(cvWarning);
    if (n > info.maxCv) cvWarning.append(el("p", { class: "field-error" }, `Il CV supera di ${(n - info.maxCv).toLocaleString("it-IT")} caratteri il massimo: accorcialo prima di iniziare.`));
  }

  async function showRedacted() {
    if (!redactedBox.hidden) { redactedBox.hidden = true; return; }
    const result = await api("/cv/oscurato", { method: "POST", body: { testo: cvArea.value } });
    redactedBox.textContent = result.testo || "(CV vuoto)";
    redactedBox.hidden = false;
  }

  function refreshExample() {
    const p = info.percorsi.find((x) => x.id === form.position);
    clear(exampleBox);
    if (form.mode !== "esempio" || !p) return;
    exampleBox.append(el("div", { class: "notice" }, icon("info"), el("div", {},
      el("strong", {}, `${p.esempio.nome}`), p.esempio.corso ? ` · ${p.esempio.corso}` : "",
      el("p", { class: "small pre-line" }, p.esempio.cv.length > 320 ? p.esempio.cv.slice(0, 320) + "…" : p.esempio.cv))));
  }

  function setMode(mode) {
    form.mode = mode;
    cvSection.hidden = mode !== "cv";
    if (mode === "cv" && !sourceBody.firstChild) selectSource(form.source);
    refreshExample();
    refreshSummary();
  }

  function refreshSummary() {
    const p = info.percorsi.find((x) => x.id === form.position);
    const who = form.mode === "esempio" ? `${p?.esempio.nome || "–"} (esempio)` : (nameInput.value.trim() || "Nome da inserire");
    clear(summary).append(
      el("div", {}, el("dt", {}, "Percorso"), el("dd", {}, p?.titolo || "–")),
      el("div", {}, el("dt", {}, "Candidato"), el("dd", {}, who)),
      el("div", {}, el("dt", {}, "Recruiter"), el("dd", {}, info.recruiter.nome)),
      el("div", {}, el("dt", {}, "Modalità"), el("dd", {}, [app.prefs.microfono ? "risposte a voce" : "risposte scritte", app.prefs.voce ? "voce attiva" : "senza voce"].join(" · "))));
  }

  nameInput.addEventListener("input", () => { nameError.hidden = true; nameInput.removeAttribute("aria-invalid"); refreshSummary(); });
  cvArea.addEventListener("input", refreshCounter);

  async function start(event) {
    event.preventDefault();
    clear(startError);
    const body = { positionId: form.position, mode: form.mode };
    if (form.mode === "cv") {
      body.name = nameInput.value.trim();
      body.cv = cvArea.value;
      if (!body.name) return fieldError("Scrivi il nome del candidato.");
      if (looksLikePath(body.name)) return fieldError("Sembra un percorso o un file, non un nome: scrivi solo il nome del candidato.");
      if (!body.cv.trim()) { startError.append(notice("bad", "Inserisci il testo del CV: incollalo o carica un file.")); cvArea.focus(); return; }
      if (body.cv.trim().length > info.maxCv) { startError.append(notice("bad", "Il CV è troppo lungo: accorcialo nell'anteprima.")); cvArea.focus(); return; }
    }
    startButton.disabled = true;
    startButton.replaceChildren(el("span", { class: "spinner" }), "La recruiter si prepara…");
    try {
      await api("/colloquio/avvia", { method: "POST", body });
      if (form.mode === "cv" && remember.checked)
        localStorage.setItem(SAVED_CV, JSON.stringify({ testo: body.cv, nome: body.name, data: new Date().toISOString() }));
      app.setInterviewActive(true);
      app.refreshStatus();
      app.go("colloquio");
    } catch (error) {
      if (/nome|percorso o un file/i.test(error.message)) fieldError(error.message);
      else startError.append(notice("bad", error.message));
      startButton.disabled = false;
      startButton.replaceChildren(icon("play"), "Inizia il colloquio");
    }
  }

  function fieldError(message) {
    nameError.textContent = message;
    nameError.hidden = false;
    nameInput.setAttribute("aria-invalid", "true");
    nameInput.focus();
  }

  if (saved) form.source = "salvato";
  setMode(form.mode);
  refreshCounter();
  refreshSummary();
}

/** Stessa regola di SessionSetup.LooksLikePath: il server la ricontrolla comunque. */
export function looksLikePath(name) {
  const value = name.trim().replace(/^["']+|["']+$/g, "");
  if (!value) return false;
  if (/[\\/]/.test(value)) return true;
  if (/\p{L}:/u.test(value)) return true;
  return /\.(txt|md|pdf)$/i.test(value);
}

function readSaved() {
  try { return JSON.parse(localStorage.getItem(SAVED_CV) || "null"); } catch { return null; }
}
