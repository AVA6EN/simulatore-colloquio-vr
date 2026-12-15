# Simulatore di colloquio di lavoro

Progetto del Laboratorio Integrato ITS Academy (GEN AI Specialist + AR/VR e 3D Artist),
commessa di Piazza del Lavoro.

Una recruiter virtuale guidata da **Google Gemini** conduce un colloquio di allenamento con
uno studente appena diplomato o iscritto a un ITS: accoglienza, domande motivazionali e
tecniche, approfondimenti sui punti deboli, chiusura. Al termine lo studente riceve un
**feedback scritto** basato su una griglia di valutazione esplicita.

Lo studente sceglie il **percorso** del colloquio:

| Percorso | Posizione simulata |
|---|---|
| GEN AI | Junior GEN AI Specialist (prompt, chatbot, uso responsabile dell'AI) |
| AR/VR | Junior AR/VR Developer e 3D Artist (Blender, Unity, ottimizzazione per i visori) |

La recruiter è una sola, con un livello **base post-diploma**: valorizza progetti scolastici
e personali e non si aspetta esperienza di lavoro.

## Provarlo subito (colloquio a voce da terminale)

Servono il [.NET 8 SDK](https://dotnet.microsoft.com/download) e una chiave API di
[Google AI Studio](https://aistudio.google.com/app/apikey).

1. Crea il file `harness/.env` con una riga `GEMINI_API_KEY=la-tua-chiave`.
   Il file è escluso da git: **non committare mai la chiave**.
2. Con il piano gratuito crea anche `harness/config/settings.local.yaml`
   (anche questo escluso da git):
   ```yaml
   model: gemini-3.5-flash-lite
   turn_timeout_seconds: 60
   ```
3. Dalla radice del repository:
   ```bash
   dotnet run --project harness/cli -- chat
   ```
4. Scegli il percorso, usa il profilo di esempio o incolla il tuo CV, poi rispondi **a voce**:
   premi Invio, parla, premi di nuovo Invio quando hai finito. La risposta viene trascritta da
   Gemini e la recruiter risponde con la voce sintetica di Windows (serve una voce italiana,
   per esempio Microsoft Elsa, già presente nelle installazioni in italiano).
   Se il microfono dà problemi puoi sempre scrivere la risposta e premere Invio; con
   `chat --testo` il colloquio è solo scritto. Scrivi `/fine` per interrompere.
   Alla fine il feedback viene salvato in `harness/runs/<data>-feedback.md` insieme alla trascrizione.
5. Prima di una demo: `dotnet run --project harness/cli -- prova-voce` controlla voce, microfono
   e trascrizione.

Dettagli su comandi, test e valutazioni: [`harness/README.md`](harness/README.md).

## Privacy

Il CV e le risposte vengono inviati a Google Gemini per generare il colloquio e il feedback.
Prima dell'invio la harness oscura email, numeri di telefono, codice fiscale e IBAN
(`harness/config/guardrails.yaml`). La recruiter non fa domande vietate nei colloqui di lavoro
(età, figli, religione, salute, politica, origine) e non ripete i dati personali.
Non inserire nel CV altri dati sensibili. Le risposte a voce vengono inviate come audio a Gemini
per la trascrizione: l'oscuramento vale per il testo trascritto, quindi a voce non vanno detti
dati come telefono o email. L'audio non viene salvato; trascrizioni e feedback restano solo sul
computer (`harness/runs/`, esclusa da git).

## Struttura del repository

| Cartella | Contenuto |
|---|---|
| [`harness/`](harness/README.md) | La harness in C#: fasi, recruiter, contesto, controlli sull'output, feedback, client Gemini, chat da terminale, test |
| [`docs/formato-scambio.md`](docs/formato-scambio.md) | Contratto 1.0 tra harness e Unity, con [schemi JSON ed esempi](docs/formato-scambio/) |
| [`docs/scelte-progettuali.md`](docs/scelte-progettuali.md) | Perché il progetto è fatto così |
| [`docs/valutazioni/`](docs/valutazioni/) | Report delle valutazioni con il modello vero |
| [`docs/flusso-git.md`](docs/flusso-git.md) | Regole di lavoro con Git |

La parte 3D (avatar, animazioni, ambiente in Unity) non è presente nel repository: voce e
microfono funzionano già da terminale.
La harness è pronta per essere usata da Unity tramite la libreria `InterviewHarness.Core` e
il formato di scambio: vedi [Uso da Unity](harness/README.md#uso-da-unity).
