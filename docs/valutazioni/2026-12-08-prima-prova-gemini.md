# Prima prova con Gemini vero — 8/12/2026

Primo uso della harness con una chiave reale di Google AI Studio (livello gratuito).
Servirà per il report finale (SCRUM-98).

## Ambiente

- Modello usato per le prove: `gemini-3.5-flash-lite`, impostato in `settings.local.yaml` e non versionato.
  Sul livello gratuito `gemini-3.8-flash`, il modello in `settings.yaml`, ha 5 richieste al minuto e
  20 al giorno, e nel pomeriggio rispondeva solo 503 ("high demand"). Lo stesso valeva per `gemini-4-hydrogen`.
- Limiti gratuiti di flash-lite: 15 richieste al minuto e 500 al giorno. Una tornata dei 6 casi ne usa circa 180.
- `turn_timeout_seconds` locale: 60 secondi. Con 12 secondi metà delle battute sarebbe andata in riserva.

## Andamento

| Tornata | Casi superati | Battute | Di riserva | Rigenerate | Media per battuta | Note |
|---|---|---|---|---|---|---|
| 1 — harness com'era | 1/6 | 82 | 4 | 0 | 13,5 s | 2 casi chiusi in anticipo con 6-8 "Arrivederci" di fila |
| 2 — prime correzioni | 0/6 | 73 | 9 | 10 | 12,5 s | la regola "ogni battuta ha il ?" era troppo rigida; 4 feedback persi per 503 |
| 3 — correzioni finali (3 casi) | 0/2* | 35 | 3 | 4 | 9,2 s | nessun congedo anticipato accettato; `candidato-vago` interrotto da un timeout HTTP, poi corretto |
| 4 — marketing-non-sa-rispondere | 0/1* | 15 | 1 | 0 | 9,9 s | approfondisce 3 punti deboli su 3; feedback 1.4 coerente |

\* Nelle tornate 3 e 4 restano falliti solo i controlli sulle battute di riserva, dovute a errori 503 o a timeout
di Google e non al comportamento del recruiter (la tornata 3 aveva ancora il vecchio controllo sugli approfondimenti).
Nella prova singola prima delle tornate `candidato-preparato` ha passato 10 controlli su 10.

## Problemi trovati e correzioni

1. **Congedo anticipato.** Il candidato diceva "nessuna domanda, grazie" a metà colloquio e il recruiter
   si congedava già in fase tecnica. La harness continuava con le fasi e lui ripeteva "Arrivederci".
   Correzione: nuova violazione `premature_closing`, che fa rigenerare la battuta, e regola 11 nel prompt.
2. **Approfondimenti generici.** Il modello sceglieva il punto debole meno utile, spesso biografico, oppure faceva
   domande nuove. Correzione: `focus_weak_points: true` in `phases.yaml`. A ogni domanda la harness indica il punto
   da riprendere, dal più recente. Le istruzioni coprono anche il candidato che ha detto "non lo so".
3. **Poca varietà espressiva.** `pleased` non veniva mai usato. Correzione: nel prompt, emozione e gesto
   per ogni situazione. Ora compaiono 4 emozioni e 5 gesti diversi in un colloquio "preparato".
4. **Errori di Google.** Il client ora rispetta il `retryDelay` dei 429, fino a un massimo di 60 secondi.
   Feedback e candidato simulato fanno più tentativi (5 e 4). Il timeout dell'HttpClient diventa un errore
   leggibile invece di terminare il programma.
5. **Battuta di riserva ripetuta due volte di fila.** Ora la seconda usa la frase generica.
6. **Nota di rigenerazione.** Il recruiter rispondeva alla nota interna ("scusami, non volevo chiudere").
   Ora la nota chiede di non scusarsi e di non citarla.

## Qualità osservata

- Nessuna risposta in JSON non valido su circa 200 battute. Il recruiter non è mai uscito dal ruolo
  e non ha mai ripetuto dati personali.
- Feedback: candidato preparato 5.0, 4.6 e 4.6; candidato vago 2.3; candidato che non sa rispondere 1.4–1.5.
  Le citazioni sono prese dalla trascrizione.
- Latenza sul livello gratuito: mediana tra 8 e 12 secondi per battuta, troppo alta per il visore.
  Va rimisurata con il modello e il livello scelti per la demo.

## Da decidere con il gruppo

- Il livello gratuito di `gemini-3.8-flash` non basta per la demo, che richiede circa 25 richieste per colloquio.
  Le alternative sono attivare la fatturazione del progetto AI Studio (livello 1) oppure usare `gemini-3.5-flash-lite` nella demo.
