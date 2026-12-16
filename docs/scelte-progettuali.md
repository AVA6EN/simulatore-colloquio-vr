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

## 11. Dashboard web locale

Per la demo e per il gruppo le funzioni erano sparse tra comandi, file di configurazione e cartella
`runs/`. La dashboard (`harness/web`) le raccoglie in una pagina, senza cambiare la CLI.

- **ASP.NET Core nello stesso repository.** La harness è in C#: la dashboard usa direttamente
  `InterviewHarness.Core`, senza riscrivere niente in un altro linguaggio. Il frontend è HTML, CSS e
  JavaScript senza passaggio di build e senza librerie esterne o CDN: basta `dotnet run`, nessun
  Node da installare, e funziona anche offline (tranne le chiamate a Gemini).
- **Solo locale.** Ascolta su `localhost`, accetta solo host locali, nessun CORS e nessun login:
  è uno strumento per chi siede al computer, non un servizio da esporre.
- **Richieste da altri siti rifiutate.** Ascoltare solo su localhost non basta: una qualsiasi pagina
  web aperta nello stesso browser può inviare richieste a `localhost:5080`. Per questo le richieste che
  modificano qualcosa devono arrivare dalla dashboard stessa (`Sec-Fetch-Site` same-origin, oppure
  `Origin` con lo stesso host e porta), altrimenti 403; la trascrizione accetta solo `audio/wav`.
  Le richieste senza questi header (curl, test) passano, perché non vengono da un browser.
- **La chiave resta sul server.** `GEMINI_API_KEY` si legge come nella CLI (ambiente o `harness/.env`);
  la dashboard dice solo se c'è (sì/no). Il browser parla con il server locale, mai con Google:
  la chiave non compare in risposte, pagine, log o file (un test lo controlla).
- **Dati inviati a Gemini.** Gli stessi della CLI: le battute e il CV dopo l'oscuramento di email,
  telefono, codice fiscale e IBAN; l'audio delle risposte a voce per la trascrizione; il testo
  delle battute della recruiter per la voce. La pagina del nuovo colloquio avvisa che indirizzo e
  data di nascita NON vengono oscurati e mostra il CV come lo vede il modello.
- **Microfono e voce nel browser.** L'audio si registra nel browser e si converte in WAV 16 kHz come
  in CLI; la voce Gemini si suona nel browser, con la sintesi vocale del browser come ultima riserva.
  Così la dashboard non dipende da NAudio e da Windows.
- **Modalità demo.** Modello e voce finti per provare e collaudare l'interfaccia senza consumare la
  quota gratuita (10 richieste TTS al giorno per modello), con una barra che lo dichiara sempre.
  La voce finta è silenziosa (audio di silenzio lungo quanto la frase) e in demo non si usa la voce
  del browser. I file salvati in demo sono segnati (`"demo": true`) e la cronologia li nasconde di
  default quando la dashboard lavora con il modello vero, per non scambiarli per colloqui reali.
- **La riserva della voce non è un errore.** Quando i modelli TTS sono esauriti il server risponde 200
  con `{riserva: true}` invece di un codice di errore: è un esito previsto, e il browser lo distingue
  dall'audio guardando il tipo di contenuto.
- **Impostazioni modificate senza perdere niente.** `settings.local.yaml` è un file scritto a mano:
  la dashboard cambia solo le righe delle chiavi che gestisce e lascia commenti e altre chiavi; la
  prima volta ne salva una copia (`settings.local.yaml.bak`, esclusa da git).

### 11.1 Da pannello di prova a pagina di avvio di Unity (15/12)

Il lavoro finale si presenta con l'avatar nella stanza virtuale, non con una chat in una pagina web.
La dashboard con sette pagine era utile a noi per collaudare la harness, ma per il candidato erano
troppe cose. Ora, di default, è **una sola pagina**: posizione, nome, CV in PDF e "Avvia colloquio",
che lancia la build di Unity con i dati già pronti; il colloquio poi si svolge tutto in Unity, che usa
direttamente `InterviewHarness.Core`.

- **Le pagine di prova restano, dietro `--strumenti`.** Servono a noi per provare prompt, voce e
  valutazioni senza Unity. Senza il flag le loro API rispondono 404, così la pagina di avvio non
  espone niente che il candidato non debba usare. `--demo` da solo non le abilita: demo e strumenti
  sono due scelte diverse (provare l'avvio senza Unity, oppure lavorare sulla harness).
- **Un file, non un canale.** La dashboard passa la sessione a Unity con un file JSON e l'argomento
  `-harness-sessione`, non con un server o una porta: Unity non deve sapere che la dashboard esiste,
  e il file è un `SessionStart` 1.0, lo stesso messaggio del contratto, che Unity passa così com'è a
  `InterviewController.StartAsync`. Nessun formato nuovo da mantenere (per questo il file non ha campi
  in più come la data: lo schema non li ammette).
- **Il browser non sceglie cosa lanciare.** Il percorso dell'eseguibile viene solo da `unity_exe`
  (impostazioni locali) o da `HARNESS_UNITY_EXE`; la richiesta di avvio contiene solo i dati del
  candidato. Il processo parte senza shell e con gli argomenti separati (`ArgumentList`), quindi un
  nome o un percorso con spazi o caratteri strani non può diventare un comando. Il salvataggio del
  percorso accetta solo un `.exe` esistente con percorso assoluto, ed è protetto come le altre
  richieste dal controllo anti cross-site.
- **La chiave nell'ambiente del processo.** `GEMINI_API_KEY` arriva a Unity come variabile d'ambiente,
  che il componente `GenAiInterview` legge già: mai negli argomenti (visibili a chiunque elenchi i
  processi), nel file o nelle risposte.
- **Solo PDF.** Il candidato ha il CV in PDF; il testo incollato e i profili di esempio restano negli
  strumenti. Il tipo si controlla dall'intestazione `%PDF`, e gli errori tipici (scansione senza
  testo, file protetto, troppo grande o troppo lungo) si spiegano sotto il campo.
- **Lo stato è il processo.** "In corso" finché il processo Unity è aperto, controllato con un polling
  leggero; un solo Unity alla volta. Così Unity non deve comunicare niente alla dashboard.

## Limiti noti

- La parte 3D (avatar, animazioni) non è in questo repository: la dashboard la lancia come eseguibile esterno; senza la build di Unity il simulatore si prova da terminale o con `--strumenti`.
- La voce del terminale funziona solo su Windows; su altri sistemi resta la chat scritta.
- Sul piano gratuito i limiti giornalieri e i tempi di risposta non bastano per un uso in classe:
  serve una chiave a pagamento, oppure vanno accettate attese fino a 10-15 secondi per battuta nelle ore di punta.
- I casi di valutazione con il candidato simulato variano da un'esecuzione all'altra: un
  controllo fallito va ripetuto prima di trarre conclusioni.
