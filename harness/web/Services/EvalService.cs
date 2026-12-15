using System.Globalization;
using InterviewHarness.Config;
using InterviewHarness.Evaluation;

namespace InterviewHarness.Web.Services;

/// <summary>
/// Tornate di valutazione (come il comando eval): una alla volta, in sottofondo, con avanzamento.
/// Salva harness/runs/&lt;data&gt;-eval.json e -eval.md nello stesso formato della CLI.
/// </summary>
public sealed class EvalService
{
    /// <summary>Stima delle richieste Gemini per caso (battute, candidato simulato, feedback).</summary>
    public const int RequestsPerCase = 30;

    private readonly HarnessHost _host;
    private readonly RunsStore _runs;
    private readonly object _gate = new();
    private Run? _run;

    private sealed class Run
    {
        public required List<EvalCase> Cases { get; init; }
        public required CancellationTokenSource Cancel { get; init; }
        public List<EvalResult> Results { get; } = new();
        public string? Current { get; set; }
        public bool Running { get; set; } = true;
        public bool Cancelled { get; set; }
        public string? Error { get; set; }
        public string? ReportFile { get; set; }
        public DateTime StartedAt { get; } = DateTime.Now;
    }

    public EvalService(HarnessHost host, RunsStore runs)
    {
        _host = host;
        _runs = runs;
    }

    public List<EvalCase> Cases(bool matrix)
    {
        var config = _host.Config;
        if (matrix) return EvalRunner.ProfileMatrix(config).ToList();
        string dir = Path.Combine(config.RootDir, "evals", "cases");
        if (!Directory.Exists(dir)) return new List<EvalCase>();
        return Directory.GetFiles(dir, "*.yaml").OrderBy(f => f).Select(HarnessConfig.ReadYaml<EvalCase>).ToList();
    }

    public object Start(string? caseId, bool matrix)
    {
        if (!_host.CanCallModel) throw new ApiException(503, HarnessHost.MissingKeyMessage);
        var cases = Cases(matrix);
        if (!string.IsNullOrEmpty(caseId)) cases = cases.Where(c => c.Id == caseId).ToList();
        if (cases.Count == 0) throw new ApiException(400, "Nessun caso di test trovato.");

        Run run;
        lock (_gate)
        {
            if (_run is { Running: true }) throw new ApiException(409, "C'è già una tornata in corso: attendi la fine o annullala.");
            run = _run = new Run { Cases = cases, Cancel = new CancellationTokenSource() };
        }
        var runner = new EvalRunner(_host.Config, _host.Llm);
        _ = Task.Run(() => ExecuteAsync(run, runner));
        return State();
    }

    private async Task ExecuteAsync(Run run, EvalRunner runner)
    {
        try
        {
            foreach (var evalCase in run.Cases)
            {
                if (run.Cancel.IsCancellationRequested) break;
                run.Current = evalCase.Id;
                var result = await runner.RunAsync(evalCase, run.Cancel.Token);
                lock (_gate) run.Results.Add(result);
            }
        }
        catch (OperationCanceledException)
        {
            // annullata dall'utente: si salva quello che c'è
        }
        catch (Exception ex)
        {
            run.Error = ex is HarnessException ? ex.Message : "La tornata si è interrotta per un errore interno.";
        }
        finally
        {
            run.Cancelled = run.Cancel.IsCancellationRequested;
            run.Current = null;
            if (run.Results.Count > 0) Save(run);
            run.Running = false;
        }
    }

    private void Save(Run run)
    {
        try
        {
            string stamp = run.StartedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var results = run.Results.ToList();
            _runs.SaveJson(stamp, "eval", results.Select(r => new
            {
                id = r.Case.Id, passed = r.Passed, error = r.Error, checks = r.Checks,
                transcript = r.Transcript, turns = r.Turns, feedback = r.Feedback,
                average_turn_ms = EvalReport.AverageTurnMilliseconds(r),
                demo = _host.Demo,
            }));
            string markdown = EvalReport.Build(_host.Config, results);
            if (_host.Demo) markdown = RunsStore.DemoNote("Tornata di prova (demo)") + markdown;
            run.ReportFile = Path.GetFileName(_runs.SaveEvalMarkdown(stamp, markdown));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            run.Error = "Impossibile salvare il report in harness/runs.";
        }
    }

    public object Cancel()
    {
        lock (_gate) _run?.Cancel.Cancel();
        return State();
    }

    public object State()
    {
        lock (_gate)
        {
            if (_run == null) return new { attiva = false, inCorso = false };
            var run = _run;
            return new
            {
                attiva = true,
                inCorso = run.Running,
                annullata = run.Cancelled,
                totale = run.Cases.Count,
                fatti = run.Results.Count,
                corrente = run.Current,
                errore = run.Error,
                report = run.ReportFile,
                avvio = run.StartedAt,
                risultati = run.Results.Select(r => new
                {
                    id = r.Case.Id,
                    superato = r.Passed,
                    errore = r.Error,
                    checkSuperati = r.Checks.Count(c => c.Passed),
                    checkTotali = r.Checks.Count,
                    battute = r.Turns.Count,
                    voto = r.Feedback?.OverallScore,
                    check = r.Checks.Select(c => new { nome = c.Name, superato = c.Passed, dettaglio = c.Detail }),
                }).ToList(),
            };
        }
    }
}
