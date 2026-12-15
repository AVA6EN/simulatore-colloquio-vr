// Impostazioni: valori effettivi di settings.yaml + settings.local.yaml; si scrive solo settings.local.yaml.
import { api } from "../api.js";
import { el, clear, icon, notice } from "../dom.js";

export async function mount(main, app) {
  let data = await api("/impostazioni");
  if (main.isConnected === false) return;
  const box = el("div");
  main.append(el("div", { class: "page-head" },
    el("div", {}, el("h1", {}, "Impostazioni"),
      el("p", {}, `Le modifiche vengono scritte solo in ${data.fileLocale}, escluso da git. Valgono dal prossimo colloquio.`))),
    box);
  render();

  function render() {
    const v = data.valori;
    const models = [...v.ttsModels];
    const input = (id, value, attrs = {}) => el("input", { id, name: id, value: String(value ?? ""), ...attrs });
    const effortSelect = (id, value) => el("select", { id, name: id }, data.efforts.map((e) => el("option", { value: e, selected: e === value }, e)));
    const overridden = (key) => data.sovrascritte.includes(key) ? el("span", { class: "pill pill-accent" }, "locale") : null;
    const errorBox = el("div", { "aria-live": "assertive" });
    const listBox = el("div", { class: "list-editor" });

    function renderModels() {
      clear(listBox);
      if (!models.length) listBox.append(el("p", { class: "hint" }, "Nessun modello: la recruiter userà subito la voce del browser."));
      models.forEach((name, i) => {
        const field = el("input", { type: "text", value: name, "aria-label": `Modello della voce ${i + 1}`, class: "grow mono" });
        field.addEventListener("input", () => (models[i] = field.value));
        listBox.append(el("div", { class: "list-editor-row" },
          el("span", { class: "order" }, i + 1), field,
          el("button", { type: "button", class: "btn btn-ghost btn-small", "aria-label": `Sposta su ${name}`, disabled: i === 0, onclick: () => { [models[i - 1], models[i]] = [models[i], models[i - 1]]; renderModels(); } }, icon("up")),
          el("button", { type: "button", class: "btn btn-ghost btn-small", "aria-label": `Sposta giù ${name}`, disabled: i === models.length - 1, onclick: () => { [models[i + 1], models[i]] = [models[i], models[i + 1]]; renderModels(); } }, icon("down")),
          el("button", { type: "button", class: "btn btn-ghost btn-small", "aria-label": `Togli ${name}`, onclick: () => { models.splice(i, 1); renderModels(); } }, icon("x"))));
      });
      listBox.append(el("div", {}, el("button", { type: "button", class: "btn btn-secondary btn-small", disabled: models.length >= 8, onclick: () => { models.push(""); renderModels(); listBox.querySelectorAll("input")[models.length - 1]?.focus(); } }, icon("nuovo"), "Aggiungi un modello")));
    }
    renderModels();

    const form = el("form", { class: "stack", novalidate: true },
      el("section", { class: "card stack" },
        el("div", { class: "card-head" }, el("h2", {}, "Modello del colloquio"),
          el("span", { class: `pill ${data.chiavePresente ? "pill-ok" : "pill-bad"}` }, `GEMINI_API_KEY: ${data.chiavePresente ? "presente" : "assente"}`)),
        el("div", { class: "form-grid" },
          el("div", { class: "field" }, el("label", { for: "model" }, "Modello ", overridden("model")), input("model", v.model, { type: "text", class: "mono", spellcheck: "false" }),
            el("p", { class: "hint" }, "Per esempio gemini-3.8-flash o gemini-3.5-flash-lite.")),
          el("div", { class: "field" }, el("label", { for: "transcriptionModel" }, "Modello di trascrizione ", overridden("transcription_model")),
            input("transcriptionModel", v.transcriptionModel, { type: "text", class: "mono", spellcheck: "false", placeholder: "vuoto = stesso modello" })),
          el("div", { class: "field" }, el("label", { for: "turnEffort" }, "Effort delle battute ", overridden("turn_effort")), effortSelect("turnEffort", v.turnEffort),
            el("p", { class: "hint" }, "low tiene bassa l'attesa; gemini-3.8-flash accetta solo low, medium, high.")),
          el("div", { class: "field" }, el("label", { for: "feedbackEffort" }, "Effort del feedback ", overridden("feedback_effort")), effortSelect("feedbackEffort", v.feedbackEffort)),
          el("div", { class: "field" }, el("label", { for: "turnTimeoutSeconds" }, "Timeout di una battuta (s) ", overridden("turn_timeout_seconds")),
            input("turnTimeoutSeconds", v.turnTimeoutSeconds, { type: "number", min: "5", max: "300", inputmode: "numeric" })))),
      el("section", { class: "card stack" },
        el("h2", {}, "Voce della recruiter"),
        el("div", { class: "form-grid" },
          el("div", { class: "field" }, el("label", { for: "ttsVoice" }, "Voce ", overridden("tts_voice")), input("ttsVoice", v.ttsVoice, { type: "text", spellcheck: "false" }),
            el("p", { class: "hint" }, "Sulafat (calda), Vindemiatrix, Callirrhoe, Kore…")),
          el("div", { class: "field" }, el("label", { for: "ttsTimeoutSeconds" }, "Timeout della voce (s) ", overridden("tts_timeout_seconds")),
            input("ttsTimeoutSeconds", v.ttsTimeoutSeconds, { type: "number", min: "5", max: "300", inputmode: "numeric" })),
          el("div", { class: "field full" },
            el("span", { class: "label" }, "Modelli della voce, in ordine di rotazione ", overridden("tts_models")),
            listBox,
            el("p", { class: "hint" }, "Il primo è quello predefinito; quando finisce la quota del giorno si passa al successivo.")))),
      errorBox,
      el("div", { class: "row" },
        el("button", { type: "submit", class: "btn btn-primary" }, "Salva in settings.local.yaml"),
        el("button", { type: "button", class: "btn btn-ghost", onclick: async () => { data = await api("/impostazioni"); render(); } }, "Annulla le modifiche")));

    form.addEventListener("submit", async (event) => {
      event.preventDefault();
      clear(errorBox);
      const f = form.elements;
      const body = {
        model: f.model.value.trim(), transcriptionModel: f.transcriptionModel.value.trim(),
        turnEffort: f.turnEffort.value, feedbackEffort: f.feedbackEffort.value,
        turnTimeoutSeconds: Number(f.turnTimeoutSeconds.value), ttsTimeoutSeconds: Number(f.ttsTimeoutSeconds.value),
        ttsVoice: f.ttsVoice.value.trim(), ttsModels: models.map((m) => m.trim()).filter(Boolean),
      };
      try {
        data = await api("/impostazioni", { method: "PUT", body });
        app.toast("Impostazioni salvate in settings.local.yaml.");
        app.refreshStatus();
        render();
      } catch (error) {
        errorBox.append(notice("bad", error.message));
        errorBox.querySelector(".notice")?.focus?.();
      }
    });

    clear(box).append(form,
      el("section", { class: "card" }, el("h2", {}, "Altri valori in uso"),
        el("p", { class: "small muted" }, `Lingua ${v.language} · timeout trascrizione ${v.transcriptionTimeoutSeconds} s · rigenerazioni massime ${v.maxGuardRetries}. Si cambiano a mano in settings.yaml.`)));
  }
}
