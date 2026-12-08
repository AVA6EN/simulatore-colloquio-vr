using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using InterviewHarness.Config;
using InterviewHarness.Exchange;
using InterviewHarness.Guardrails;
using InterviewHarness.Llm;
using InterviewHarness.Prompting;
using InterviewHarness.Session;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace InterviewHarness.Feedback
{
    /// <summary>
    /// Genera il feedback finale secondo la griglia in config/evaluation.yaml.
    /// Il modello assegna punteggio, motivazione ed evidenze per criterio;
    /// il voto complessivo è calcolato qui (media pesata), in modo deterministico.
    /// </summary>
    public class FeedbackGenerator
    {
        private const int MaxAttempts = 2;

        private readonly HarnessConfig _config;
        private readonly ILlmClient _llm;
        private readonly PromptBuilder _prompts;

        public FeedbackGenerator(HarnessConfig config, ILlmClient llm, PromptBuilder prompts)
        {
            _config = config;
            _llm = llm;
            _prompts = prompts;
        }

        public async Task<FeedbackReport> GenerateAsync(SessionSetup setup, IReadOnlyList<TranscriptEntry> transcript, CancellationToken ct = default)
        {
            var grid = _config.Evaluation;
            var redactor = new PiiRedactor(_config.Guardrails.PiiRedaction);
            string system = redactor.Redact(_prompts.BuildFeedbackSystem(setup, FormatTranscript(setup, transcript)));
            string schema = OutputSchemas.Feedback(grid.Criteria.Select(c => c.Id));
            string lastError = "";

            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                LlmResponse response;
                try
                {
                    response = await _llm.CompleteAsync(new LlmRequest
                    {
                        Purpose = "feedback",
                        Model = _config.Settings.Model,
                        System = system,
                        Messages = new List<LlmMessage> { new LlmMessage(LlmRole.User, "Scrivi ora il feedback del colloquio.") },
                        MaxTokens = _config.Settings.FeedbackMaxTokens,
                        Effort = _config.Settings.FeedbackEffort,
                        JsonSchema = schema,
                        MaxRetries = 5,
                    }, ct).ConfigureAwait(false);
                }
                catch (HttpRequestException ex)
                {
                    throw new HarnessException("Impossibile generare il feedback. Connessione al servizio non disponibile.", ex);
                }
                catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
                {
                    throw new HarnessException("Impossibile generare il feedback. Il servizio non ha risposto in tempo.", ex);
                }

                var report = TryBuildReport(response.Text, grid, out lastError);
                if (report == null) continue;
                report.Summary = redactor.Redact(report.Summary);
                report.Strengths = report.Strengths.Select(redactor.Redact).ToList();
                report.Improvements = report.Improvements.Select(redactor.Redact).ToList();
                foreach (var criterion in report.Criteria)
                {
                    criterion.Motivation = redactor.Redact(criterion.Motivation);
                    criterion.Evidence = criterion.Evidence.Select(redactor.Redact).ToList();
                    criterion.Suggestion = redactor.Redact(criterion.Suggestion);
                }
                return report;
            }
            throw new HarnessException("Impossibile generare il feedback: " + lastError);
        }

        public static string FormatTranscript(SessionSetup setup, IReadOnlyList<TranscriptEntry> transcript)
        {
            var sb = new StringBuilder();
            foreach (var e in transcript)
            {
                string who = e.Speaker == "recruiter" ? $"Recruiter ({setup.Persona.Name})" : $"Candidato ({setup.Student.FirstName})";
                string pause = e.SilenceSeconds is double seconds
                    ? $" (pausa: {seconds.ToString("0.##", CultureInfo.InvariantCulture)} s)"
                    : "";
                sb.AppendLine($"[{e.Phase}] {who}{pause}: {(string.IsNullOrEmpty(e.Text) ? "(nessuna risposta)" : e.Text)}");
            }
            return sb.ToString();
        }

        /// <summary>Costruisce il report dal JSON del modello; null se mancano dati.</summary>
        public static FeedbackReport? TryBuildReport(string raw, EvaluationGrid grid, out string error)
        {
            error = "";
            int start = raw?.IndexOf('{') ?? -1;
            int end = raw?.LastIndexOf('}') ?? -1;
            if (raw == null || start < 0 || end <= start) { error = "risposta non JSON"; return null; }

            JObject obj;
            try { obj = JObject.Parse(raw.Substring(start, end - start + 1)); }
            catch (JsonException) { error = "JSON non valido"; return null; }

            var items = (obj["criteria"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            var report = new FeedbackReport
            {
                Summary = Text(obj["summary"]),
                Strengths = ToStringList(obj["strengths"]),
                Improvements = ToStringList(obj["improvements"]),
            };
            if (report.Summary.Length == 0 || report.Strengths.Count == 0 || report.Improvements.Count == 0)
            {
                error = "sintesi, punti di forza o aree di miglioramento mancanti";
                return null;
            }

            foreach (var criterion in grid.Criteria)
            {
                var matches = items.Where(item => Text(item["id"]) == criterion.Id).ToArray();
                if (matches.Length != 1) { error = $"criterio '{criterion.Id}' mancante o duplicato"; return null; }
                var item = matches[0];
                string motivation = Text(item["motivation"]);
                string suggestion = Text(item["suggestion"]);
                if (item["score"]?.Type != JTokenType.Integer ||
                    !int.TryParse(item["score"]!.ToString(), out int score) ||
                    motivation.Length == 0 || suggestion.Length == 0 || item["evidence"] is not JArray)
                {
                    error = $"criterio '{criterion.Id}' incompleto";
                    return null;
                }
                report.Criteria.Add(new CriterionFeedback
                {
                    Id = criterion.Id,
                    Name = criterion.Name,
                    Weight = criterion.Weight,
                    Score = Math.Max(1, Math.Min(5, score)),
                    Motivation = motivation,
                    Evidence = ToStringList(item["evidence"]),
                    Suggestion = suggestion,
                });
            }

            report.OverallScore = OverallScore(report.Criteria);
            report.OverallLabel = Label(grid, report.OverallScore);
            return report;
        }

        public static double OverallScore(IReadOnlyCollection<CriterionFeedback> criteria)
        {
            double totalWeight = criteria.Sum(c => c.Weight);
            if (totalWeight <= 0) return 0;
            return Math.Round(criteria.Sum(c => c.Score * c.Weight) / totalWeight, 1, MidpointRounding.AwayFromZero);
        }

        public static string Label(EvaluationGrid grid, double score)
        {
            int rounded = (int)Math.Round(score, MidpointRounding.AwayFromZero);
            return grid.Scale.TryGetValue(rounded, out var label) ? label : "";
        }

        private static string Text(JToken? token) =>
            token?.Type == JTokenType.String ? ((string?)token ?? "").Trim() : "";

        private static List<string> ToStringList(JToken? token) =>
            token is JArray arr ? arr.Select(Text).Where(s => s.Length > 0).ToList() : new List<string>();
    }
}
