using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using InterviewHarness.Config;
using InterviewHarness.Exchange;
using InterviewHarness.Session;
using InterviewHarness.Web.Services;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace InterviewHarness.Web.Tests;

/// <summary>Pagina di avvio di Unity: launcher finto, nessun processo vero, CV inventati.</summary>
public class AvvioTests
{
    private const string CvText = "Diploma di perito informatico. Progetto ITS: assistente con modelli linguistici per una biblioteca.";

    /// <summary>Launcher finto: registra gli avvii; il "processo" resta aperto finché il test non chiama Exit.</summary>
    private sealed class FakeLauncher : IUnityLauncher
    {
        private sealed class Running : IRunningUnity { public bool HasExited { get; set; } }
        private Running? _last;
        public List<UnityLaunch> Launches { get; } = new();
        public bool Fail { get; set; }
        public bool RequiresExecutable => true;

        public IRunningUnity Start(UnityLaunch launch)
        {
            Launches.Add(launch);
            if (Fail) throw new UnityLaunchException("Non riesco ad avviare l'applicazione Unity: accesso negato all'eseguibile.");
            return _last = new Running();
        }

        public void Exit() { if (_last != null) _last.HasExited = true; }
    }

    private static byte[] Pdf(params string[] lines)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(595, 842);
        for (int i = 0; i < lines.Length; i++)
            page.AddText(lines[i], 10, new UglyToad.PdfPig.Core.PdfPoint(40, 800 - i * 14), font);
        return builder.Build();
    }

    private static MultipartFormDataContent Form(string? percorso = "junior-genai-specialist", string? nome = "Anna", byte[]? cv = null, string fileName = "cv.pdf")
    {
        var form = new MultipartFormDataContent();
        if (percorso != null) form.Add(new StringContent(percorso), "percorso");
        if (nome != null) form.Add(new StringContent(nome), "nome");
        if (cv != null)
        {
            var file = new ByteArrayContent(cv);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            form.Add(file, "cv", fileName);
        }
        return form;
    }

    /// <summary>Dashboard senza --strumenti, con chiave finta e un "eseguibile" finto (il launcher non lo esegue).</summary>
    private static async Task<(Dashboard D, FakeLauncher Launcher, string Exe)> Ready(bool withKey = true)
    {
        var launcher = new FakeLauncher();
        var d = new Dashboard(demo: false, withKey: withKey, tools: false, launcher: launcher);
        string folder = Path.Combine(d.Root, "Build Unity");
        Directory.CreateDirectory(folder);
        string exe = Path.Combine(folder, "Colloquio.exe");
        File.WriteAllBytes(exe, new byte[] { 0x4D, 0x5A });
        var state = await Dashboard.Read(await d.Http.PutAsJsonAsync("/api/avvio/unity", new { percorso = exe }));
        Assert.True(state.GetProperty("unity").GetProperty("pronto").GetBoolean());
        return (d, launcher, exe);
    }

    private static string SessionFile(Dashboard d) => Path.Combine(d.RunsDir, UnityStartService.SessionFileName);

    [Fact]
    public async Task Avvio_LanciaUnityConArgomentoEFileDiSessioneCompatibileConIlCore()
    {
        var (d, launcher, exe) = await Ready();
        using var _ = d;

        var response = await d.Http.PostAsync("/api/avvio", Form(cv: Pdf("Anna Bianchi", CvText)));
        string responseText = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var state = await Dashboard.Read(await d.Http.GetAsync("/api/avvio/stato"));
        Assert.True(state.GetProperty("inCorso").GetBoolean());
        Assert.Equal("Anna", state.GetProperty("candidato").GetString());

        var launch = Assert.Single(launcher.Launches);
        Assert.Equal(exe, launch.ExePath);
        Assert.Equal(Path.GetDirectoryName(exe), launch.WorkingDirectory);
        string sessionPath = SessionFile(d);
        Assert.Equal(new[] { "-harness-sessione", sessionPath }, launch.Arguments);
        Assert.True(Path.IsPathFullyQualified(launch.Arguments[1]));

        // Il file è un SessionStart 1.0: Unity lo legge e lo passa così com'è a InterviewController.StartAsync.
        string json = File.ReadAllText(sessionPath);
        var start = ExchangeSerializer.FromJson<SessionStart>(json);
        Assert.Equal("1.0", start.Version);
        Assert.Equal("session_start", start.Type);
        Assert.Equal("junior-genai-specialist", start.PositionId);
        Assert.Equal("Anna", start.StudentProfile!.FirstName);
        Assert.Contains("perito informatico", start.StudentProfile.Cv);
        var setup = SessionSetup.FromMessage(HarnessConfig.Load(d.Root), start);
        Assert.Equal("Anna", setup.Student.FirstName);
        Assert.DoesNotContain("\"firstName\"", json); // snake_case come il resto del contratto

        // La chiave arriva SOLO nell'ambiente del processo figlio.
        Assert.Equal(Dashboard.SecretKey, launch.Environment["GEMINI_API_KEY"]);
        Assert.DoesNotContain(Dashboard.SecretKey, json);
        Assert.DoesNotContain(launch.Arguments, a => a.Contains(Dashboard.SecretKey));
        Assert.DoesNotContain(Dashboard.SecretKey, responseText);
        Assert.DoesNotContain(Dashboard.SecretKey, state.GetRawText());
        Assert.DoesNotContain(Dashboard.SecretKey, File.ReadAllText(Path.Combine(d.Root, "config", "settings.local.yaml")));
        Assert.Empty(Directory.GetFiles(d.RunsDir, "*.tmp"));
    }

    [Fact]
    public async Task Avvio_SenzaChiave_NessunaVariabileNelProcesso()
    {
        var (d, launcher, _) = await Ready(withKey: false);
        using var __ = d;
        await Dashboard.Read(await d.Http.PostAsync("/api/avvio", Form(cv: Pdf(CvText))));
        Assert.Empty(Assert.Single(launcher.Launches).Environment);
    }

    [Fact]
    public async Task SecondoAvvio_MentreUnityEAperto_409_PoiDiNuovoLibero()
    {
        var (d, launcher, _) = await Ready();
        using var _ = d;
        await Dashboard.Read(await d.Http.PostAsync("/api/avvio", Form(cv: Pdf(CvText))));

        var (status, error) = await Dashboard.Failure(await d.Http.PostAsync("/api/avvio", Form(nome: "Luca", cv: Pdf(CvText))));
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("già un colloquio in corso", error);
        Assert.Single(launcher.Launches);
        Assert.Contains("\"Anna\"", File.ReadAllText(SessionFile(d))); // la sessione in corso non viene sovrascritta

        launcher.Exit();
        var state = await Dashboard.Read(await d.Http.GetAsync("/api/avvio/stato"));
        Assert.False(state.GetProperty("inCorso").GetBoolean());
        await Dashboard.Read(await d.Http.PostAsync("/api/avvio", Form(nome: "Luca", cv: Pdf(CvText))));
        Assert.Equal(2, launcher.Launches.Count);
        Assert.Contains("\"Luca\"", File.ReadAllText(SessionFile(d))); // sovrascrive la sessione precedente
    }

    public static IEnumerable<object[]> BadCvs()
    {
        var scan = new PdfDocumentBuilder();
        scan.AddPage(595, 842);
        yield return new object[] { scan.Build(), "cv.pdf", "non contiene testo" };
        yield return new object[] { Encoding.UTF8.GetBytes("Non sono un PDF"), "cv.pdf", "non è un PDF vero" };
        yield return new object[] { Encoding.ASCII.GetBytes("%PDF-1.7\nrovinato senza oggetti"), "cv.pdf", "danneggiato o protetto" };
        yield return new object[] { Pdf(CvText), "cv.docx", "file PDF (.pdf)" };
        yield return new object[] { new byte[CvReader.MaxFileBytes + 1], "grande.pdf", "supera 5 MB" };
        yield return new object[] { Array.Empty<byte>(), "vuoto.pdf", "vuoto" };
        var lines = Enumerable.Range(0, 60).Select(i => $"Riga {i:00} " + new string('x', 200)).ToArray();
        yield return new object[] { Pdf(lines), "lungo.pdf", "il massimo è 12000" };
    }

    [Theory]
    [MemberData(nameof(BadCvs))]
    public async Task CvNonValido_ErroreSulCampoCv_NienteLancioNeFile(byte[] content, string fileName, string expected)
    {
        var (d, launcher, _) = await Ready();
        using var _ = d;
        var response = await d.Http.PostAsync("/api/avvio", Form(cv: content, fileName: fileName));
        var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(expected, body.GetProperty("errore").GetString());
        Assert.Equal("cv", body.GetProperty("campo").GetString());
        Assert.Empty(launcher.Launches);
        Assert.False(File.Exists(SessionFile(d)));
    }

    [Fact]
    public async Task CvMancante_ErroreSulCampoCv()
    {
        var (d, launcher, _) = await Ready();
        using var _ = d;
        var (status, error) = await Dashboard.Failure(await d.Http.PostAsync("/api/avvio", Form(cv: null)));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("Carica il CV in PDF", error);
        Assert.Empty(launcher.Launches);
    }

    [Theory]
    [InlineData("", "Scrivi il nome")]
    [InlineData("   ", "Scrivi il nome")]
    [InlineData(@"C:\Users\anna\cv.pdf", "percorso o un file")]
    [InlineData("cv.pdf", "percorso o un file")]
    [InlineData("Annaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "al massimo 60")]
    public async Task NomeNonValido_ErroreSulCampoNome(string name, string expected)
    {
        var (d, launcher, _) = await Ready();
        using var _ = d;
        var response = await d.Http.PostAsync("/api/avvio", Form(nome: name, cv: Pdf(CvText)));
        var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(expected, body.GetProperty("errore").GetString());
        Assert.Equal("nome", body.GetProperty("campo").GetString());
        Assert.Empty(launcher.Launches);
    }

    [Fact]
    public async Task PosizioneSconosciuta_ErroreSulCampoPercorso()
    {
        var (d, _, _) = await Ready();
        using var __ = d;
        var response = await d.Http.PostAsync("/api/avvio", Form(percorso: "../../segreti", cv: Pdf(CvText)));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"campo\":\"percorso\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnityNonImpostato_409_ENessunLancio()
    {
        var launcher = new FakeLauncher();
        using var d = new Dashboard(demo: false, tools: false, launcher: launcher);
        var state = await d.Get("/api/avvio/stato");
        Assert.False(state.GetProperty("unity").GetProperty("pronto").GetBoolean());
        Assert.Contains("non è ancora impostato", state.GetProperty("unity").GetProperty("problema").GetString());

        var response = await d.Http.PostAsync("/api/avvio", Form(cv: Pdf(CvText)));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("\"campo\":\"unity\"", await response.Content.ReadAsStringAsync());
        Assert.Empty(launcher.Launches);
        Assert.False(File.Exists(SessionFile(d)));
    }

    [Fact]
    public async Task PercorsoUnity_SoloAssolutoEsistenteExe_SalvatoSoloInSettingsLocal()
    {
        using var d = new Dashboard(demo: false, tools: false, launcher: new FakeLauncher(),
            localSettings: "# scritto a mano\nmodel: gemini-3.5-flash-lite\n");
        string exe = Path.Combine(d.Root, "Colloquio.exe");
        File.WriteAllBytes(exe, new byte[] { 0x4D, 0x5A });
        string text = Path.Combine(d.Root, "leggimi.txt");
        File.WriteAllText(text, "x");

        foreach (var (value, expected) in new[]
        {
            (@"Build\Colloquio.exe", "percorso completo"),
            (@"\\server\condivisa\Colloquio.exe", "percorso completo"),
            (text, ".exe"),
            (Path.Combine(d.Root, "Manca.exe"), "non esiste"),
        })
        {
            var (status, error) = await Dashboard.Failure(await d.Http.PutAsJsonAsync("/api/avvio/unity", new { percorso = value }));
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Contains(expected, error);
        }

        // Le virgolette di "Copia come percorso" vengono tolte; le altre righe del file restano.
        var state = await Dashboard.Read(await d.Http.PutAsJsonAsync("/api/avvio/unity", new { percorso = $"\"{exe}\"" }));
        Assert.Equal(exe, state.GetProperty("unity").GetProperty("percorso").GetString());
        Assert.Equal("impostazioni", state.GetProperty("unity").GetProperty("origine").GetString());
        string local = File.ReadAllText(Path.Combine(d.Root, "config", "settings.local.yaml"));
        Assert.Contains("model: gemini-3.5-flash-lite", local);
        Assert.Contains("unity_exe: ", local);

        state = await Dashboard.Read(await d.Http.PutAsJsonAsync("/api/avvio/unity", new { percorso = "" }));
        Assert.False(state.GetProperty("unity").GetProperty("pronto").GetBoolean());
        Assert.DoesNotContain("unity_exe", File.ReadAllText(Path.Combine(d.Root, "config", "settings.local.yaml")));
    }

    [Fact]
    public async Task LancioFallito_ErroreItaliano_NessunFileDiSessione()
    {
        var (d, launcher, _) = await Ready();
        using var _ = d;
        launcher.Fail = true;
        var (status, error) = await Dashboard.Failure(await d.Http.PostAsync("/api/avvio", Form(cv: Pdf(CvText))));
        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.Contains("accesso negato", error);
        Assert.False(File.Exists(SessionFile(d)));
        Assert.False((await d.Get("/api/avvio/stato")).GetProperty("inCorso").GetBoolean());
    }

    [Fact]
    public void LauncherVero_EseguibileInesistente_ErroreLeggibile()
    {
        var launch = new UnityLaunch(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".exe"),
            new[] { "-harness-sessione", "x.json" }, Path.GetTempPath(), new Dictionary<string, string>());
        var error = Assert.Throws<UnityLaunchException>(() => new ProcessUnityLauncher().Start(launch));
        Assert.Contains("non esiste più", error.Message);
    }

    [Fact]
    public async Task Demo_NonRichiedeUnity_SimulaAvvioETermine()
    {
        using var d = new Dashboard(demo: true, tools: false, demoUnityDuration: TimeSpan.FromMilliseconds(400));
        var state = await d.Get("/api/avvio/stato");
        Assert.True(state.GetProperty("demo").GetBoolean());
        Assert.False(state.GetProperty("unity").GetProperty("richiesto").GetBoolean());

        state = await Dashboard.Read(await d.Http.PostAsync("/api/avvio", Form(cv: Pdf(CvText))));
        Assert.True(state.GetProperty("inCorso").GetBoolean());
        await Task.Delay(700);
        Assert.False((await d.Get("/api/avvio/stato")).GetProperty("inCorso").GetBoolean());
    }

    [Theory]
    [InlineData("GET", "/api/stato")]
    [InlineData("GET", "/api/colloquio")]
    [InlineData("POST", "/api/colloquio/avvia")]
    [InlineData("POST", "/api/cv/estrai")]
    [InlineData("GET", "/api/voce/stato")]
    [InlineData("POST", "/api/voce/sintesi")]
    [InlineData("GET", "/api/cronologia")]
    [InlineData("GET", "/api/eval/casi")]
    [InlineData("GET", "/api/prompt")]
    [InlineData("GET", "/api/impostazioni")]
    [InlineData("PUT", "/api/impostazioni")]
    [InlineData("GET", "/js/views/nuovo.js")]
    [InlineData("GET", "/js/views/colloquio.js")]
    [InlineData("GET", "/js/audio.js")]
    public async Task SenzaStrumenti_AltriEndpointEVisteNonEsistono(string method, string path)
    {
        using var d = new Dashboard(demo: true, tools: false);
        var response = await d.Http.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = method == "GET" ? null : JsonContent.Create(new { }) });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/js/app.js")]
    [InlineData("/js/views/avvio.js")]
    [InlineData("/css/app.css")]
    [InlineData("/api/percorsi")]
    [InlineData("/api/avvio/stato")]
    public async Task SenzaStrumenti_PaginaDiAvvioDisponibile(string path)
    {
        using var d = new Dashboard(demo: true, tools: false);
        Assert.Equal(HttpStatusCode.OK, (await d.Http.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task ConStrumenti_LeAltrePagineCiSono()
    {
        using var d = new Dashboard(demo: true, tools: true);
        Assert.True((await d.Get("/api/avvio/stato")).GetProperty("strumenti").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await d.Http.GetAsync("/api/stato")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await d.Http.GetAsync("/js/views/nuovo.js")).StatusCode);
    }

    [Theory]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Origin", "http://sito-malevolo.example")]
    public async Task AvvioDaAltroSito_Rifiutato403(string header, string value)
    {
        var (d, launcher, _) = await Ready();
        using var _ = d;
        var post = new HttpRequestMessage(HttpMethod.Post, "/api/avvio") { Content = Form(cv: Pdf(CvText)) };
        post.Headers.TryAddWithoutValidation(header, value);
        Assert.Equal(HttpStatusCode.Forbidden, (await d.Http.SendAsync(post)).StatusCode);

        var put = new HttpRequestMessage(HttpMethod.Put, "/api/avvio/unity") { Content = JsonContent.Create(new { percorso = @"C:\Windows\System32\calc.exe" }) };
        put.Headers.TryAddWithoutValidation(header, value);
        Assert.Equal(HttpStatusCode.Forbidden, (await d.Http.SendAsync(put)).StatusCode);

        Assert.Empty(launcher.Launches);
        Assert.DoesNotContain("calc.exe", File.ReadAllText(Path.Combine(d.Root, "config", "settings.local.yaml")));
    }
}
