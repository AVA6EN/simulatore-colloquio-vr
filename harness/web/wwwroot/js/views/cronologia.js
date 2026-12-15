// Cronologia: i file in harness/runs (colloqui, feedback, eval, trascrizioni di Unity).
import { api } from "../api.js";
import { el, clear, icon, notice, formatDate, formatScore } from "../dom.js";
import { renderFeedback, renderTranscript } from "./feedback.js";

const TYPES = { colloquio: "Colloquio", eval: "Valutazione", unity: "Unity" };
const STATES = { valutato: ["Valutato", "pill-ok"], concluso: ["Senza feedback", "pill-warn"], in_corso: ["Interrotto", "pill-warn"], annullato: ["Annullato", ""] };

export async function mount(main, app) {
  let entries = await api("/cronologia");
  if (app.isStale(main)) return;
  let filter = "tutti";
  let selected = null;
  // Fuori dalla demo i colloqui di prova sono nascosti di default, per non confonderli con quelli veri.
  let hideDemo = !app.status?.demo;
  const demoSwitch = el("input", { type: "checkbox", checked: hideDemo, onchange: (e) => { hideDemo = e.target.checked; renderList(); } });

  const filters = ["tutti", "colloquio", "eval", "unity"].map((id) => el("button", {
    type: "button", class: "tab", "aria-pressed": String(id === filter), dataset: { id },
    onclick: () => { filter = id; filters.forEach((b) => b.setAttribute("aria-pressed", String(b.dataset.id === id))); renderList(); },
  }, id === "tutti" ? "Tutti" : TYPES[id]));
  const listBox = el("div");
  const detailBox = el("div", { "aria-live": "polite" });

  main.append(
    el("div", { class: "page-head" },
      el("div", {}, el("h1", { tabindex: "-1" }, "Cronologia"), el("p", {}, "Colloqui, feedback e valutazioni salvati in harness/runs, dal più recente."))),
    el("div", { class: "toolbar" }, el("div", { class: "tabs", role: "group", "aria-label": "Filtra per tipo" }, filters),
      el("label", { class: "switch" }, demoSwitch, "Nascondi demo")),
    el("div", { class: "split" }, el("section", { class: "card", "aria-label": "Elenco" }, listBox), detailBox));
  renderList();

  function renderList() {
    clear(listBox);
    const shown = entries.filter((e) => (filter === "tutti" || e.tipo === filter) && !(hideDemo && e.demo));
    const hidden = entries.filter((e) => (filter === "tutti" || e.tipo === filter) && hideDemo && e.demo).length;
    if (!shown.length) {
      listBox.append(el("div", { class: "empty" }, el("h3", {}, "Nessun file in cronologia"),
        el("p", {}, hidden ? `${hidden === 1 ? "Una voce di prova nascosta" : `${hidden} voci di prova nascoste`}: togli «Nascondi demo» per vederle.`
          : filter === "tutti" ? "I colloqui e le valutazioni compaiono qui appena vengono salvati." : "Nessun elemento di questo tipo."),
        el("a", { class: "btn btn-secondary", href: "#/nuovo" }, "Nuovo colloquio")));
      return;
    }
    listBox.append(el("div", { class: "table-wrap" }, el("table", { class: "table" },
      el("caption", { class: "visually-hidden" }, "Cronologia dei file"),
      el("thead", {}, el("tr", {},
        el("th", { scope: "col" }, "Data"), el("th", { scope: "col" }, "Tipo"), el("th", { scope: "col" }, "Dettaglio"), el("th", { scope: "col", class: "num" }, "Voto"))),
      // Tutta la riga si apre con il clic; con la tastiera si usa il pulsante della data (alto 32 px).
      el("tbody", {}, shown.map((e) => el("tr", { class: `is-clickable${selected === e.id ? " is-selected" : ""}`, onclick: (ev) => { if (!ev.target.closest("button")) open(e.id); } },
        el("td", { class: "nowrap" }, el("button", { type: "button", class: "row-button", onclick: () => open(e.id), "aria-label": `Apri ${TYPES[e.tipo] || e.tipo} del ${formatDate(e.data)}` }, formatDate(e.data))),
        el("td", { class: "nowrap" }, TYPES[e.tipo] || e.tipo, e.demo ? el("span", { class: "pill pill-warn demo-pill" }, "Demo") : null),
        el("td", {}, describe(e)),
        el("td", { class: "num" }, e.voto !== null && e.voto !== undefined ? formatScore(e.voto) : "–")))))));
  }

  function describe(e) {
    if (e.tipo === "eval") return e.esito || "Report";
    if (e.tipo === "unity") return e.id;
    const [label, cls] = STATES[e.stato] || [e.stato || "", ""];
    return el("span", {}, [e.candidato, e.percorso].filter(Boolean).join(" · ") || "Colloquio", " ", label ? el("span", { class: `pill ${cls}` }, label) : null);
  }

  async function open(id) {
    selected = id;
    renderList();
    clear(detailBox).append(el("div", { class: "card typing" }, el("span", { class: "spinner" }), "Apro…"));
    try {
      const detail = await api("/cronologia/" + encodeURIComponent(id));
      clear(detailBox).append(renderDetail(detail));
      detailBox.querySelector("h2")?.focus();
    } catch (error) {
      clear(detailBox).append(el("div", { class: "card" }, notice("bad", error.message)));
    }
  }

  function renderDetail(d) {
    const data = d.dati;
    const head = el("div", { class: "card stack" },
      el("div", { class: "card-head" },
        el("h2", { tabindex: "-1" }, `${TYPES[d.tipo] || d.tipo} del ${formatDate(d.data)}`, demoOf(d) ? el("span", { class: "pill pill-warn demo-pill" }, "Demo") : null),
        el("button", { type: "button", class: "btn btn-danger btn-small", onclick: () => remove(d) }, icon("trash"), "Elimina")),
      el("div", { class: "row" }, d.file.map((name) => el("a", { class: "btn btn-secondary btn-small", href: `/api/cronologia/file/${encodeURIComponent(name)}`, download: name }, icon("download"), name))));
    const parts = [head];

    if (d.tipo === "eval" && Array.isArray(data)) {
      parts.push(el("section", { class: "card" }, el("h2", {}, "Casi"),
        el("table", { class: "table table-wrap" },
          el("thead", {}, el("tr", {}, el("th", { scope: "col" }, "Caso"), el("th", { scope: "col" }, "Esito"), el("th", { scope: "col", class: "num" }, "Check"), el("th", { scope: "col", class: "num" }, "Voto"))),
          el("tbody", {}, data.map((r) => el("tr", {},
            el("td", {}, r.id, r.error ? el("p", { class: "field-error" }, r.error) : null),
            el("td", {}, el("span", { class: `pill ${r.passed ? "pill-ok" : "pill-bad"}` }, r.passed ? "Superato" : "Non superato")),
            el("td", { class: "num" }, `${(r.checks || []).filter((c) => c.Passed ?? c.passed).length}/${(r.checks || []).length}`),
            el("td", { class: "num" }, r.feedback ? formatScore(r.feedback.overall_score) : "–")))))));
    } else if (data) {
      if (data.feedback) parts.push(renderFeedback(data.feedback));
      parts.push(el("section", { class: "card" }, el("h2", {}, "Trascrizione"),
        renderTranscript(data.transcript || [], { candidate: data.setup?.student })));
    } else if (d.markdown) {
      parts.push(el("section", { class: "card" }, el("h2", {}, "Report"), el("pre", { class: "code" }, d.markdown)));
    }
    return el("div", { class: "stack" }, parts);
  }

  async function remove(d) {
    const ok = await app.confirm({
      title: "Eliminare questi file?",
      text: `Vengono cancellati da harness/runs: ${d.file.join(", ")}. Non si può annullare.`,
      ok: "Elimina definitivamente",
    });
    if (!ok) return;
    try {
      await api(`/cronologia/${encodeURIComponent(d.id)}?conferma=${encodeURIComponent(d.id)}`, { method: "DELETE" });
      app.toast("File eliminati.");
      entries = await api("/cronologia");
      selected = null;
      clear(detailBox);
      renderList();
      // Il dettaglio cancellato sparisce: il fuoco va alla prima voce rimasta (o al titolo della pagina).
      (listBox.querySelector(".row-button") || main.querySelector("h1"))?.focus();
    } catch (error) {
      app.toast(error.message, { kind: "bad" });
    }
  }
}

/** Il dettaglio viene da un colloquio o da una tornata fatti in modalità demo. */
function demoOf(d) {
  if (Array.isArray(d.dati)) return d.dati.some((r) => r.demo === true);
  return d.dati?.demo === true;
}
