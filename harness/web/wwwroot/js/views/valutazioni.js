// Valutazioni (eval): casi in harness/evals/cases o matrice dei percorsi, avanzamento e risultati.
import { api } from "../api.js";
import { el, clear, icon, notice, formatScore, plural } from "../dom.js";

let poll = null;
export function unmount() { clearInterval(poll); poll = null; }

export async function mount(main, app) {
  let matrix = false;
  let info = await api("/eval/casi");
  let state = await api("/eval/stato");
  if (app.isStale(main)) return;

  const casesBox = el("div");
  const runBox = el("div", { "aria-live": "polite" });
  const caseSelect = el("select", { id: "caso" });
  const modeTabs = [["casi", "Casi di test"], ["matrice", "Matrice dei percorsi"]].map(([id, label]) => el("button", {
    type: "button", class: "tab", "aria-pressed": String(id === "casi"), dataset: { id },
    onclick: async () => {
      matrix = id === "matrice";
      modeTabs.forEach((t) => t.setAttribute("aria-pressed", String(t.dataset.id === id)));
      info = await api("/eval/casi" + (matrix ? "?matrice=true" : ""));
      renderCases();
    },
  }, label));
  const startButton = el("button", { type: "button", class: "btn btn-primary", onclick: start }, icon("play"), "Avvia la tornata");

  main.append(
    el("div", { class: "page-head" },
      el("div", {}, el("h1", {}, "Valutazioni"),
        el("p", {}, "Colloqui di controllo automatici: verificano fasi, regole e feedback. Usano il modello vero (in demo quello finto)."))),
    el("div", { class: "split" },
      el("section", { class: "card stack", "aria-labelledby": "casi-titolo" },
        el("div", { class: "card-head" }, el("h2", { id: "casi-titolo" }, "Cosa provare"),
          el("div", { class: "tabs", role: "group", "aria-label": "Tipo di tornata" }, modeTabs)),
        casesBox,
        el("div", { class: "field" }, el("label", { for: "caso" }, "Casi da eseguire"), caseSelect),
        el("div", { id: "costo" }),
        el("div", { class: "row" }, startButton)),
      runBox));

  renderCases();
  renderRun();
  if (state.inCorso) watch();

  function renderCases() {
    clear(casesBox);
    clear(caseSelect).append(el("option", { value: "" }, `Tutti (${info.casi.length})`), info.casi.map((c) => el("option", { value: c.id }, c.id)));
    if (!info.casi.length) { casesBox.append(el("p", { class: "muted" }, "Nessun caso in harness/evals/cases.")); return; }
    casesBox.append(el("div", { class: "table-wrap" }, el("table", { class: "table" },
      el("thead", {}, el("tr", {}, el("th", { scope: "col" }, "Caso"), el("th", { scope: "col", class: "nowrap" }, "Candidato"))),
      el("tbody", {}, info.casi.map((c) => el("tr", {},
        el("td", {}, el("strong", {}, c.id), el("p", { class: "small muted" }, c.descrizione)),
        el("td", { class: "small nowrap" }, c.candidato)))))));
    caseSelect.onchange = renderCost;
    renderCost();
  }

  function selectedCount() { return caseSelect.value ? 1 : info.casi.length; }

  function renderCost() {
    const n = selectedCount();
    clear(document.getElementById("costo")).append(app.status?.demo
      ? notice("info", "In modalità demo la tornata usa il modello finto: nessuna richiesta a Gemini.")
      : notice("warn", el("strong", {}, `Circa ${(n * info.richiestePerCaso).toLocaleString("it-IT")} richieste Gemini `),
          `(${plural(n, "caso", "casi")} × ~${info.richiestePerCaso}). Sul piano gratuito i limiti giornalieri possono esaurirsi a metà tornata.`));
  }

  async function start() {
    const n = selectedCount();
    if (!app.status?.demo && !await app.confirm({
      title: "Avviare la tornata?",
      text: `Consuma circa ${n * info.richiestePerCaso} richieste Gemini (${plural(n, "caso", "casi")}) e può durare diversi minuti.`,
      ok: "Avvia",
    })) return;
    try {
      state = await api("/eval/avvia", { method: "POST", body: { caso: caseSelect.value || null, matrice: matrix } });
      renderRun();
      watch();
    } catch (error) {
      app.toast(error.message, { kind: "bad" });
    }
  }

  function watch() {
    clearInterval(poll);
    poll = setInterval(async () => {
      if (app.isStale(main)) { clearInterval(poll); return; }
      try { state = await api("/eval/stato"); } catch { return; }
      if (app.isStale(main)) return;
      renderRun();
      if (!state.inCorso) { clearInterval(poll); app.refreshStatus(); }
    }, 1200);
  }

  function renderRun() {
    clear(runBox);
    startButton.disabled = !!state.inCorso;
    if (!state.attiva) {
      runBox.append(el("section", { class: "card empty" }, el("h3", {}, "Nessuna tornata in questa sessione"),
        el("p", {}, "Le tornate precedenti sono nella cronologia, con il report in Markdown."),
        el("a", { class: "btn btn-secondary", href: "#/cronologia" }, "Apri la cronologia")));
      return;
    }
    const fill = el("div", { class: "progress-fill" });
    fill.style.transform = `scaleX(${state.totale ? state.fatti / state.totale : 0})`;
    const passed = state.risultati.filter((r) => r.superato).length;
    runBox.append(el("section", { class: "card stack", "aria-labelledby": "tornata-titolo" },
      el("div", { class: "card-head" },
        el("h2", { id: "tornata-titolo" }, state.inCorso ? "Tornata in corso" : state.annullata ? "Tornata annullata" : "Tornata conclusa"),
        state.inCorso ? el("button", { type: "button", class: "btn btn-danger btn-small", onclick: async () => { state = await api("/eval/annulla", { method: "POST" }); renderRun(); } }, "Annulla") : null),
      el("div", { class: "progress", role: "progressbar", "aria-valuemin": "0", "aria-valuemax": String(state.totale), "aria-valuenow": String(state.fatti), "aria-label": "Avanzamento" }, fill),
      el("p", { class: "small" }, `${state.fatti} di ${plural(state.totale, "caso", "casi")}`, state.corrente ? ` · in corso: ${state.corrente}` : "", !state.inCorso ? ` · ${passed} ${passed === 1 ? "superato" : "superati"}` : ""),
      state.errore ? notice("bad", state.errore) : null,
      state.report ? el("div", { class: "row" }, el("a", { class: "btn btn-secondary btn-small", href: `/api/cronologia/file/${encodeURIComponent(state.report)}`, download: state.report }, icon("download"), "Scarica il report (.md)")) : null,
      state.risultati.length ? el("div", { class: "stack-s" }, state.risultati.map((r) => el("details", {},
        el("summary", {}, el("span", { class: `pill ${r.superato ? "pill-ok" : "pill-bad"}` }, r.superato ? "Superato" : "Non superato"), ` ${r.id} · ${r.checkSuperati}/${r.checkTotali} check · voto ${formatScore(r.voto)}`),
        r.errore ? el("p", { class: "field-error" }, r.errore) : null,
        el("ul", { class: "bullets small" }, r.check.map((c) => el("li", {}, `${c.superato ? "✔" : "✘"} ${c.nome} — ${c.dettaglio}`)))))) : null));
  }
}
