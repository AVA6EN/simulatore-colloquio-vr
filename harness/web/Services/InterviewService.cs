using System.Globalization;
using InterviewHarness.Config;
using InterviewHarness.Exchange;
using InterviewHarness.Guardrails;
using InterviewHarness.Prompting;
using InterviewHarness.Session;

namespace InterviewHarness.Web.Services;

/// <summary>Errore con stato HTTP e messaggio leggibile in italiano (mai uno stack trace).</summary>
public sealed class ApiException : Exception
{
    public ApiException(int status, string message, string? field = null) : base(message) { Status = status; Field = field; }
    public int Status { get; }
    /// <summary>Campo del modulo a cui si riferisce l'errore (la pagina lo mostra lì vicino); null = errore generale.</summary>
    public string? Field { get; }
}

public sealed class StartRequest
{
    public string PositionId { get; set; } = "";
    /// <summary>"esempio" = profilo di esempio del percorso; "cv" = nome e CV del candidato.</summary>
    public string Mode { get; set; } = "esempio";
    public string? Name { get; set; }
    public string? Cv { get; set; }
}

public sealed class AnswerRequest
{
    public string Text { get; set; } = "";
    public double? SilenceSeconds { get; set; }
    /// <summary>"scritta" o "voce": solo per la trascrizione mostrata.</summary>
    public string? Channel { get; set; }
}

/// <summary>
/// Un solo colloquio attivo alla volta, come InterviewController: battute, fine anticipata,
/// feedback ripetibile se fallisce, annullamento. Salva nella stessa forma della CLI
/// (runs/&lt;data&gt;-chat.json e runs/&lt;data&gt;-feedback.md).
/// </summary>
public sealed class InterviewService
{
    private readonly HarnessHost _host;
    private readonly RunsStore _runs;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private Active? _active;

    private sealed class Active
    {
        public required InterviewSession Session { get; init; }
        public required string Stamp { get; init; }
        public required HarnessConfig Config { get; init; }
        public FeedbackReport? Feedback { get; set; }
        public string? FeedbackError { get; set; }
        public string? FeedbackFile { get; set; }
        public string? RunFile { get; set; }
        public string? StorageError { get; set; }
        public bool Cancelled { get; set; }
        public List<string> Channels { get; } = new();
    }

    public InterviewService(HarnessHost host, RunsStore runs)
    {
        _host = host;
        _runs = runs;
    }

    public object State() => Describe(_active);

    public async Task<object> StartAsync(StartRequest request, CancellationToken ct)
    {
        await Enter(ct);
        try
        {
            if (_active != null && _active.Feedback == null && !_active.Cancelled)
                throw new ApiException(409, "C'è già un colloquio in corso: terminalo o annullalo prima di iniziarne un altro.");
            if (!_host.CanCallModel) throw new ApiException(503, HarnessHost.MissingKeyMessage);

            var config = _host.Config;
            var position = config.LoadPositions().FirstOrDefault(p => p.Id == request.PositionId)
                ?? throw new ApiException(400, "Scegli un percorso valido.");
            SessionSetup setup;
            if (request.Mode == "cv")
            {
                string name = (request.Name ?? "").Trim();
                if (name.Length == 0) throw new ApiException(400, "Scrivi il nome del candidato.");
                if (name.Length > 60) throw new ApiException(400, "Il nome può avere al massimo 60 caratteri.");
                if (SessionSetup.LooksLikePath(name))
                    throw new ApiException(400, "Sembra un percorso o un file, non un nome: scrivi solo il nome del candidato.");
                setup = SessionSetup.FromProfile(config, new SessionStart { PositionId = position.Id },
                    new StudentProfile { FirstName = name, Cv = request.Cv ?? "" });
            }
            else
            {
                setup = SessionSetup.FromIds(config, position.ExampleStudent, position.Id, "", "");
            }

            var session = new InterviewSession(config, _host.Llm, setup);
            await session.StartAsync(ct);
            _active = new Active
            {
                Session = session,
                Config = config,
                // Stesso formato della CLI (con i decimi di microsecondo): due colloqui nello stesso secondo non si sovrascrivono.
                Stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture),
            };
            Save(_active);
            return Describe(_active);
        }
        finally { _busy.Release(); }
    }

    public async Task<object> RespondAsync(AnswerRequest request, CancellationToken ct)
    {
        await Enter(ct);
        try
        {
            var active = RequireRunning();
            if (active.Session.IsFinished)
                throw new ApiException(409, "Il colloquio è concluso: genera il feedback.");
            string text = (request.Text ?? "").Trim();
            if (text.Length == 0) throw new ApiException(400, "Scrivi una risposta oppure registrala a voce.");
            if (text.Length > 4000) throw new ApiException(400, "La risposta può avere al massimo 4000 caratteri.");
            await active.Session.RespondAsync(new CandidateTurn { Text = text, SilenceSeconds = request.SilenceSeconds }, ct);
            active.Channels.Add(request.Channel == "voce" ? "voce" : "scritta");
            Save(active);
            return Describe(active);
        }
        finally { _busy.Release(); }
    }

    /// <summary>Feedback finale; si può ripetere se la generazione fallisce. Termina anche un colloquio non concluso.</summary>
    public async Task<object> FeedbackAsync(CancellationToken ct)
    {
        await Enter(ct);
        try
        {
            var active = _active ?? throw new ApiException(409, "Nessun colloquio da valutare.");
            if (active.Cancelled) throw new ApiException(409, "Il colloquio è stato annullato.");
            if (active.Feedback != null) return Describe(active);
            if (!active.Session.Transcript.Any(t => t.Speaker == "candidate"))
                throw new ApiException(400, "Rispondi almeno a una domanda prima di chiedere il feedback.");
            try
            {
                var end = await active.Session.EndAsync(ct);
                active.Feedback = end.Feedback;
                active.FeedbackError = null;
                Save(active);
                string markdown = FeedbackMarkdown.Build(active.Session.Setup, active.Session.Transcript, end.Feedback);
                if (_host.Demo) markdown = RunsStore.DemoNote("Colloquio di prova (demo)") + markdown;
                active.FeedbackFile = _runs.SaveFeedbackMarkdown(active.Stamp, markdown);
            }
            catch (HarnessException ex)
            {
                active.FeedbackError = ex.Message + " La trascrizione è salvata: puoi riprovare.";
                Save(active);
            }
            return Describe(active);
        }
        finally { _busy.Release(); }
    }

    public async Task<object> CancelAsync(CancellationToken ct)
    {
        await Enter(ct);
        try
        {
            if (_active != null && _active.Feedback == null)
            {
                _active.Cancelled = true;
                Save(_active);
            }
            _active = null;
            return Describe(null);
        }
        finally { _busy.Release(); }
    }

    /// <summary>Testo della battuta corrente da leggere (per la voce): solo battute della sessione, niente testo libero.</summary>
    public string? SpeechOf(int turnId)
    {
        var turns = _active?.Session.Turns;
        return turns?.FirstOrDefault(t => t.Turn.TurnId == turnId)?.Turn.Speech;
    }

    private async Task Enter(CancellationToken ct)
    {
        if (!await _busy.WaitAsync(TimeSpan.Zero, ct))
            throw new ApiException(409, "Attendi: la recruiter sta ancora rispondendo.");
    }

    private Active RequireRunning() =>
        _active is { Cancelled: false } active && active.Feedback == null
            ? active
            : throw new ApiException(409, "Nessun colloquio in corso: avviane uno nuovo.");

    private void Save(Active active)
    {
        var session = active.Session;
        var setup = session.Setup;
        try
        {
            active.RunFile = _runs.SaveJson(active.Stamp, "chat", new
            {
                setup = new { student = setup.Student.FirstName, position = setup.Position.Id, recruiter = setup.Persona.Id, difficulty = setup.Difficulty.Id },
                transcript = session.Transcript,
                turns = session.Turns,
                feedback = active.Feedback,
                source = "dashboard",
                demo = _host.Demo,
                status = active.Cancelled ? "annullato" : active.Feedback != null ? "valutato" : session.IsFinished ? "concluso" : "in_corso",
            });
            active.StorageError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            active.StorageError = "Impossibile salvare la trascrizione in harness/runs.";
        }
    }

    private object Describe(Active? active)
    {
        if (active == null) return new { attivo = false };
        var session = active.Session;
        var config = active.Config;
        var setup = session.Setup;
        int currentIndex = config.Phases.FindIndex(p => p.Id == session.CurrentPhaseId);
        var recruiterLines = session.Transcript.Where(t => t.Speaker == "recruiter").ToList();
        var phases = config.Phases.Select((phase, index) =>
        {
            var (min, max) = PromptBuilder.PhaseLimits(phase, setup.Difficulty);
            var lines = recruiterLines.Where(t => t.Phase == phase.Id).ToList();
            return new
            {
                id = phase.Id,
                nome = phase.Name,
                obiettivo = phase.Goal,
                min,
                max,
                battute = lines.Count,
                domande = lines.Sum(l => OutputGuard.CountQuestions(l.Text)),
                stato = session.IsFinished || index < currentIndex ? "fatta" : index == currentIndex ? "corrente" : "da_fare",
            };
        }).ToList();

        int candidateIndex = 0;
        int turnIndex = 0;
        var messages = new List<object>();
        foreach (var entry in session.Transcript)
        {
            if (entry.Speaker == "recruiter")
            {
                var record = session.Turns[turnIndex++];
                messages.Add(new
                {
                    chi = "recruiter",
                    testo = entry.Text,
                    fase = entry.Phase,
                    turno = new
                    {
                        id = record.Turn.TurnId,
                        emozione = record.Turn.Emotion,
                        gesto = record.Turn.Gesture,
                        intensita = record.Turn.Intensity,
                        fine = record.Turn.EndOfInterview,
                        rigenerazioni = record.Retries,
                        violazioni = record.Violations,
                        riserva = record.UsedFallback,
                        erroreGenerazione = record.GenerationError,
                        millisecondi = record.ElapsedMilliseconds,
                        json = ExchangeSerializer.ToJson(record.Turn, indented: true),
                    },
                });
            }
            else
            {
                string channel = candidateIndex < active.Channels.Count ? active.Channels[candidateIndex] : "scritta";
                candidateIndex++;
                messages.Add(new { chi = "candidato", testo = entry.Text, fase = entry.Phase, canale = channel });
            }
        }

        return new
        {
            attivo = true,
            id = active.Stamp,
            annullato = active.Cancelled,
            concluso = session.IsFinished,
            faseCorrente = session.CurrentPhaseId,
            candidato = setup.Student.FirstName,
            percorso = new { id = setup.Position.Id, titolo = setup.Position.Title, azienda = setup.Position.Company },
            recruiter = new { nome = setup.Persona.Name, ruolo = setup.Persona.Role },
            livello = setup.Difficulty.Name,
            fasi = phases,
            messaggi = messages,
            feedback = active.Feedback,
            erroreFeedback = active.FeedbackError,
            fileTrascrizione = active.RunFile == null ? null : Path.GetFileName(active.RunFile),
            fileFeedback = active.FeedbackFile == null ? null : Path.GetFileName(active.FeedbackFile),
            erroreSalvataggio = active.StorageError,
        };
    }
}
