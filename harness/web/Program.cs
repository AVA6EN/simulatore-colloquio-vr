using System.Text.Json;
using InterviewHarness;
using InterviewHarness.Config;
using InterviewHarness.Exchange;
using InterviewHarness.Guardrails;
using InterviewHarness.Prompting;
using InterviewHarness.Session;
using InterviewHarness.Speech;
using InterviewHarness.Web.Services;
using Microsoft.AspNetCore.Diagnostics;

// Dashboard locale della harness: ascolta solo su localhost, nessun login, nessun CORS.
// Avvio: dotnet run --project harness/web                 (pagina di avvio: lancia l'applicazione Unity)
//        dotnet run --project harness/web -- --demo       (Unity simulato, modello e voce finti, nessuna quota)
//        dotnet run --project harness/web -- --strumenti  (anche le pagine per provare la harness senza Unity)
bool demo = args.Contains("--demo") || Environment.GetEnvironmentVariable("HARNESS_DEMO") == "1";
bool tools = args.Contains("--strumenti") || Environment.GetEnvironmentVariable("HARNESS_STRUMENTI") == "1";
int port = 5080;
for (int i = 0; i < args.Length - 1; i++)
    if (args[i] == "--port" && int.TryParse(args[i + 1], out int p) && p is > 1023 and < 65536) port = p;
var hostArgs = args.Where((a, i) => a != "--demo" && a != "--strumenti" && a != "--port" && (i == 0 || args[i - 1] != "--port")).ToArray();

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = hostArgs,
    // dotnet run parte dalla cartella del progetto: i file in wwwroot si modificano senza ricompilare.
    WebRootPath = Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "js"))
        ? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot")
        : Path.Combine(AppContext.BaseDirectory, "wwwroot"),
});
builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenLocalhost(port);
    options.Limits.MaxRequestBodySize = 30 * 1024 * 1024; // 5 minuti di WAV 16 kHz mono ≈ 9,6 MB
});
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);
builder.Services.AddSingleton(_ => new HarnessHostOptions
{
    RootDir = FindRoot(),
    Demo = demo,
    Tools = tools,
});
builder.Services.AddSingleton<HarnessHost>();
builder.Services.AddSingleton<RunsStore>();
builder.Services.AddSingleton<InterviewService>();
builder.Services.AddSingleton<EvalService>();
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<IUnityLauncher>(services =>
{
    var options = services.GetRequiredService<HarnessHostOptions>();
    return options.Demo ? new DemoUnityLauncher(options.DemoUnityDuration) : new ProcessUnityLauncher();
});
builder.Services.AddSingleton<UnityStartService>();

var app = builder.Build();

// Errori: sempre un messaggio leggibile in italiano, mai uno stack trace.
app.UseExceptionHandler(errors => errors.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    string? field = (error as ApiException)?.Field;
    (int status, string message) = error switch
    {
        ApiException api => (api.Status, api.Message),
        HarnessException harness => (400, harness.Message),
        BadHttpRequestException bad when bad.StatusCode == 413 => (413, "Il file o la registrazione sono troppo grandi."),
        BadHttpRequestException => (400, "Richiesta non valida."),
        JsonException => (400, "Richiesta non valida: dati JSON non leggibili."),
        _ => (500, "Errore interno della dashboard. Riprova; se continua, riavvia con dotnet run --project harness/web."),
    };
    if (status == 500)
        app.Logger.LogError("Errore interno: {Type} {Message}", error?.GetType().Name, error?.Message);
    context.Response.StatusCode = status;
    await context.Response.WriteAsJsonAsync(new { errore = message, campo = field });
}));

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    headers["Content-Security-Policy"] =
        "default-src 'self'; img-src 'self' data: blob:; media-src 'self' blob:; style-src 'self'; script-src 'self'; connect-src 'self'; frame-ancestors 'none'";
    // API mai in cache; i file statici si riconvalidano sempre (dopo un aggiornamento niente JS vecchi).
    headers["Cache-Control"] = context.Request.Path.StartsWithSegments("/api") ? "no-store" : "no-cache";
    await next();
});
// Richieste da altri siti: una pagina web aperta nel browser non deve poter annullare il colloquio,
// cambiare le impostazioni o consumare quota. Le richieste senza questi header (curl, test) passano.
app.Use(async (context, next) =>
{
    var request = context.Request;
    if (request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)
        && !SameOrigin(request))
    {
        context.Response.StatusCode = 403;
        await context.Response.WriteAsJsonAsync(new { errore = "Richiesta rifiutata: arriva da un'altra pagina web. Usa la dashboard su http://localhost." });
        return;
    }
    await next();
});

// Senza --strumenti la dashboard è solo la pagina di avvio: il resto dell'API e le altre viste non esistono.
app.Use(async (context, next) =>
{
    var options = context.RequestServices.GetRequiredService<HarnessHostOptions>();
    if (!options.Tools && !AvailableWithoutTools(context.Request.Path))
    {
        context.Response.StatusCode = 404;
        if (context.Request.Path.StartsWithSegments("/api"))
            await context.Response.WriteAsJsonAsync(new { errore = "Indirizzo dell'API non trovato." });
        return;
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

var api = app.MapGroup("/api");

// ---- Stato generale -------------------------------------------------------------------------
api.MapGet("/stato", (HarnessHost host) => new
{
    demo = host.Demo,
    chiavePresente = host.HasApiKey,
    modelloDisponibile = host.CanCallModel,
    avvisoChiave = host.CanCallModel ? null : HarnessHost.MissingKeyMessage,
    modello = host.Config.Settings.Model,
    contatori = host.Counters.Snapshot(),
});

api.MapGet("/percorsi", (HarnessHost host) =>
{
    var config = host.Config;
    var persona = config.GetPersona("");
    var difficulty = config.GetDifficulty("");
    return new
    {
        percorsi = OrderedPositions(config).Select(p =>
        {
            var student = config.LoadStudent(p.ExampleStudent);
            return new
            {
                id = p.Id, titolo = p.Title, azienda = p.Company, settore = p.Sector, descrizione = p.Description.Trim(),
                esempio = new { nome = student.FirstName, corso = student.Course, cv = student.Cv.Trim() },
            };
        }),
        recruiter = new { nome = persona.Name, ruolo = persona.Role },
        livello = difficulty.Name,
        fasi = config.Phases.Select(f => new { id = f.Id, nome = f.Name }),
        maxCv = SessionSetup.MaxCvLength,
        oscurati = config.Guardrails.PiiRedaction.Select(r => r.Id),
    };
});

// ---- Avvio dell'applicazione Unity ------------------------------------------------------------
api.MapGet("/avvio/stato", (UnityStartService launcher) => launcher.State());
api.MapPost("/avvio", (HttpRequest request, UnityStartService launcher) => launcher.StartAsync(request)).DisableAntiforgery();
api.MapPut("/avvio/unity", (UnityExe body, UnityStartService launcher) => launcher.SaveExe(body.Percorso));

// ---- CV ---------------------------------------------------------------------------------------
api.MapPost("/cv/estrai", async (HttpRequest request) =>
{
    if (!request.HasFormContentType) throw new ApiException(400, "Carica un file .pdf, .txt o .md.");
    var form = await request.ReadFormAsync();
    var file = form.Files.FirstOrDefault() ?? throw new ApiException(400, "Nessun file ricevuto.");
    await using var stream = file.OpenReadStream();
    var result = CvReader.Read(file.FileName, stream);
    return new { testo = result.Text, caratteri = result.Characters, massimo = result.MaxCharacters, troppoLungo = result.TooLong, avviso = result.Warning };
}).DisableAntiforgery();

api.MapPost("/cv/oscurato", (CvText body, HarnessHost host) =>
{
    var redactor = new PiiRedactor(host.Config.Guardrails.PiiRedaction);
    return new { testo = redactor.Redact(body.Testo ?? "") };
});

// ---- Colloquio --------------------------------------------------------------------------------
api.MapGet("/colloquio", (InterviewService interviews) => interviews.State());
api.MapPost("/colloquio/avvia", (StartRequest body, InterviewService interviews) =>
    interviews.StartAsync(body, CancellationToken.None));
api.MapPost("/colloquio/rispondi", (AnswerRequest body, InterviewService interviews) =>
    interviews.RespondAsync(body, CancellationToken.None));
api.MapPost("/colloquio/feedback", (InterviewService interviews) => interviews.FeedbackAsync(CancellationToken.None));
api.MapPost("/colloquio/annulla", (InterviewService interviews) => interviews.CancelAsync(CancellationToken.None));

// ---- Voce -------------------------------------------------------------------------------------
api.MapPost("/voce/trascrivi", async (HttpRequest request, HarnessHost host) =>
{
    if (!host.CanCallModel) throw new ApiException(503, HarnessHost.MissingKeyMessage);
    if (!string.Equals(request.ContentType?.Split(';')[0].Trim(), "audio/wav", StringComparison.OrdinalIgnoreCase))
        throw new ApiException(415, "Registrazione non valida: serve un file audio/wav.");
    using var buffer = new MemoryStream();
    await request.Body.CopyToAsync(buffer);
    byte[] wav = buffer.ToArray();
    if (!Wav.IsWav(wav)) throw new ApiException(400, "Registrazione non valida: serve un file WAV.");
    var (pcm, rate, channels) = Wav.ReadPcm16(wav);
    double seconds = pcm.Length / (2.0 * rate * channels);
    if (seconds < 0.7) throw new ApiException(400, "Registrazione troppo breve: premi il microfono, parla, e premilo di nuovo quando hai finito.");
    if (seconds > 5 * 60 + 5) throw new ApiException(400, "La registrazione supera i 5 minuti.");
    if (Wav.PeakLevel(pcm) < 0.02)
        throw new ApiException(400, "Non ho sentito niente: controlla che il microfono sia acceso e consentito dal browser. Puoi anche scrivere la risposta.");
    var transcriber = new SpeechTranscriber(host.Config, host.Llm);
    string text = await transcriber.TranscribeAsync(wav);
    if (text.Length == 0) throw new ApiException(422, "Non ho capito la risposta: riprova più vicino al microfono oppure scrivila.");
    return new { testo = text, secondi = Math.Round(seconds, 1) };
});

api.MapPost("/voce/sintesi", async (SpeechRequest body, HarnessHost host, InterviewService interviews, HttpContext context) =>
{
    string text = body.Prova ? VoiceSample : interviews.SpeechOf(body.Turno) ?? throw new ApiException(404, "Battuta non trovata nel colloquio corrente.");
    var voice = host.Voice;
    // Riserva: 200 con JSON (non un errore HTTP); il browser distingue dal Content-Type (audio/wav = voce).
    if (voice.Tts == null || !voice.Fallback.Available)
        return Results.Json(new { riserva = true, avvisi = voice.TakeNotices(), motivo = voice.DisabledReason ?? voice.FailureReason });
    byte[]? wav = await voice.Fallback.TrySynthesizeAsync(text, context.RequestAborted);
    var notices = voice.TakeNotices();
    if (wav == null)
        return Results.Json(new { riserva = true, avvisi = notices, motivo = voice.FailureReason });
    context.Response.Headers["X-Tts-Modello"] = voice.Tts.Model;
    if (notices.Count > 0) context.Response.Headers["X-Tts-Avvisi"] = Uri.EscapeDataString(string.Join("\n", notices));
    return Results.File(wav, "audio/wav");
});

api.MapGet("/voce/stato", (HarnessHost host) =>
{
    var voice = host.Voice;
    var tts = voice.Tts;
    return new
    {
        demo = host.Demo,
        voce = host.Config.Settings.TtsVoice,
        attiva = tts != null && voice.Fallback.Available,
        motivo = voice.DisabledReason ?? voice.FailureReason,
        inUso = tts?.Model,
        modelli = voice.Models.Select(m => new
        {
            nome = m,
            esaurito = tts?.IsExhausted(m) ?? false,
            inUso = tts?.Model == m,
            richieste = host.Counters.GetTts(m),
        }),
        contatori = host.Counters.Snapshot(),
        // Sola lettura: gli avvisi si consegnano (una volta) solo con /voce/sintesi.
        avvisiInAttesa = voice.PeekNotices(),
        frase = VoiceSample,
        quotaGiornalieraPerModello = 10,
    };
});

api.MapPost("/voce/azzera", (HarnessHost host) =>
{
    host.ResetVoice();
    return Results.NoContent();
});

// ---- Cronologia -------------------------------------------------------------------------------
api.MapGet("/cronologia", (RunsStore runs) => runs.List());
api.MapGet("/cronologia/{id}", (string id, RunsStore runs) => Results.Content(runs.DetailJson(id), "application/json"));
api.MapGet("/cronologia/file/{name}", (string name, RunsStore runs) =>
{
    string path = runs.PathOf(name);
    string type = name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? "text/markdown; charset=utf-8" : "application/json";
    return Results.File(path, type, name);
});
api.MapDelete("/cronologia/{id}", (string id, string? conferma, RunsStore runs) => new { cancellati = runs.Delete(id, conferma) });

// ---- Valutazioni ------------------------------------------------------------------------------
api.MapGet("/eval/casi", (bool? matrice, EvalService evals) =>
{
    var cases = evals.Cases(matrice == true);
    return new
    {
        casi = cases.Select(c => new
        {
            id = c.Id, descrizione = c.Description.Trim(), percorso = c.Setup.Position,
            candidato = c.Candidate.Mode == "simulated" ? "simulato" : "risposte fisse",
        }),
        richiestePerCaso = EvalService.RequestsPerCase,
    };
});
api.MapGet("/eval/stato", (EvalService evals) => evals.State());
api.MapPost("/eval/avvia", (EvalStart body, EvalService evals) => evals.Start(body.Caso, body.Matrice));
api.MapPost("/eval/annulla", (EvalService evals) => evals.Cancel());

// ---- Anteprima del prompt ---------------------------------------------------------------------
api.MapGet("/prompt", (string? percorso, string? fase, HarnessHost host) =>
{
    var config = host.Config;
    var position = OrderedPositions(config).FirstOrDefault(p => p.Id == percorso) ?? OrderedPositions(config).First();
    int index = string.IsNullOrEmpty(fase) ? 0 : config.Phases.FindIndex(p => p.Id == fase);
    if (index < 0) throw new ApiException(400, $"Fase '{fase}' non trovata.");
    var setup = SessionSetup.FromIds(config, position.ExampleStudent, position.Id, "", "");
    var (min, max) = PromptBuilder.PhaseLimits(config.Phases[index], setup.Difficulty);
    var redactor = new PiiRedactor(config.Guardrails.PiiRedaction);
    string prompt = new PromptBuilder(config).BuildRecruiterSystem(setup, $"Corso: {setup.Student.Course}\n\n{setup.Student.Cv}",
        new PhaseState { PhaseIndex = index, MinQuestions = min, MaxQuestions = max }, new List<string>());
    return new { testo = redactor.Redact(prompt), percorso = position.Title, fase = config.Phases[index].Name, candidato = setup.Student.FirstName };
});

// ---- Impostazioni -----------------------------------------------------------------------------
api.MapGet("/impostazioni", (SettingsService settings) => settings.Read());
api.MapPut("/impostazioni", (SettingsUpdate body, SettingsService settings) => settings.Write(body));

api.MapFallback(() => Results.Json(new { errore = "Indirizzo dell'API non trovato." }, statusCode: 404));

var harnessHost = app.Services.GetRequiredService<HarnessHost>();
app.Lifetime.ApplicationStarted.Register(() =>
{
    Console.WriteLine($"Dashboard della harness: http://localhost:{port}" + (harnessHost.Demo ? "  (MODALITÀ DEMO: Unity simulato, modello e voce finti)" : ""));
    Console.WriteLine(harnessHost.Options.Tools
        ? "Strumenti attivi: colloquio in chat, cronologia, valutazioni, prompt, voce, impostazioni."
        : "Pagina di avvio di Unity. Per le pagine di prova della harness avvia con --strumenti.");
    if (!harnessHost.CanCallModel) Console.WriteLine(HarnessHost.MissingKeyMessage);
});
app.Run();

public partial class Program
{
    /// <summary>La cartella harness: dalla cartella corrente (come la CLI) oppure da quella del programma.</summary>
    private static string FindRoot()
    {
        try { return HarnessConfig.FindHarnessRoot(Directory.GetCurrentDirectory()); }
        catch (HarnessException) { return HarnessConfig.FindHarnessRoot(AppContext.BaseDirectory); }
    }

    /// <summary>Senza --strumenti: pagina di avvio, i suoi file e le API /api/percorsi e /api/avvio*.</summary>
    public static bool AvailableWithoutTools(PathString path)
    {
        if (path.StartsWithSegments("/api"))
            return path.Equals("/api/percorsi", StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments("/api/avvio");
        if (path.StartsWithSegments("/js/views")) return path.Equals("/js/views/avvio.js", StringComparison.OrdinalIgnoreCase);
        return !ToolsOnlyFiles.Any(file => path.Equals(file, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string[] ToolsOnlyFiles = { "/js/audio.js", "/js/recorder-worklet.js" };

    public const string VoiceSample = "Ciao, sono la voce del recruiter. Se mi senti bene, la sintesi vocale funziona.";

    /// <summary>Percorsi con GEN AI per primo (è la harness del gruppo GEN AI), poi gli altri in ordine di file.</summary>
    public static List<InterviewHarness.Config.JobPosition> OrderedPositions(HarnessConfig config) =>
        config.LoadPositions().OrderBy(p => p.Sector == "gen-ai" ? 0 : 1).ToList();

    /// <summary>
    /// Sec-Fetch-Site (messo dal browser) deve essere same-origin o none; senza, Origin deve avere lo stesso host e porta.
    /// Senza nessuno dei due (curl, test) la richiesta passa: la dashboard ascolta comunque solo su localhost.
    /// </summary>
    public static bool SameOrigin(HttpRequest request)
    {
        string site = request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length > 0) return site is "same-origin" or "none";
        string origin = request.Headers.Origin.ToString();
        if (origin.Length == 0) return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
               string.Equals(uri.Authority, request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record CvText(string? Testo);
public sealed record UnityExe(string? Percorso);
public sealed record SpeechRequest(int Turno, bool Prova);
public sealed record EvalStart(string? Caso, bool Matrice);
