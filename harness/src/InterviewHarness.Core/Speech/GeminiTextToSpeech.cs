using System;
using System.Collections.Generic;
using System.Globalization;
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
    ///
    /// Rotazione dei modelli: sul piano gratuito ogni modello TTS ha una quota giornaliera propria
    /// (10 richieste al giorno). Quando un modello finisce la quota del giorno (o non esiste, 404)
    /// viene segnato come esaurito per il resto della sessione e si passa al successivo dell'elenco,
    /// con la stessa voce. Solo quando sono esauriti tutti SynthesizeAsync dà errore (e chi chiama passa alla riserva).
    /// </summary>
    public sealed class GeminiTextToSpeech : ITextToSpeech, IDisposable
    {
        /// <summary>Frequenza dell'audio Gemini quando arriva come PCM grezzo (audio/L16) senza indicarla.</summary>
        public const int DefaultSampleRate = 24000;

        /// <summary>
        /// Oltre questa attesa non si riprova lo stesso modello: la voce serve subito,
        /// quindi si prova il modello successivo (senza segnare come esaurito quello attuale).
        /// </summary>
        private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(5);

        /// <summary>Un 429 che chiede di aspettare più di così è la quota giornaliera, non quella al minuto.</summary>
        private static readonly TimeSpan DailyQuotaDelay = TimeSpan.FromMinutes(5);
        private const int MaxRetries = 2;

        private readonly HttpClient _http;
        private readonly bool _ownsHttp;
        private readonly string _apiKey;
        private readonly string _baseUrl;
        private readonly string[] _models;
        private readonly bool[] _exhausted;
        private readonly object _gate = new object();
        private int _active;

        /// <summary>Modelli nell'ordine in cui vengono provati; il primo è il predefinito.</summary>
        public IReadOnlyList<string> Models => _models;
        /// <summary>Il modello in uso (l'ultimo che ha risposto, all'inizio il primo dell'elenco).</summary>
        public string Model { get { lock (_gate) return _models[_active]; } }
        public string Voice { get; }
        public TimeSpan Timeout { get; }

        /// <summary>
        /// Avviso quando la voce passa a un altro modello: (nuovo modello, motivo). Una sola volta per cambio.
        /// </summary>
        public event Action<string, string>? ModelChanged;

        public GeminiTextToSpeech(string apiKey, string model, string voice, TimeSpan timeout,
                                  HttpClient? http = null, string baseUrl = GeminiLlmClient.DefaultBaseUrl)
            : this(apiKey, new[] { model }, voice, timeout, http, baseUrl)
        {
        }

        public GeminiTextToSpeech(string apiKey, IEnumerable<string> models, string voice, TimeSpan timeout,
                                  HttpClient? http = null, string baseUrl = GeminiLlmClient.DefaultBaseUrl)
        {
            if (string.IsNullOrWhiteSpace(apiKey)) throw new HarnessException("Chiave API Gemini mancante.");
            _models = (models ?? Enumerable.Empty<string>()).Where(m => !string.IsNullOrWhiteSpace(m))
                                                            .Select(m => m.Trim()).Distinct().ToArray();
            if (_models.Length == 0) throw new HarnessException("Nessun modello per la voce (tts_models) indicato.");
            _exhausted = new bool[_models.Length];
            _apiKey = apiKey;
            Voice = voice ?? "";
            Timeout = timeout;
            _baseUrl = baseUrl.TrimEnd('/');
            _ownsHttp = http == null;
            _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
        }

        /// <summary>True se il modello è stato segnato come esaurito (quota del giorno finita o inesistente).</summary>
        public bool IsExhausted(string model)
        {
            int i = Array.IndexOf(_models, model);
            lock (_gate) return i >= 0 && _exhausted[i];
        }

        public async Task<byte[]> SynthesizeAsync(string text, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Testo vuoto.", nameof(text));
            string body = BuildRequestBody(text, Voice).ToString(Formatting.None);

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(Timeout);
                try
                {
                    var problems = new List<string>();
                    for (int i = 0; i < _models.Length; i++)
                    {
                        lock (_gate) if (_exhausted[i]) continue;
                        var attempt = await TryModelAsync(_models[i], body, timeout.Token).ConfigureAwait(false);
                        if (attempt.Audio != null)
                        {
                            Activate(i, problems);
                            return attempt.Audio;
                        }
                        if (attempt.Exhausted) lock (_gate) _exhausted[i] = true;
                        if (attempt.Fatal) throw new HarnessException(attempt.Problem);
                        problems.Add($"{_models[i]}: {attempt.Problem}");
                    }
                    bool allExhausted;
                    lock (_gate) allExhausted = _exhausted.All(e => e);
                    if (allExhausted)
                        throw new HarnessException("Errore Gemini 429 (voce): quota giornaliera finita su tutti i modelli della voce" +
                                                   (problems.Count > 0 ? $" ({string.Join("; ", problems)})" : "") + ".");
                    throw new HarnessException("Nessun modello della voce ha risposto: " + string.Join("; ", problems) + ".");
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

        private sealed class Attempt
        {
            public byte[]? Audio;
            public bool Exhausted;   // da non riprovare per il resto della sessione
            public bool Fatal;       // inutile provare altri modelli (chiave non valida)
            public string Problem = "";
        }

        /// <summary>Un modello: riprova i limiti al minuto con attese brevi e i 5xx, poi rinuncia.</summary>
        private async Task<Attempt> TryModelAsync(string model, string body, CancellationToken ct)
        {
            string url = $"{_baseUrl}/models/{Uri.EscapeDataString(model)}:generateContent";
            for (int attempt = 0; ; attempt++)
            {
                using (var message = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    message.Headers.Add("x-goog-api-key", _apiKey);
                    message.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    using (var response = await _http.SendAsync(message, ct).ConfigureAwait(false))
                    {
                        string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var status = response.StatusCode;
                        if (response.IsSuccessStatusCode)
                        {
                            try { return new Attempt { Audio = ParseAudio(json) }; }
                            catch (HarnessException ex) { return new Attempt { Problem = ex.Message }; }
                        }

                        string problem = $"errore {(int)status}, {GeminiLlmClient.ErrorMessage(status, json)}";
                        if (status == (HttpStatusCode)429 && IsDailyQuota(json))
                            return new Attempt { Exhausted = true, Problem = "quota giornaliera finita" };
                        if (status == HttpStatusCode.NotFound)
                            return new Attempt { Exhausted = true, Problem = "modello non disponibile (404)" };
                        if (status == HttpStatusCode.Unauthorized || status == HttpStatusCode.Forbidden ||
                            (status == HttpStatusCode.BadRequest && GeminiLlmClient.ErrorMessage(status, json).Contains("Chiave")))
                            return new Attempt { Fatal = true, Problem = $"Errore Gemini {(int)status} (voce): {GeminiLlmClient.ErrorMessage(status, json)}" };

                        var delay = GeminiLlmClient.RetryDelay(json, attempt);
                        if (GeminiLlmClient.IsRetryable(status) && attempt < MaxRetries && delay <= MaxRetryDelay)
                        {
                            await Task.Delay(delay, ct).ConfigureAwait(false);
                            continue;
                        }
                        return new Attempt { Problem = problem };
                    }
                }
            }
        }

        /// <summary>Segna il modello come quello in uso; se è cambiato, avvisa una volta.</summary>
        private void Activate(int index, List<string> problems)
        {
            lock (_gate)
            {
                if (index == _active) return;
                _active = index;
            }
            string reason = problems.Count > 0 ? string.Join("; ", problems) : "modello precedente non disponibile";
            ModelChanged?.Invoke(_models[index], reason);
        }

        /// <summary>
        /// Distingue la quota giornaliera (modello esaurito fino a domani) dal limite al minuto:
        /// quotaId o messaggio "per day", oppure un retryDelay di più di qualche minuto (pubblico per i test).
        /// </summary>
        public static bool IsDailyQuota(string errorBody)
        {
            JObject error;
            try { error = JObject.Parse(errorBody)["error"] as JObject ?? new JObject(); }
            catch (JsonException) { return false; }

            string message = (string?)error["message"] ?? "";
            if (message.IndexOf("per day", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("PerDay", StringComparison.Ordinal) >= 0)
                return true;

            foreach (var detail in (error["details"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                foreach (var violation in (detail["violations"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                {
                    string quotaId = (string?)violation["quotaId"] ?? "";
                    if (quotaId.IndexOf("PerDay", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
                string hint = (string?)detail["retryDelay"] ?? "";
                if (hint.EndsWith("s", StringComparison.Ordinal) &&
                    double.TryParse(hint.Substring(0, hint.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) &&
                    TimeSpan.FromSeconds(seconds) > DailyQuotaDelay)
                    return true;
            }
            return false;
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
