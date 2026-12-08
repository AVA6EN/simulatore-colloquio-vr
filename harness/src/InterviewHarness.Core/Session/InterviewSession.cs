using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using InterviewHarness.Config;
using InterviewHarness.Exchange;
using InterviewHarness.Feedback;
using InterviewHarness.Guardrails;
using InterviewHarness.Llm;
using InterviewHarness.Prompting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace InterviewHarness.Session
{
    public class TranscriptEntry
    {
        public string Speaker { get; set; } = "";   // "recruiter" | "candidate"
        public string Phase { get; set; } = "";
        public string Text { get; set; } = "";
        public double? SilenceSeconds { get; set; }
    }

    /// <summary>Cosa è successo in un turno del recruiter: utile per log, test e valutazioni.</summary>
    public class TurnRecord
    {
        public RecruiterTurn Turn { get; set; } = new RecruiterTurn();
        public List<string> Violations { get; set; } = new List<string>();
        public int Retries { get; set; }
        public bool UsedFallback { get; set; }
        public string? GenerationError { get; set; }
        public long ElapsedMilliseconds { get; set; }
        public long InputTokens { get; set; }
        public long OutputTokens { get; set; }
        public IReadOnlyList<string> WeakPointsBeforeTurn { get; set; } = Array.Empty<string>();
    }

    /// <summary>
    /// Un colloquio. Gestisce le fasi (macchina a stati), il contesto inviato al modello,
    /// i controlli sull'output e produce i messaggi del formato di scambio per Unity.
    /// </summary>
    public class InterviewSession
    {
        public const string ClosingFallbackSpeech =
            "Grazie per il tuo tempo, il colloquio è terminato. A breve riceverai un riscontro scritto. Arrivederci!";

        private const int MaxWeakPoints = 8;

        private readonly HarnessConfig _config;
        private readonly ILlmClient _llm;
        private readonly PromptBuilder _prompts;
        private readonly OutputGuard _guard;
        private readonly PiiRedactor _redactor;
        private readonly string _redactedProfile;
        private readonly SemaphoreSlim _turnGate = new SemaphoreSlim(1);

        private readonly List<LlmMessage> _history = new List<LlmMessage>();
        private readonly List<TranscriptEntry> _transcript = new List<TranscriptEntry>();
        private readonly List<TurnRecord> _turns = new List<TurnRecord>();
        private readonly List<string> _weakPoints = new List<string>();

        private int _phaseIndex;
        private int _turnsInPhase;
        private readonly HashSet<string> _focusedWeakPoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int _questionsInPhase;
        private bool _lastGoalMet;
        private bool _started;

        public SessionSetup Setup { get; }
        public bool IsFinished { get; private set; }
        public string CurrentPhaseId => _config.Phases[_phaseIndex].Id;
        public IReadOnlyList<TranscriptEntry> Transcript => _transcript;
        public IReadOnlyList<TurnRecord> Turns => _turns;
        public IReadOnlyList<string> WeakPoints => _weakPoints;
        /// <summary>Ultimo system prompt inviato (per debug e test).</summary>
        public string LastSystemPrompt { get; private set; } = "";

        public InterviewSession(HarnessConfig config, ILlmClient llm, SessionSetup setup)
        {
            _config = config;
            _llm = llm;
            Setup = setup;
            _prompts = new PromptBuilder(config);
            _guard = new OutputGuard(config.Guardrails);
            _redactor = new PiiRedactor(config.Guardrails.PiiRedaction);
            _redactedProfile = _redactor.Redact($"Corso: {setup.Student.Course}\n\n{setup.Student.Cv}");
        }

        /// <summary>Prima battuta del recruiter (accoglienza).</summary>
        public Task<RecruiterTurn> StartAsync(CancellationToken ct = default) =>
            RunTurnAsync(start: true, "", null, ct);

        /// <summary>Riceve la risposta dello studente e restituisce la battuta successiva del recruiter.</summary>
        public Task<RecruiterTurn> RespondAsync(string candidateText, CancellationToken ct = default) =>
            RunTurnAsync(start: false, (candidateText ?? "").Trim(), null, ct);

        public Task<RecruiterTurn> RespondAsync(CandidateTurn message, CancellationToken ct = default)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            if (message.SilenceSeconds is double seconds && (seconds < 0 || double.IsNaN(seconds) || double.IsInfinity(seconds)))
                throw new HarnessException("silence_seconds deve essere un numero finito maggiore o uguale a zero.");
            return RunTurnAsync(start: false, (message.Text ?? "").Trim(), message.SilenceSeconds, ct);
        }

        /// <summary>Feedback finale secondo la griglia di valutazione.</summary>
        public Task<FeedbackReport> GenerateFeedbackAsync(CancellationToken ct = default) =>
            new FeedbackGenerator(_config, _llm, _prompts).GenerateAsync(Setup, _transcript, ct);

        public async Task<InterviewEnd> EndAsync(CancellationToken ct = default) =>
            new InterviewEnd { Feedback = await GenerateFeedbackAsync(ct).ConfigureAwait(false) };

        // ------------------------------------------------------------------

        private async Task<RecruiterTurn> RunTurnAsync(bool start, string candidateText, double? silenceSeconds, CancellationToken ct)
        {
            await _turnGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (start && _started) throw new HarnessException("Il colloquio è già iniziato.");
                if (!start && !_started) throw new HarnessException("Chiama StartAsync prima di RespondAsync.");
                if (IsFinished) throw new HarnessException("Il colloquio è già terminato.");

                var phaseState = (_phaseIndex, _turnsInPhase, _questionsInPhase, _lastGoalMet);
                int historyIndex = _history.Count;
                int transcriptIndex = _transcript.Count;
                if (start)
                {
                    string name = _redactor.Redact(Setup.Student.FirstName);
                    _history.Add(new LlmMessage(LlmRole.User,
                        $"[Il candidato {name} entra nella stanza e si siede davanti a te. Inizia il colloquio.]"));
                }
                else
                {
                    string text = _redactor.Redact(candidateText);
                    _transcript.Add(new TranscriptEntry
                    {
                        Speaker = "candidate", Phase = CurrentPhaseId, Text = text, SilenceSeconds = silenceSeconds,
                    });
                    _history.Add(new LlmMessage(LlmRole.User,
                        string.IsNullOrEmpty(text) ? "[Il candidato resta in silenzio e non risponde.]" : text));
                    AdvancePhaseIfNeeded();
                }

                try
                {
                    var turn = await GenerateTurnAsync(ct).ConfigureAwait(false);
                    _started = true;
                    return turn;
                }
                catch
                {
                    (_phaseIndex, _turnsInPhase, _questionsInPhase, _lastGoalMet) = phaseState;
                    _history.RemoveRange(historyIndex, _history.Count - historyIndex);
                    _transcript.RemoveRange(transcriptIndex, _transcript.Count - transcriptIndex);
                    throw;
                }
            }
            finally
            {
                _turnGate.Release();
            }
        }

        private (int min, int max) CurrentLimits() =>
            PromptBuilder.PhaseLimits(_config.Phases[_phaseIndex], Setup.Difficulty);

        private bool IsLastPhase => _phaseIndex == _config.Phases.Count - 1;

        /// <summary>
        /// La harness decide il passaggio di fase: si avanza se il modello ha segnalato l'obiettivo
        /// raggiunto (e sono state fatte abbastanza domande) oppure al limite di battute.
        /// </summary>
        private void AdvancePhaseIfNeeded()
        {
            if (IsLastPhase) return;
            var (min, max) = CurrentLimits();
            bool goalReached = _lastGoalMet && _questionsInPhase >= min;
            if (goalReached || _turnsInPhase >= max)
            {
                _phaseIndex++;
                _questionsInPhase = 0;
                _turnsInPhase = 0;
                _lastGoalMet = false;
            }
        }

        private async Task<RecruiterTurn> GenerateTurnAsync(CancellationToken ct)
        {
            var phase = _config.Phases[_phaseIndex];
            var (min, max) = CurrentLimits();
            bool forcedFinal = IsLastPhase && _turnsInPhase >= max - 1;

            string system = _prompts.BuildRecruiterSystem(Setup, _redactedProfile,
                new PhaseState { PhaseIndex = _phaseIndex, QuestionsAsked = _questionsInPhase, MinQuestions = min, MaxQuestions = max },
                _weakPoints);
            string? focus = FocusWeakPoint(phase);
            if (focus != null)
                system += "\n\n# Punto da riprendere in questa battuta\n\n" + focus +
                          "\n\nRiprendilo nominando l'argomento con parole sue e chiedi un esempio concreto " +
                          "(situazione, azione, risultato) o, se ha detto di non saperlo, come colmerebbe la lacuna.";
            if (forcedFinal)
                system += "\n\n# Nota\n\nQuesta è la tua ULTIMA battuta: ringrazia il candidato, spiega che riceverà un riscontro scritto " +
                          "e congedalo con «arrivederci». Non fare domande. Imposta `phase_goal_met` a true.";
            system = _redactor.Redact(system);
            LastSystemPrompt = system;

            var record = new TurnRecord { WeakPointsBeforeTurn = _weakPoints.ToArray() };
            var elapsed = Stopwatch.StartNew();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(_config.Settings.TurnTimeoutSeconds));
            RecruiterModelOutput? accepted = null;
            string? lastRaw = null;
            List<GuardViolation> violations = new List<GuardViolation>();

            for (int attempt = 0; attempt <= _config.Settings.MaxGuardRetries; attempt++)
            {
                var messages = new List<LlmMessage>(_history);
                if (attempt > 0 && lastRaw != null)
                {
                    messages.Add(new LlmMessage(LlmRole.Assistant, lastRaw));
                    messages.Add(new LlmMessage(LlmRole.User,
                        "[Nota per il recruiter, non detta dal candidato: la battuta precedente non rispetta le regole. " +
                        string.Join(" ", violations.Select(v => v.Message)) +
                        " Riscrivi la battuta rispondendo all'ultimo intervento del candidato, senza scusarti e senza riferimenti a questa nota.]"));
                }

                LlmResponse response;
                try
                {
                    response = await _llm.CompleteAsync(new LlmRequest
                    {
                        Purpose = "recruiter_turn",
                        Model = _config.Settings.Model,
                        System = system,
                        Messages = messages,
                        MaxTokens = _config.Settings.TurnMaxTokens,
                        Effort = _config.Settings.TurnEffort,
                        JsonSchema = OutputSchemas.RecruiterTurn(ExchangeVocabulary.Emotions, ExchangeVocabulary.Gestures),
                    }, deadline.Token).ConfigureAwait(false);
                    deadline.Token.ThrowIfCancellationRequested();
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    record.GenerationError = "Il servizio non ha risposto in tempo.";
                    break;
                }
                catch (HttpRequestException)
                {
                    record.GenerationError = "Connessione al servizio non disponibile.";
                    break;
                }
                catch (HarnessException ex)
                {
                    record.GenerationError = _redactor.Redact(ex.Message);
                    break;
                }

                record.InputTokens += response.InputTokens;
                record.OutputTokens += response.OutputTokens;
                var parsed = TryParse(response.Text);
                if (parsed == null)
                {
                    lastRaw = "{}";
                    violations = new List<GuardViolation> { new GuardViolation("invalid_json", "La risposta non è un oggetto JSON valido nel formato richiesto.") };
                }
                else
                {
                    OutputGuard.Sanitize(parsed, phase.DefaultEmotion);
                    parsed.Speech = _redactor.Redact(parsed.Speech);
                    parsed.WeakPoints = parsed.WeakPoints.Select(_redactor.Redact).ToList();
                    lastRaw = Serialize(parsed);
                    violations = _guard.Check(parsed);
                    if (forcedFinal && !IsFarewell(parsed))
                        violations.Add(new GuardViolation("missing_conclusion", "Chiudi il colloquio con un congedo, senza domande."));
                    // Visto nelle eval reali: se il candidato dice "nessuna domanda, grazie" a metà colloquio,
                    // il recruiter si congeda in anticipo. Solo la fase di chiusura può salutare.
                    if (!IsLastPhase && OutputGuard.LooksLikeClosing(parsed.Speech))
                        violations.Add(new GuardViolation("premature_closing",
                            $"Siamo ancora nella fase \"{phase.Name}\": non congedarti e non dire che il colloquio è finito. " +
                            "Reagisci brevemente e fai la domanda successiva."));
                }

                record.Violations.AddRange(violations.Select(v => v.Code));
                if (violations.Count == 0) { accepted = parsed; break; }
                if (attempt < _config.Settings.MaxGuardRetries) record.Retries++;
            }

            ct.ThrowIfCancellationRequested();
            if (accepted == null)
            {
                record.UsedFallback = true;
                accepted = new RecruiterModelOutput
                {
                    Speech = forcedFinal ? ClosingFallbackSpeech :
                        FallbackFor(phase),
                    Emotion = phase.DefaultEmotion,
                    Gesture = forcedFinal ? "wave" : "nod",
                    Intensity = 0.4,
                    PhaseGoalMet = forcedFinal,
                };
            }

            _turnsInPhase++;
            _questionsInPhase += OutputGuard.CountQuestions(accepted.Speech);
            _lastGoalMet = accepted.PhaseGoalMet;
            MergeWeakPoints(accepted.WeakPoints);

            // Nell'ultima fase il colloquio finisce quando il recruiter si congeda
            // (obiettivo raggiunto e nessuna domanda nella battuta) o al massimo di battute.
            bool end = IsLastPhase && (forcedFinal ||
                (_turnsInPhase >= min && IsFarewell(accepted)));
            if (accepted.Gesture != "none" && _turns.Count >= 2 &&
                _turns[_turns.Count - 1].Turn.Gesture == accepted.Gesture &&
                _turns[_turns.Count - 2].Turn.Gesture == accepted.Gesture)
                accepted.Gesture = "none";

            var turn = new RecruiterTurn
            {
                TurnId = _turns.Count + 1,
                Phase = phase.Id,
                Speech = accepted.Speech,
                Emotion = accepted.Emotion,
                Gesture = accepted.Gesture,
                Intensity = accepted.Intensity,
                EndOfInterview = end,
            };
            record.Turn = turn;
            record.ElapsedMilliseconds = elapsed.ElapsedMilliseconds;
            _turns.Add(record);
            IsFinished = end;

            _history.Add(new LlmMessage(LlmRole.Assistant, Serialize(accepted)));
            _transcript.Add(new TranscriptEntry { Speaker = "recruiter", Phase = phase.Id, Text = accepted.Speech });
            return turn;
        }

        private void MergeWeakPoints(IEnumerable<string> newPoints)
        {
            foreach (var p in newPoints)
            {
                string redacted = _redactor.Redact(p);
                if (_weakPoints.Any(w => string.Equals(w, redacted, StringComparison.OrdinalIgnoreCase))) continue;
                _weakPoints.Add(redacted);
            }
            while (_weakPoints.Count > MaxWeakPoints) _weakPoints.RemoveAt(0);
        }

        /// <summary>
        /// Punto debole da riprendere nella prossima battuta di una fase con focus_weak_points:
        /// il più recente non ancora usato (le ultime fasi sono le più legate alla posizione).
        /// </summary>
        private string? FocusWeakPoint(PhaseConfig phase)
        {
            if (!phase.FocusWeakPoints) return null;
            string? point = _weakPoints.LastOrDefault(w => !_focusedWeakPoints.Contains(w));
            if (point != null) _focusedWeakPoints.Add(point);
            return point;
        }

        /// <summary>
        /// Battuta di riserva della fase; se l'ultima battuta era già quella, usa la riserva generica
        /// per non far ripetere all'avatar la stessa frase due volte di fila.
        /// </summary>
        private string FallbackFor(PhaseConfig phase)
        {
            string speech = string.IsNullOrWhiteSpace(phase.FallbackSpeech) ? _config.Guardrails.FallbackSpeech : phase.FallbackSpeech;
            if (_turns.Count > 0 && string.Equals(_turns[_turns.Count - 1].Turn.Speech, speech, StringComparison.Ordinal))
                speech = _config.Guardrails.FallbackSpeech;
            return speech;
        }

        private static bool IsFarewell(RecruiterModelOutput output)
        {
            if (!output.PhaseGoalMet || OutputGuard.CountQuestions(output.Speech) > 0) return false;
            return output.Speech.IndexOf("arrivederci", StringComparison.OrdinalIgnoreCase) >= 0 ||
                output.Speech.IndexOf("buona giornata", StringComparison.OrdinalIgnoreCase) >= 0 ||
                output.Speech.IndexOf("buona serata", StringComparison.OrdinalIgnoreCase) >= 0 ||
                output.Speech.IndexOf("buon proseguimento", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Legge il JSON del modello; tollera eventuali ```json ... ``` attorno.</summary>
        public static RecruiterModelOutput? TryParse(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            int start = raw.IndexOf('{');
            int end = raw.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            try
            {
                var obj = JObject.Parse(raw.Substring(start, end - start + 1));
                return new RecruiterModelOutput
                {
                    Speech = obj["speech"] is JValue { Type: JTokenType.String } speech ? (string)speech! : "",
                    Emotion = obj["emotion"] is JValue { Type: JTokenType.String } emotion ? (string)emotion! : "neutral",
                    Gesture = obj["gesture"] is JValue { Type: JTokenType.String } gesture ? (string)gesture! : "none",
                    Intensity = obj["intensity"]?.Type == JTokenType.Float || obj["intensity"]?.Type == JTokenType.Integer
                        ? (double)obj["intensity"]! : 0.5,
                    PhaseGoalMet = obj["phase_goal_met"]?.Type == JTokenType.Boolean && (bool)obj["phase_goal_met"]!,
                    WeakPoints = obj["weak_points"] is JArray arr
                        ? arr.Where(t => t.Type == JTokenType.String).Select(t => t.ToString()).ToList()
                        : new List<string>(),
                };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string Serialize(RecruiterModelOutput o) => new JObject
        {
            ["speech"] = o.Speech,
            ["emotion"] = o.Emotion,
            ["gesture"] = o.Gesture,
            ["intensity"] = o.Intensity,
            ["phase_goal_met"] = o.PhaseGoalMet,
            ["weak_points"] = new JArray(o.WeakPoints.Cast<object>().ToArray()),
        }.ToString(Formatting.None);
    }
}
