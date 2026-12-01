# Formato di scambio Harness ⇄ Unity

> **Versione 0.2 implementata lato GEN AI. Approvazione congiunta in attesa.**
> Ogni modifica a questo file va fatta con una pull request revisionata da almeno
> un membro GEN AI e uno AR/VR, e fa salire il campo `version`.

Questo documento è il **contratto** tra le due metà del progetto:

```
 Studente (voce/testo)            Harness (GEN AI)                     Unity (AR/VR)
 ───────────────────▶  CandidateTurn  ──▶  Gemini + regole  ──▶  RecruiterTurn  ──▶  avatar parla, si muove
                                                              └─▶ InterviewEnd   ──▶  schermata feedback
```

Unity non deve sapere come funziona la harness, e la harness non deve sapere come
sono fatte le animazioni: entrambe rispettano solo i messaggi qui sotto.

---

## 1. `SessionStart` — Unity → Harness

Inviato una volta, quando lo studente avvia il colloquio dal menu.

```json
{
  "version": "0.2",
  "type": "session_start",
  "student_profile_id": "studente-esempio",
  "position_id": "junior-developer",
  "recruiter_id": "it-tech-lead",
  "difficulty": "medio"
}
```

Gli id fanno riferimento ai file in `harness/data/` e `harness/config/`.
In alternativa a `student_profile_id`, la versione 0.2 accetta un profilo dal menu
come `"student_profile": {"first_name":"Luca","course":"ITS","cv":"Testo del CV"}`.
Inviare uno solo dei due campi. Il CV deve contenere da 1 a 12.000 caratteri dopo
la rimozione degli spazi ai bordi. La harness oscura i recapiti prima di inviare il contesto a Gemini.

La libreria supporta anche la versione 0.1 con profili salvati. Tutti i messaggi di
una sessione usano la versione dichiarata in `session_start`.

## 2. `CandidateTurn` — Unity → Harness

La risposta dello studente, già trasformata in testo.

```json
{
  "version": "0.2",
  "type": "candidate_turn",
  "text": "Buongiorno, mi chiamo Luca e ho appena finito il corso ITS...",
  "silence_seconds": 1.4
}
```

| Campo | Tipo | Note |
|---|---|---|
| `text` | string | Testo della risposta. Vuoto se lo studente non ha risposto. |
| `silence_seconds` | number, opzionale | Pausa prima di rispondere (utile per il feedback). |

## 3. `RecruiterTurn` — Harness → Unity

Una battuta del recruiter.

```json
{
  "version": "0.2",
  "type": "recruiter_turn",
  "turn_id": 3,
  "phase": "motivazionale",
  "speech": "Interessante. Cosa ti ha spinto a scegliere proprio lo sviluppo web?",
  "emotion": "interested",
  "gesture": "lean_forward",
  "intensity": 0.6,
  "end_of_interview": false
}
```

| Campo | Tipo | Valori ammessi | Uso in Unity |
|---|---|---|---|
| `turn_id` | int | progressivo da 1 | log / debug |
| `phase` | string | `accoglienza`, `motivazionale`, `tecnica`, `approfondimento`, `chiusura` | UI facoltativa (es. barra di avanzamento) |
| `speech` | string | max ~60 parole, niente markdown/emoji | testo da sintetizzare (TTS) e da cui ricavare il lip sync |
| `emotion` | string | vedi tabella 5.1 | espressione facciale / blend shape |
| `gesture` | string | vedi tabella 5.2 | animazione del corpo |
| `intensity` | number | 0.0 – 1.0 | peso dell'espressione |
| `end_of_interview` | bool | | se `true`, dopo il parlato Unity attende `InterviewEnd` |

## 4. `InterviewEnd` — Harness → Unity

Inviato dopo l'ultima battuta di chiusura. Contiene il feedback scritto da mostrare.

```json
{
  "version": "0.2",
  "type": "interview_end",
  "feedback": {
    "overall_score": 3.6,
    "overall_label": "Buono",
    "summary": "Hai presentato bene il tuo percorso...",
    "criteria": [
      {
        "id": "comunicazione",
        "name": "Comunicazione",
        "score": 4,
        "weight": 0.2,
        "motivation": "Risposte chiare e ben strutturate...",
        "evidence": ["\"Nel progetto finale mi sono occupato di...\""],
        "suggestion": "Prova a chiudere ogni risposta con un risultato concreto."
      }
    ],
    "strengths": ["..."],
    "improvements": ["..."]
  }
}
```

---

## 5. Vocabolario condiviso

Le liste sono **chiuse**: la harness scarta o corregge qualsiasi valore che non è
qui. Il team AR/VR deve avere un'animazione/espressione per ogni voce (anche
riusando la stessa clip per più voci).

### 5.1 `emotion`

| Valore | Significato |
|---|---|
| `neutral` | Espressione di base, attenta |
| `friendly` | Sorriso leggero, accogliente (saluti) |
| `interested` | Sopracciglia leggermente alzate, coinvolto |
| `thoughtful` | Riflessivo, sta valutando la risposta |
| `skeptical` | Leggero dubbio (risposta vaga, va approfondita) |
| `pleased` | Soddisfatto di una buona risposta |
| `serious` | Professionale, concentrato (domande tecniche) |

### 5.2 `gesture`

| Valore | Significato |
|---|---|
| `none` | Nessun gesto, solo idle/parlato |
| `nod` | Annuisce |
| `wave` | Saluto con la mano |
| `handshake` | Porge la mano (accoglienza/chiusura) |
| `hand_open` | Mano aperta, gesto esplicativo mentre parla |
| `lean_forward` | Si sporge in avanti, interesse |
| `lean_back` | Si appoggia allo schienale, ascolto rilassato |
| `take_notes` | Prende appunti |
| `think_chin` | Mano al mento, riflette |

### 5.3 Stati gestiti solo da Unity

Questi stati non arrivano dalla harness: li decide Unity in base al flusso.

| Stato | Quando |
|---|---|
| `idle` | Nessuno parla |
| `listening` | Lo studente sta parlando (cenni leggeri, sguardo sullo studente) |
| `waiting` | In attesa della risposta del modello (es. `take_notes` o `thoughtful` in loop) |
| `speaking` | Durante il TTS del campo `speech` |

---

## 6. Integrazione e responsabilità

- La libreria GEN AI fornisce `InterviewController`, le tre DLL e i dati versionati
  per `StreamingAssets`. Il componente `GenAiInterview.cs` inizializza il client e su Android
  legge il manifesto tramite `UnityWebRequest`. La procedura è descritta in
  [Uso da Unity](../harness/README.md#uso-da-unity).
- L'input di base è testo, compreso quello proveniente da eventuale trascrizione vocale.
  Unity invia `candidate_turn` con la pausa misurata, se disponibile.
- Unity mostra lo stato `waiting` mentre aspetta `StartAsync` o `RespondAsync`, poi
  pronuncia `speech` e applica `emotion`, `gesture` e `intensity`.
  Il limite predefinito per la battuta è 12 secondi, incluse rigenerazioni e nuovi tentativi.
  Se la harness restituisce una battuta di riserva, l'intervista può continuare.
- Dopo il parlato dell'ultima battuta, Unity chiama `EndAsync` e mostra l'attesa del
  feedback. Se la generazione fallisce, il controller conserva la trascrizione e permette
  di ripetere `EndAsync`.

Per chiudere SCRUM-64, GEN AI e AR/VR devono approvare il formato nella stessa PR,
confermare TTS e lip sync in italiano ed eventuale STT, e assegnare un responsabile AR/VR
a ogni emozione e gesto. La libreria consegna `speech` e i metadati, mentre Unity
gestisce audio, animazioni e interfaccia.
