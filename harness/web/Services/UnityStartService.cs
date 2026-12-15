using System.Text;
using InterviewHarness.Exchange;
using InterviewHarness.Session;

namespace InterviewHarness.Web.Services;

/// <summary>
/// Pagina di avvio: dal modulo (percorso, nome, CV in PDF) al file di sessione e al lancio dell'applicazione Unity.
/// Contratto con Unity: docs/formato-scambio.md, sezione "Avvio dalla dashboard".
/// L'eseguibile viene SOLO da HARNESS_UNITY_EXE o da unity_exe nelle impostazioni, mai dalla richiesta.
/// </summary>
public sealed class UnityStartService
{
    public const string ExeVariable = "HARNESS_UNITY_EXE";
    public const string ExeSetting = "unity_exe";
    public const string SessionArgument = "-harness-sessione";
    public const string SessionFileName = "sessione-corrente.json";
    public const string KeyVariable = "GEMINI_API_KEY";
    public const int MaxNameLength = 60;

    private readonly HarnessHost _host;
    private readonly IUnityLauncher _launcher;
    private readonly SettingsService _settings;
    private readonly object _gate = new();
    private IRunningUnity? _running;
    private DateTime _startedAt;
    private string _positionTitle = "";
    private string _candidate = "";

    public UnityStartService(HarnessHost host, IUnityLauncher launcher, SettingsService settings)
    {
        _host = host;
        _launcher = launcher;
        _settings = settings;
    }

    public string SessionPath => Path.Combine(_host.RunsDir, SessionFileName);

    /// <summary>Percorso dell'eseguibile e da dove viene: la variabile d'ambiente vince sul file.</summary>
    public (string Path, string Source) ConfiguredExe()
    {
        if (_host.Options.ReadUnityExeFromEnvironment)
        {
            string? fromEnv = Environment.GetEnvironmentVariable(ExeVariable)?.Trim().Trim('"');
            if (!string.IsNullOrEmpty(fromEnv)) return (fromEnv, "variabile");
        }
        string fromFile = _settings.ReadString(ExeSetting).Trim();
        return (fromFile, fromFile.Length > 0 ? "impostazioni" : "");
    }

    /// <summary>null se il percorso va bene, altrimenti il problema in italiano.</summary>
    public static string? ExeProblem(string? path)
    {
        string value = path?.Trim() ?? "";
        if (value.Length == 0) return "Il percorso dell'applicazione Unity non è ancora impostato.";
        if (value.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(value) || value.StartsWith(@"\\", StringComparison.Ordinal))
            return @"Serve il percorso completo su questo computer, per esempio C:\Colloquio\Colloquio.exe.";
        if (!string.Equals(Path.GetExtension(value), ".exe", StringComparison.OrdinalIgnoreCase))
            return "Il file deve essere l'eseguibile .exe della build di Unity.";
        if (!File.Exists(value)) return "Il file indicato non esiste: controlla il percorso della build di Unity.";
        return null;
    }

    public object State()
    {
        lock (_gate)
        {
            bool running = IsRunning();
            var (path, source) = ConfiguredExe();
            string? problem = _launcher.RequiresExecutable ? ExeProblem(path) : null;
            return new
            {
                demo = _host.Demo,
                strumenti = _host.Options.Tools,
                inCorso = running,
                avviatoAlle = running ? _startedAt : (DateTime?)null,
                percorso = running ? _positionTitle : null,
                candidato = running ? _candidate : null,
                unity = new
                {
                    richiesto = _launcher.RequiresExecutable,
                    pronto = problem == null,
                    percorso = path.Length > 0 ? path : null,
                    origine = source,
                    problema = problem,
                },
                maxMegabyte = CvReader.MaxFileBytes / (1024 * 1024),
                maxCaratteri = SessionSetup.MaxCvLength,
                maxNome = MaxNameLength,
            };
        }
    }

    /// <summary>Salva solo unity_exe in settings.local.yaml (vuoto = la toglie).</summary>
    public object SaveExe(string? path)
    {
        string value = (path ?? "").Trim().Trim('"').Trim(); // "Copia come percorso" di Esplora file aggiunge le virgolette
        if (value.Length > 0 && ExeProblem(value) is { } problem) throw new ApiException(400, problem, "unity");
        _settings.SaveLocalValue(ExeSetting, value.Length == 0 ? null : value);
        return State();
    }

    public async Task<object> StartAsync(HttpRequest request)
    {
        if (!request.HasFormContentType) throw new ApiException(400, "Richiesta non valida: invia il modulo della pagina di avvio.");
        var form = await request.ReadFormAsync();
        string positionId = form["percorso"].ToString();
        string name = form["nome"].ToString().Trim();
        var file = form.Files.GetFile("cv");
        byte[]? pdf = file == null || file.Length > CvReader.MaxFileBytes ? null : await ReadAll(file);

        lock (_gate)
        {
            if (IsRunning())
                throw new ApiException(409, "C'è già un colloquio in corso in Unity: chiudi l'applicazione prima di avviarne un altro.");

            string exe = "";
            if (_launcher.RequiresExecutable)
            {
                exe = ConfiguredExe().Path;
                if (ExeProblem(exe) is { } problem)
                    throw new ApiException(409, problem + " Indicalo in «Applicazione Unity» qui sotto.", "unity");
            }

            var config = _host.Config;
            var position = config.LoadPositions().FirstOrDefault(p => p.Id == positionId)
                ?? throw new ApiException(400, "Scegli una posizione valida.", "percorso");
            ValidateName(name);
            string cv = ReadCv(file, pdf);

            var start = new SessionStart
            {
                PositionId = position.Id,
                StudentProfile = new CandidateProfile { FirstName = name, Cv = cv },
            };
            SessionSetup.FromMessage(config, start); // stessi controlli che farà InterviewController.StartAsync in Unity

            string sessionPath = SessionPath;
            WriteSession(sessionPath, ExchangeSerializer.ToJson(start, indented: true));

            var environment = new Dictionary<string, string>();
            if (_host.ApiKeyForChildProcess is { Length: > 0 } key) environment[KeyVariable] = key;
            try
            {
                _running = _launcher.Start(new UnityLaunch(
                    exe,
                    new[] { SessionArgument, sessionPath },
                    exe.Length > 0 ? Path.GetDirectoryName(exe)! : _host.RunsDir,
                    environment));
            }
            catch (UnityLaunchException ex)
            {
                TryDelete(sessionPath);
                throw new ApiException(500, ex.Message, "unity");
            }
            catch (Exception ex) when (ex is not ApiException)
            {
                TryDelete(sessionPath);
                throw new ApiException(500, "Non riesco ad avviare l'applicazione Unity: il sistema ha rifiutato l'avvio.", "unity");
            }
            _startedAt = DateTime.UtcNow;
            _positionTitle = position.Title;
            _candidate = name;
        }
        return State();
    }

    private bool IsRunning()
    {
        if (_running is { HasExited: true }) _running = null;
        return _running != null;
    }

    public static void ValidateName(string name)
    {
        if (name.Length == 0) throw new ApiException(400, "Scrivi il nome del candidato.", "nome");
        if (name.Length > MaxNameLength) throw new ApiException(400, $"Il nome può avere al massimo {MaxNameLength} caratteri.", "nome");
        if (name.Any(char.IsControl)) throw new ApiException(400, "Il nome contiene caratteri non validi.", "nome");
        if (SessionSetup.LooksLikePath(name))
            throw new ApiException(400, "Sembra un percorso o un file, non un nome: scrivi solo il nome del candidato.", "nome");
    }

    private static string ReadCv(IFormFile? file, byte[]? pdf)
    {
        if (file == null) throw new ApiException(400, "Carica il CV in PDF.", "cv");
        if (!string.Equals(Path.GetExtension(file.FileName), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new ApiException(400, "Il CV deve essere un file PDF (.pdf).", "cv");
        if (pdf == null)
            throw new ApiException(400, $"Il PDF supera {CvReader.MaxFileBytes / (1024 * 1024)} MB: esporta un CV più leggero (senza immagini grandi).", "cv");
        if (pdf.Length == 0) throw new ApiException(400, "Il file è vuoto.", "cv");
        if (!CvReader.LooksLikePdf(pdf)) throw new ApiException(400, "Il file ha l'estensione .pdf ma non è un PDF vero.", "cv");

        string text;
        try { text = CvReader.ExtractPdf(pdf); }
        catch (ApiException ex) { throw new ApiException(ex.Status, ex.Message, "cv"); }
        if (text.Length == 0)
            throw new ApiException(400, "Il PDF non contiene testo (probabilmente è una scansione o un'immagine): esportalo come PDF con testo, per esempio da Word con «Salva come PDF».", "cv");
        if (text.Length > SessionSetup.MaxCvLength)
            throw new ApiException(400, $"Il CV ha {text.Length} caratteri, il massimo è {SessionSetup.MaxCvLength}: carica una versione più breve.", "cv");
        return text;
    }

    private static async Task<byte[]> ReadAll(IFormFile file)
    {
        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    /// <summary>Scrittura atomica: Unity non trova mai un file a metà. Sovrascrive la sessione precedente.</summary>
    private static void WriteSession(string path, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json, new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
