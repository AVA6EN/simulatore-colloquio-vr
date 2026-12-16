using InterviewHarness.Config;
using InterviewHarness.Llm;
using InterviewHarness.Speech;

namespace InterviewHarness.Web.Services;

/// <summary>Come avviare la dashboard: cartella della harness, modalità demo, client HTTP (sostituibili nei test).</summary>
public sealed class HarnessHostOptions
{
    public string RootDir { get; set; } = "";
    public bool Demo { get; set; }
    /// <summary>Chiave da usare al posto di GEMINI_API_KEY / harness/.env (solo per i test).</summary>
    public string? ApiKeyOverride { get; set; }
    /// <summary>False nei test: non leggere la chiave vera dall'ambiente o da harness/.env.</summary>
    public bool ReadKeyFromEnvironment { get; set; } = true;
    /// <summary>Handler HTTP per il modello (test con server finto); null = rete vera.</summary>
    public HttpMessageHandler? LlmHandler { get; set; }
    /// <summary>Handler HTTP per la voce (test con server finto); null = rete vera.</summary>
    public HttpMessageHandler? TtsHandler { get; set; }
    /// <summary>Pagine e API per gli sviluppatori (colloquio in chat, cronologia, eval...): solo con --strumenti.</summary>
    public bool Tools { get; set; }
    /// <summary>False nei test: non leggere HARNESS_UNITY_EXE dall'ambiente.</summary>
    public bool ReadUnityExeFromEnvironment { get; set; } = true;
    /// <summary>In --demo, dopo quanto il finto Unity "termina".</summary>
    public TimeSpan DemoUnityDuration { get; set; } = TimeSpan.FromSeconds(8);
}

/// <summary>
/// Stato condiviso della dashboard: configurazione, client Gemini (veri o finti), contatori delle richieste.
/// La chiave API resta qui dentro: non esce mai in risposte, log o HTML.
/// </summary>
public sealed class HarnessHost : IDisposable
{
    private readonly HarnessHostOptions _options;
    private readonly object _gate = new();
    private string? _apiKey;
    private ILlmClient? _llm;
    private VoiceState? _voice;

    public HarnessHost(HarnessHostOptions options)
    {
        _options = options;
        RootDir = Path.GetFullPath(options.RootDir);
        Demo = options.Demo;
        Config = HarnessConfig.Load(RootDir);
        _apiKey = ReadApiKey();
    }

    public string RootDir { get; }
    public bool Demo { get; }
    public HarnessConfig Config { get; private set; }
    public RequestCounters Counters { get; } = new();
    public string RunsDir => Path.Combine(RootDir, "runs");

    /// <summary>Solo sì/no: la chiave non viene mai restituita.</summary>
    public bool HasApiKey => !string.IsNullOrEmpty(_apiKey);

    public HarnessHostOptions Options => _options;

    /// <summary>
    /// La chiave per l'ambiente del processo Unity (ProcessStartInfo.Environment): mai in argomenti, file, log o risposte.
    /// </summary>
    internal string? ApiKeyForChildProcess => _apiKey;

    /// <summary>Il modello si può chiamare: in demo sempre (modello finto), altrimenti serve la chiave.</summary>
    public bool CanCallModel => Demo || HasApiKey;

    public const string MissingKeyMessage =
        "Chiave GEMINI_API_KEY mancante: impostala nell'ambiente oppure crea harness/.env con la riga GEMINI_API_KEY=..., " +
        "poi riavvia la dashboard. Per provare l'interfaccia senza chiave avvia con --demo.";

    /// <summary>Client del modello (con contatore). Errore leggibile se manca la chiave.</summary>
    public ILlmClient Llm
    {
        get
        {
            lock (_gate)
            {
                if (_llm != null) return _llm;
                ILlmClient inner;
                if (Demo) inner = new DemoLlmClient(() => Config);
                else
                {
                    if (!HasApiKey) throw new HarnessException(MissingKeyMessage);
                    var handler = new CountingHandler(_options.LlmHandler ?? new HttpClientHandler(), Counters, null);
                    inner = new GeminiLlmClient(_apiKey!, new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) });
                }
                return _llm = new CountingLlmClient(inner, Counters, countCalls: Demo);
            }
        }
    }

    /// <summary>Voce Gemini con rotazione dei modelli; null se tts_models è vuoto.</summary>
    public VoiceState Voice
    {
        get
        {
            lock (_gate) return _voice ??= CreateVoice();
        }
    }

    private VoiceState CreateVoice()
    {
        var settings = Config.Settings;
        var models = settings.EffectiveTtsModels();
        if (models.Count == 0) return new VoiceState(null, models, "La voce Gemini è disattivata (tts_models vuoto).");
        if (!Demo && !HasApiKey) return new VoiceState(null, models, MissingKeyMessage);

        HttpMessageHandler transport = Demo ? new DemoTtsHandler() : _options.TtsHandler ?? new HttpClientHandler();
        var http = new HttpClient(new CountingHandler(transport, Counters, "voce")) { Timeout = TimeSpan.FromSeconds(90) };
        var tts = new GeminiTextToSpeech(Demo ? "chiave-demo" : _apiKey!, models, settings.TtsVoice,
            TimeSpan.FromSeconds(settings.TtsTimeoutSeconds), http);
        return new VoiceState(tts, models, null);
    }

    /// <summary>Rilegge settings.yaml + settings.local.yaml e ricrea i client (le quote esaurite ripartono da zero).</summary>
    public void Reload()
    {
        lock (_gate)
        {
            Config = HarnessConfig.Load(RootDir);
            _voice?.Dispose();
            _voice = null;
            (_llm as IDisposable)?.Dispose();
            _llm = null;
        }
    }

    /// <summary>Ricrea solo la voce: riprova Gemini dopo che era passata alla riserva.</summary>
    public void ResetVoice()
    {
        lock (_gate)
        {
            _voice?.Dispose();
            _voice = null;
        }
    }

    private string? ReadApiKey()
    {
        if (!string.IsNullOrEmpty(_options.ApiKeyOverride)) return _options.ApiKeyOverride;
        if (!_options.ReadKeyFromEnvironment) return null;
        const string variable = "GEMINI_API_KEY";
        string? key = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrEmpty(key)) return key;
        string envFile = Path.Combine(RootDir, ".env");
        if (!File.Exists(envFile)) return null;
        return File.ReadAllLines(envFile)
            .Select(l => l.Trim())
            .Where(l => l.StartsWith(variable + "=", StringComparison.Ordinal))
            .Select(l => l[(variable.Length + 1)..].Trim().Trim('"'))
            .FirstOrDefault(k => k.Length > 0);
    }

    public void Dispose()
    {
        _voice?.Dispose();
        (_llm as IDisposable)?.Dispose();
    }
}

/// <summary>
/// La voce Gemini della dashboard: rotazione dei modelli (GeminiTextToSpeech) e riserva definitiva
/// per la sessione (TextToSpeechFallback). Gli avvisi si consegnano al browser una volta sola.
/// </summary>
public sealed class VoiceState : IDisposable
{
    private readonly object _gate = new();
    private readonly Queue<string> _notices = new();

    public VoiceState(GeminiTextToSpeech? tts, IReadOnlyList<string> models, string? disabledReason)
    {
        Tts = tts;
        Models = models;
        DisabledReason = disabledReason;
        Fallback = new TextToSpeechFallback(tts, reason =>
        {
            lock (_gate)
            {
                FailureReason = reason;
                _notices.Enqueue($"Voce Gemini non disponibile ({reason}): da qui in poi legge la voce del browser.");
            }
        });
        if (tts != null)
            tts.ModelChanged += (model, reason) =>
            {
                lock (_gate) _notices.Enqueue($"Voce Gemini: uso {model} ({reason}).");
            };
    }

    public GeminiTextToSpeech? Tts { get; }
    public IReadOnlyList<string> Models { get; }
    public string? DisabledReason { get; }
    public TextToSpeechFallback Fallback { get; }
    public string? FailureReason { get; private set; }

    /// <summary>Avvisi in attesa, senza consumarli (pagina Voce e quote).</summary>
    public List<string> PeekNotices()
    {
        lock (_gate) return _notices.ToList();
    }

    /// <summary>Avvisi non ancora mostrati (cambio di modello, passaggio alla riserva).</summary>
    public List<string> TakeNotices()
    {
        lock (_gate)
        {
            var list = _notices.ToList();
            _notices.Clear();
            return list;
        }
    }

    public void Dispose() => Tts?.Dispose();
}
