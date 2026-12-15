using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using InterviewHarness.Llm;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace InterviewHarness.Speech
{
    /// <summary>Text to speech: trasforma una battuta in audio WAV (PCM 16 bit).</summary>
    public interface ITextToSpeech
    {
        /// <summary>Restituisce il WAV della frase; HarnessException se il servizio non risponde come previsto.</summary>
        Task<byte[]> SynthesizeAsync(string text, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Text to speech con Gemini (modelli "-tts" su generateContent, responseModalities AUDIO).
    /// Stessa chiave GEMINI_API_KEY della harness. Usa solo HttpClient e Newtonsoft.Json, come GeminiLlmClient.
    /// Viene inviato solo il testo del recruiter (generato dal modello), mai l'audio o i dati del candidato.
    /// </summary>
    public sealed class GeminiTextToSpeech : ITextToSpeech, IDisposable
    {
        /// <summary>Frequenza dell'audio Gemini quando arriva come PCM grezzo (audio/L16) senza indicarla.</summary>
        public const int DefaultSampleRate = 24000;

        /// <summary>
        /// Oltre questa attesa non si riprova: la voce serve subito, e un 429 con un'attesa lunga
        /// (quota giornaliera esaurita) va trattato come un errore per passare alla voce di riserva.
        /// </summary>
        private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(5);
        private const int MaxRetries = 2;

        private readonly HttpClient _http;
        private readonly bool _ownsHttp;
        private readonly string _apiKey;
        private readonly string _baseUrl;

        public string Model { get; }
        public string Voice { get; }
        public TimeSpan Timeout { get; }

        public GeminiTextToSpeech(string apiKey, string model, string voice, TimeSpan timeout,
                                  HttpClient? http = null, string baseUrl = GeminiLlmClient.DefaultBaseUrl)
        {
            if (string.IsNullOrWhiteSpace(apiKey)) throw new HarnessException("Chiave API Gemini mancante.");
            if (string.IsNullOrWhiteSpace(model)) throw new HarnessException("Modello per la voce (tts_model) mancante.");
            _apiKey = apiKey;
            Model = model;
            Voice = voice ?? "";
            Timeout = timeout;
            _baseUrl = baseUrl.TrimEnd('/');
            _ownsHttp = http == null;
            _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        }

        public async Task<byte[]> SynthesizeAsync(string text, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Testo vuoto.", nameof(text));
            string body = BuildRequestBody(text, Voice).ToString(Formatting.None);
            string url = $"{_baseUrl}/models/{Uri.EscapeDataString(Model)}:generateContent";

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(Timeout);
                try
                {
                    for (int attempt = 0; ; attempt++)
                    {
                        using (var message = new HttpRequestMessage(HttpMethod.Post, url))
                        {
                            message.Headers.Add("x-goog-api-key", _apiKey);
                            message.Content = new StringContent(body, Encoding.UTF8, "application/json");
                            using (var response = await _http.SendAsync(message, timeout.Token).ConfigureAwait(false))
                            {
                                string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                                if (response.IsSuccessStatusCode) return ParseAudio(json);

                                var delay = GeminiLlmClient.RetryDelay(json, attempt);
                                if (GeminiLlmClient.IsRetryable(response.StatusCode) && attempt < MaxRetries && delay <= MaxRetryDelay)
                                {
                                    await Task.Delay(delay, timeout.Token).ConfigureAwait(false);
                                    continue;
                                }
                                throw new HarnessException(
                                    $"Errore Gemini {(int)response.StatusCode} (voce): {GeminiLlmClient.ErrorMessage(response.StatusCode, json)}");
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new HarnessException($"La voce Gemini non è arrivata entro {Timeout.TotalSeconds:0} secondi.");
                }
                catch (HttpRequestException ex)
                {
                    throw new HarnessException("Voce Gemini non raggiungibile: connessione al servizio non disponibile.", ex);
                }
            }
        }

        /// <summary>Corpo della richiesta: solo il testo da leggere, nessuna nota di regia (pubblico per i test).</summary>
        public static JObject BuildRequestBody(string text, string voice)
        {
            var generationConfig = new JObject { ["responseModalities"] = new JArray("AUDIO") };
            if (!string.IsNullOrWhiteSpace(voice))
                generationConfig["speechConfig"] = new JObject
                {
                    ["voiceConfig"] = new JObject { ["prebuiltVoiceConfig"] = new JObject { ["voiceName"] = voice } },
                };
            return new JObject
            {
                ["contents"] = new JArray(new JObject
                {
                    ["role"] = "user",
                    ["parts"] = new JArray(new JObject { ["text"] = text }),
                }),
                ["generationConfig"] = generationConfig,
            };
        }

        /// <summary>
        /// Estrae l'audio dalla risposta e lo restituisce sempre come WAV:
        /// audio/wav così com'è, PCM grezzo (audio/L16;rate=24000, audio/pcm) con l'intestazione aggiunta.
        /// </summary>
        public static byte[] ParseAudio(string json)
        {
            JObject obj;
            try { obj = JObject.Parse(json); }
            catch (JsonException ex) { throw new HarnessException("Risposta della voce Gemini non valida: " + ex.Message); }

            string? blocked = (string?)obj["promptFeedback"]?["blockReason"];
            if (!string.IsNullOrEmpty(blocked)) throw new HarnessException($"Gemini ha bloccato la sintesi vocale: {blocked}");

            var candidate = (obj["candidates"] as JArray)?.FirstOrDefault() as JObject;
            var inline = (candidate?["content"]?["parts"] as JArray)?.OfType<JObject>()
                .Select(p => p["inlineData"] as JObject).FirstOrDefault(d => d?["data"] != null);
            if (inline == null)
            {
                string finish = (string?)candidate?["finishReason"] ?? "";
                throw new HarnessException("Gemini non ha restituito audio" + (finish.Length > 0 ? $" ({finish})." : "."));
            }

            byte[] data;
            try { data = Convert.FromBase64String((string)inline["data"]!); }
            catch (FormatException) { throw new HarnessException("Audio della voce Gemini non valido."); }
            if (data.Length == 0) throw new HarnessException("Gemini ha restituito un audio vuoto.");

            string mime = ((string?)inline["mimeType"] ?? "").ToLowerInvariant();
            if (Wav.IsWav(data)) return data;
            if (mime.Contains("wav"))
                throw new HarnessException("Audio WAV della voce Gemini senza intestazione valida.");
            if (mime.StartsWith("audio/l16") || mime.StartsWith("audio/pcm") || mime.Length == 0)
            {
                var rate = Regex.Match(mime, @"rate=(\d+)");
                return Wav.FromPcm16(data, rate.Success ? int.Parse(rate.Groups[1].Value) : DefaultSampleRate);
            }
            throw new HarnessException($"Formato audio della voce Gemini non supportato: {mime}.");
        }

        public void Dispose()
        {
            if (_ownsHttp) _http.Dispose();
        }
    }

    /// <summary>
    /// Catena di riserva della voce: prova Gemini; al primo errore (quota, rete, timeout) avvisa una volta
    /// e da lì in poi restituisce sempre null, così chi chiama passa alla voce di riserva per tutta la sessione.
    /// </summary>
    public sealed class TextToSpeechFallback
    {
        private readonly ITextToSpeech? _primary;
        private readonly Action<string> _onFailure;
        private int _failed;

        /// <param name="primary">Voce principale; null = assente (si usa subito la riserva).</param>
        /// <param name="onFailure">Chiamata una sola volta, con il motivo, quando la voce principale smette di funzionare.</param>
        public TextToSpeechFallback(ITextToSpeech? primary, Action<string> onFailure)
        {
            _primary = primary;
            _onFailure = onFailure ?? throw new ArgumentNullException(nameof(onFailure));
        }

        public bool Available => _primary != null && Volatile.Read(ref _failed) == 0;

        /// <summary>Il WAV della frase, oppure null se bisogna usare la riserva. L'annullamento del chiamante passa.</summary>
        public async Task<byte[]?> TrySynthesizeAsync(string text, CancellationToken cancellationToken = default)
        {
            if (!Available) return null;
            try
            {
                return await _primary!.SynthesizeAsync(text, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HarnessException || ex is HttpRequestException || ex is OperationCanceledException)
            {
                Fail(ex.Message);
                return null;
            }
        }

        /// <summary>Segna la voce principale come non disponibile (es. riproduzione dell'audio non riuscita).</summary>
        public void Fail(string reason)
        {
            if (Interlocked.Exchange(ref _failed, 1) == 0) _onFailure(reason);
        }
    }
}
