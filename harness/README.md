# Harness del recruiter (GEN AI)

La harness è lo strato che governa il modello linguistico durante il colloquio.
Il modello usato è **Google Gemini** (modello e parametri in `config/settings.yaml`).
Sostituisce il singolo system prompt statico con componenti separati, versionati e testati.

```
                       ┌──────────────── harness/ ────────────────┐
 Unity ──CandidateTurn──▶ InterviewSession                         │
                       │   ├─ macchina a stati delle FASI           │  config/phases.yaml
                       │   ├─ PromptBuilder (persona + contesto     │  config/recruiters.yaml
                       │   │   + istruzioni di fase)                │  prompts/**/*.md
                       │   ├─ PiiRedactor (privacy)                 │  config/guardrails.yaml
                       │   ├─ ILlmClient ──▶ Gemini (API Google)    │
                       │   └─ OutputGuard (regole sull'output,      │  config/guardrails.yaml
                       │       rigenerazione, battuta di riserva)   │
 Unity ◀─RecruiterTurn──┤                                           │
 Unity ◀─InterviewEnd───┤ FeedbackGenerator (griglia di valutazione)│  config/evaluation.yaml
                       └───────────────────────────────────────────┘
```

Formato dei messaggi con Unity: [`docs/formato-scambio.md`](../docs/formato-scambio.md).

## Struttura

| Percorso | Contenuto |
|---|---|
| `config/settings.yaml` | Modello Gemini, effort, limiti di token, tentativi di rigenerazione |
| `config/phases.yaml` | Le 5 fasi del colloquio con obiettivo e numero di domande |
| `config/recruiters.yaml` | Il recruiter unico (Chiara Ferraris) e il livello base post-diploma |
| `config/evaluation.yaml` | Griglia di valutazione del feedback (criteri, pesi, descrittori) |
| `config/guardrails.yaml` | Regole sull'output, domande vietate, oscuramento dati personali |
| `prompts/system/recruiter.md` | Template del system prompt del recruiter |
| `prompts/phases/*.md` | Istruzioni specifiche di ogni fase |
| `prompts/feedback.md` | Template del prompt per il feedback finale |
| `data/positions/` | I due percorsi selezionabili: `junior-genai-specialist` (GEN AI) e `junior-ar-vr-developer` (AR/VR) |
| `data/students/` | Un profilo di esempio per percorso (`studente-genai`, `studente-arvr`) |
| `src/InterviewHarness.Core` | Libreria C# della harness (netstandard2.1, usabile in Unity), incluso il client Gemini |
| `cli/` | Strumento da terminale: chat di prova, valutazioni, anteprima prompt |
| `web/` | Dashboard web locale: colloquio a voce o scritto, feedback, cronologia, eval, impostazioni |
| `tests/` | Test unitari (modello finto, gratuiti) e test della dashboard (`InterviewHarness.Web.Tests`) |
| `evals/` | Casi di valutazione con il modello vero |

## Come funziona un turno

1. **Contesto**: il CV dello studente e le sue risposte passano dal `PiiRedactor`, che oscura email, telefono, codice fiscale e IBAN.
2. **Prompt**: `PromptBuilder` compone il system prompt da persona del recruiter, livello di difficoltà, posizione, profilo, punti deboli raccolti finora e istruzioni della fase corrente.
3. **Modello**: Gemini risponde con un JSON vincolato da uno schema (`responseJsonSchema`): `speech`, `emotion`, `gesture`, `intensity`, `phase_goal_met`, `weak_points`.
4. **Controlli**: `OutputGuard` verifica lunghezza, una sola domanda, permanenza nel ruolo, domande vietate per legge, assenza di markdown. Se qualcosa non va, la battuta viene rigenerata spiegando l'errore al modello; dopo `max_guard_retries` tentativi si usa una battuta di riserva.
5. **Fasi**: la harness (non il modello) decide quando cambiare fase, in base a `phase_goal_met` e ai limiti min/max di domande.
6. **Approfondimenti**: i `weak_points` segnalati dal modello vengono accumulati e mostrati nella fase di approfondimento, così il recruiter torna sulle risposte deboli.
7. **Feedback**: a fine colloquio un'altra chiamata valuta la trascrizione con la griglia; il voto complessivo è calcolato dalla harness come media pesata.

Il limite complessivo per una battuta è `turn_timeout_seconds` e comprende i tentativi HTTP
e le rigenerazioni. In caso di errore o timeout, la sessione usa la battuta di riserva
della fase e riprova al turno successivo. `TurnRecord` espone il tempo trascorso e
l'eventuale errore di generazione. La CLI salva la trascrizione prima del feedback e
permette di riprovare a generarlo.

## Comandi

Serve il [.NET 8 SDK](https://dotnet.microsoft.com/download). Dalla radice del repository:

```bash
dotnet test harness/InterviewHarness.sln
```

```bash
dotnet run --project harness/cli -- prompt --phase tecnica
```

```bash
dotnet run --project harness/cli -- chat
```

Senza opzioni la chat mostra un menu: si sceglie il percorso (GEN AI o AR/VR), si usa il profilo
di esempio oppure si incolla o carica il proprio CV, poi si risponde al recruiter. Alla fine il
feedback viene mostrato e salvato in `harness/runs/<data>-feedback.md` insieme alla trascrizione.
Per saltare il menu: `chat --position junior-ar-vr-developer` oppure `chat --cv mio-cv.txt --name Luca`.

### Colloquio a voce

Di base il colloquio è a voce (solo Windows):

- **Speech to text.** A ogni domanda il candidato preme Invio, parla e preme di nuovo Invio.
  L'audio (WAV 16 kHz mono, massimo 5 minuti) viene registrato con NAudio e trascritto da Gemini
  con una richiesta separata (`Speech/SpeechTranscriber.cs`, prompt `prompts/transcription.md`).
  Il testo trascritto entra nel colloquio come una risposta scritta, compreso l'oscuramento dei dati.
  Un audio muto viene scartato prima dell'invio.
- **Text to speech.** Le battute della recruiter vengono lette da una voce di Gemini
  (`Speech/GeminiTextToSpeech.cs`, voce Sulafat) e suonate con NAudio. L'audio si scarica mentre
  il testo è già a schermo (circa 3 secondi per una battuta). Premere Invio interrompe la voce.
  Sul piano gratuito ogni modello TTS ha solo 10 richieste al giorno, meno di un colloquio: i
  quattro modelli di `tts_models` si usano a rotazione. Quando uno finisce la quota del giorno (o
  non esiste) si passa al successivo per il resto della sessione, con un avviso grigio ("uso
  gemini-3.8-flash-tts"); un limite al minuto invece si riprova sullo stesso modello. Solo quando
  sono finiti tutti, la harness avvisa una volta e usa la voce di Windows (System.Speech, per esempio
  Microsoft Elsa) per il resto della sessione; senza nemmeno quella, le battute restano solo scritte.
- **Riserva scritta.** Se il microfono non c'è o la trascrizione non riesce, basta scrivere la
  risposta e premere Invio. `chat --testo` disattiva microfono e voce.

```bash
dotnet run --project harness/cli -- prova-voce          # voce, microfono e trascrizione
dotnet run --project harness/cli -- prova-voce frase.wav # salva la frase di prova di Gemini, senza casse
dotnet run --project harness/cli -- trascrivi file.wav  # trascrizione di un file, senza microfono
```

Ogni risposta a voce costa una richiesta Gemini in più (circa 20 per un colloquio completo invece
di 11). Il modello di trascrizione si può cambiare con `transcription_model` in `config/settings.yaml`.
Anche la voce costa una richiesta in più per ogni battuta del recruiter (circa 11 a colloquio:
con le trascrizioni si arriva a circa 30 richieste Gemini in più). Sul piano gratuito la rotazione
dei quattro modelli dà circa 40 battute lette al giorno, cioè 3-4 colloqui; con la chiave a pagamento
i limiti giornalieri si alzano e si paga a consumo, senza cambiare il codice (il primo modello
dell'elenco resta quello usato). Impostazioni in `config/settings.yaml`: `tts_models` (ordine di
rotazione, il primo è il predefinito), `tts_voice`, `tts_timeout_seconds`; `tts_models: []` usa solo
la voce di Windows (`tts_model`, un solo modello, vale ancora se l'elenco è vuoto). A Gemini viene
inviato solo il testo del recruiter, generato dal modello, non dati del candidato.

Nel menu della chat, se alla domanda "Come ti chiami?" si scrive un percorso o un file (per esempio
il CV, con `\`, `/`, `C:` o `.txt`/`.md`/`.pdf`), il nome non viene accettato e la domanda viene ripetuta.

```bash
dotnet run --project harness/cli -- eval
```

```bash
dotnet run --project harness/cli -- eval --matrix
```

`chat` ed `eval` chiamano l'API: serve la chiave in `GEMINI_API_KEY` oppure in un file
`harness/.env` (già escluso da git) con la riga `GEMINI_API_KEY=...`. La chiave si crea su
Google AI Studio. **Non committare mai la chiave.**

Con il livello gratuito di AI Studio (limiti verificati l'8/12/2026) `gemini-3.8-flash` concede
5 richieste al minuto e 20 al giorno: non basta nemmeno per un colloquio completo. Per le prove
crea `harness/config/settings.local.yaml` (escluso da git) con:

```yaml
model: gemini-3.5-flash-lite   # 15 richieste al minuto, 500 al giorno
turn_timeout_seconds: 60       # sul gratuito una battuta richiede spesso più di 20 secondi
```

Una tornata completa di `eval` (6 casi) usa circa 180 richieste. Sul gratuito Google risponde
spesso 503 ("high demand"): la harness riprova da sola, rispettando i tempi di attesa indicati da Gemini.

## Dashboard

Una pagina web locale. **Di default è solo la pagina di avvio** del colloquio in Unity: il candidato
sceglie la posizione, scrive il nome, carica il CV in PDF e preme **Avvia colloquio**; la dashboard
estrae il testo del CV, scrive `runs/sessione-corrente.json` e lancia la build di Unity, dove si svolge
tutto il colloquio. Contratto con Unity: [formato di scambio, sezione 7](../docs/formato-scambio.md#7-avvio-dalla-dashboard-argomento--harness-sessione).

```bash
dotnet run --project harness/web                          # pagina di avvio: lancia Unity
dotnet run --project harness/web -- --demo                # Unity simulato: non apre niente, "termina" dopo qualche secondo
dotnet run --project harness/web -- --strumenti           # anche le pagine per provare la harness senza Unity
dotnet run --project harness/web -- --demo --strumenti    # strumenti con modello e voce finti
```

Poi apri **http://localhost:5080** (porta diversa: `-- --port 5090`; demo anche con `HARNESS_DEMO=1`,
strumenti con `HARNESS_STRUMENTI=1`). `--demo` da solo **non** mostra gli strumenti.

**Pagina di avvio.**
- *Percorso dell'applicazione Unity.* La prima volta la pagina dice che manca: apri "Applicazione
  Unity" e incolla il percorso completo dell'eseguibile della build per PC (per esempio
  `C:\Colloquio\Colloquio.exe`; le virgolette di "Copia come percorso" vanno bene). Si accettano solo
  percorsi assoluti a un file `.exe` esistente; il valore va in `config/settings.local.yaml` come
  `unity_exe` (escluso da git; in `settings.yaml` la chiave è vuota). La variabile `HARNESS_UNITY_EXE`,
  se c'è, ha la precedenza. Il browser non può scegliere cosa lanciare: l'avvio usa solo questo valore.
- *CV.* Solo PDF con testo, al massimo 5 MB e 12.000 caratteri estratti; si controlla il tipo vero
  (intestazione `%PDF`), non solo l'estensione. Scansioni, PDF protetti o rovinati danno un errore
  sotto il campo. Il testo non finisce nei log né nel repository.
- *Lancio.* `Colloquio.exe -harness-sessione "<percorso assoluto di runs/sessione-corrente.json>"`,
  senza shell, nella cartella dell'eseguibile; `GEMINI_API_KEY` (ambiente o `harness/.env`) passa
  nell'ambiente del processo, mai negli argomenti o nel file. Un solo Unity alla volta: la pagina
  mostra "Colloquio in corso in Unity…" e torna al modulo quando l'applicazione si chiude.
  Chiudere la dashboard non chiude Unity.

**Strumenti (`--strumenti`).** Tornano la navigazione laterale e le pagine qui sotto, con la pagina di
avvio come prima voce. Senza il flag queste API e i loro file non esistono (404).

La dashboard ascolta solo su `localhost`, senza login: non va esposta in rete. Le richieste che
modificano qualcosa (POST, PUT, DELETE) arrivate da un'altra pagina web aperta nel browser vengono
rifiutate con 403 (controllo di `Sec-Fetch-Site` e `Origin`); quelle senza questi header (curl, test) passano.

| Pagina | Cosa fa |
|---|---|
| Nuovo colloquio | Percorso, profilo di esempio oppure nome e CV (incollato, `.txt`/`.md` o PDF con testo), anteprima del testo come lo vede il modello, voce e microfono sì/no |
| Colloquio in corso | Conversazione con la recruiter; fasi e domande; per ogni battuta emozione, gesto, intensità, tempo, battuta di riserva o rigenerazione e il JSON `recruiter_turn` per Unity; risposta scritta o a voce (la trascrizione si corregge prima dell'invio); termina o annulla |
| Feedback | Voto (media pesata della harness), grafico e tabella dei criteri, motivazioni, punti di forza e da migliorare, file `.md` e `.json` da scaricare |
| Cronologia | I file di `runs/` (colloqui, feedback, eval, Unity) con data e voto; badge "Demo" e filtro "Nascondi demo" (acceso di default fuori dalla demo); dettaglio; cancellazione solo con conferma |
| Valutazioni | Casi di `evals/cases` o matrice dei percorsi, con stima delle richieste prima di partire, avanzamento e report |
| Anteprima prompt | Il prompt di sistema per percorso e fase, come `prompt --phase` |
| Voce e quote | Modelli TTS in uso ed esauriti, prova della voce (una richiesta), richieste Gemini fatte dalla dashboard |
| Impostazioni | Modello, effort, timeout, modelli e voce TTS, modello di trascrizione: scrive **solo** `config/settings.local.yaml`, riga per riga (commenti e altre chiavi restano); la prima volta che riscrive un file fatto a mano ne salva una copia in `settings.local.yaml.bak` (esclusa da git) |

- **Voce.** Il microfono è quello del browser: l'audio diventa un WAV 16 kHz mono (massimo 5 minuti)
  e va al server per la trascrizione; un audio muto viene scartato. La recruiter parla con Gemini TTS
  (stessa rotazione dei modelli della CLI); quando i modelli sono esauriti il server risponde 200 con
  `{riserva: true}` (non un errore) e il browser legge con la sua voce italiana; se non c'è, restano solo
  le battute scritte. Ogni passaggio alla riserva si annuncia una volta. In demo la voce del browser non
  si usa mai, per non produrre suoni.
- **Modalità demo.** Battute di prova con emozioni e gesti vari, una battuta di riserva, una
  rigenerazione, un feedback completo e una trascrizione di prova; la voce finta è un audio di
  silenzio lungo quanto la frase (si provano riproduzione e interruzione senza suoni), e il primo
  modello TTS "finisce la quota" dopo tre frasi per mostrare la rotazione.
  Una barra in alto ricorda che è una demo. I file salvati in `runs/` hanno `"demo": true` (e una riga
  "di prova (demo)" in testa ai Markdown), così in cronologia non si confondono con i colloqui veri.
- **Salvataggi.** Gli stessi file della CLI (nome con data, ora e decimi di microsecondo, come la CLI:
  due colloqui nello stesso secondo non si sovrascrivono): `runs/<data>-chat.json` dopo ogni battuta (con lo stato:
  in corso, concluso, valutato, annullato), `runs/<data>-feedback.md`, `runs/<data>-eval.json` e `.md`.
- **Limiti.** Un solo colloquio alla volta. Il CV salvato "in questo browser" resta nel
  `localStorage` del browser (mai nel repository). Il conteggio delle quote vale per l'esecuzione corrente.

## Test

- **Test unitari** (`tests/`): usano un modello finto, sono gratuiti e verificano la logica
  della harness: configurazione coerente, regole sull'output, oscuramento dei dati, passaggi di
  fase, rigenerazione, battuta di riserva, calcolo del voto, formato dei messaggi per Unity.
- **Test della dashboard** (`tests/InterviewHarness.Web.Tests`): server in memoria su una copia
  temporanea della harness, modello e voce finti (nessuna chiamata reale): colloquio completo,
  feedback ripetibile, 503 → battuta di riserva, nome-file e CV troppo lungo rifiutati, PDF senza
  testo, impostazioni validate e scritte solo in `settings.local.yaml` (commenti conservati, numeri
  senza virgolette, copia di sicurezza), chiave mai nelle risposte, rotazione e riserva della voce
  (200 con JSON), stato della voce di sola lettura, richieste da altri siti rifiutate (403), flag demo
  nei file, voce demo silenziosa, cronologia con conferma, eval.
- **Valutazioni** (`evals/`): colloqui completi con il modello vero e aspettative misurabili.
  Vedi [`evals/README.md`](evals/README.md).

## Uso da Unity

`InterviewHarness.Core` non dipende da Unity né da SDK esterni: si compila per
.NET Standard 2.1 e usa Newtonsoft.Json e YamlDotNet. Per preparare il materiale da importare:

```bash
dotnet build harness/src/InterviewHarness.Core/InterviewHarness.Core.csproj -c Release -t:PrepareUnityAssets
```

Il comando crea `bin/unity/Assets` nella cartella del progetto Core. Copia il contenuto
nel progetto Unity del team. Usa una sola copia di Newtonsoft.Json se Unity ha già
il relativo pacchetto. `InterviewGenAi/` comprende il componente di inizializzazione
e la configurazione del linker. La struttura `StreamingAssets/harness/` va copiata integra.

Aggiungi `GenAiInterview` a un oggetto della scena. Da uno script Unity, sul thread
principale, chiama `await genAi.InitializeAsync(chiave)` e usa `genAi.Controller`.
Sul desktop puoi omettere il parametro se il processo Unity riceve `GEMINI_API_KEY`.
La chiave viene fornita a runtime. Il pacchetto può essere generato senza credenziali.

```csharp
await genAi.InitializeAsync(chiave);
var controller = genAi.Controller;
var cancellation = genAi.LifetimeToken;
var turn = await controller.StartAsync(new SessionStart
{
    PositionId = "junior-genai-specialist",   // o "junior-ar-vr-developer"
    StudentProfile = new CandidateProfile { FirstName = nome, Cv = cv }
}, cancellation);
// Mostrare e pronunciare turn.Speech. Inviare questa chiamata quando arriva una risposta.
turn = await controller.RespondAsync(new CandidateTurn { Text = risposta }, cancellation);
if (turn.EndOfInterview)
{
    // Dopo il parlato dell'ultima battuta.
    InterviewEnd end = await controller.EndAsync(cancellation);
    // Mostrare end.Feedback e ripetere EndAsync se la generazione è fallita.
}
```

I tipi dei messaggi sono nel namespace `InterviewHarness.Exchange`. Per il menu,
`Positions` restituisce id ed etichette dei due percorsi. Recruiter e livello sono unici e
non vanno indicati. Per un profilo salvato usa `StudentProfileId` al posto di `StudentProfile`.

Su Android il componente estrae i file dichiarati nel manifesto degli StreamingAssets
nella cache Unity. Il controller salva trascrizioni e feedback in
`Application.persistentDataPath/interview-runs`. Usa `LastTurn` per leggere tempo ed
eventuali errori di generazione, e `StorageError` per segnalare problemi di salvataggio.
Un errore di feedback permette un nuovo tentativo senza ripetere il colloquio.

Per verificare il progetto integrato, prova avvio, invio, feedback e riavvio su desktop
e su visore. Il test .NET del controller copre lo stesso scambio con un modello simulato.
