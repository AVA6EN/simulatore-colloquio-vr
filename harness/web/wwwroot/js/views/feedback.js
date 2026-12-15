// Feedback finale e trascrizione: usati dal colloquio e dalla cronologia.
import { el, clear, formatScore } from "../dom.js";

/**
 * feedback: FeedbackReport (camelCase dall'API o snake_case dai file in harness/runs).
 * Restituisce le sezioni: voto, grafico dei criteri (con vista tabella), dettaglio, punti di forza e da migliorare.
 */
export function renderFeedback(raw) {
  const f = normalize(raw);
  // File salvati da Unity o da versioni vecchie: a volte c'è solo il voto, senza criteri.
  if (!f.criteria.length)
    return el("section", { class: "card" }, el("div", { class: "score-hero" },
      el("div", { class: "score-num" }, formatScore(f.overallScore), el("small", {}, " / 5")),
      el("div", { class: "stack-s" },
        f.overallLabel ? el("p", { class: "score-label" }, f.overallLabel) : null,
        el("p", { class: "muted" }, f.summary || "Il file contiene solo il voto complessivo, senza il dettaglio dei criteri."))));
  return el("div", { class: "stack" },
    el("section", { class: "card", "aria-labelledby": "voto-titolo" },
      el("div", { class: "score-hero" },
        el("div", { class: "score-num", id: "voto-titolo" }, formatScore(f.overallScore), el("small", {}, " / 5")),
        el("div", { class: "stack-s" },
          el("p", { class: "score-label" }, f.overallLabel),
          el("p", { class: "muted" }, f.summary),
          el("p", { class: "hint" }, "Media pesata dei criteri, calcolata dalla harness con i pesi di config/evaluation.yaml.")))),
    el("section", { class: "card", "aria-labelledby": "criteri-titolo" },
      criteriaChart(f)),
    el("section", { class: "card", "aria-labelledby": "dettaglio-titolo" },
      el("div", { class: "card-head" }, el("h2", { id: "dettaglio-titolo" }, "Motivazioni per criterio")),
      el("div", { class: "criteria" }, f.criteria.map((c) => el("article", { class: "criterion" },
        el("div", { class: "criterion-head" }, el("h3", {}, c.name), el("span", { class: "pill pill-accent" }, `${c.score}/5 · peso ${Math.round(c.weight * 100)}%`)),
        el("p", {}, c.motivation),
        c.evidence.map((e) => el("blockquote", { class: "evidence" }, e.replace(/^["“”]+|["“”]+$/g, ""))),
        c.suggestion ? el("p", { class: "small" }, el("strong", {}, "Consiglio: "), c.suggestion) : null)))),
    el("div", { class: "two-col" },
      el("section", { class: "card stack-s" }, el("h2", {}, "Punti di forza"), list(f.strengths)),
      el("section", { class: "card stack-s" }, el("h2", {}, "Da migliorare"), list(f.improvements))));
}

function list(items) {
  return items.length ? el("ul", { class: "bullets" }, items.map((s) => el("li", {}, s))) : el("p", { class: "muted" }, "Nessuno indicato.");
}

/** Barre orizzontali, una sola serie (voto 1-5): valore in punta, riga tratteggiata della media pesata, tooltip e tabella. */
function criteriaChart(f) {
  const wrap = el("div", { class: "stack" });
  const chartView = el("div", { class: "chart", role: "group", "aria-label": "Voto per criterio, scala da 0 a 5" });
  const tableView = el("table", { class: "table", hidden: true },
    el("caption", { class: "visually-hidden" }, "Voto per criterio"),
    el("thead", {}, el("tr", {}, el("th", { scope: "col" }, "Criterio"), el("th", { scope: "col", class: "num" }, "Voto"), el("th", { scope: "col", class: "num" }, "Peso"))),
    el("tbody", {}, f.criteria.map((c) => el("tr", {},
      el("th", { scope: "row" }, c.name), el("td", { class: "num" }, `${c.score}/5`), el("td", { class: "num" }, `${Math.round(c.weight * 100)}%`)))));
  const toggle = el("button", { type: "button", class: "btn btn-ghost btn-small", "aria-pressed": "false" }, "Mostra come tabella");
  toggle.addEventListener("click", () => {
    const table = tableView.hidden;
    tableView.hidden = !table;
    chartView.hidden = table;
    toggle.setAttribute("aria-pressed", String(table));
    toggle.textContent = table ? "Mostra come grafico" : "Mostra come tabella";
  });

  const tooltip = el("div", { class: "tooltip", hidden: true, role: "tooltip", id: "chart-tip" });
  for (const c of f.criteria) {
    const bar = el("div", { class: "chart-bar" });
    bar.style.width = `${(c.score / 5) * 100}%`;
    const value = el("span", { class: "chart-value" }, `${c.score}`);
    value.style.left = `${(c.score / 5) * 100}%`;
    const ref = el("div", { class: "chart-ref" });
    ref.style.left = `${(f.overallScore / 5) * 100}%`;
    const hit = el("button", { type: "button", class: "chart-hit", "aria-label": `${c.name}: ${c.score} su 5, peso ${Math.round(c.weight * 100)}%`, "aria-describedby": "chart-tip" });
    const show = () => {
      tooltip.textContent = `${c.name}: ${c.score}/5 (peso ${Math.round(c.weight * 100)}%). ${c.motivation}`;
      tooltip.hidden = false;
      const box = hit.getBoundingClientRect(), host = chartView.getBoundingClientRect();
      tooltip.style.left = `${Math.max(0, box.left - host.left + (box.width * c.score) / 5 - 40)}px`;
      tooltip.style.top = `${box.bottom - host.top + 6}px`;
    };
    const hide = () => { tooltip.hidden = true; };
    hit.addEventListener("mouseenter", show);
    hit.addEventListener("focus", show);
    hit.addEventListener("mouseleave", hide);
    hit.addEventListener("blur", hide);
    chartView.append(el("div", { class: "chart-row" },
      el("div", { class: "chart-label" }, el("b", {}, c.name), el("span", {}, `peso ${Math.round(c.weight * 100)}%`)),
      el("div", { class: "chart-track" },
        el("div", { class: "chart-grid", "aria-hidden": "true" }, [1, 2, 3, 4, 5].map(() => el("span"))),
        bar, value, ref, hit)));
  }
  chartView.append(
    el("div", { class: "chart-axis", "aria-hidden": "true" }, el("span"),
      el("div", { class: "chart-axis-ticks" }, [0, 1, 2, 3, 4, 5].map((n) => el("span", {}, n)))),
    el("div", { class: "chart-axis" }, el("span"),
      el("p", { class: "chart-ref-label" }, `Linea tratteggiata: media pesata ${formatScore(f.overallScore)}`)),
    tooltip);

  wrap.append(el("div", { class: "card-head" }, el("h2", { id: "criteri-titolo" }, "Voto per criterio"), toggle), chartView, tableView);
  return wrap;
}

/** Accetta sia il JSON dell'API (camelCase) sia quello salvato dalla harness (snake_case). */
export function normalize(f) {
  const pick = (a, b) => (f[a] !== undefined ? f[a] : f[b]);
  return {
    overallScore: Number(pick("overallScore", "overall_score") ?? 0),
    overallLabel: pick("overallLabel", "overall_label") || "",
    summary: f.summary || "",
    criteria: (f.criteria || []).map((c) => ({
      id: c.id, name: c.name || c.id, score: Number(c.score ?? 0), weight: Number(c.weight ?? 0),
      motivation: c.motivation || "", evidence: c.evidence || [], suggestion: c.suggestion || "",
    })),
    strengths: f.strengths || [],
    improvements: f.improvements || [],
  };
}

/** Trascrizione semplice (cronologia): elenco di battute. */
export function renderTranscript(entries, names = {}) {
  if (!entries?.length) return el("p", { class: "muted" }, "Trascrizione vuota.");
  return el("div", { class: "conversation" }, entries.map((t) => {
    const recruiter = (t.speaker || t.chi) === "recruiter";
    return el("div", { class: `msg ${recruiter ? "msg-recruiter" : "msg-candidate"}` },
      el("div", { class: "msg-meta" }, recruiter ? names.recruiter || "Recruiter" : names.candidate || "Candidato", el("span", { class: "pill" }, t.phase || t.fase || "")),
      el("div", { class: "bubble" }, t.text ?? t.testo ?? ""));
  }));
}

export { clear };
