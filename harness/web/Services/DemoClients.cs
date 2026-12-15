using System.Net;
using System.Text;
using InterviewHarness.Config;
using InterviewHarness.Llm;
using InterviewHarness.Speech;
using Newtonsoft.Json.Linq;

namespace InterviewHarness.Web.Services;

/// <summary>
/// Modello finto della modalità demo: battute di prova con emozioni e gesti vari, una battuta di riserva
/// (tre risposte non valide di fila), una rigenerazione (due domande in una battuta), un feedback completo
/// e una trascrizione di prova. Serve solo a provare l'interfaccia senza consumare quota Gemini.
/// </summary>
public sealed class DemoLlmClient : ILlmClient
{
    private readonly Func<HarnessConfig> _config;

    public DemoLlmClient(Func<HarnessConfig> config) { _config = config; }

    /// <summary>Le battute, una per turno del recruiter: (testo, emozione, gesto, intensità).</summary>
    private static readonly (string Speech, string Emotion, string Gesture, double Intensity)[] Script =
    {
        ("Ciao, benvenuto e grazie per essere qui. Sono Chiara Ferraris. Per iniziare, mi racconti in breve il tuo percorso dopo il diploma?",
            "friendly", "handshake", 0.6),
        ("Interessante, mi piace il passaggio dalla scuola al corso ITS. Che cosa ti ha spinto a scegliere proprio questo percorso?",
            "interested", "nod", 0.55),
        ("Capisco. Se pensi allo stage, che cosa ti piacerebbe imparare nei primi mesi in azienda?",
            "encouraging", "hand_open", 0.5),
        ("", "", "", 0), // battuta di riserva: il modello finto risponde tre volte con un testo non valido
        ("Bene. Nel progetto che hai citato, come hai verificato che il risultato funzionasse davvero?",
            "thoughtful", "think_chin", 0.6),
        ("Prima mi hai detto che il lavoro di gruppo è stato difficile. Mi racconti un episodio preciso e come l'hai gestito?",
            "serious", "lean_forward", 0.65),
        ("Grazie, è stato un racconto chiaro. Prima di salutarci, c'è qualcosa sulla posizione che vuoi chiedermi?",
            "pleased", "lean_back", 0.5),
        ("Grazie a te per il tempo e per le risposte. Riceverai un riscontro scritto con i punti di forza e cosa allenare. Arrivederci e buona giornata!",
            "friendly", "wave", 0.6),
    };

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string text = request.Purpose switch
        {
            "recruiter_turn" => RecruiterTurn(request),
            "feedback" => Feedback(),
            "transcription" => "{\"transcript\": \"Questa è una trascrizione di prova della modalità demo: nel progetto di gruppo ho curato i test con due compagni.\"}",
            "candidate_simulator" => "Nel progetto di scuola ho lavorato in coppia: ho preparato i dati di prova e controllato i risultati con il docente.",
            _ => "{}",
        };
        // Un piccolo ritardo per vedere gli stati di attesa dell'interfaccia.
        return Task.Delay(request.Purpose == "feedback" ? 900 : 450, cancellationToken)
            .ContinueWith(_ => new LlmResponse { Text = text, StopReason = "STOP", InputTokens = 0, OutputTokens = 0 },
                cancellationToken, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
    }

    private static string RecruiterTurn(LlmRequest request)
    {
        // Le battute già accettate sono i messaggi "model" della storia; in una rigenerazione
        // la harness aggiunge la risposta scartata e una nota, che non vanno contate.
        bool retry = request.Messages.Count > 0 &&
                     request.Messages[^1].Role == LlmRole.User &&
                     request.Messages[^1].Text.StartsWith("[Nota per il recruiter", StringComparison.Ordinal);
        int done = request.Messages.Count(m => m.Role == LlmRole.Assistant) - (retry ? 1 : 0);
        int index = Math.Min(done, Script.Length - 1);
        if (request.System.Contains("ULTIMA battuta", StringComparison.Ordinal)) index = Script.Length - 1;

        if (index == 3) return "Risposta non valida della modalità demo";
        var (speech, emotion, gesture, intensity) = Script[index];
        if (index == 5 && !retry)
            speech = "Prima mi hai parlato del lavoro di gruppo. Che cosa è andato storto? E come l'hai risolto?";
        bool last = index == Script.Length - 1;
        return new JObject
        {
            ["speech"] = speech,
            ["emotion"] = emotion,
            ["gesture"] = gesture,
            ["intensity"] = intensity,
            ["phase_goal_met"] = true,
            ["weak_points"] = index == 4 && !last ? new JArray("lavoro di gruppo: esempio ancora generico") : new JArray(),
        }.ToString();
    }

    private string Feedback()
    {
        var scores = new Dictionary<string, (int Score, string Motivation, string Evidence, string Suggestion)>
        {
            ["comunicazione"] = (4, "Risposte ordinate e comprensibili, con un ritmo calmo anche nelle domande tecniche.",
                "nel progetto di gruppo ho curato i test", "Apri ogni risposta con la frase chiave, poi aggiungi i dettagli."),
            ["motivazione"] = (4, "Spiega bene perché ha scelto il corso ITS e cosa vuole imparare nello stage.",
                "vorrei imparare a lavorare su un progetto vero", "Collega la motivazione a un'attività precisa dell'azienda."),
            ["competenze"] = (3, "Conosce le basi, ma alcune parole tecniche restano generiche.",
                "ho controllato i risultati con il docente", "Prepara due esempi in cui usi un termine tecnico e spieghi cosa hai fatto."),
            ["esempi_concreti"] = (2, "Gli esempi ci sono ma manca quasi sempre il risultato finale.",
                "è stato difficile organizzarsi", "Usa lo schema situazione, azione, risultato per ogni esempio."),
            ["gestione_domande_difficili"] = (3, "Davanti alla domanda sul lavoro di gruppo resta calmo ma risponde in modo vago.",
                "abbiamo cercato di parlarne", "Ammetti la difficoltà e racconta che cosa faresti diversamente."),
        };
        var criteria = _config().Evaluation.Criteria.Select(c =>
        {
            var s = scores.TryGetValue(c.Id, out var v) ? v : (3, "Valutazione di prova della modalità demo.", "esempio", "Consiglio di prova.");
            return new JObject
            {
                ["id"] = c.Id,
                ["score"] = s.Item1,
                ["motivation"] = s.Item2,
                ["evidence"] = new JArray(s.Item3),
                ["suggestion"] = s.Item4,
            };
        });
        return new JObject
        {
            ["summary"] = "Colloquio di prova della modalità demo: buona motivazione e comunicazione chiara, esempi da rendere più concreti.",
            ["criteria"] = new JArray(criteria),
            ["strengths"] = new JArray("Motivazione chiara per il percorso", "Risposte ordinate"),
            ["improvements"] = new JArray("Chiudere ogni esempio con il risultato", "Usare i termini tecnici con un esempio"),
        }.ToString();
    }
}

/// <summary>
/// Server TTS finto della modalità demo: risponde come Gemini con un WAV di SILENZIO (24 kHz) lungo quanto
/// la frase letta a voce (circa 15 caratteri al secondo), così riproduzione, attesa e interruzione si provano
/// senza nessun suono. Il primo modello finisce la "quota giornaliera" dopo tre frasi, per vedere la rotazione.
/// </summary>
public sealed class DemoTtsHandler : HttpMessageHandler
{
    public const int CallsBeforeQuota = 3;
    public const int SampleRate = 24000;
    private readonly Dictionary<string, int> _calls = new();
    private string? _firstModel;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(250, cancellationToken);
        string model = CountingHandler.ModelOf(request.RequestUri);
        int calls;
        lock (_calls)
        {
            _firstModel ??= model;
            _calls[model] = calls = (_calls.TryGetValue(model, out int n) ? n : 0) + 1;
        }
        if (model == _firstModel && calls > CallsBeforeQuota)
            return Json(HttpStatusCode.TooManyRequests,
                "{\"error\":{\"code\":429,\"message\":\"Demo: requests per day limit exceeded on Free Tier.\"," +
                "\"details\":[{\"violations\":[{\"quotaId\":\"GenerateRequestsPerDayPerProjectPerModel-FreeTier\"}]}]}}");

        string text = "";
        try
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            text = (string?)JObject.Parse(body)["contents"]?[0]?["parts"]?[0]?["text"] ?? "";
        }
        catch (Newtonsoft.Json.JsonException) { /* durata minima */ }

        byte[] wav = Silence(text);
        var response = new JObject
        {
            ["candidates"] = new JArray(new JObject
            {
                ["content"] = new JObject
                {
                    ["role"] = "model",
                    ["parts"] = new JArray(new JObject
                    {
                        ["inlineData"] = new JObject { ["mimeType"] = "audio/wav", ["data"] = Convert.ToBase64String(wav) },
                    }),
                },
                ["finishReason"] = "STOP",
            }),
        };
        return Json(HttpStatusCode.OK, response.ToString());
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>Durata di lettura stimata: circa 15 caratteri al secondo, tra 0,5 e 30 secondi.</summary>
    public static TimeSpan Duration(string text) =>
        TimeSpan.FromSeconds(Math.Clamp((text ?? "").Length / 15.0, 0.5, 30));

    /// <summary>WAV di soli zeri: nessun suono udibile.</summary>
    public static byte[] Silence(string text) =>
        Wav.FromPcm16(new byte[(int)(Duration(text).TotalSeconds * SampleRate) * 2], SampleRate);
}
