using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using InterviewHarness.Speech;
using InterviewHarness.Web.Services;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace InterviewHarness.Web.Tests;

/// <summary>Endpoint della dashboard con modello finto (demo) o server HTTP finto: nessuna chiamata reale.</summary>
public class DashboardTests
{
    private static async Task<JsonElement> AnswerUntilEnd(Dashboard d, JsonElement state)
    {
        for (int i = 0; i < 20 && !state.GetProperty("concluso").GetBoolean(); i++)
            state = await d.Post("/api/colloquio/rispondi", new { text = $"Risposta di prova numero {i + 1} con un esempio concreto.", channel = i % 2 == 0 ? "scritta" : "voce" });
        return state;
    }

    [Fact]
    public async Task ColloquioCompleto_InDemo_SalvaTrascrizioneEFeedbackComeLaCli()
    {
        using var d = new Dashboard(demo: true);

        var state = await d.Post("/api/colloquio/avvia", new { positionId = "junior-genai-specialist", mode = "esempio" });
        Assert.True(state.GetProperty("attivo").GetBoolean());
        Assert.Equal(5, state.GetProperty("fasi").GetArrayLength());
        var first = state.GetProperty("messaggi")[0].GetProperty("turno");
        Assert.Contains("\"type\": \"recruiter_turn\"", first.GetProperty("json").GetString());

        state = await AnswerUntilEnd(d, state);
        Assert.True(state.GetProperty("concluso").GetBoolean());
        var turns = state.GetProperty("messaggi").EnumerateArray().Where(m => m.GetProperty("chi").GetString() == "recruiter")
            .Select(m => m.GetProperty("turno")).ToList();
        Assert.Contains(turns, t => t.GetProperty("riserva").GetBoolean());              // battuta di riserva della demo
        Assert.Contains(turns, t => t.GetProperty("rigenerazioni").GetInt32() > 0);       // rigenerazione della demo
        Assert.True(turns.Select(t => t.GetProperty("emozione").GetString()).Distinct().Count() >= 4);
        Assert.True(turns.Select(t => t.GetProperty("gesto").GetString()).Distinct().Count() >= 4);

        state = await d.Post("/api/colloquio/feedback");
        var feedback = state.GetProperty("feedback");
        Assert.InRange(feedback.GetProperty("overallScore").GetDouble(), 1, 5);
        Assert.Equal(5, feedback.GetProperty("criteria").GetArrayLength());

        string stamp = state.GetProperty("fileTrascrizione").GetString()!.Replace("-chat.json", "");
        string markdown = File.ReadAllText(Path.Combine(d.RunsDir, $"{stamp}-feedback.md"));
        Assert.StartsWith("> **Colloquio di prova (demo):**", markdown);
        Assert.Contains("\n# Feedback del colloquio — ", markdown);
        Assert.Contains("| Criterio | Voto | Peso |", markdown);
        var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(d.RunsDir, $"{stamp}-chat.json"))).RootElement;
        Assert.Equal("valutato", saved.GetProperty("status").GetString());
        Assert.True(saved.GetProperty("demo").GetBoolean());
        Assert.True(saved.GetProperty("feedback").GetProperty("overall_score").GetDouble() > 0);

        // Cronologia: la voce c'è, il dettaglio si apre, i file si scaricano.
        var list = await d.Get("/api/cronologia");
        var entry = list.EnumerateArray().Single();
        Assert.Equal("colloquio", entry.GetProperty("tipo").GetString());
        Assert.True(entry.GetProperty("demo").GetBoolean());
        Assert.Equal(stamp, entry.GetProperty("id").GetString());
        var detail = await d.Get("/api/cronologia/" + stamp);
        Assert.Contains("Feedback del colloquio", detail.GetProperty("markdown").GetString());
        var download = await d.Http.GetAsync($"/api/cronologia/file/{stamp}-feedback.md");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
    }

    [Fact]
    public async Task UnSoloColloquio_AllaVolta_EAnnullamentoSegnato()
    {
        using var d = new Dashboard(demo: true);
        await d.Post("/api/colloquio/avvia", new { positionId = "junior-genai-specialist", mode = "esempio" });

        var (status, error) = await Dashboard.Failure(await d.Http.PostAsJsonAsync("/api/colloquio/avvia", new { positionId = "junior-genai-specialist", mode = "esempio" }));
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("già un colloquio", error);

        var state = await d.Post("/api/colloquio/annulla");
        Assert.False(state.GetProperty("attivo").GetBoolean());
        var entry = (await d.Get("/api/cronologia")).EnumerateArray().Single();
        Assert.Equal("annullato", entry.GetProperty("stato").GetString());
    }

    [Fact]
    public async Task FeedbackRipetibile_SeLaGenerazioneFallisce()
    {
        // Battute dal server finto; il feedback fallisce la prima volta (JSON non valido) e riesce la seconda.
        int feedbackCalls = 0;
        var llm = new FakeHttp(request =>
        {
            string body = request.Content!.ReadAsStringAsync().Result;
            bool feedback = body.Contains("\"strengths\"", StringComparison.Ordinal); // schema JSON del feedback
            if (feedback && ++feedbackCalls == 1) return FakeHttp.Json(HttpStatusCode.OK, Gemini("non è json"));
            if (feedback) return FakeHttp.Json(HttpStatusCode.OK, Gemini(FeedbackJson()));
            return FakeHttp.Json(HttpStatusCode.OK, Gemini("{\"speech\":\"Grazie, arrivederci e buona giornata.\",\"emotion\":\"friendly\",\"gesture\":\"wave\",\"intensity\":0.5,\"phase_goal_met\":true,\"weak_points\":[]}"));
        });
        using var d = new Dashboard(demo: false, withKey: true, llm: llm);
        await d.Post("/api/colloquio/avvia", new { positionId = "junior-genai-specialist", mode = "esempio" });
        await d.Post("/api/colloquio/rispondi", new { text = "Una risposta." });

        var state = await d.Post("/api/colloquio/feedback");
        if (state.GetProperty("feedback").ValueKind == JsonValueKind.Null)
        {
            Assert.Contains("puoi riprovare", state.GetProperty("erroreFeedback").GetString());
            state = await d.Post("/api/colloquio/feedback");
        }
        Assert.NotEqual(JsonValueKind.Null, state.GetProperty("feedback").ValueKind);
    }

    [Fact]
    public async Task Errore503DelModello_DiventaBattutaDiRiserva_SenzaEccezioniGrezze()
    {
        var llm = new FakeHttp(_ => FakeHttp.Json(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"code\":503,\"message\":\"The model is overloaded.\"}}"));
        using var d = new Dashboard(demo: false, withKey: true, llm: llm, localSettings: "turn_timeout_seconds: 5\n");

        var state = await d.Post("/api/colloquio/avvia", new { positionId = "junior-genai-specialist", mode = "esempio" });

        var turn = state.GetProperty("messaggi")[0].GetProperty("turno");
        Assert.True(turn.GetProperty("riserva").GetBoolean());
        Assert.False(string.IsNullOrEmpty(turn.GetProperty("erroreGenerazione").GetString()));
        Assert.DoesNotContain("Exception", state.ToString());
        Assert.True(llm.Urls.Count >= 1);
    }

    [Theory]
    [InlineData(@"C:\Users\prova\cv.pdf")]
    [InlineData("documenti/cv")]
    [InlineData("curriculum.txt")]
    public async Task NomeCheSembraUnFile_Rifiutato(string name)
    {
        using var d = new Dashboard(demo: true);
        var (status, error) = await Dashboard.Failure(await d.Http.PostAsJsonAsync("/api/colloquio/avvia",
            new { positionId = "junior-genai-specialist", mode = "cv", name, cv = "Diploma di perito informatico." }));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("percorso o un file", error);
    }

    [Fact]
    public async Task CvTroppoLungo_Rifiutato()
    {
        using var d = new Dashboard(demo: true);
        var (status, error) = await Dashboard.Failure(await d.Http.PostAsJsonAsync("/api/colloquio/avvia",
            new { positionId = "junior-genai-specialist", mode = "cv", name = "Anna", cv = new string('a', 12001) }));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("12000", error);
    }

    [Fact]
    public async Task Pdf_ConTesto_Estratto_SenzaTesto_ErroreChiaro()
    {
        using var d = new Dashboard(demo: true);

        var withText = new PdfDocumentBuilder();
        var font = withText.AddStandard14Font(Standard14Font.Helvetica);
        withText.AddPage(595, 842).AddText("Diploma di perito informatico", 12, new UglyToad.PdfPig.Core.PdfPoint(50, 780), font);
        var ok = await d.Http.PostAsync("/api/cv/estrai", Upload(withText.Build(), "cv.pdf"));
        var result = await Dashboard.Read(ok);
        Assert.Contains("perito informatico", result.GetProperty("testo").GetString());

        var empty = new PdfDocumentBuilder();
        empty.AddPage(595, 842);
        var (status, error) = await Dashboard.Failure(await d.Http.PostAsync("/api/cv/estrai", Upload(empty.Build(), "scansione.pdf")));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("non contiene testo estraibile", error);

        var (badStatus, badError) = await Dashboard.Failure(await d.Http.PostAsync("/api/cv/estrai", Upload(Encoding.UTF8.GetBytes("x"), "cv.docx")));
        Assert.Equal(HttpStatusCode.BadRequest, badStatus);
        Assert.Contains("Formato non supportato", badError);
    }

    [Fact]
    public async Task CvDaFileDiTesto_LungoOltreIlLimite_RestituitoConAvviso()
    {
        using var d = new Dashboard(demo: true);
        var result = await Dashboard.Read(await d.Http.PostAsync("/api/cv/estrai", Upload(Encoding.UTF8.GetBytes(new string('b', 13000)), "cv.txt")));
        Assert.True(result.GetProperty("troppoLungo").GetBoolean());
        Assert.Contains("accorcialo", result.GetProperty("avviso").GetString());
    }

    [Fact]
    public async Task Impostazioni_ValidateEScritteSoloInSettingsLocal()
    {
        using var d = new Dashboard(demo: true);
        string settingsPath = Path.Combine(d.Root, "config", "settings.yaml");
        string before = File.ReadAllText(settingsPath);
        var current = (await d.Get("/api/impostazioni")).GetProperty("valori");
        var models = current.GetProperty("ttsModels").EnumerateArray().Select(m => m.GetString()!).Reverse().ToList();

        object Body(int timeout, string model = "gemini-3.5-flash-lite", string voice = "Kore") => new
        {
            model, turnEffort = "low", feedbackEffort = "high", turnTimeoutSeconds = timeout, ttsTimeoutSeconds = 60,
            ttsModels = models, ttsVoice = voice, transcriptionModel = "",
        };

        var (status, error) = await Dashboard.Failure(await d.Http.PutAsJsonAsync("/api/impostazioni", Body(2, "Modello Strano!")));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("timeout delle battute", error);
        Assert.Contains("modello", error);
        Assert.False(File.Exists(Path.Combine(d.Root, "config", "settings.local.yaml")));

        var saved = await Dashboard.Read(await d.Http.PutAsJsonAsync("/api/impostazioni", Body(25)));
        Assert.Equal(25, saved.GetProperty("valori").GetProperty("turnTimeoutSeconds").GetInt32());
        string local = File.ReadAllText(Path.Combine(d.Root, "config", "settings.local.yaml"));
        Assert.Contains("turn_timeout_seconds: 25", local);
        Assert.Contains("tts_voice: Kore", local);
        Assert.Contains("- gemini-2.5-flash-preview-tts", local);
        Assert.DoesNotContain("feedback_effort", local); // uguale a settings.yaml: non va sovrascritto
        Assert.Equal(before, File.ReadAllText(settingsPath));
    }

    [Fact]
    public async Task Chiave_MaiPresenteNelleRisposte()
    {
        using var d = new Dashboard(demo: false, withKey: true,
            tts: new FakeHttp(_ => FakeHttp.Json(HttpStatusCode.TooManyRequests, DailyQuota)));
        var bodies = new List<string>();
        foreach (string path in new[] { "/api/stato", "/api/percorsi", "/api/impostazioni", "/api/voce/stato", "/api/cronologia",
                     "/api/prompt", "/api/eval/casi", "/api/eval/stato", "/api/colloquio", "/api/inesistente" })
            bodies.Add(await (await d.Http.GetAsync(path)).Content.ReadAsStringAsync());
        bodies.Add(await (await d.Http.PostAsJsonAsync("/api/voce/sintesi", new { prova = true })).Content.ReadAsStringAsync());

        Assert.All(bodies, body => Assert.DoesNotContain(Dashboard.SecretKey, body));
        Assert.Contains("\"chiavePresente\":true", bodies[0]);
        foreach (string file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "wwwroot"), "*", SearchOption.AllDirectories))
            Assert.DoesNotContain(Dashboard.SecretKey, File.ReadAllText(file));
    }

    [Fact]
    public async Task SenzaChiave_ErroreChiaro_ELeAltrePagineFunzionano()
    {
        using var d = new Dashboard(demo: false, withKey: false);
        var status = await d.Get("/api/stato");
        Assert.False(status.GetProperty("modelloDisponibile").GetBoolean());

        var (code, error) = await Dashboard.Failure(await d.Http.PostAsJsonAsync("/api/colloquio/avvia", new { positionId = "junior-genai-specialist", mode = "esempio" }));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, code);
        Assert.Contains("GEMINI_API_KEY", error);

        Assert.Contains("Ruolo", (await d.Get("/api/prompt")).GetProperty("testo").GetString());
        Assert.Equal(JsonValueKind.Array, (await d.Get("/api/cronologia")).ValueKind);
    }

    private const string DailyQuota =
        "{\"error\":{\"code\":429,\"message\":\"requests per day limit exceeded on Free Tier\",\"details\":[{\"violations\":[{\"quotaId\":\"GenerateRequestsPerDayPerProjectPerModel-FreeTier\"}]}]}}";

    [Fact]
    public async Task Voce_PrimoModelloEsaurito_UsaIlSecondo_TuttiEsauriti_RiservaConUnSoloAvviso()
    {
        string first = "";
        var tts = new FakeHttp(request =>
        {
            string model = CountingHandler.ModelOf(request.RequestUri);
            if (first == "") first = model;
            return model == first
                ? FakeHttp.Json(HttpStatusCode.TooManyRequests, DailyQuota)
                : FakeHttp.Json(HttpStatusCode.OK, Gemini(null, Wav.FromPcm16(new byte[480], 24000)));
        });
        using var d = new Dashboard(demo: false, withKey: true, tts: tts);

        var response = await d.Http.PostAsJsonAsync("/api/voce/sintesi", new { prova = true });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("audio/wav", response.Content.Headers.ContentType?.MediaType);
        string notices = Uri.UnescapeDataString(response.Headers.GetValues("X-Tts-Avvisi").Single());
        Assert.Contains("uso gemini-3.8-flash-tts", notices);

        var second = await d.Http.PostAsJsonAsync("/api/voce/sintesi", new { prova = true });
        Assert.False(second.Headers.Contains("X-Tts-Avvisi")); // l'avviso del cambio di modello arriva una volta sola

        var voice = await d.Get("/api/voce/stato");
        var models = voice.GetProperty("modelli").EnumerateArray().ToList();
        Assert.True(models[0].GetProperty("esaurito").GetBoolean());
        Assert.True(models[1].GetProperty("inUso").GetBoolean());
        Assert.Equal(1, models[0].GetProperty("richieste").GetInt32()); // il modello esaurito non viene richiamato
    }

    [Fact]
    public async Task Voce_TuttiIModelliEsauriti_Riserva200ConUnSoloAvviso()
    {
        var tts = new FakeHttp(_ => FakeHttp.Json(HttpStatusCode.TooManyRequests, DailyQuota));
        using var d = new Dashboard(demo: false, withKey: true, tts: tts);

        var first = await Dashboard.ReadFallback(await d.Http.PostAsJsonAsync("/api/voce/sintesi", new { prova = true }));
        Assert.True(first.GetProperty("riserva").GetBoolean());
        Assert.Single(first.GetProperty("avvisi").EnumerateArray());
        int calls = tts.Urls.Count;

        var second = await Dashboard.ReadFallback(await d.Http.PostAsJsonAsync("/api/voce/sintesi", new { prova = true }));
        Assert.Empty(second.GetProperty("avvisi").EnumerateArray());
        Assert.Equal(calls, tts.Urls.Count); // passata alla riserva: Gemini non viene più chiamato
    }

    [Fact]
    public async Task Demo_VoceFintaSilenziosa_LungaQuantoLaFrase()
    {
        using var d = new Dashboard(demo: true);
        var state = await d.Post("/api/colloquio/avvia", new { positionId = "junior-genai-specialist", mode = "esempio" });
        var first = state.GetProperty("messaggi")[0];
        int turn = first.GetProperty("turno").GetProperty("id").GetInt32();
        string speech = first.GetProperty("testo").GetString()!;

        var response = await d.Http.PostAsJsonAsync("/api/voce/sintesi", new { turno = turn });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var (pcm, rate, channels) = Wav.ReadPcm16(await response.Content.ReadAsByteArrayAsync());

        Assert.Equal(0.0, Wav.PeakLevel(pcm));                                  // nessun suono udibile
        double seconds = pcm.Length / (2.0 * rate * channels);
        Assert.Equal(DemoTtsHandler.Duration(speech).TotalSeconds, seconds, 1);   // durata proporzionale al testo
        Assert.True(seconds > 2);

        var shortSample = Wav.ReadPcm16(DemoTtsHandler.Silence("Ciao"));
        Assert.Equal(0.5, shortSample.Pcm.Length / (2.0 * shortSample.SampleRate), 2);
    }

    [Fact]
    public async Task Trascrizione_AudioMutoScartato_InDemoRestituisceIlTesto()
    {
        using var d = new Dashboard(demo: true);
        var silent = new ByteArrayContent(Wav.FromPcm16(new byte[32000 * 2], 16000));
        silent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        var (status, error) = await Dashboard.Failure(await d.Http.PostAsync("/api/voce/trascrivi", silent));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("Non ho sentito niente", error);

        var samples = Enumerable.Range(0, 32000).Select(i => (float)(0.3 * Math.Sin(2 * Math.PI * 220 * i / 16000))).ToArray();
        var voice = new ByteArrayContent(Wav.FromSamples(samples, 16000));
        voice.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        var text = await Dashboard.Read(await d.Http.PostAsync("/api/voce/trascrivi", voice));
        Assert.False(string.IsNullOrEmpty(text.GetProperty("testo").GetString()));
    }

    [Fact]
    public async Task Cronologia_CancellazioneSoloConConferma()
    {
        using var d = new Dashboard(demo: true);
        await d.Post("/api/colloquio/avvia", new { positionId = "junior-genai-specialist", mode = "esempio" });
        await d.Post("/api/colloquio/annulla");
        string id = (await d.Get("/api/cronologia")).EnumerateArray().Single().GetProperty("id").GetString()!;

        var (status, _) = await Dashboard.Failure(await d.Http.DeleteAsync($"/api/cronologia/{id}"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Single(Directory.GetFiles(d.RunsDir));

        var deleted = await Dashboard.Read(await d.Http.DeleteAsync($"/api/cronologia/{id}?conferma={id}"));
        Assert.Single(deleted.GetProperty("cancellati").EnumerateArray());
        Assert.Empty(Directory.GetFiles(d.RunsDir));

        var (badStatus, _) = await Dashboard.Failure(await d.Http.GetAsync("/api/cronologia/file/..%5C..%5Cconfig%5Csettings.yaml"));
        Assert.True(badStatus is HttpStatusCode.BadRequest or HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Eval_InDemo_TornataConAvanzamentoESalvataggio()
    {
        using var d = new Dashboard(demo: true);
        var cases = await d.Get("/api/eval/casi?matrice=true");
        Assert.Equal(2, cases.GetProperty("casi").GetArrayLength());

        await d.Post("/api/eval/avvia", new { caso = (string?)null, matrice = true });
        JsonElement state = default;
        for (int i = 0; i < 120; i++)
        {
            state = await d.Get("/api/eval/stato");
            if (!state.GetProperty("inCorso").GetBoolean()) break;
            await Task.Delay(250);
        }
        Assert.False(state.GetProperty("inCorso").GetBoolean());
        Assert.Equal(2, state.GetProperty("fatti").GetInt32());
        Assert.EndsWith("-eval.md", state.GetProperty("report").GetString());
        string report = state.GetProperty("report").GetString()!;
        Assert.StartsWith("> **Tornata di prova (demo):**", File.ReadAllText(Path.Combine(d.RunsDir, report)));
        var evalJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(d.RunsDir, report.Replace(".md", ".json")))).RootElement;
        Assert.All(evalJson.EnumerateArray(), r => Assert.True(r.GetProperty("demo").GetBoolean()));
        Assert.Contains((await d.Get("/api/cronologia")).EnumerateArray(), e => e.GetProperty("tipo").GetString() == "eval");
    }

    // ---- Revisione 1

    [Theory]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Sec-Fetch-Site", "same-site")]
    [InlineData("Origin", "http://evil.example")]
    [InlineData("Origin", "http://localhost:6000")]
    public async Task RichiestaDaAltroSito_Rifiutata403(string header, string value)
    {
        using var d = new Dashboard(demo: true);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/colloquio/annulla") { Content = JsonContent.Create(new { }) };
        request.Headers.TryAddWithoutValidation(header, value);
        var (status, error) = await Dashboard.Failure(await d.Http.SendAsync(request));
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Contains("altra pagina web", error);
    }

    [Fact]
    public async Task RichiestaStessaOrigine_EGetNonToccate()
    {
        using var d = new Dashboard(demo: true);
        string host = d.Http.BaseAddress!.Authority;
        foreach (var (header, value) in new[] { ("Sec-Fetch-Site", "same-origin"), ("Sec-Fetch-Site", "none"), ("Origin", $"http://{host}") })
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/colloquio/annulla") { Content = JsonContent.Create(new { }) };
            request.Headers.TryAddWithoutValidation(header, value);
            Assert.Equal(HttpStatusCode.OK, (await d.Http.SendAsync(request)).StatusCode);
        }
        var get = new HttpRequestMessage(HttpMethod.Get, "/api/stato");
        get.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.OK, (await d.Http.SendAsync(get)).StatusCode);
    }

    [Fact]
    public async Task Trascrizione_SoloAudioWav()
    {
        using var d = new Dashboard(demo: true);
        var (status, _) = await Dashboard.Failure(await d.Http.PostAsync("/api/voce/trascrivi", new StringContent("ciao", Encoding.UTF8, "text/plain")));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, status);
    }

    [Fact]
    public async Task FuoriDallaDemo_FileSenzaFlagDemo()
    {
        var llm = new FakeHttp(_ => FakeHttp.Json(HttpStatusCode.OK, Gemini("{\"speech\":\"Ciao, mi racconti il tuo percorso?\",\"emotion\":\"friendly\",\"gesture\":\"nod\",\"intensity\":0.5,\"phase_goal_met\":false,\"weak_points\":[]}")));
        using var d = new Dashboard(demo: false, withKey: true, llm: llm);
        var state = await d.Post("/api/colloquio/avvia", new { positionId = "junior-genai-specialist", mode = "esempio" });
        string file = state.GetProperty("fileTrascrizione").GetString()!;
        Assert.False(JsonDocument.Parse(File.ReadAllText(Path.Combine(d.RunsDir, file))).RootElement.GetProperty("demo").GetBoolean());
        Assert.False((await d.Get("/api/cronologia")).EnumerateArray().Single().GetProperty("demo").GetBoolean());
    }

    [Fact]
    public async Task StatoDellaVoce_NonConsumaGliAvvisi_EDaLaFraseDiProva()
    {
        string first = "";
        var tts = new FakeHttp(request =>
        {
            string model = CountingHandler.ModelOf(request.RequestUri);
            if (first == "") first = model;
            return model == first ? FakeHttp.Json(HttpStatusCode.TooManyRequests, DailyQuota)
                                  : FakeHttp.Json(HttpStatusCode.OK, Gemini(null, Wav.FromPcm16(new byte[480], 24000)));
        });
        using var d = new Dashboard(demo: false, withKey: true, tts: tts);
        // Il cambio di modello avviene, ma l'avviso resta in attesa finché non lo ritira /voce/sintesi.
        await d.Http.PostAsJsonAsync("/api/voce/sintesi", new { prova = true });
        var status1 = await d.Get("/api/voce/stato");
        var status2 = await d.Get("/api/voce/stato");
        Assert.Equal("Ciao, sono la voce del recruiter. Se mi senti bene, la sintesi vocale funziona.", status1.GetProperty("frase").GetString());
        Assert.Equal(status1.GetProperty("avvisiInAttesa").GetArrayLength(), status2.GetProperty("avvisiInAttesa").GetArrayLength());
        Assert.False(status1.TryGetProperty("avvisi", out _));
    }

    [Fact]
    public async Task StatoDellaVoce_AvvisoInAttesaArrivaAllaSintesi()
    {
        var tts = new FakeHttp(_ => FakeHttp.Json(HttpStatusCode.TooManyRequests, DailyQuota));
        using var d = new Dashboard(demo: false, withKey: true, tts: tts);
        var fallback = await Dashboard.ReadFallback(await d.Http.PostAsJsonAsync("/api/voce/sintesi", new { prova = true }));
        Assert.Single(fallback.GetProperty("avvisi").EnumerateArray());
        // Lo stato letto dopo non ripropone né consuma niente.
        Assert.Empty((await d.Get("/api/voce/stato")).GetProperty("avvisiInAttesa").EnumerateArray());
    }

    [Fact]
    public async Task Impostazioni_ConservanoCommentiEAltreChiavi_NumeriSenzaVirgolette_ECopiaDiSicurezza()
    {
        const string original = "# Override locale scritto a mano\n# seconda riga di commento\nmodel: gemini-3.5-flash-lite\nturn_timeout_seconds: 60\nmax_guard_retries: 3\n";
        using var d = new Dashboard(demo: true, localSettings: original);
        string local = Path.Combine(d.Root, "config", "settings.local.yaml");
        var models = (await d.Get("/api/impostazioni")).GetProperty("valori").GetProperty("ttsModels").EnumerateArray().Select(m => m.GetString()!).ToList();

        object Body(int timeout) => new
        {
            model = "gemini-3.5-flash-lite", turnEffort = "low", feedbackEffort = "high", turnTimeoutSeconds = timeout,
            ttsTimeoutSeconds = 45, ttsModels = models, ttsVoice = "Sulafat", transcriptionModel = "",
        };
        await Dashboard.Read(await d.Http.PutAsJsonAsync("/api/impostazioni", Body(61)));

        string text = File.ReadAllText(local);
        Assert.StartsWith("# Override locale scritto a mano\n# seconda riga di commento\n", text);
        Assert.Contains("\nturn_timeout_seconds: 61\n", text);
        Assert.Contains("\ntts_timeout_seconds: 45\n", text);
        Assert.Contains("\nmax_guard_retries: 3\n", text);       // chiave non gestita: resta com'è
        Assert.DoesNotContain("'", text);
        Assert.Equal(original, File.ReadAllText(local + ".bak"));  // copia del file scritto a mano

        var config = InterviewHarness.Config.HarnessConfig.Load(d.Root);
        Assert.Equal(61, config.Settings.TurnTimeoutSeconds);
        Assert.Equal(45, config.Settings.TtsTimeoutSeconds);
        Assert.Equal(3, config.Settings.MaxGuardRetries);

        // Seconda scrittura: la copia di sicurezza non viene rifatta e i commenti restano.
        await Dashboard.Read(await d.Http.PutAsJsonAsync("/api/impostazioni", Body(62)));
        Assert.Equal(original, File.ReadAllText(local + ".bak"));
        Assert.StartsWith("# Override locale scritto a mano", File.ReadAllText(local));
        Assert.Equal(62, InterviewHarness.Config.HarnessConfig.Load(d.Root).Settings.TurnTimeoutSeconds);
    }

    [Fact]
    public async Task DueColloquiNelloStessoSecondo_FileDiversi()
    {
        using var d = new Dashboard(demo: true);
        var a = await d.Post("/api/colloquio/avvia", new { positionId = "junior-genai-specialist", mode = "esempio" });
        await d.Post("/api/colloquio/annulla");
        var b = await d.Post("/api/colloquio/avvia", new { positionId = "junior-genai-specialist", mode = "esempio" });
        Assert.NotEqual(a.GetProperty("fileTrascrizione").GetString(), b.GetProperty("fileTrascrizione").GetString());
        Assert.Equal(2, Directory.GetFiles(d.RunsDir, "*-chat.json").Length);
        // L'id del colloquio (a cui il browser lega i turni già letti) cambia anche se i turni ripartono da 1.
        Assert.False(string.IsNullOrEmpty(a.GetProperty("id").GetString()));
        Assert.NotEqual(a.GetProperty("id").GetString(), b.GetProperty("id").GetString());
        Assert.Equal(b.GetProperty("id").GetString(), (await d.Get("/api/colloquio")).GetProperty("id").GetString());
    }

    [Fact]
    public async Task Percorsi_GenAiPerPrimo()
    {
        using var d = new Dashboard(demo: true);
        var positions = (await d.Get("/api/percorsi")).GetProperty("percorsi");
        Assert.Equal("junior-genai-specialist", positions[0].GetProperty("id").GetString());
    }

    private static MultipartFormDataContent Upload(byte[] bytes, string name)
    {
        var content = new MultipartFormDataContent();
        content.Add(new ByteArrayContent(bytes), "file", name);
        return content;
    }

    /// <summary>Risposta generateContent di Gemini con testo o con audio.</summary>
    private static string Gemini(string? text, byte[]? audio = null)
    {
        var part = audio != null
            ? new Dictionary<string, object> { ["inlineData"] = new { mimeType = "audio/wav", data = Convert.ToBase64String(audio) } }
            : new Dictionary<string, object> { ["text"] = text! };
        return JsonSerializer.Serialize(new { candidates = new[] { new { content = new { role = "model", parts = new[] { part } }, finishReason = "STOP" } } });
    }

    private static string FeedbackJson()
    {
        var ids = new[] { "comunicazione", "motivazione", "competenze", "esempi_concreti", "gestione_domande_difficili" };
        return JsonSerializer.Serialize(new
        {
            summary = "Prova.",
            criteria = ids.Select(id => new { id, score = 3, motivation = "m", evidence = new[] { "e" }, suggestion = "s" }),
            strengths = new[] { "a" },
            improvements = new[] { "b" },
        });
    }
}
