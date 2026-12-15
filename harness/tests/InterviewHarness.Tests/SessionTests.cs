using InterviewHarness.Exchange;
using InterviewHarness.Config;
using InterviewHarness.Llm;
using InterviewHarness.Session;
using Newtonsoft.Json.Linq;
using Xunit;

namespace InterviewHarness.Tests;

/// <summary>Flusso del colloquio con un modello finto: fasi, controlli, riserva, fine.</summary>
public class SessionTests
{
    private static InterviewSession NewSession(FakeLlmClient llm, string difficulty = "") =>
        new(TestData.Config, llm, TestData.Setup(difficulty));

    [Fact]
    public async Task PrimaBattuta_EAccoglienzaENonPassaDatiPersonali()
    {
        var llm = new FakeLlmClient(TestData.Turn("Ciao Luca, sono Marco. Raccontami di te?", emotion: "friendly", gesture: "handshake"));
        var session = NewSession(llm);

        var turn = await session.StartAsync();

        Assert.Equal("accoglienza", turn.Phase);
        Assert.Equal(1, turn.TurnId);
        Assert.Equal("handshake", turn.Gesture);
        Assert.False(turn.EndOfInterview);
        Assert.Equal("recruiter_turn", llm.Requests[0].Purpose);
        Assert.NotNull(llm.Requests[0].JsonSchema);
    }

    [Fact]
    public async Task ObiettivoRaggiunto_PassaAllaFaseSuccessiva()
    {
        var llm = new FakeLlmClient(
            TestData.Turn("Ciao, presentati?", goalMet: true),
            TestData.Turn("Perché questa posizione?"));
        var session = NewSession(llm);

        await session.StartAsync();
        var turn = await session.RespondAsync("Sono Luca, studio all'ITS.");

        Assert.Equal("motivazionale", turn.Phase);
        Assert.Contains("Domande motivazionali", llm.Requests[1].System);
    }

    [Fact]
    public async Task MassimoDiDomande_ForzaIlPassaggioDiFase()
    {
        // accoglienza: max 2 domande; il modello non segnala mai l'obiettivo raggiunto
        var llm = new FakeLlmClient(_ => TestData.Turn("Dimmi di più?"));
        var session = NewSession(llm);

        await session.StartAsync();
        var second = await session.RespondAsync("risposta");
        var third = await session.RespondAsync("risposta");

        Assert.Equal("accoglienza", second.Phase);
        Assert.Equal("motivazionale", third.Phase);
    }

    [Fact]
    public async Task ViolazioneDelleRegole_RigeneraLaBattutaSpiegandoLErrore()
    {
        var llm = new FakeLlmClient(
            TestData.Turn("Sei sposato?"),
            TestData.Turn("Raccontami del tuo percorso?"));
        var session = NewSession(llm);

        var turn = await session.StartAsync();

        Assert.Equal("Raccontami del tuo percorso?", turn.Speech);
        Assert.Equal(1, session.Turns[0].Retries);
        Assert.Contains("forbidden_topic:stato_civile_figli", session.Turns[0].Violations);
        var retryMessages = llm.Requests[1].Messages;
        Assert.Equal(LlmRole.User, retryMessages[^1].Role);
        Assert.Contains("argomento vietato", retryMessages[^1].Text);
    }

    [Fact]
    public async Task CongedoPrimaDellaChiusura_VieneRigenerato()
    {
        // Visto nelle eval reali: il candidato dice "nessuna domanda, grazie" in fase tecnica
        // e il recruiter si congeda, lasciando il colloquio bloccato in un giro di saluti.
        var llm = new FakeLlmClient(
            TestData.Turn("Perfetto Luca, il colloquio si conclude qui. Arrivederci.", goalMet: true),
            TestData.Turn("Raccontami del tuo percorso all'ITS."));
        var session = NewSession(llm);

        var turn = await session.StartAsync();

        // Un invito senza punto interrogativo ("Raccontami…") resta valido.
        Assert.Equal("Raccontami del tuo percorso all'ITS.", turn.Speech);
        Assert.False(turn.EndOfInterview);
        Assert.Equal(new[] { "premature_closing" }, session.Turns[0].Violations);
        Assert.Contains("non congedarti", llm.Requests[1].Messages[^1].Text);
        Assert.Contains("senza scusarti", llm.Requests[1].Messages[^1].Text);
    }

    [Fact]
    public async Task Approfondimento_IndicaUnPuntoDeboleDiversoAOgniDomanda_DalPiuRecente()
    {
        int n = 0;
        // Obiettivo raggiunto in ogni fase tranne l'approfondimento, per restarci due battute.
        var llm = new FakeLlmClient(r => TestData.Turn($"Domanda {++n}?", !r.System.Contains("# Fase attuale: Approfondimenti"),
            "neutral", "none", $"punto debole {n}"));
        var session = NewSession(llm);

        var turn = await session.StartAsync();
        while (turn.Phase != "approfondimento") turn = await session.RespondAsync("risposta");
        int first = llm.Requests.Count - 1;
        turn = await session.RespondAsync("risposta");

        static string? Focus(string system) => system.Contains("# Punto da riprendere in questa battuta")
            ? system.Split("# Punto da riprendere in questa battuta\n\n")[1].Split('\n')[0] : null;
        string? a = Focus(llm.Requests[first].System);
        string? b = Focus(llm.Requests[first + 1].System);
        Assert.Equal($"punto debole {first}", a);   // l'ultimo registrato prima dell'approfondimento
        Assert.NotNull(b);
        Assert.NotEqual(a, b);
        Assert.Null(Focus(llm.Requests[0].System)); // nelle altre fasi nessun punto imposto
    }

    [Fact]
    public async Task InvitoAFareDomande_PrimaDellaChiusura_VieneRigenerato()
    {
        var llm = new FakeLlmClient(
            TestData.Turn("Visto che abbiamo fatto una bella panoramica, ti andrebbe di farmi tu qualche domanda?"),
            TestData.Turn("Raccontami un progetto in cui hai usato un chatbot?"));
        var session = NewSession(llm);

        var turn = await session.StartAsync();

        Assert.Equal("Raccontami un progetto in cui hai usato un chatbot?", turn.Speech);
        Assert.Contains("premature_closing", session.Turns[0].Violations);
    }

    [Fact]
    public async Task BattutaDiRiserva_NonVieneRipetutaDueVolteDiFila()
    {
        var llm = new FakeLlmClient(_ => TestData.Turn("Come intelligenza artificiale non posso."));
        var session = NewSession(llm);

        var first = await session.StartAsync();
        var second = await session.RespondAsync("Sono Luca.");

        Assert.True(session.Turns[0].UsedFallback && session.Turns[1].UsedFallback);
        Assert.NotEqual(first.Speech, second.Speech);
        Assert.Equal(TestData.Config.Guardrails.FallbackSpeech, second.Speech);
    }

    [Fact]
    public async Task ViolazioniRipetute_UsaLaBattutaDiRiserva()
    {
        var llm = new FakeLlmClient(_ => TestData.Turn("Come intelligenza artificiale non posso."));
        var session = NewSession(llm);

        var turn = await session.StartAsync();

        Assert.True(session.Turns[0].UsedFallback);
        Assert.Equal(TestData.Config.Phases[0].FallbackSpeech, turn.Speech);
        Assert.Equal(TestData.Config.Settings.MaxGuardRetries + 1, llm.Requests.Count);
    }

    [Fact]
    public async Task RispostaNonJson_ConsideraErroreERiprova()
    {
        var llm = new FakeLlmClient("non sono json", TestData.Turn("Ciao, presentati?"));
        var session = NewSession(llm);

        var turn = await session.StartAsync();

        Assert.Equal("Ciao, presentati?", turn.Speech);
        Assert.Contains("invalid_json", session.Turns[0].Violations);
    }

    [Fact]
    public async Task PuntiDeboli_VengonoPassatiAlleFasiSuccessive()
    {
        var llm = new FakeLlmClient(
            TestData.Turn("Ciao, presentati?", goalMet: true),
            TestData.Turn("Perché ti candidi?", false, "neutral", "none", "Motivazione generica, nessun riferimento all'azienda"),
            TestData.Turn("Cosa sai di noi?"));
        var session = NewSession(llm);

        await session.StartAsync();
        await session.RespondAsync("Sono Luca.");
        await session.RespondAsync("Mi piace la tecnologia.");

        Assert.Single(session.WeakPoints);
        Assert.Contains("Motivazione generica", llm.Requests[2].System);
    }

    [Fact]
    public async Task DatiPersonaliDelCandidato_NonArrivanoAlModello()
    {
        var llm = new FakeLlmClient(_ => TestData.Turn("Grazie. Cosa ti piace dello sviluppo?"));
        var session = NewSession(llm);

        await session.StartAsync();
        await session.RespondAsync("Scrivimi a luca.rossi@example.com o al 333 123 4567");

        string sent = string.Join("\n", llm.Requests[^1].Messages.Select(m => m.Text));
        Assert.DoesNotContain("luca.rossi@example.com", sent);
        Assert.DoesNotContain("333 123 4567", sent);
        Assert.Contains("[EMAIL]", sent);
    }

    [Fact]
    public async Task ColloquioCompleto_AttraversaTutteLeFasiETermina()
    {
        // Il modello finto segnala sempre l'obiettivo raggiunto; nell'ultima fase si congeda senza domande.
        var llm = new FakeLlmClient(req =>
            req.System.Contains("Fase attuale: Chiusura")
                ? TestData.Turn("Grazie Luca, ti faremo sapere. Arrivederci!", goalMet: true, emotion: "friendly", gesture: "wave")
                : TestData.Turn("Prossima domanda?", goalMet: true));
        var session = NewSession(llm);

        var turn = await session.StartAsync();
        int guard = 0;
        while (!turn.EndOfInterview && guard++ < 30) turn = await session.RespondAsync("risposta");

        Assert.True(session.IsFinished);
        Assert.Equal("chiusura", turn.Phase);
        Assert.Equal(
            TestData.Config.Phases.Select(p => p.Id),
            session.Turns.Select(t => t.Turn.Phase).Distinct());
        await Assert.ThrowsAsync<HarnessException>(() => session.RespondAsync("ancora?"));
    }

    [Fact]
    public async Task Chiusura_SeIlModelloNonSiCongeda_ForzaLUltimaBattuta()
    {
        var llm = new FakeLlmClient(req =>
            req.System.Contains("ULTIMA battuta")
                ? TestData.Turn("Grazie, arrivederci.", goalMet: true)
                : TestData.Turn("Hai domande?", goalMet: true));
        var session = NewSession(llm);

        var turn = await session.StartAsync();
        int guard = 0;
        while (!turn.EndOfInterview && guard++ < 30) turn = await session.RespondAsync("sì, una domanda");

        Assert.True(turn.EndOfInterview);
        Assert.Equal("Grazie, arrivederci.", turn.Speech);
    }

    [Theory]
    [InlineData("Puoi raccontarmi un altro esempio?")]
    [InlineData("Va bene.")]
    public async Task Chiusura_RifiutaUnaBattutaSenzaCongedo(string speech)
    {
        var llm = new FakeLlmClient(_ => TestData.Turn(speech, goalMet: true));
        var session = NewSession(llm);
        var turn = await session.StartAsync();
        for (int i = 0; !turn.EndOfInterview && i < 30; i++)
            turn = await session.RespondAsync("risposta");

        Assert.True(turn.EndOfInterview);
        Assert.Equal(InterviewSession.ClosingFallbackSpeech, turn.Speech);
        Assert.Contains("missing_conclusion", session.Turns[^1].Violations);
    }

    [Fact]
    public async Task ReteAssente_UsaLaRiservaEPoiProvaIlTurnoSuccessivo()
    {
        int attempts = 0;
        var llm = new FakeLlmClient(_ =>
        {
            if (++attempts == 1) throw new HttpRequestException("offline");
            return TestData.Turn("Raccontami com'è andato il tuo tirocinio?");
        });
        var session = NewSession(llm);

        var first = await session.StartAsync();
        var second = await session.RespondAsync("Ho lavorato su un'app.");

        Assert.Equal(TestData.Config.Phases[0].FallbackSpeech, first.Speech);
        Assert.Contains("Connessione", session.Turns[0].GenerationError);
        Assert.False(session.Turns[1].UsedFallback);
        Assert.Equal(2, second.TurnId);
    }

    [Fact]
    public async Task ChiaveRifiutata_IlColloquioProsegueEMostraIlMotivo()
    {
        var llm = new FakeLlmClient(_ =>
            throw new HarnessException("Errore Gemini 403 (recruiter_turn): Verifica la chiave API Gemini e le autorizzazioni del progetto."));
        var session = NewSession(llm);

        var first = await session.StartAsync();

        Assert.False(string.IsNullOrWhiteSpace(first.Speech));
        Assert.True(session.Turns[0].UsedFallback);
        Assert.Contains("Verifica la chiave API Gemini", session.Turns[0].GenerationError);
        Assert.False(first.EndOfInterview);
    }

    [Fact]
    public async Task Timeout_AnnullaLaRichiestaEUsaLaRiserva()
    {
        var config = HarnessConfig.Load(TestData.Config.RootDir);
        config.Settings.TurnTimeoutSeconds = 1;
        var session = new InterviewSession(config, new SlowLlmClient(), TestData.Setup());

        var first = await session.StartAsync();

        Assert.Equal(config.Phases[0].FallbackSpeech, first.Speech);
        Assert.True(session.Turns[0].UsedFallback);
        Assert.Contains("in tempo", session.Turns[0].GenerationError);
    }

    [Fact]
    public async Task TurnoAnnullato_NonDuplicaLaRispostaQuandoSiRiprova()
    {
        using var cancellation = new CancellationTokenSource();
        int attempts = 0;
        var llm = new FakeLlmClient(_ =>
        {
            if (++attempts == 2) cancellation.Cancel();
            return TestData.Turn("Puoi raccontarmi del tuo tirocinio?", goalMet: true);
        });
        var session = NewSession(llm);
        await session.StartAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.RespondAsync("Ho svolto uno stage.", cancellation.Token));
        Assert.Equal("accoglienza", session.CurrentPhaseId);
        Assert.Single(session.Transcript);

        var next = await session.RespondAsync("Ho svolto uno stage.");
        Assert.Equal("motivazionale", next.Phase);
        Assert.Single(session.Transcript, entry => entry.Speaker == "candidate");
        Assert.Single(llm.Requests[^1].Messages, message => message.Text == "Ho svolto uno stage.");
    }

    [Fact]
    public async Task ProfiloInserito_PersonalizzaLeDomandeEOscuraICampi()
    {
        var llm = new FakeLlmClient(TestData.Turn("Mi racconti del progetto di accessibilità?"));
        var start = new SessionStart { PositionId = "junior-ar-vr-developer" };
        var profile = new StudentProfile { FirstName = "studente@example.com", Cv = "Progetto di accessibilità. IBAN IT60 X054 2811 1010 0000 0123 456" };
        var setup = SessionSetup.FromProfile(TestData.Config, start, profile);
        var session = new InterviewSession(TestData.Config, llm, setup);
        await session.StartAsync();

        var request = Assert.Single(llm.Requests);
        Assert.Contains("Progetto di accessibilità", request.System);
        Assert.Contains("[IBAN]", request.System);
        Assert.DoesNotContain("studente@example.com", request.System);
        Assert.DoesNotContain("studente@example.com", Assert.Single(request.Messages).Text);
        Assert.Throws<HarnessException>(() => SessionSetup.FromProfile(TestData.Config, start, new StudentProfile()));
        Assert.Throws<HarnessException>(() => SessionSetup.FromProfile(TestData.Config, start,
            new StudentProfile { Cv = new string('a', SessionSetup.MaxCvLength + 1) }));
    }

    [Fact]
    public async Task GestoRipetuto_VieneSostituitoAllaTerzaBattuta()
    {
        var llm = new FakeLlmClient(_ => TestData.Turn("Puoi farmi un esempio?", gesture: "nod"));
        var session = NewSession(llm);

        var first = await session.StartAsync();
        var second = await session.RespondAsync("Una risposta.");
        var third = await session.RespondAsync("Un'altra risposta.");

        Assert.Equal(new[] { "nod", "nod", "none" }, new[] { first.Gesture, second.Gesture, third.Gesture });
    }

    [Fact]
    public async Task JSONConTipiErrati_RigeneraLaBattuta()
    {
        var llm = new FakeLlmClient("{\"speech\":{},\"emotion\":[]}", TestData.Turn("Come hai iniziato?"));
        var session = NewSession(llm);
        var turn = await session.StartAsync();

        Assert.Equal("Come hai iniziato?", turn.Speech);
        Assert.Equal(1, session.Turns[0].Retries);
    }

    [Fact]
    public async Task TurnoDaUnity_ConservaLaPausaPerIlFeedback()
    {
        var session = NewSession(new FakeLlmClient(_ => TestData.Turn("Puoi farmi un esempio?")));
        await session.StartAsync();
        await session.RespondAsync(new CandidateTurn { Text = "Sì, durante lo stage.", SilenceSeconds = 1.4 });

        var candidate = Assert.Single(session.Transcript, entry => entry.Speaker == "candidate");
        Assert.Equal(1.4, candidate.SilenceSeconds);
        Assert.Contains("pausa: 1.4 s", Feedback.FeedbackGenerator.FormatTranscript(session.Setup, session.Transcript));
    }

    private sealed class SlowLlmClient : ILlmClient
    {
        public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new LlmResponse();
        }
    }

    [Fact]
    public void RecruiterTurn_UsaINomiDeiCampiDelFormatoDiScambio()
    {
        var json = JObject.Parse(ExchangeSerializer.ToJson(new RecruiterTurn { TurnId = 3, Phase = "tecnica", Speech = "Ciao" }));
        foreach (var field in new[] { "version", "type", "turn_id", "phase", "speech", "emotion", "gesture", "intensity", "end_of_interview" })
            Assert.True(json.ContainsKey(field), field);
        Assert.Equal("recruiter_turn", (string?)json["type"]);
    }

    [Theory]
    [InlineData(@"C:\Users\Elia\cv.txt", true)]
    [InlineData("\"C:\\cv\"", true)]
    [InlineData("documenti/cv", true)]
    [InlineData("cv.PDF", true)]
    [InlineData("curriculum.md", true)]
    [InlineData("Elia", false)]
    [InlineData("Anna Maria D'Angelo", false)]
    [InlineData("Dr. Rossi", false)]
    [InlineData("", false)]
    public void Nome_CheSembraUnPercorso_VieneRiconosciuto(string name, bool path)
    {
        Assert.Equal(path, SessionSetup.LooksLikePath(name));
    }
}
