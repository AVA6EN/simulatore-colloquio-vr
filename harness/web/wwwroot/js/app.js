// Guscio della dashboard: navigazione per hash, stato generale, avvisi, conferme.
// Senza --strumenti c'è solo la pagina di avvio di Unity; le altre viste si caricano solo con il flag
// (il server, senza flag, non le serve nemmeno).
import { api } from "./api.js";
import { el, clear, icon } from "./dom.js";
import * as avvio from "./views/avvio.js";

const LAUNCH = { id: "avvio", label: "Avvio in Unity", icon: "play", view: avvio, group: "Avvio" };
const TOOL_ROUTES = [
  { id: "nuovo", label: "Nuovo colloquio", icon: "nuovo", load: () => import("./views/nuovo.js"), group: "Colloquio in chat" },
  { id: "colloquio", label: "Colloquio in corso", icon: "colloquio", load: () => import("./views/colloquio.js") },
  { id: "cronologia", label: "Cronologia", icon: "cronologia", load: () => import("./views/cronologia.js"), group: "Risultati" },
  { id: "valutazioni", label: "Valutazioni", icon: "eval", load: () => import("./views/valutazioni.js") },
  { id: "prompt", label: "Anteprima prompt", icon: "prompt", load: () => import("./views/prompt.js"), group: "Strumenti" },
  { id: "voce", label: "Voce e quote", icon: "voce", load: () => import("./views/voce.js") },
  { id: "impostazioni", label: "Impostazioni", icon: "impostazioni", load: () => import("./views/impostazioni.js") },
];
let ROUTES = [LAUNCH];
let tools = false;

export const app = {
  status: null,
  interviewActive: false,
  prefs: loadPrefs(),
  go(route) { location.hash = "#/" + route; },
  /** True se il nodo non è più nella pagina (l'utente ha cambiato pagina mentre caricava). */
  isStale(node) { return !node.isConnected; },
  toast,
  confirm: confirmDialog,
  refreshStatus,
  setInterviewActive(active) {
    app.interviewActive = active;
    document.querySelector('[data-route="colloquio"] .dot')?.toggleAttribute("hidden", !active);
  },
  savePrefs() { localStorage.setItem("harness.prefs", JSON.stringify(app.prefs)); },
};

function loadPrefs() {
  try { return { voce: true, microfono: true, ...JSON.parse(localStorage.getItem("harness.prefs") || "{}") }; }
  catch { return { voce: true, microfono: true }; }
}

let current = null;
let navigation = 0;

function buildNav() {
  const list = document.getElementById("nav-list");
  for (const route of ROUTES) {
    if (route.group) list.append(el("li", { class: "nav-group", "aria-hidden": "true" }, route.group));
    list.append(el("li", {},
      el("a", { class: "nav-link", href: "#/" + route.id, dataset: { route: route.id }, title: route.label },
        icon(route.icon), el("span", { class: "nav-label" }, route.label),
        route.id === "colloquio" ? el("span", { class: "dot", hidden: true, "aria-label": "in corso" }) : null)));
  }
}

async function render() {
  const id = (location.hash.match(/^#\/([a-z]+)/) || [])[1] || "avvio";
  const route = ROUTES.find((r) => r.id === id) || ROUTES[0];
  for (const link of document.querySelectorAll(".nav-link")) link.removeAttribute("aria-current");
  document.querySelector(`.nav-link[data-route="${route.id}"]`)?.setAttribute("aria-current", "page");

  current?.view.unmount?.();
  current = route;
  // Ogni pagina monta in un suo contenitore: se si cambia pagina prima che finisca di caricare,
  // il contenitore vecchio è già staccato e quello che la pagina aggiunge dopo non si vede.
  const token = ++navigation;
  const main = clear(document.getElementById("contenuto"));
  const page = el("div", { class: "page" });
  main.append(page);
  document.title = tools ? `${route.label} — Harness colloqui` : "Simulatore di colloquio — avvio";
  try {
    route.view ??= await route.load();
    if (token !== navigation) return;
    await route.view.mount(page, app);
  } catch (error) {
    if (token === navigation)
      page.append(el("div", { class: "card" }, el("h1", {}, route.label),
        el("p", { class: "muted" }, error.message || "Errore nel caricare la pagina.")));
  }
  if (token !== navigation) return;
  if (document.activeElement === document.body || !main.contains(document.activeElement)) main.focus({ preventScroll: true });
}

async function refreshStatus() {
  try {
    const status = await api("/stato");
    app.status = status;
    document.body.classList.toggle("has-demo", status.demo);
    document.getElementById("demo-bar").hidden = !status.demo;
    const dot = document.getElementById("key-dot");
    dot.className = "status-dot " + (status.modelloDisponibile ? "ok" : "bad");
    document.getElementById("key-text").textContent = status.demo
      ? "Demo: nessuna chiave usata"
      : status.chiavePresente ? "Chiave Gemini: presente" : "Chiave Gemini: assente";
    document.getElementById("model-text").textContent = status.demo ? "Modello finto" : `Modello ${status.modello}`;
  } catch (error) {
    document.getElementById("key-text").textContent = error.message;
  }
  return app.status;
}

function toast(message, { kind = "info", timeout = 6000 } = {}) {
  const box = document.getElementById("toasts");
  const close = el("button", { type: "button", "aria-label": "Chiudi avviso" }, "×");
  const node = el("div", { class: "toast" + (kind === "bad" ? " bad" : "") }, el("span", {}, message), close);
  close.addEventListener("click", () => node.remove());
  box.append(node);
  if (timeout) setTimeout(() => node.remove(), timeout);
}

function confirmDialog({ title, text, ok }) {
  const dialog = document.getElementById("confirm");
  document.getElementById("confirm-title").textContent = title;
  document.getElementById("confirm-text").textContent = text;
  document.getElementById("confirm-ok").textContent = ok;
  dialog.returnValue = "";
  dialog.showModal();
  return new Promise((resolve) => dialog.addEventListener("close", () => resolve(dialog.returnValue === "si"), { once: true }));
}

let launchState = null;
try { launchState = await api("/avvio/stato"); } catch { /* la pagina di avvio mostra l'errore */ }
tools = !!launchState?.strumenti;
document.body.classList.toggle("solo-avvio", !tools);
if (tools) {
  ROUTES = [LAUNCH, ...TOOL_ROUTES];
  buildNav();
  await refreshStatus();
  try {
    const state = await api("/colloquio");
    app.setInterviewActive(state.attivo && !state.feedback);
  } catch { /* lo stato si rilegge entrando nella pagina */ }
} else {
  document.querySelector(".nav").hidden = true;
  if (launchState?.demo) {
    document.body.classList.add("has-demo");
    document.getElementById("demo-bar").hidden = false;
    document.getElementById("demo-text").textContent = "Modalità demo: Unity non viene aperto, il colloquio è simulato per pochi secondi.";
  }
}
window.addEventListener("hashchange", render);
render();
