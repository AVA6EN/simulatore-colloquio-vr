// Anteprima del prompt: come il comando "prompt --phase", senza chiamare il modello.
import { api } from "../api.js";
import { el, clear, icon } from "../dom.js";

export async function mount(main) {
  const info = await api("/percorsi");
  if (main.isConnected === false) return;
  const position = el("select", { id: "percorso" }, info.percorsi.map((p) => el("option", { value: p.id }, p.titolo)));
  const phase = el("select", { id: "fase" }, info.fasi.map((f, i) => el("option", { value: f.id }, `${i + 1}. ${f.nome}`)));
  const meta = el("p", { class: "muted small", "aria-live": "polite" });
  const output = el("pre", { class: "code", tabindex: "0", "aria-label": "Prompt di sistema della recruiter" });
  const copy = el("button", { type: "button", class: "btn btn-secondary btn-small" }, "Copia");

  main.append(
    el("div", { class: "page-head" },
      el("div", {}, el("h1", {}, "Anteprima prompt"),
        el("p", {}, "Il prompt di sistema della recruiter per una fase, con il candidato di esempio del percorso e i dati già oscurati. Non chiama il modello."))),
    el("section", { class: "card stack" },
      el("div", { class: "form-grid" },
        el("div", { class: "field" }, el("label", { for: "percorso" }, "Percorso"), position),
        el("div", { class: "field" }, el("label", { for: "fase" }, "Fase"), phase)),
      el("div", { class: "row" }, el("div", { class: "grow" }, meta), copy),
      output));

  async function load() {
    const result = await api(`/prompt?percorso=${encodeURIComponent(position.value)}&fase=${encodeURIComponent(phase.value)}`);
    output.textContent = result.testo;
    clear(meta).append(`${result.percorso} · fase ${result.fase} · candidato di esempio ${result.candidato} · ${result.testo.length.toLocaleString("it-IT")} caratteri`);
  }
  copy.addEventListener("click", async () => {
    try { await navigator.clipboard.writeText(output.textContent); copy.replaceChildren(icon("check"), "Copiato"); }
    catch { copy.textContent = "Copia non riuscita"; }
    setTimeout(() => (copy.textContent = "Copia"), 1800);
  });
  position.addEventListener("change", load);
  phase.addEventListener("change", load);
  await load();
}
