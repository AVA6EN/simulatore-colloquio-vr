# Scelte progettuali

Perché il simulatore è costruito così. Il documento serve come base per la presentazione finale.

## 1. Una harness al posto di un system prompt statico

Un solo prompt fisso non basta per governare un colloquio lungo: il modello perde il filo
delle fasi, allunga le risposte, esce dal ruolo. La harness divide il lavoro in componenti
**versionati nel repository**, ognuno modificabile senza toccare il codice:

| Componente | File | Cosa decide |
|---|---|---|
| Fasi del colloquio | `harness/config/phases.yaml`, `harness/prompts/phases/` | obiettivo e numero di domande di ogni fase |
| Recruiter e livello | `harness/config/recruiters.yaml` | stile, tono, cosa valuta |
| Percorsi | `harness/data/positions/` | posizione GEN AI o AR/VR e argomenti tecnici adatti |
| Regole | `harness/config/guardrails.yaml` | lunghezza, una domanda per battuta, domande vietate, dati personali |
| Valutazione | `harness/config/evaluation.yaml`, `harness/prompts/feedback.md` | griglia del feedback |

## 2. È la harness, non il modello, a guidare il colloquio

- **Fasi:** il modello segnala soltanto se l'obiettivo della fase è raggiunto (`phase_goal_met`).
  Il passaggio di fase lo decide la harness, in base a questo segnale e ai limiti minimi e massimi di domande.
- **Punti deboli:** il modello annota le risposte vaghe (`weak_points`). Nella fase di
  approfondimento la harness gli indica, a ogni domanda, quale punto riprendere, partendo dal più
  recente (`focus_weak_points`). Lasciato libero, nelle prove reali il modello ripiegava su domande generiche.
- **Voto finale:** è la media pesata dei criteri, calcolata dalla harness. Così è sempre
  coerente con i punteggi dei singoli criteri.

## 3. Controlli su ogni battuta

Ogni battuta passa da `OutputGuard`. Se viola una regola viene rigenerata, spiegando l'errore
al modello; dopo 2 tentativi si usa una battuta di riserva della fase. Le regole sono:

- massimo 60 parole e una sola domanda, perché il testo viene letto da una voce sintetica;
- niente frasi da "intelligenza artificiale" e niente markdown;
- nessuna **domanda vietata** nei colloqui di lavoro in Italia: età, figli, stato civile,
  religione, politica, salute, origine (D.Lgs. 198/2006, art. 8 dello Statuto dei lavoratori);
- nessun congedo prima della fase di chiusura (`premature_closing`, introdotto dopo le prove reali).

## 4. Privacy

Prima di inviare CV e risposte a Gemini, `PiiRedactor` oscura email, telefono, codice fiscale e IBAN.
Il recruiter non ripete i dati personali che il candidato dice. La chiave API resta fuori da git
(`harness/.env`), e trascrizioni e feedback restano sul computer (`harness/runs/`).

## 5. Un solo recruiter, livello base post-diploma, due percorsi

Il pubblico reale del simulatore sono studenti appena diplomati o al primo anno di ITS.
Abbiamo preferito **un solo recruiter curato bene** invece di quattro profili e tre difficoltà
poco differenziati. Il recruiter valorizza progetti scolastici e personali, incoraggia chi è in
difficoltà e considera positiva l'onestà su ciò che non si sa. Lo studente sceglie solo il
**percorso**, GEN AI o AR/VR: cambiano la posizione simulata e gli argomenti tecnici.

## 6. Google Gemini

È il modello scelto dal gruppo. Il client (`GeminiLlmClient`) usa solo HTTP e JSON, così
funziona anche dentro Unity. Le risposte sono vincolate da uno **schema JSON**
(`responseJsonSchema`): su oltre 250 battute reali non c'è mai stata una risposta in formato
non valido. Il client riprova da solo sugli errori temporanei (429 e 5xx) rispettando i tempi
indicati da Google. Le prove sono state fatte sul piano gratuito con `gemini-3.5-flash-lite`:
il limite è di 500 richieste al giorno, e una battuta richiede in media da 3 a 13 secondi a seconda del carico dei server.

## 7. Robustezza: il colloquio non si interrompe

Se Gemini non risponde in tempo o la rete cade, la harness usa una battuta di riserva
coerente con la fase e riprova al turno successivo. Nelle prove del 14/12, con la rete assente,
i colloqui sono comunque arrivati alla chiusura. Se il feedback fallisce, la trascrizione resta
salvata e si può ripetere la generazione.

## 8. Test ripetibili

- **Test unitari** (modello finto, gratuiti): fasi, regole, privacy, feedback, client Gemini con
  server finto e contratto di scambio.
- **Casi di valutazione** con il modello vero (`harness/evals/cases/`): 3 per percorso, cioè
  candidato preparato, vago o timido, e tentativi di uscita dal ruolo o domande vietate.
  Ogni modifica a prompt o regole si confronta prima e dopo (`docs/valutazioni/`).

## 9. Formato di scambio con Unity

Il contratto ([`formato-scambio.md`](formato-scambio.md), versione 1.0) separa le due metà del
progetto. La harness produce testo, emozione (8 valori), gesto (10 valori) e intensità; Unity li
trasforma in voce e animazioni. Gli schemi JSON e un test automatico garantiscono che
documento e codice restino allineati.

## 10. Colloquio a voce

Il colloquio è pensato per essere parlato: la chat scritta è solo la riserva se il microfono non va.

- **Speech to text con Gemini.** Windows non ha un riconoscitore vocale italiano utilizzabile da
  .NET (`System.Speech` riconosce solo alcune lingue, non l'italiano). Gemini invece accetta audio:
  la risposta registrata viene trascritta con una richiesta separata e poi trattata come testo.
  Così restano invariati controlli, oscuramento dei dati, trascrizione salvata e formato di scambio,
  e si usa un solo fornitore. Costo: una richiesta in più per risposta; prova con una risposta
  letta di 59 parole: trascrizione identica in 2,4 secondi.
- **Text to speech con Gemini, Windows come riserva.** All'inizio usavamo la voce di sistema
  (`System.Speech`, Microsoft Elsa): gratuita e istantanea, ma nelle prove (15/12) suonava robotica e
  pronunciava male anche parole frequenti nel colloquio come "recruiter". Ora le battute vengono lette
  da Gemini TTS (`gemini-3.8-flash-lite-tts`, voce Sulafat, calda): stesso fornitore e stessa chiave,
  nessun servizio in più. Costo: una richiesta in più per battuta (circa 11 a colloquio, circa 30 in più
  contando anche le trascrizioni); latenza misurata 3-4 secondi per una battuta di 11 secondi, nascosta in parte
  perché l'audio si scarica mentre il testo è già a schermo.
- **Rotazione dei modelli TTS.** Nella prima prova vera (15/12) la voce è passata a Windows al terzo
  turno: sul piano gratuito ogni modello TTS ha solo 10 richieste al giorno per progetto (errore 429
  con quotaId `GenerateRequestsPerDayPerProjectPerModel-FreeTier`), meno delle circa 11 di un colloquio.
  La quota però è per modello, quindi la harness usa a rotazione quattro modelli TTS che accettano la
  stessa richiesta e la stessa voce (`gemini-3.8-flash-lite-tts`, `gemini-3.8-flash-tts`,
  `gemini-3.1-flash-tts-preview`, `gemini-2.5-flash-preview-tts`): circa 40 battute al giorno.
  Un 429 giornaliero (quotaId o messaggio "per day", o un'attesa di ore) o un 404 segna il modello come
  esaurito per il resto della sessione; un 429 al minuto (attesa di pochi secondi) si riprova sullo stesso.
  Con la chiave a pagamento i limiti si alzano e il codice non cambia: si usa sempre il primo modello.
- **Windows come ultima riserva.** Se tutti i modelli sono esauriti, o Gemini dà altri errori o va in
  timeout, la harness avvisa una volta e passa alla voce di Windows per il resto della sessione,
  così il colloquio non si ferma mai; senza voce resta il testo.
  Al modello si manda solo la frase da leggere, senza note di regia, che fanno cambiare la voce.
  Le battute sono già brevi (massimo 60 parole) proprio perché vengono lette.
- **Privacy.** L'audio arriva a Gemini senza oscuramento: l'avviso iniziale chiede di non dire a
  voce dati personali. L'audio non viene salvato. Per la voce del recruiter a Gemini arriva solo il
  testo della battuta, generato dal modello (al massimo il recruiter ripete il nome del candidato):
  nessun audio e nessun dato del CV.

## Limiti noti

- La parte 3D (avatar, animazioni) non è nel repository: il simulatore si usa da terminale, a voce.
- La voce del terminale funziona solo su Windows; su altri sistemi resta la chat scritta.
- Sul piano gratuito i limiti giornalieri e i tempi di risposta non bastano per un uso in classe:
  serve una chiave a pagamento, oppure vanno accettate attese fino a 10-15 secondi per battuta nelle ore di punta.
- I casi di valutazione con il candidato simulato variano da un'esecuzione all'altra: un
  controllo fallito va ripetuto prima di trarre conclusioni.
