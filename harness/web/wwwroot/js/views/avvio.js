// Pagina di avvio: posizione, nome e CV in PDF, poi "Avvia colloquio" lancia l'applicazione Unity.
// Il colloquio si svolge tutto in Unity; qui si vede solo se è in corso (GET /api/avvio/stato).
import { api, ApiError } from "../api.js";
import { el, icon, notice, clear } from "../dom.js";

const POLL_MS = 2000;
const timeFormat = new Intl.DateTimeFormat("it-IT", { hour: "2-digit", minute: "2-digit" });

let stopPolling = null;
let dropGuard = null;

export function unmount() {
  stopPolling?.();
  stopPolling = null;
  if (dropGuard) {
    window.removeEventListener("dragover", dropGuard);
    window.removeEventListener("drop", dropGuard);
    dropGuard = null;
  }
}

export async function mount(main, app) {
  let [info, state] = await Promise.all([api("/percorsi"), api("/avvio/stato")]);
  if (app.isStale(main)) return;

  const form = { position: info.percorsi[0]?.id || "", file: null, fileOk: false, sending: false };
  const maxBytes = state.maxMegabyte * 1024 * 1024;

  // File trascinati fuori dalla zona: il browser non deve aprire il PDF al posto della pagina.
  dropGuard = (event) => { if (!event.target.closest?.(".dropzone")) event.preventDefault(); };
  window.addEventListener("dragover", dropGuard);
  window.addEventListener("drop", dropGuard);

  // ---- Intestazione
  main.append(el("header", { class: "launch-head" },
    el("div", { class: "brand-mark", "aria-hidden": "true" }, "HC"),
    el("div", {},
      el("h1", {}, "Simulatore di colloquio"),
      el("p", { class: "muted" }, `Inserisci i dati del candidato e avvia: il colloquio con ${info.recruiter.nome} si svolge nella stanza virtuale, in Unity.`))));

  const body = el("div", { class: "launch-body" });
  main.append(body);

  // ---- Campi
  const nameInput = el("input", {
    type: "text", id: "nome", name: "nome", autocomplete: "given-name", maxlength: String(state.maxNome),
    "aria-describedby": "nome-hint nome-errore", required: true, spellcheck: "false",
  });
  const nameError = el("p", { class: "field-error", id: "nome-errore", hidden: true });

  const positionError = el("p", { class: "field-error", id: "percorso-errore", hidden: true });
  const positionCards = info.percorsi.map((p) => el("label", { class: "choice" },
    el("input", {
      type: "radio", name: "percorso", value: p.id, checked: p.id === form.position,
      onchange: () => { form.position = p.id; setError(positionError, null); refresh(); },
    }),
    el("span", { class: "choice-title" }, p.titolo),
    el("span", { class: "choice-sub" }, p.azienda)));

  const fileInput = el("input", { type: "file", accept: ".pdf,application/pdf", class: "visually-hidden", tabindex: "-1", "aria-hidden": "true" });
  const pickButton = el("button", { type: "button", class: "btn btn-secondary btn-small", "aria-describedby": "cv-hint cv-errore" }, icon("upload"), "Scegli il PDF");
  const fileBox = el("div", { class: "file-chosen", hidden: true });
  const cvError = el("p", { class: "field-error", id: "cv-errore", hidden: true });
  const dropzone = el("div", { class: "dropzone launch-drop" },
    el("p", { id: "cv-hint" }, el("strong", {}, "Trascina qui il CV"), ` oppure sceglilo dal computer. Solo PDF con testo, al massimo ${state.maxMegabyte} MB.`),
    pickButton,
    fileInput);

  const unityBox = el("div", {});
  const startError = el("div", { "aria-live": "assertive" });
  const missing = el("p", { class: "hint", id: "avvio-mancano", "aria-live": "polite" });
  const startButton = el("button", { type: "submit", class: "btn btn-primary btn-launch", "aria-describedby": "avvio-mancano" }, icon("play"), "Avvia colloquio");

  const formNode = el("form", { class: "card launch-form stack", novalidate: true, onsubmit: start, "aria-label": "Dati del candidato" },
    el("fieldset", { class: "stack-s", "aria-describedby": "percorso-errore" },
      el("legend", { class: "label" }, "Posizione"),
      el("div", { class: "choice-grid" }, positionCards),
      positionError),
    el("div", { class: "field" },
      el("label", { for: "nome" }, "Nome del candidato"),
      nameInput,
      el("p", { class: "hint", id: "nome-hint" }, "Solo il nome: la recruiter lo usa durante il colloquio."),
      nameError),
    el("div", { class: "field" },
      el("span", { class: "label", id: "cv-label" }, "Curriculum (PDF)"),
      dropzone,
      fileBox,
      cvError),
    el("div", { class: "launch-actions" }, startError, startButton, missing));

  const running = el("section", { class: "card launch-running", "aria-labelledby": "in-corso-titolo", hidden: true });
  const endedNotice = el("div", { "aria-live": "polite" });

  body.append(endedNotice, formNode, running, unityBox);

  // ---- Comportamento
  nameInput.addEventListener("input", () => { setError(nameError, null, nameInput); refresh(); });
  nameInput.addEventListener("blur", () => { if (nameInput.value.trim()) setError(nameError, nameProblem(nameInput.value), nameInput); });
  pickButton.addEventListener("click", () => fileInput.click());
  fileInput.addEventListener("change", () => { if (fileInput.files[0]) chooseFile(fileInput.files[0]); fileInput.value = ""; });
  dropzone.addEventListener("dragover", (e) => { e.preventDefault(); dropzone.classList.add("is-over"); });
  dropzone.addEventListener("dragleave", () => dropzone.classList.remove("is-over"));
  dropzone.addEventListener("drop", (e) => {
    e.preventDefault();
    dropzone.classList.remove("is-over");
    const files = [...(e.dataTransfer?.files || [])];
    if (files.length > 1) return setError(cvError, "Trascina un solo file: il CV in PDF.");
    if (files[0]) chooseFile(files[0]);
  });

  function nameProblem(value) {
    const name = value.trim();
    if (!name) return "Scrivi il nome del candidato.";
    if (name.length > state.maxNome) return `Il nome può avere al massimo ${state.maxNome} caratteri.`;
    if (/[\\/]|[A-Za-z]:|\.(txt|md|pdf)$/i.test(name)) return "Sembra un percorso o un file, non un nome: scrivi solo il nome del candidato.";
    return null;
  }

  async function chooseFile(file) {
    form.file = file;
    form.fileOk = false;
    setError(cvError, null);
    const problem = await fileProblem(file);
    if (form.file !== file) return; // nel frattempo ne è stato scelto un altro
    form.fileOk = !problem;
    showFile(file, problem);
    if (problem) setError(cvError, problem);
    refresh();
  }

  async function fileProblem(file) {
    if (!/\.pdf$/i.test(file.name)) return "Il CV deve essere un file PDF (.pdf).";
    if (file.size === 0) return "Il file è vuoto.";
    if (file.size > maxBytes) return `Il PDF supera ${state.maxMegabyte} MB: esporta un CV più leggero (senza immagini grandi).`;
    try {
      const head = new TextDecoder("latin1").decode(await file.slice(0, 1024).arrayBuffer());
      if (!head.includes("%PDF-")) return "Il file ha l'estensione .pdf ma non è un PDF vero.";
    } catch {
      return "Non riesco a leggere il file: riprova a sceglierlo.";
    }
    return null;
  }

  function showFile(file, problem) {
    clear(fileBox);
    fileBox.hidden = false;
    fileBox.classList.toggle("is-bad", !!problem);
    fileBox.append(
      icon(problem ? "warn" : "check"),
      el("div", { class: "file-chosen-text" },
        el("span", { class: "file-name" }, file.name),
        el("span", { class: "hint" }, formatSize(file.size))),
      el("button", { type: "button", class: "btn btn-ghost btn-small", onclick: removeFile, "aria-label": `Togli ${file.name}` }, "Togli"));
  }

  function removeFile() {
    form.file = null;
    form.fileOk = false;
    fileBox.hidden = true;
    clear(fileBox);
    setError(cvError, null);
    refresh();
    pickButton.focus();
  }

  function missingItems() {
    const list = [];
    if (!form.position) list.push("la posizione");
    if (nameProblem(nameInput.value)) list.push("il nome");
    if (!form.file) list.push("il CV in PDF");
    else if (!form.fileOk) list.push("un CV in PDF valido");
    if (!state.unity.pronto) list.push("il percorso dell'applicazione Unity");
    return list;
  }

  function refresh() {
    const list = missingItems();
    startButton.disabled = form.sending || list.length > 0;
    missing.textContent = form.sending ? "Avvio in corso…" : list.length ? `Per avviare ${list.length > 1 ? "mancano" : "manca"} ${joinItalian(list)}.` : state.demo
      ? "Modalità demo: Unity non viene aperto, il colloquio simulato dura pochi secondi."
      : "Si aprirà l'applicazione Unity con questi dati.";
  }

  async function start(event) {
    event.preventDefault();
    if (startButton.disabled) return;
    clear(startError);
    const data = new FormData();
    data.append("percorso", form.position);
    data.append("nome", nameInput.value.trim());
    data.append("cv", form.file, form.file.name);
    form.sending = true;
    startButton.replaceChildren(el("span", { class: "spinner", "aria-hidden": "true" }), "Avvio…");
    refresh();
    try {
      state = await api("/avvio", { method: "POST", body: data });
      if (app.isStale(main)) return;
      showRunning(true);
    } catch (error) {
      if (app.isStale(main)) return;
      showStartError(error);
    } finally {
      form.sending = false;
      startButton.replaceChildren(icon("play"), "Avvia colloquio");
      refresh();
    }
  }

  function showStartError(error) {
    const field = error instanceof ApiError ? error.body?.campo : null;
    if (error instanceof ApiError && error.status === 409 && !field) return poll(true); // già in corso: mostra lo stato
    if (field === "nome") return setError(nameError, error.message, nameInput, true);
    if (field === "percorso") return setError(positionError, error.message, null, true, formNode.querySelector('input[name="percorso"]'));
    if (field === "cv") {
      form.fileOk = false;
      if (form.file) showFile(form.file, error.message);
      return setError(cvError, error.message, null, true, pickButton);
    }
    if (field === "unity") {
      startError.append(notice("bad", error.message));
      return loadState().then(() => unityBox.querySelector("input")?.focus());
    }
    startError.append(notice("bad", error.message));
  }

  function showRunning(focus) {
    formNode.hidden = true;
    unityBox.hidden = true;
    clear(endedNotice);
    running.hidden = false;
    const started = state.avviatoAlle ? timeFormat.format(new Date(state.avviatoAlle)) : "";
    const heading = el("h2", { id: "in-corso-titolo", tabindex: "-1" }, state.demo ? "Colloquio simulato in corso…" : "Colloquio in corso in Unity…");
    running.replaceChildren(
      el("div", { class: "launch-live" }, el("span", { class: "live-dot", "aria-hidden": "true" }), heading),
      el("dl", { class: "summary-list launch-summary" },
        el("div", {}, el("dt", {}, "Candidato"), el("dd", {}, state.candidato || "")),
        el("div", {}, el("dt", {}, "Posizione"), el("dd", {}, state.percorso || "")),
        el("div", {}, el("dt", {}, "Avviato alle"), el("dd", {}, started))),
      el("p", { class: "muted" }, state.demo
        ? "Modalità demo: nessuna applicazione è stata aperta. Fra pochi secondi la pagina torna al modulo."
        : "Prosegui nella finestra di Unity. Quando chiudi l'applicazione, questa pagina torna al modulo per il prossimo candidato."));
    if (focus) heading.focus();
    startPolling();
  }

  function showForm(ended) {
    running.hidden = true;
    formNode.hidden = false;
    unityBox.hidden = false;
    if (ended) {
      nameInput.value = "";
      removeFile();
      endedNotice.replaceChildren(notice("ok", el("strong", {}, "Colloquio terminato. "), "Puoi avviarne un altro con un nuovo candidato."));
      nameInput.focus();
    }
    renderUnity();
    refresh();
  }

  function startPolling() {
    stopPolling?.();
    let timer = null;
    let stopped = false;
    const tick = async () => {
      if (stopped) return;
      await poll(false);
      if (!stopped && state.inCorso) timer = setTimeout(tick, POLL_MS);
    };
    stopPolling = () => { stopped = true; clearTimeout(timer); };
    timer = setTimeout(tick, POLL_MS);
  }

  async function poll(focus) {
    const wasRunning = !running.hidden;
    try {
      state = await api("/avvio/stato");
    } catch (error) {
      if (app.isStale(main)) return;
      clear(endedNotice).append(notice("warn", error.message));
      return;
    }
    if (app.isStale(main)) return;
    if (state.inCorso) {
      if (!wasRunning) showRunning(focus);
      else clear(endedNotice);
    } else if (wasRunning) showForm(true);
  }

  async function loadState() {
    state = await api("/avvio/stato");
    if (app.isStale(main)) return;
    renderUnity();
    refresh();
  }

  // ---- Applicazione Unity: percorso dell'eseguibile (solo su questo computer)
  function renderUnity() {
    const unity = state.unity;
    const pathInput = el("input", {
      type: "text", id: "unity-exe", name: "unity-exe", spellcheck: "false", autocomplete: "off", value: unity.origine === "impostazioni" ? unity.percorso || "" : "",
      placeholder: "C:\\Colloquio\\Colloquio.exe", "aria-describedby": "unity-hint unity-errore", class: "mono",
    });
    const pathError = el("p", { class: "field-error", id: "unity-errore", hidden: true });
    const save = el("button", { type: "submit", class: "btn btn-secondary btn-small" }, "Salva percorso");
    const fromVariable = unity.origine === "variabile";

    const statusLine = !unity.richiesto
      ? el("p", { class: "hint" }, "Modalità demo: Unity non viene avviato, il percorso serve solo per l'uso normale.")
      : unity.pronto
        ? el("p", { class: "unity-ok" }, icon("check"), el("span", {}, "Pronta: ", el("span", { class: "mono path" }, unity.percorso)))
        : null;

    const details = el("details", { class: "card unity-card", open: unity.richiesto && !unity.pronto },
      el("summary", {}, el("span", { class: "label" }, "Applicazione Unity"),
        unity.richiesto ? el("span", { class: `pill ${unity.pronto ? "pill-ok" : "pill-warn"}` }, unity.pronto ? "pronta" : "da impostare") : el("span", { class: "pill" }, "demo")),
      el("form", { class: "stack-s unity-form", novalidate: true, onsubmit: saveExe },
        statusLine,
        fromVariable
          ? notice("info", "Il percorso arriva dalla variabile d'ambiente HARNESS_UNITY_EXE, che ha la precedenza su quello salvato qui.")
          : null,
        el("label", { for: "unity-exe" }, "Percorso dell'eseguibile della build per PC"),
        el("div", { class: "unity-row" }, pathInput, save),
        el("p", { class: "hint", id: "unity-hint" }, "Percorso completo del file .exe. Viene salvato solo su questo computer, in harness/config/settings.local.yaml."),
        pathError));

    const problem = unity.richiesto && !unity.pronto
      ? notice("warn", el("strong", {}, "Applicazione Unity non pronta. "), unity.problema, " Indica il percorso qui sotto.")
      : null;
    unityBox.replaceChildren(...[problem, details].filter(Boolean));

    async function saveExe(event) {
      event.preventDefault();
      setError(pathError, null, pathInput);
      save.disabled = true;
      try {
        state = await api("/avvio/unity", { method: "PUT", body: { percorso: pathInput.value } });
        if (app.isStale(main)) return;
        renderUnity();
        refresh();
        app.toast(state.unity.percorso ? "Percorso dell'applicazione Unity salvato." : "Percorso dell'applicazione Unity tolto.");
        unityBox.querySelector("summary")?.focus();
      } catch (error) {
        if (app.isStale(main)) return;
        setError(pathError, error.message, pathInput, true);
        save.disabled = false;
      }
    }
  }

  renderUnity();
  refresh();
  if (state.inCorso) showRunning(false);
}

function setError(node, message, input = null, focus = false, focusTarget = null) {
  node.textContent = message || "";
  node.hidden = !message;
  if (input) input.setAttribute("aria-invalid", message ? "true" : "false");
  if (message && focus) (focusTarget || input || node).focus?.();
}

function formatSize(bytes) {
  if (bytes < 1024) return `${bytes} byte`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024).toLocaleString("it-IT")} kB`;
  return `${(bytes / (1024 * 1024)).toLocaleString("it-IT", { maximumFractionDigits: 1 })} MB`;
}

function joinItalian(items) {
  return items.length < 2 ? items.join("") : `${items.slice(0, -1).join(", ")} e ${items.at(-1)}`;
}
