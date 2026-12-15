using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using InterviewHarness.Config;
using InterviewHarness.Llm;
using InterviewHarness.Prompting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace InterviewHarness.Speech
{
    /// <summary>
    /// Speech to text: trascrive con Gemini la risposta a voce del candidato.
    /// Il testo ottenuto entra poi nella sessione come una risposta scritta
    /// (oscuramento dei dati personali compreso). Funziona anche in Unity.
    /// </summary>
    public sealed class SpeechTranscriber
    {
        /// <summary>Limite delle richieste inline di Gemini (20 MB) meno il margine per base64 e prompt.</summary>
        public const int MaxAudioBytes = 14 * 1024 * 1024;

        private readonly HarnessConfig _config;
        private readonly ILlmClient _llm;

        public SpeechTranscriber(HarnessConfig config, ILlmClient llm)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _llm = llm ?? throw new ArgumentNullException(nameof(llm));
        }

        public static string Schema { get; } = new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject { ["transcript"] = new JObject { ["type"] = "string" } },
            ["required"] = new JArray("transcript"),
            ["additionalProperties"] = false,
        }.ToString(Formatting.None);

        /// <summary>Restituisce il testo detto nell'audio, oppure "" se non c'è voce comprensibile.</summary>
        public async Task<string> TranscribeAsync(byte[] audio, string mimeType = "audio/wav", CancellationToken cancellationToken = default)
        {
            if (audio == null || audio.Length == 0) return "";
            if (audio.Length > MaxAudioBytes)
                throw new HarnessException("Registrazione troppo lunga da trascrivere: prova a rispondere in meno tempo.");

            var settings = _config.Settings;
            string system = PromptTemplate.Render(_config.ReadPrompt("transcription.md"),
                new Dictionary<string, string> { ["language"] = LanguageName(settings.Language) });

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(settings.TranscriptionTimeoutSeconds));
                LlmResponse response;
                try
                {
                    response = await _llm.CompleteAsync(new LlmRequest
                    {
                        Purpose = "transcription",
                        Model = string.IsNullOrWhiteSpace(settings.TranscriptionModel) ? settings.Model : settings.TranscriptionModel,
                        System = system,
                        Messages = new List<LlmMessage>
                        {
                            new LlmMessage(LlmRole.User, "Trascrivi la risposta del candidato.") { Audio = audio, AudioMimeType = mimeType },
                        },
                        MaxTokens = settings.TranscriptionMaxTokens,
                        Effort = settings.TranscriptionEffort,
                        JsonSchema = Schema,
                        MaxRetries = 2,
                    }, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new HarnessException($"La trascrizione non è arrivata entro {settings.TranscriptionTimeoutSeconds} secondi.");
                }
                catch (HttpRequestException ex)
                {
                    throw new HarnessException("Trascrizione non riuscita: connessione al servizio non disponibile.", ex);
                }
                return Parse(response.Text);
            }
        }

        /// <summary>Legge {"transcript": "..."} e normalizza gli spazi.</summary>
        public static string Parse(string json)
        {
            string text;
            try { text = (string?)JObject.Parse(json)["transcript"] ?? ""; }
            catch (JsonException ex) { throw new HarnessException("Trascrizione non valida: " + ex.Message); }
            return string.Join(" ", text.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries));
        }

        private static string LanguageName(string code)
        {
            switch ((code ?? "").ToLowerInvariant())
            {
                case "it": return "italiano";
                case "en": return "inglese";
                default: return code ?? "";
            }
        }
    }
}
