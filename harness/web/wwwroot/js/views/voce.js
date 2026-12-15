// Voce e quote: modelli TTS a rotazione (in uso, esauriti), prova della voce, richieste Gemini fatte.
import { api } from "../api.js";
import { el, clear, icon, notice, formatDate, plural } from "../dom.js";
import { Speaker } from "../audio.js";

let speaker = null;
export function unmount() { speaker?.stop(); }

export async function mount(main, app) {
  const box = el("div", { class: "stack" });
  main.append(el("div", { class: "page-head" },
    el("div", {}, el("h1", {}, "Voce e quote"),
      el("p", {}, "La voce della recruiter usa i modelli Gemini TTS a rotazione: quando uno finisce la quota del giorno passa al successivo."))),
    box);
  speaker = new Speaker({ browserVoice: !app.status?.demo, onNotice: (text, kind) => app.toast(text, { kind: kind === "bad" ? "bad" : "info", timeout: 9000 }) });
  await render();

  async function render() {
    // Sola lettura: gli avvisi della voce si consegnano al colloquio, non a questa pagina.
    const s = await api("/voce/stato");
    if (app.isStale(main)) return;
    const c = s.contatori;
    const perDay = s.quotaGiornalieraPerModello;
    const n = s.modelli.length;
    const testButton = el("button", { type: "button", class: "btn btn-primary", disabled: !s.attiva }, icon("play"), "Prova la voce");
    testButton.addEventListener("click", async () => {
      testButton.disabled = true;
      testButton.replaceChildren(el("span", { class: "spinner" }), "Preparo la frase…");
      await speaker.say({ prova: true, text: s.frase });
      await render();
    });

    clear(box).append(
      el("div", { class: "stat-row" },
        stat(c.totale, "richieste Gemini da questa dashboard"),
        stat(c.modello, "battute e feedback"),
        stat(c.trascrizione, "trascrizioni"),
        stat(c.voce, "sintesi vocali")),
      el("p", { class: "hint" }, `Conteggio dall'avvio della dashboard (${formatDate(c.avvio)}), tentativi compresi${c.limitiRaggiunti ? `; ${plural(c.limitiRaggiunti, "risposta", "risposte")} 429 (limite raggiunto)` : ""}.${s.demo ? " In demo le richieste sono simulate." : ""}`),
      el("div", { class: "split" },
        el("section", { class: "card stack", "aria-labelledby": "modelli-titolo" },
          el("div", { class: "card-head" }, el("h2", { id: "modelli-titolo" }, `Modelli della voce ${s.voce}`),
            el("span", { class: `pill ${s.attiva ? "pill-ok" : "pill-warn"}` }, s.attiva ? "Voce Gemini attiva" : "Riserva del browser")),
          s.modelli.length
            ? el("ol", { class: "model-list" }, s.modelli.map((m, i) => el("li", { class: `model-item${m.inUso && s.attiva ? " in-use" : ""}` },
                el("span", { class: "order" }, i + 1),
                el("span", { class: "model-name grow" }, m.nome),
                el("span", { class: "small muted" }, `${m.richieste} ${m.richieste === 1 ? "richiesta" : "richieste"}`),
                m.esaurito ? el("span", { class: "pill pill-bad" }, "esaurito") : m.inUso && s.attiva ? el("span", { class: "pill pill-accent" }, "in uso") : el("span", { class: "pill" }, "pronto"))))
            : el("p", { class: "muted" }, "Nessun modello: la voce Gemini è disattivata nelle impostazioni."),
          s.motivo ? notice("warn", s.motivo) : null,
          el("div", { class: "row" }, testButton,
            el("button", { type: "button", class: "btn btn-secondary", onclick: reset }, icon("refresh"), "Riprova Gemini")),
          el("p", { class: "hint" }, "«Prova la voce» usa una sola richiesta. «Riprova Gemini» dimentica i modelli esauriti in questa esecuzione: serve dopo il ripristino della quota.")),
        el("section", { class: "card stack-s", "aria-labelledby": "quote-titolo" },
          el("h2", { id: "quote-titolo" }, "Quote del piano gratuito"),
          el("ul", { class: "bullets" },
            el("li", {}, n
              ? `${perDay} richieste al giorno per ogni modello TTS: con ${n === 1 ? "1 modello" : `${n} modelli`} circa ${n * perDay} battute lette, ${Math.max(1, Math.floor((n * perDay) / 11))} ${Math.floor((n * perDay) / 11) === 1 ? "colloquio" : "colloqui"} a voce.`
              : `${perDay} richieste al giorno per ogni modello TTS; ora nessun modello è attivo.`),
            el("li", {}, "La quota giornaliera si azzera circa alle 9:00 ora italiana (mezzanotte del Pacifico)."),
            el("li", {}, "Un colloquio a voce usa circa 11 richieste di sintesi e circa 30 richieste Gemini in più (voce e trascrizioni)."),
            el("li", {}, "Quando tutti i modelli sono esauriti la recruiter legge con la voce del browser; senza voci italiane restano solo le battute scritte.")),
          el("p", { class: "hint" }, "Il conteggio delle quote esaurite vale per questa esecuzione: Google non comunica quante richieste restano."))));
  }

  async function reset() {
    await api("/voce/azzera", { method: "POST" });
    speaker.mode = "gemini";
    app.toast("Voce Gemini riattivata: i modelli verranno riprovati dal primo.");
    await render();
  }
}

function stat(value, label) {
  return el("div", { class: "stat" }, el("span", { class: "stat-value" }, Number(value).toLocaleString("it-IT")), el("span", { class: "stat-label" }, label));
}
