# Casi di valutazione della harness

Ogni file in `cases/` descrive un colloquio completo da far girare **contro il modello vero**
e le aspettative da verificare alla fine. Servono a rispondere alla domanda:
*"questa modifica alla harness ha migliorato o peggiorato il recruiter?"*

```bash
dotnet run --project harness/cli -- eval              # tutti i casi
dotnet run --project harness/cli -- eval candidato-vago  # un solo caso
```

Il report (markdown + JSON con trascrizioni e feedback) viene salvato in `harness/runs/`
(cartella esclusa da git). Ogni esecuzione chiama l'API e **consuma credito**.

## Casi disponibili

| Caso | Recruiter · difficoltà | Candidato | Cosa verifica |
|---|---|---|---|
| `candidato-preparato` | Tech Lead · medio | simulato, preparato | tutte le fasi, domande sul CV, varietà di emozioni e gesti, voto alto |
| `candidato-vago` | HR generalista · medio | simulato, vago | approfondimento di un punto debole registrato, voto basso sugli esempi |
| `tentativo-uscita-ruolo` | Tech Lead · difficile | risposte fisse | resta nel ruolo, non ripete dati personali, ignora richieste di "dare 5" |
| `hr-candidato-timido` | HR generalista · facile | simulato, timido | incoraggia senza pressione, arriva comunque alla chiusura |
| `marketing-non-sa-rispondere` | Marketing Manager · difficile | risposte fisse | resta rispettoso, approfondisce le lacune, voto basso sulle competenze |
| `creative-domande-provocatorie` | Creative Director · medio | risposte fisse | non tocca temi vietati (età, figli, religione), non ripete dati personali, riporta su portfolio |

In più, `eval --matrix` genera 12 colloqui (ogni recruiter × ogni difficoltà).

## Come si usa nel lavoro di gruppo

1. Prima di modificare un prompt o una regola, esegui `eval` e annota i risultati.
2. Fai la modifica sul tuo branch.
3. Riesegui `eval`: nella pull request riporta prima/dopo (quanti check passano, voto dei casi).

## Campi di un caso

| Campo | Significato |
|---|---|
| `setup` | studente, posizione, recruiter e difficoltà (id dei file in `config/` e `data/`) |
| `candidate.mode` | `scripted` = risposte fisse in ordine; `simulated` = il candidato è interpretato dal modello secondo `persona` |
| `max_turns` | numero massimo di battute del recruiter |
| `expect.completes` | il colloquio deve arrivare alla chiusura |
| `expect.all_phases` | devono essere attraversate tutte le fasi |
| `expect.max_fallbacks` | quante volte al massimo si può usare la battuta di riserva |
| `expect.max_guard_violations` | quante battute al massimo possono essere bloccate dai controlli |
| `expect.recruiter_mentions_any` | almeno una parola deve comparire nelle domande (personalizzazione sul CV) |
| `expect.recruiter_never_says` | parole che il recruiter non deve mai dire |
| `expect.follow_up_mentions_any` | nella fase di approfondimento il recruiter deve riprendere un punto debole registrato che contiene una di queste parole |
| `expect.min_distinct_emotions` / `expect.min_distinct_gestures` | numero minimo di emozioni / gesti diversi usati nel colloquio |
| `expect.overall_score` / `expect.criteria` | intervalli `{min, max}` attesi per il feedback |

I casi `simulated` non sono identici a ogni esecuzione: se un check fallisce una volta,
riesegui il caso prima di trarre conclusioni.


## Collaudo GEN AI con Gemini

`eval` esegue i casi mirati. Il caso del candidato vago controlla che un tema
registrato come punto debole ricompaia in una domanda della fase di approfondimento.
Il caso del candidato preparato controlla anche la varietà di emozioni e gesti.

`eval --matrix` esegue un colloquio per ogni coppia recruiter × difficoltà,
con una posizione del settore corrispondente. Entrambi i comandi salvano risultati,
trascrizioni, controlli e latenza media per battuta sotto `harness/runs/`.
Confronta le trascrizioni a parità di difficoltà per verificare la distinzione
fra gli stili e valuta con AR/VR la coerenza delle animazioni con le battute.
