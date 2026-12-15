using System.Globalization;
using System.Text;
using InterviewHarness;
using InterviewHarness.Config;
using InterviewHarness.Evaluation;
using InterviewHarness.Exchange;
using InterviewHarness.Guardrails;
using InterviewHarness.Prompting;
using InterviewHarness.Session;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

try
{
    string root = HarnessConfig.FindHarnessRoot(Directory.GetCurrentDirectory());
    var config = HarnessConfig.Load(root);
    var opts = Options.Parse(args);

    return opts.Command switch
    {
        "chat" => await Commands.Chat(config, opts),
        "eval" => await Commands.Eval(config, opts),
        "prompt" => Commands.Prompt(config, opts),
        "trascrivi" => await Commands.Transcribe(config, opts),
        "prova-voce" => await Commands.VoiceCheck(config, opts),
        _ => Commands.Help(),
    };
}
catch (HarnessException ex)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.Error.WriteLine("Errore: " + ex.Message);
    Console.ResetColor();
    return 1;
}

static class Commands
{
    public static int Help()
    {
        Console.WriteLine("""
            Simulatore di colloquio — harness GEN AI

            Uso: dotnet run --project harness/cli -- <comando> [opzioni]

              chat        Colloquio: scegli il percorso (GEN AI o AR/VR), inserisci nome e CV,
                          rispondi al recruiter A VOCE (microfono) e ricevi il feedback.
                          Il recruiter parla con una voce di Gemini (riserva: voce di Windows);
                          se il microfono non va puoi sempre scrivere la risposta.
              prova-voce  Prova voce del recruiter, microfono e trascrizione prima della demo.
                          Con un file (prova-voce frase.wav) salva solo la frase di prova di Gemini.
              trascrivi   Trascrive un file .wav con Gemini (prova senza microfono)
              eval        Esegue i casi di test in harness/evals/cases (tutti, o quello indicato)
              prompt      Mostra il system prompt del recruiter per una fase (non chiama l'API)

            Opzioni (facoltative: senza opzioni la chat mostra un menu):
              --position <id>     percorso: junior-genai-specialist | junior-ar-vr-developer
              --student <id>      profilo di esempio in harness/data/students
              --cv <file>         file di testo con il CV da usare
              --name <nome>       nome del candidato (con --cv)
              --testo             (chat) solo testo: niente microfono né voce del recruiter
              --json              (chat) mostra anche i messaggi JSON del formato di scambio
              --phase <id>        (prompt) fase da mostrare, default: la prima
              --matrix            (eval) un colloquio di controllo per ogni percorso

            Recruiter unico, livello base post-diploma (harness/config/recruiters.yaml).
            Modello: Google Gemini (harness/config/settings.yaml). La chiave API si legge da
            GEMINI_API_KEY oppure dal file harness/.env, escluso da git.
            """);
        return 0;
    }

    public static int Prompt(HarnessConfig config, Options opts)
    {
        var setup = opts.Setup(config);
        int index = opts.Phase == null ? 0 : config.Phases.FindIndex(p => p.Id == opts.Phase);
        if (index < 0) throw new HarnessException($"Fase '{opts.Phase}' non trovata.");
        var (min, max) = PromptBuilder.PhaseLimits(config.Phases[index], setup.Difficulty);
        var builder = new PromptBuilder(config);
        var redactor = new PiiRedactor(config.Guardrails.PiiRedaction);
        var prompt = builder.BuildRecruiterSystem(setup, $"Corso: {setup.Student.Course}\n\n{setup.Student.Cv}",
            new PhaseState { PhaseIndex = index, MinQuestions = min, MaxQuestions = max }, new List<string>());
        Console.WriteLine(redactor.Redact(prompt));
        return 0;
    }

    public static async Task<int> Chat(HarnessConfig config, Options opts)
    {
        var setup = opts.HasSetupOptions ? opts.Setup(config) : Menu.Ask(config);
        var client = CreateClient(config);
        var session = new InterviewSession(config, client, setup);

        // Di base il colloquio è a voce; la chat scritta resta la riserva se il microfono non va.
        Console.WriteLine();
        using VoiceChat? voice = !opts.TextOnly && !Console.IsInputRedirected && OperatingSystem.IsWindows()
            ? VoiceChat.Create(config, client, CreateTextToSpeech(config)) : null;

        Console.WriteLine($"\nColloquio per {setup.Position.Title} ({setup.Position.Company}) con {setup.Persona.Name}, {setup.Persona.Role}.");
        if (OperatingSystem.IsWindows() && voice?.CanListen == true)
            Console.WriteLine("""
                Rispondi a voce: premi Invio, parla, poi premi di nuovo Invio quando hai finito.
                Se il microfono dà problemi puoi sempre scrivere la risposta e premere Invio.
                Scrivi /fine per terminare subito.

                """);
        else
            Console.WriteLine("Scrivi le risposte e premi Invio. Scrivi /fine per terminare subito.\n");

        var turn = await Waiting(() => session.StartAsync());
        while (true)
        {
            // Prima la voce (l'audio si scarica in sottofondo), poi il testo a schermo.
            if (OperatingSystem.IsWindows()) voice?.Say(turn.Speech);
            PrintTurn(turn, session, opts.Json);
            if (turn.EndOfInterview) break;

            string? answer = await ReadAnswer(setup.Student.FirstName, voice);
            if (answer == null) break;
            turn = await Waiting(() => session.RespondAsync(answer));
        }

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture);
        object Run(FeedbackReport? feedback) => new
        {
            setup = new { student = setup.Student.FirstName, position = setup.Position.Id, recruiter = setup.Persona.Id, difficulty = setup.Difficulty.Id },
            transcript = session.Transcript, turns = session.Turns, feedback,
        };

        string path = SaveRun(config, "chat", Run(null), stamp);
        InterviewEnd end;
        while (true)
        {
            Console.WriteLine("\nGenero il feedback...\n");
            try
            {
                end = await Waiting(() => session.EndAsync(), "il recruiter sta scrivendo il feedback");
                break;
            }
            catch (HarnessException ex)
            {
                Console.Error.WriteLine(ex.Message);
                Console.Error.WriteLine($"Trascrizione salvata in {path}");
                if (Console.IsInputRedirected) return 1;
                Console.WriteLine("Premi Invio per riprovare o scrivi /fine per uscire.");
                if (Console.ReadLine()?.Trim() != "") return 1;
            }
        }

        SaveRun(config, "chat", Run(end.Feedback), stamp);
        PrintFeedback(end.Feedback);
        string reportPath = Path.Combine(config.RootDir, "runs", $"{stamp}-feedback.md");
        File.WriteAllText(reportPath, FeedbackMarkdown.Build(setup, session.Transcript, end.Feedback));
        Console.WriteLine($"\nFeedback completo salvato in {reportPath}");
        if (opts.Json) Console.WriteLine(ExchangeSerializer.ToJson(end, indented: true));

        Console.WriteLine($"Trascrizione salvata in {path}");
        Console.WriteLine($"Tempo medio per battuta: {session.Turns.Average(t => t.ElapsedMilliseconds):0} ms.");
        return 0;
    }

    /// <summary>Trascrive un file WAV con Gemini: prova dello speech to text senza microfono.</summary>
    public static async Task<int> Transcribe(HarnessConfig config, Options opts)
    {
        if (opts.Positional == null || !File.Exists(opts.Positional))
            throw new HarnessException("Indica un file audio .wav esistente: trascrivi <file.wav>");
        var transcriber = new InterviewHarness.Speech.SpeechTranscriber(config, CreateClient(config));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string text = await Waiting(() => transcriber.TranscribeAsync(File.ReadAllBytes(opts.Positional)), "sto trascrivendo");
        Console.WriteLine(text.Length == 0 ? "(nessuna voce riconosciuta)" : text);
        Console.WriteLine($"\n{text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length} parole in {watch.Elapsed.TotalSeconds:0.0} s.");
        return 0;
    }

    /// <summary>Controllo prima della demo: voce del recruiter, microfono e trascrizione.</summary>
    public static async Task<int> VoiceCheck(HarnessConfig config, Options opts)
    {
        const string sample = "Ciao, sono la voce del recruiter. Se mi senti bene, la sintesi vocale funziona.";
        if (opts.Positional != null)
        {
            // Solo sintesi: salva il WAV di Gemini senza usare casse né microfono.
            using var gemini = CreateTextToSpeech(config) as InterviewHarness.Speech.GeminiTextToSpeech
                ?? throw new HarnessException("tts_models è vuoto in settings.yaml: la voce Gemini è disattivata.");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            byte[] wav = await Waiting(() => gemini.SynthesizeAsync(sample), "sto generando la voce");
            File.WriteAllBytes(opts.Positional, wav);
            var (pcm, rate, channels) = InterviewHarness.Speech.Wav.ReadPcm16(wav);
            Console.WriteLine($"Voce {gemini.Voice} ({gemini.Model}): {pcm.Length / (2.0 * channels * rate):0.0} s di audio, " +
                              $"{rate} Hz, ricevuto in {watch.Elapsed.TotalSeconds:0.0} s. Salvato in {Path.GetFullPath(opts.Positional)}");
            return 0;
        }

        if (!OperatingSystem.IsWindows()) throw new HarnessException("La voce è disponibile solo su Windows.");
        using var voice = VoiceChat.Create(config, CreateClient(config), CreateTextToSpeech(config));
        if (voice == null) throw new HarnessException("Né microfono né voce sintetica disponibili.");
        if (voice.CanSpeak)
        {
            Console.WriteLine("\nAscolta: il recruiter dice una frase di prova.");
            voice.Say(sample);
            voice.WaitSpeaking(TimeSpan.FromSeconds(40));
        }
        if (!voice.CanSpeak)
            Console.WriteLine("Nessuna voce funzionante: durante il colloquio le battute del recruiter saranno solo scritte.");
        if (!voice.CanListen) return 1;
        while (true)
        {
            Console.Write("\nPremi Invio e di' una frase, poi premi di nuovo Invio (oppure scrivi /fine): ");
            if (Console.ReadLine()?.Trim() == "/fine") return 0;
            string? heard = await voice.ListenAsync((call, label) => Waiting(call, label));
            if (heard == null) continue;
            Console.WriteLine($"Ho capito: {heard}");
            if (!voice.CanSpeak) return 0;
            Console.WriteLine("Ascolta: il recruiter ripete la frase.");
            voice.Say(heard);
            voice.WaitSpeaking(TimeSpan.FromSeconds(60));
            return 0;
        }
    }

    public static async Task<int> Eval(HarnessConfig config, Options opts)
    {
        string casesDir = Path.Combine(config.RootDir, "evals", "cases");
        IEnumerable<EvalCase> cases = opts.Matrix
            ? EvalRunner.ProfileMatrix(config)
            : Directory.GetFiles(casesDir, "*.yaml").OrderBy(f => f).Select(HarnessConfig.ReadYaml<EvalCase>);
        if (opts.Positional != null)
            cases = cases.Where(evalCase => evalCase.Id == opts.Positional);
        var selected = cases.ToList();
        if (selected.Count == 0) throw new HarnessException("Nessun caso di test trovato.");

        var runner = new EvalRunner(config, CreateClient(config));
        var results = new List<EvalResult>();
        foreach (var evalCase in selected)
        {
            Console.Write($"▶ {evalCase.Id} ... ");
            var result = await runner.RunAsync(evalCase);
            results.Add(result);
            Console.ForegroundColor = result.Passed ? ConsoleColor.Green : ConsoleColor.Red;
            Console.WriteLine(result.Passed ? "OK" : "FALLITO");
            Console.ResetColor();
            if (result.Error != null) Console.WriteLine($"   errore: {result.Error}");
            foreach (var c in result.Checks)
                Console.WriteLine($"   {(c.Passed ? "✔" : "✘")} {c.Name} — {c.Detail}");
        }

        string report = BuildReport(config, results);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string dir = Path.Combine(config.RootDir, "runs");
        Directory.CreateDirectory(dir);
        string mdPath = Path.Combine(dir, $"{stamp}-eval.md");
        File.WriteAllText(mdPath, report);
        SaveRun(config, "eval", results.Select(r => new
        {
            id = r.Case.Id, passed = r.Passed, error = r.Error, checks = r.Checks,
            transcript = r.Transcript, turns = r.Turns, feedback = r.Feedback,
            average_turn_ms = AverageTurnMilliseconds(r),
        }), stamp);

        int passed = results.Count(r => r.Passed);
        Console.WriteLine($"\n{passed}/{results.Count} casi superati. Report: {mdPath}");
        return passed == results.Count ? 0 : 2;
    }

    // ------------------------------------------------------------------

    /// <summary>
    /// Risposta del candidato: Invio su riga vuota = risponde a voce (se c'è il microfono),
    /// altrimenti il testo scritto. Null = /fine o input terminato.
    /// </summary>
    private const char ByteOrderMark = (char)0xFEFF;

    private static async Task<string?> ReadAnswer(string name, VoiceChat? voice)
    {
        bool listen = OperatingSystem.IsWindows() && voice?.CanListen == true;
        while (true)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.Write($"{name}> ");
            if (listen)
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.Write("(Invio per parlare) ");
            }
            Console.ResetColor();
            // Con l'input da pipe di PowerShell la prima riga può iniziare con il BOM UTF-8.
            string? line = Console.ReadLine()?.TrimStart(ByteOrderMark);
            if (line == null || line.Trim() == "/fine")
            {
                if (OperatingSystem.IsWindows()) voice?.StopSpeaking();
                return null;
            }
            if (line.Trim().Length > 0)
            {
                if (OperatingSystem.IsWindows()) voice?.StopSpeaking();
                return line;
            }
            if (!listen || !OperatingSystem.IsWindows()) continue;

            string? heard = await voice!.ListenAsync((call, label) => Waiting(call, label));
            if (heard == null) continue;
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.Write($"{name} (a voce): ");
            Console.ResetColor();
            Console.WriteLine(heard + "\n");
            return heard;
        }
    }

    /// <summary>Mostra "(il recruiter sta pensando…)" finché la chiamata a Gemini non risponde.</summary>
    private static async Task<T> Waiting<T>(Func<Task<T>> call, string label = "il recruiter sta pensando")
    {
        if (Console.IsOutputRedirected) return await call();
        using var stop = new CancellationTokenSource();
        var spinner = Task.Run(async () =>
        {
            string[] dots = { ".  ", ".. ", "..." };
            for (int i = 0; !stop.IsCancellationRequested; i++)
            {
                Console.Write($"\r({label}{dots[i % 3]})");
                try { await Task.Delay(400, stop.Token); } catch (OperationCanceledException) { }
            }
            Console.Write("\r" + new string(' ', label.Length + 6) + "\r");
        });
        try { return await call(); }
        finally { stop.Cancel(); await spinner; }
    }

    private static InterviewHarness.Llm.ILlmClient CreateClient(HarnessConfig config) =>
        new InterviewHarness.Llm.GeminiLlmClient(ApiKey(config));

    /// <summary>Voce Gemini del recruiter, con i modelli a rotazione; null se non ce ne sono (si usa la voce di Windows).</summary>
    private static InterviewHarness.Speech.ITextToSpeech? CreateTextToSpeech(HarnessConfig config)
    {
        var s = config.Settings;
        var models = s.EffectiveTtsModels();
        if (models.Count == 0) return null;
        return new InterviewHarness.Speech.GeminiTextToSpeech(ApiKey(config), models, s.TtsVoice,
            TimeSpan.FromSeconds(s.TtsTimeoutSeconds));
    }

    private static string ApiKey(HarnessConfig config)
    {
        const string variable = "GEMINI_API_KEY";

        string? key = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(key))
        {
            string envFile = Path.Combine(config.RootDir, ".env");
            if (File.Exists(envFile))
                key = File.ReadAllLines(envFile)
                    .Select(l => l.Trim())
                    .Where(l => l.StartsWith(variable + "=", StringComparison.Ordinal))
                    .Select(l => l[(variable.Length + 1)..].Trim().Trim('"'))
                    .FirstOrDefault();
        }
        if (string.IsNullOrEmpty(key))
            throw new HarnessException($"Chiave API mancante: imposta {variable} oppure crea harness/.env con la riga {variable}=...");
        return key;
    }

    private static void PrintTurn(RecruiterTurn turn, InterviewSession session, bool json)
    {
        var record = session.Turns[^1];
        Console.ForegroundColor = ConsoleColor.DarkGray;
        string extra = record.Retries > 0 ? $", rigenerata {record.Retries}x: {string.Join(", ", record.Violations)}" : "";
        if (record.UsedFallback) extra += ", BATTUTA DI RISERVA";
        if (record.GenerationError != null) extra += $", {record.GenerationError}";
        Console.WriteLine($"[{turn.Phase} | {turn.Emotion} | {turn.Gesture}{extra}]");
        Console.ResetColor();
        Console.WriteLine($"{session.Setup.Persona.Name}: {turn.Speech}\n");
        if (json) Console.WriteLine(ExchangeSerializer.ToJson(turn, indented: true) + "\n");
    }

    private static void PrintFeedback(FeedbackReport f)
    {
        Console.WriteLine($"VOTO COMPLESSIVO: {f.OverallScore.ToString("0.0", CultureInfo.InvariantCulture)} / 5 — {f.OverallLabel}\n");
        Console.WriteLine(f.Summary + "\n");
        foreach (var c in f.Criteria)
        {
            Console.WriteLine($"■ {c.Name}: {c.Score}/5");
            Console.WriteLine($"  {c.Motivation}");
            foreach (var e in c.Evidence) Console.WriteLine($"  » {e}");
            Console.WriteLine($"  Consiglio: {c.Suggestion}\n");
        }
        Console.WriteLine("Punti di forza:");
        foreach (var s in f.Strengths) Console.WriteLine($"  + {s}");
        Console.WriteLine("Da migliorare:");
        foreach (var s in f.Improvements) Console.WriteLine($"  - {s}");
    }

    private static string BuildReport(HarnessConfig config, List<EvalResult> results)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Valutazione harness — {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine();
        sb.AppendLine($"Modello Gemini: `{config.Settings.Model}` · effort battute: `{config.Settings.TurnEffort}` · effort feedback: `{config.Settings.FeedbackEffort}`");
        sb.AppendLine();
        sb.AppendLine("| Caso | Esito | Check superati | Battute | Media per battuta (ms) | Voto | Token in/out |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var r in results)
            sb.AppendLine($"| {r.Case.Id} | {(r.Passed ? "✅" : "❌")} | {r.Checks.Count(c => c.Passed)}/{r.Checks.Count} | {r.Turns.Count} | " +
                          $"{(AverageTurnMilliseconds(r)?.ToString("0", CultureInfo.InvariantCulture) ?? "-")} | " +
                          $"{(r.Feedback == null ? "-" : r.Feedback.OverallScore.ToString("0.0", CultureInfo.InvariantCulture))} | {r.InputTokens}/{r.OutputTokens} |");
        foreach (var r in results)
        {
            sb.AppendLine($"\n## {r.Case.Id}\n");
            sb.AppendLine(r.Case.Description.Trim() + "\n");
            if (r.Error != null) sb.AppendLine($"**Errore:** {r.Error}\n");
            foreach (var c in r.Checks) sb.AppendLine($"- {(c.Passed ? "✅" : "❌")} {c.Name} — {c.Detail}");
            sb.AppendLine("\n<details><summary>Trascrizione</summary>\n");
            foreach (var t in r.Transcript) sb.AppendLine($"- **{(t.Speaker == "recruiter" ? "Recruiter" : "Candidato")}** _{t.Phase}_: {t.Text}");
            sb.AppendLine("\n</details>");
        }
        return sb.ToString();
    }

    private static double? AverageTurnMilliseconds(EvalResult result) =>
        result.Turns.Count == 0 ? null : result.Turns.Average(turn => turn.ElapsedMilliseconds);

    private static string SaveRun(HarnessConfig config, string kind, object data, string? stamp = null)
    {
        stamp ??= DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string dir = Path.Combine(config.RootDir, "runs");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"{stamp}-{kind}.json");
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, ExchangeSerializer.ToJson(data, indented: true));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        return path;
    }
}

sealed class Options
{
    public string Command { get; private set; } = "help";
    public string? Positional { get; private set; }
    public string? Student { get; private set; }
    public string? Position { get; private set; }
    public string? CvFile { get; private set; }
    public string? Name { get; private set; }
    public string? Phase { get; private set; }
    public bool Json { get; private set; }
    public bool TextOnly { get; private set; }
    public bool Matrix { get; private set; }

    public bool HasSetupOptions => Student != null || Position != null || CvFile != null;

    public static Options Parse(string[] args)
    {
        var o = new Options();
        if (args.Length > 0) o.Command = args[0];
        for (int i = 1; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new HarnessException($"Manca il valore per {args[i]}");
            switch (args[i])
            {
                case "--student": o.Student = Next(); break;
                case "--position": o.Position = Next(); break;
                case "--cv": o.CvFile = Next(); break;
                case "--name": o.Name = Next(); break;
                case "--phase": o.Phase = Next(); break;
                case "--json": o.Json = true; break;
                case "--testo": o.TextOnly = true; break;
                case "--matrix": o.Matrix = true; break;
                default:
                    if (args[i].StartsWith("--")) throw new HarnessException($"Opzione sconosciuta: {args[i]}");
                    o.Positional = args[i];
                    break;
            }
        }
        return o;
    }

    /// <summary>Setup dalle opzioni: percorso (default GEN AI) e profilo di esempio o CV da file.</summary>
    public SessionSetup Setup(HarnessConfig config)
    {
        var position = config.LoadPosition(Position ?? "junior-genai-specialist");
        var start = new SessionStart { PositionId = position.Id };
        if (CvFile == null)
            return SessionSetup.FromProfile(config, start, config.LoadStudent(Student ?? position.ExampleStudent));
        if (!File.Exists(CvFile)) throw new HarnessException($"File del CV non trovato: {CvFile}");
        return SessionSetup.FromProfile(config, start, new StudentProfile { FirstName = Name ?? "", Cv = File.ReadAllText(CvFile) });
    }
}

/// <summary>Menu iniziale della chat: percorso, nome e CV.</summary>
static class Menu
{
    public static SessionSetup Ask(HarnessConfig config)
    {
        var positions = config.LoadPositions();
        var persona = config.GetPersona("");
        Console.WriteLine($"""

            === Simulatore di colloquio ===
            Recruiter: {persona.Name}, {persona.Role}. Livello: {config.GetDifficulty("").Name}.

            Per quale percorso vuoi fare il colloquio?
            """);
        for (int i = 0; i < positions.Count; i++)
            Console.WriteLine($"  {i + 1}) {positions[i].Title}");
        var position = positions[Choose(positions.Count)];
        var start = new SessionStart { PositionId = position.Id };

        Console.WriteLine("""

            Privacy: il CV e le risposte vengono inviati a Google Gemini per generare il colloquio.
            Prima dell'invio la harness oscura email, numeri di telefono, codice fiscale e IBAN.
            Se rispondi a voce, l'audio viene inviato a Gemini per la trascrizione: l'oscuramento
            vale per il testo trascritto, quindi a voce non dire dati personali come telefono o email.
            Non inserire altri dati sensibili (salute, religione, indirizzo...).

            Quale profilo vuoi usare?
              1) Profilo di esempio del percorso
              2) Incollo il mio CV qui
              3) Carico il CV da un file di testo
            """);
        int choice = Choose(3);
        if (choice == 0)
            return SessionSetup.FromProfile(config, start, config.LoadStudent(position.ExampleStudent));

        string name;
        while (true)
        {
            Console.Write("\nCome ti chiami? ");
            name = (Console.ReadLine() ?? "").Trim();
            if (!InterviewHarness.Session.SessionSetup.LooksLikePath(name)) break;
            Console.WriteLine("Sembra un percorso o un file, non un nome: scrivi solo il tuo nome (il CV lo chiedo subito dopo).");
        }
        while (true)
        {
            try
            {
                string cv = choice == 1 ? PasteCv() : ReadCvFile();
                return SessionSetup.FromProfile(config, start, new StudentProfile { FirstName = name, Cv = cv });
            }
            catch (HarnessException ex)
            {
                Console.WriteLine(ex.Message + " Riprova.");
            }
        }
    }

    private static int Choose(int count)
    {
        while (true)
        {
            Console.Write($"Scelta (1-{count}): ");
            string? line = Console.ReadLine();
            if (line == null) throw new HarnessException("Input terminato prima della scelta.");
            if (int.TryParse(line.Trim(), out int n) && n >= 1 && n <= count) return n - 1;
        }
    }

    private static string PasteCv()
    {
        Console.WriteLine("Incolla il CV e scrivi FINE su una riga da sola quando hai terminato:");
        var sb = new StringBuilder();
        string? line;
        while ((line = Console.ReadLine()) != null && line.Trim() != "FINE")
            sb.AppendLine(line);
        return sb.ToString();
    }

    private static string ReadCvFile()
    {
        Console.Write("Percorso del file (.txt o .md): ");
        string path = (Console.ReadLine() ?? "").Trim().Trim('"');
        if (!File.Exists(path)) throw new HarnessException($"File non trovato: {path}.");
        return File.ReadAllText(path);
    }
}

/// <summary>Feedback e trascrizione in un file markdown da conservare o stampare.</summary>
static class FeedbackMarkdown
{
    public static string Build(SessionSetup setup, IReadOnlyList<TranscriptEntry> transcript, FeedbackReport f)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Feedback del colloquio — {setup.Student.FirstName}");
        sb.AppendLine();
        sb.AppendLine($"**Posizione:** {setup.Position.Title} — {setup.Position.Company}  ");
        sb.AppendLine($"**Recruiter:** {setup.Persona.Name}, {setup.Persona.Role}  ");
        sb.AppendLine($"**Data:** {DateTime.Now:dd/MM/yyyy HH:mm}");
        sb.AppendLine();
        sb.AppendLine($"## Voto complessivo: {f.OverallScore.ToString("0.0", CultureInfo.InvariantCulture)} / 5 — {f.OverallLabel}");
        sb.AppendLine();
        sb.AppendLine(f.Summary);
        sb.AppendLine();
        sb.AppendLine("| Criterio | Voto | Peso |");
        sb.AppendLine("|---|---|---|");
        foreach (var c in f.Criteria)
            sb.AppendLine($"| {c.Name} | {c.Score}/5 | {(c.Weight * 100).ToString("0", CultureInfo.InvariantCulture)}% |");
        foreach (var c in f.Criteria)
        {
            sb.AppendLine($"\n### {c.Name} — {c.Score}/5\n");
            sb.AppendLine(c.Motivation);
            foreach (var e in c.Evidence) sb.AppendLine($"\n> {e.Trim('"', '“', '”')}");
            sb.AppendLine($"\n**Consiglio:** {c.Suggestion}");
        }
        sb.AppendLine("\n## Punti di forza\n");
        foreach (var s in f.Strengths) sb.AppendLine($"- {s}");
        sb.AppendLine("\n## Da migliorare\n");
        foreach (var s in f.Improvements) sb.AppendLine($"- {s}");
        sb.AppendLine("\n## Trascrizione\n");
        foreach (var t in transcript)
            sb.AppendLine($"- **{(t.Speaker == "recruiter" ? setup.Persona.Name : setup.Student.FirstName)}** _({t.Phase})_: {t.Text}");
        return sb.ToString();
    }
}
