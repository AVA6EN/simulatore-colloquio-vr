# Formato di scambio Harness ⇄ Unity — versione 1.0

> **Versione 1.0, definitiva lato GEN AI (14/12/2026).**
> Schemi JSON in [`formato-scambio/schemi/`](formato-scambio/schemi/), esempi validi in
> [`formato-scambio/esempi/`](formato-scambio/esempi/). Un test (`ExchangeContractTests`)
> verifica che schemi, esempi e codice della harness restino allineati.

Questo documento è il **contratto** tra le due metà del progetto. Chi realizza la parte Unity
non deve sapere come funziona la harness: basta rispettare i quattro messaggi qui sotto.

```
 Studente (voce/testo)            Harness (GEN AI)                     Unity (AR/VR)
 ───────────────────▶  CandidateTurn  ──▶  Gemini + regole  ──▶  RecruiterTurn  ──▶  avatar parla, si muove
                                                              └─▶ InterviewEnd   ──▶  schermata feedback
```

Oggi la stessa harness si usa anche **senza Unity**, da terminale:
`dotnet run --project harness/cli -- chat` (con `--json` mostra i messaggi di questo formato).

## Cosa cambia rispetto alla 0.2

| | 0.2 | 1.0 |
|---|---|---|
| Recruiter | 4 profili × 3 difficoltà | **un solo recruiter**, livello **base post-diploma** |
| Scelta dello studente | posizione, recruiter, difficoltà | solo il **percorso**: GEN AI o AR/VR |
| `recruiter_id`, `difficulty` | obbligatori | **facoltativi** (vuoti = valori unici) |
| Emozioni | 7 | 8 (+ `encouraging`) |
| Gesti | 9 | 10 (+ `explain`) |
| Versioni accettate | 0.1 e 0.2 | solo `1.0` |

---

## 1. `SessionStart` — Unity → Harness

Inviato una volta, quando lo studente avvia il colloquio dal menu.
Schema: [`session_start.schema.json`](formato-scambio/schemi/session_start.schema.json).

```json
{
  "version": "1.0",
  "type": "session_start",
  "position_id": "junior-ar-vr-developer",
  "student_profile": {
    "first_name": "Luca",
    "course": "ITS Academy - AR/VR e 3D Artist",
    "cv": "Diploma di perito informatico. Progetto ITS: stanza di un museo virtuale in Unity..."
  }
}
```

| Campo | Obbligatorio | Valori |
|---|---|---|
| `position_id` | sì | `junior-genai-specialist` (percorso GEN AI) o `junior-ar-vr-developer` (percorso AR/VR) |
| `student_profile` | uno dei due | profilo inserito nel menu; `cv` da 1 a 12.000 caratteri |
| `student_profile_id` | uno dei due | profilo salvato in `harness/data/students/` (`studente-genai`, `studente-arvr`) |
| `recruiter_id`, `difficulty` | no | se assenti si usano l'unico recruiter e il livello base |

Prima di inviare il contesto a Gemini la harness oscura email, telefono, codice fiscale e IBAN.

## 2. `CandidateTurn` — Unity → Harness

La risposta dello studente, già trasformata in testo (tastiera o trascrizione vocale).
Schema: [`candidate_turn.schema.json`](formato-scambio/schemi/candidate_turn.schema.json).

```json
{
  "version": "1.0",
  "type": "candidate_turn",
  "text": "All'ITS ho modellato in Blender tre oggetti per un museo virtuale...",
  "silence_seconds": 1.4
}
```

| Campo | Tipo | Note |
|---|---|---|
| `text` | string | Testo della risposta. Vuoto se lo studente non ha risposto. |
| `silence_seconds` | number, facoltativo | Pausa prima di rispondere, se misurata. |

## 3. `RecruiterTurn` — Harness → Unity

Una battuta del recruiter. Schema: [`recruiter_turn.schema.json`](formato-scambio/schemi/recruiter_turn.schema.json).

```json
{
  "version": "1.0",
  "type": "recruiter_turn",
  "turn_id": 4,
  "phase": "tecnica",
  "speech": "Bel progetto. Quando l'avete provato sul visore, cosa avete fatto perché la scena restasse fluida?",
  "emotion": "interested",
  "gesture": "lean_forward",
  "intensity": 0.6,
  "end_of_interview": false
}
```

| Campo | Tipo | Valori ammessi | Uso in Unity |
|---|---|---|---|
| `turn_id` | int | progressivo da 1 | log / debug |
| `phase` | string | `accoglienza`, `motivazionale`, `tecnica`, `approfondimento`, `chiusura` | barra di avanzamento (facoltativa) |
| `speech` | string | massimo 60 parole, niente markdown o emoji | testo per la sintesi vocale e il lip sync |
| `emotion` | string | tabella 5.1 | espressione facciale |
| `gesture` | string | tabella 5.2 | animazione del corpo |
| `intensity` | number | da 0.0 a 1.0 | quanto è marcata l'espressione |
| `end_of_interview` | bool | | se `true`, dopo il parlato Unity chiede il feedback (`EndAsync`) |

## 4. `InterviewEnd` — Harness → Unity

Inviato dopo l'ultima battuta. Contiene il feedback scritto da mostrare.
Schema: [`interview_end.schema.json`](formato-scambio/schemi/interview_end.schema.json),
esempio completo: [`interview_end.json`](formato-scambio/esempi/interview_end.json).

| Campo | Contenuto |
|---|---|
| `overall_score` | voto da 1 a 5, media pesata **calcolata dalla harness** |
| `overall_label` | `Insufficiente`, `Da migliorare`, `Sufficiente`, `Buono`, `Ottimo` |
| `summary` | sintesi di 2-4 frasi |
| `criteria[]` | per ognuno dei 5 criteri di `harness/config/evaluation.yaml`: `score`, `weight`, `motivation`, `evidence` (citazioni testuali), `suggestion` |
| `strengths`, `improvements` | da 2 a 4 punti ciascuno |

---

## 5. Vocabolario condiviso

Le liste sono **chiuse**: la harness corregge qualsiasi valore che non è qui
(emozione sconosciuta → quella di default della fase, gesto sconosciuto → `none`).
Chi realizza l'avatar deve avere un'espressione per ogni emozione e un'animazione per
ogni gesto; la stessa clip può servire più voci.

### 5.1 `emotion` (8)

| Valore | Espressione | Quando la usa il recruiter |
|---|---|---|
| `neutral` | viso rilassato e attento | spiegazioni, passaggi di fase |
| `friendly` | sorriso aperto | saluto iniziale e congedo |
| `interested` | sopracciglia leggermente alzate, sguardo coinvolto | domanda curiosa su ciò che ha detto il candidato |
| `thoughtful` | sguardo pensieroso | sta valutando una risposta |
| `skeptical` | lieve dubbio, un sopracciglio alzato | risposta vaga da approfondire |
| `pleased` | sorriso soddisfatto | risposta convincente con un esempio concreto |
| `serious` | viso concentrato e professionale | domanda tecnica |
| `encouraging` | sorriso caldo e rassicurante | candidato timido, in difficoltà o che ammette di non sapere |

### 5.2 `gesture` (10)

| Valore | Animazione | Quando |
|---|---|---|
| `none` | nessun gesto, solo idle o parlato | battute neutre |
| `nod` | annuisce | conferma, risposta buona |
| `wave` | saluto con la mano | congedo finale |
| `handshake` | porge la mano | saluto iniziale |
| `hand_open` | mano aperta verso il candidato | invito a parlare, incoraggiamento |
| `explain` | entrambe le mani accompagnano la spiegazione | spiega come si svolge il colloquio o risponde a una domanda |
| `lean_forward` | si sporge in avanti | interesse, domanda curiosa |
| `lean_back` | si appoggia allo schienale | ascolto rilassato, riflessione su una risposta vaga |
| `take_notes` | prende appunti | domande tecniche |
| `think_chin` | mano al mento | riflette |

Tutti i gesti devono funzionare **da seduto alla scrivania** e sovrapporsi al parlato.
La harness evita lo stesso gesto per più di due battute di fila.

### 5.3 Stati gestiti solo da Unity

Questi stati non arrivano dalla harness: li decide Unity in base al flusso.

| Stato | Quando |
|---|---|
| `idle` | nessuno parla |
| `listening` | lo studente sta parlando |
| `waiting` | in attesa della risposta del modello (anche 10 secondi sul piano gratuito di Gemini) |
| `speaking` | durante la sintesi vocale di `speech` |

---

## 6. Integrazione con Unity

- La libreria fornisce `InterviewController` (metodi `StartAsync`, `RespondAsync`, `EndAsync`),
  tre DLL e i dati per `StreamingAssets`; il componente `harness/unity/GenAiInterview.cs`
  la inizializza. Procedura: [Uso da Unity](../harness/README.md#uso-da-unity).
- Il menu mostra i percorsi da `InterviewController.Positions` (id e titolo).
- Mentre aspetta `StartAsync` o `RespondAsync` Unity mostra lo stato `waiting`, poi pronuncia
  `speech` e applica `emotion`, `gesture` e `intensity`. Se Gemini non risponde in tempo la
  harness restituisce una battuta di riserva coerente con la fase: il colloquio continua.
- Dopo l'ultima battuta Unity chiama `EndAsync` e mostra l'attesa del feedback. Se la generazione
  fallisce, la trascrizione resta salvata e `EndAsync` si può ripetere.
- Trascrizione vocale: la libreria offre `SpeechTranscriber.TranscribeAsync(wav)`, la stessa usata
  dal colloquio a voce da terminale. In Unity si registra con `Microphone`, si converte con
  `Wav.FromSamples(campioni, frequenza, canali)` e il testo ottenuto va in `CandidateTurn.text`.
  Il formato dei messaggi non cambia: la risposta arriva sempre come testo.
- Sintesi vocale e lip sync restano a carico di Unity: la harness consegna testo e metadati
  (da terminale la voce è quella di Windows).

---

## 7. Avvio dalla dashboard: argomento `-harness-sessione`

Nella presentazione il candidato non usa la chat: apre la **pagina di avvio** della dashboard
(`dotnet run --project harness/web`), sceglie la posizione, scrive il nome, carica il CV in PDF e
preme **Avvia colloquio**. La dashboard estrae il testo del PDF, scrive un file di sessione e lancia
la build di Unity per PC. Da lì il colloquio si svolge tutto in Unity, con `InterviewController`
come descritto sopra: Unity non parla con la dashboard.

**Riga di comando.** L'eseguibile riceve due argomenti separati:

```
Colloquio.exe -harness-sessione "C:\...\harness\runs\sessione-corrente.json"
```

- il percorso è **assoluto** e può contenere spazi (arriva come un solo argomento);
- la cartella di lavoro del processo è quella dell'eseguibile;
- la chiave Gemini **non** è negli argomenti né nel file: arriva nella variabile d'ambiente
  `GEMINI_API_KEY` del processo, che `GenAiInterview.InitializeAsync()` legge già se non riceve la chiave.

**Il file è un `SessionStart` 1.0** (sezione 1), codifica UTF-8 senza BOM, sempre con `student_profile`:

```json
{
  "version": "1.0",
  "type": "session_start",
  "student_profile_id": "",
  "position_id": "junior-genai-specialist",
  "recruiter_id": "",
  "difficulty": "",
  "student_profile": {
    "first_name": "Giulia",
    "course": "",
    "cv": "testo estratto dal PDF…"
  }
}
```

È valido per lo schema `session_start.schema.json`. La dashboard ha già controllato percorso, nome
(1-60 caratteri, non un percorso di file) e CV (1-12.000 caratteri) con le stesse regole della harness.
Il file viene sovrascritto a ogni avvio (scrittura atomica: non si legge mai a metà) e contiene dati
personali: resta in `harness/runs/`, esclusa da git, e Unity non deve copiarlo altrove.

**Lettura in Unity** (per esempio nello `Start` del menu):

```csharp
using System;
using System.IO;
using InterviewHarness.Exchange;

static string SessionFileFromCommandLine()
{
    string[] args = Environment.GetCommandLineArgs();
    for (int i = 0; i < args.Length - 1; i++)
        if (args[i] == "-harness-sessione") return args[i + 1];
    return null;
}

// ...
string path = SessionFileFromCommandLine();
if (path != null && File.Exists(path))
{
    SessionStart start = ExchangeSerializer.FromJson<SessionStart>(File.ReadAllText(path));
    await genAi.InitializeAsync();                       // chiave da GEMINI_API_KEY
    var turn = await genAi.Controller.StartAsync(start, genAi.LifetimeToken);
    // Si entra subito nella stanza: niente menu, i dati del candidato sono già scelti.
}
else
{
    // Nessun argomento (avvio dall'Editor o con doppio clic): modalità libera, con il menu
    // dei percorsi (InterviewController.Positions) e l'inserimento di nome e CV.
}
```

- Se l'argomento c'è ma il file manca o non si legge, Unity mostra un messaggio e torna al menu.
- Se `StartAsync` lancia `HarnessException` (per esempio un file scritto a mano non valido), il
  messaggio è già in italiano e si può mostrare così com'è.
- La dashboard considera il colloquio "in corso" finché il **processo** Unity è aperto: alla chiusura
  dell'applicazione la pagina torna al modulo per il candidato successivo. Unity non deve fare
  altro per segnalarlo.
- Il percorso dell'eseguibile si imposta sul computer della demo, nella pagina di avvio
  (sezione "Applicazione Unity", salvato in `harness/config/settings.local.yaml` come `unity_exe`)
  oppure con la variabile `HARNESS_UNITY_EXE`. Procedura: [Dashboard](../harness/README.md#dashboard).
