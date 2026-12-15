using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using InterviewHarness.Evaluation;
using InterviewHarness.Exchange;
using InterviewHarness.Session;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace InterviewHarness.Web.Services;

/// <summary>
/// File in harness/runs: gli stessi della CLI (&lt;data&gt;-chat.json, -feedback.md, -eval.json, -eval.md)
/// più le trascrizioni salvate da Unity (InterviewController). Nessuna cancellazione senza conferma.
/// </summary>
public sealed partial class RunsStore
{
    private readonly HarnessHost _host;

    public RunsStore(HarnessHost host) { _host = host; }

    private string Dir => _host.RunsDir;

    [GeneratedRegex(@"^(?<stamp>\d{8}-\d{6}(?:-\d+)?)-(?<kind>chat|feedback|eval)\.(?<ext>json|md)$")]
    private static partial Regex RunName();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,120}$")]
    private static partial Regex SafeName();

    /// <summary>Salva come SaveRun della CLI: scrittura su un file temporaneo e poi sostituzione.</summary>
    public string SaveJson(string stamp, string kind, object data) =>
        WriteAtomic($"{stamp}-{kind}.json", ExchangeSerializer.ToJson(data, indented: true));

    public string SaveFeedbackMarkdown(string stamp, string markdown) => WriteAtomic($"{stamp}-feedback.md", markdown);

    public string SaveEvalMarkdown(string stamp, string markdown) => WriteAtomic($"{stamp}-eval.md", markdown);

    private string WriteAtomic(string name, string content)
    {
        Directory.CreateDirectory(Dir);
        string path = Path.Combine(Dir, name);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        return path;
    }

    public sealed record RunEntry(string Id, string Tipo, DateTime Data, List<string> File, double? Voto,
        string? Candidato, string? Percorso, string? Stato, string? Esito, bool Demo = false);

    /// <summary>Prima riga dei Markdown salvati in modalità demo.</summary>
    public static string DemoNote(string what) =>
        $"> **{what}:** modello e voce finti della dashboard, nessuna richiesta a Gemini. Non è un risultato reale.\n\n";

    public List<RunEntry> List()
    {
        if (!Directory.Exists(Dir)) return new List<RunEntry>();
        var files = Directory.GetFiles(Dir).Select(Path.GetFileName).OfType<string>()
            .Where(n => !n.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)).ToList();
        var entries = new List<RunEntry>();

        foreach (var group in files.Select(n => (Name: n, Match: RunName().Match(n))).Where(x => x.Match.Success)
                     .GroupBy(x => (Stamp: x.Match.Groups["stamp"].Value, Kind: x.Match.Groups["kind"].Value == "eval" ? "eval" : "chat")))
        {
            var names = group.Select(x => x.Name).OrderBy(n => n).ToList();
            var date = ParseStamp(group.Key.Stamp) ?? File.GetLastWriteTime(Path.Combine(Dir, names[0]));
            entries.Add(group.Key.Kind == "eval" ? DescribeEval(group.Key.Stamp, date, names) : DescribeChat(group.Key.Stamp, date, names));
        }

        foreach (var name in files.Where(n => !RunName().IsMatch(n) && n.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            var info = ReadJson(name);
            entries.Add(new RunEntry(name, "unity", File.GetLastWriteTime(Path.Combine(Dir, name)), new List<string> { name },
                Score(info), null, null, null, null));
        }
        return entries.OrderByDescending(e => e.Data).ToList();
    }

    private RunEntry DescribeChat(string stamp, DateTime date, List<string> names)
    {
        var json = names.Contains($"{stamp}-chat.json") ? ReadJson($"{stamp}-chat.json") : null;
        double? score = Score(json);
        string? status = (string?)json?["status"] ?? (score != null ? "valutato" : null);
        var setup = json?["setup"] as JObject;
        return new RunEntry(stamp, "colloquio", date, names, score, (string?)setup?["student"],
            PositionTitle((string?)setup?["position"]), status, null, Demo: (bool?)json?["demo"] == true);
    }

    private RunEntry DescribeEval(string stamp, DateTime date, List<string> names)
    {
        var json = names.Contains($"{stamp}-eval.json") ? ReadJsonToken($"{stamp}-eval.json") as JArray : null;
        string? outcome = json == null ? null : $"{json.Count(r => (bool?)r["passed"] == true)}/{json.Count} casi superati";
        bool demo = json != null && json.OfType<JObject>().Any(r => (bool?)r["demo"] == true);
        return new RunEntry(stamp, "eval", date, names, null, null, null, null, outcome, demo);
    }

    private string? PositionTitle(string? id)
    {
        if (id == null) return null;
        try { return _host.Config.LoadPositions().FirstOrDefault(p => p.Id == id)?.Title ?? id; }
        catch (HarnessException) { return id; }
    }

    /// <summary>Dettaglio di una voce: i file JSON letti e i Markdown come testo, in un unico JSON.</summary>
    public string DetailJson(string id)
    {
        var entry = List().FirstOrDefault(e => e.Id == id) ?? throw new ApiException(404, "Voce della cronologia non trovata.");
        var result = new JObject
        {
            ["id"] = entry.Id,
            ["tipo"] = entry.Tipo,
            ["data"] = entry.Data.ToString("s", CultureInfo.InvariantCulture),
            ["file"] = new JArray(entry.File),
        };
        foreach (var name in entry.File)
        {
            string key = name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? "markdown" : "dati";
            result[key] = key == "markdown" ? File.ReadAllText(Path.Combine(Dir, name)) : ReadJsonToken(name);
        }
        return result.ToString(Formatting.None);
    }

    public string PathOf(string name)
    {
        if (!SafeName().IsMatch(name) || name.Contains("..", StringComparison.Ordinal))
            throw new ApiException(400, "Nome di file non valido.");
        string path = Path.Combine(Dir, name);
        if (!File.Exists(path)) throw new ApiException(404, "File non trovato in harness/runs.");
        return path;
    }

    /// <summary>Cancella tutti i file di una voce; richiede la conferma esplicita (lo stesso id ripetuto).</summary>
    public List<string> Delete(string id, string? confirmation)
    {
        if (confirmation != id) throw new ApiException(400, "Conferma la cancellazione ripetendo l'identificativo della voce.");
        var entry = List().FirstOrDefault(e => e.Id == id) ?? throw new ApiException(404, "Voce della cronologia non trovata.");
        foreach (var name in entry.File) File.Delete(PathOf(name));
        return entry.File;
    }

    private JObject? ReadJson(string name) => ReadJsonToken(name) as JObject;

    /// <summary>Voto del feedback, se c'è ("feedback": null per i colloqui non valutati).</summary>
    private static double? Score(JObject? run) =>
        run?["feedback"] is JObject feedback && feedback["overall_score"] is JValue { Type: JTokenType.Float or JTokenType.Integer } value
            ? (double)value
            : null;

    private JToken? ReadJsonToken(string name)
    {
        try { return JToken.Parse(File.ReadAllText(Path.Combine(Dir, name))); }
        catch (Exception ex) when (ex is JsonException or IOException) { return null; }
    }

    private static DateTime? ParseStamp(string stamp) =>
        DateTime.TryParseExact(stamp[..15], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}

/// <summary>Stesso formato del feedback Markdown della CLI (cli/Program.cs, FeedbackMarkdown).</summary>
public static class FeedbackMarkdown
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

/// <summary>Stesso formato del report delle eval della CLI (cli/Program.cs, BuildReport).</summary>
public static class EvalReport
{
    public static string Build(InterviewHarness.Config.HarnessConfig config, IReadOnlyList<EvalResult> results)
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

    public static double? AverageTurnMilliseconds(EvalResult result) =>
        result.Turns.Count == 0 ? null : result.Turns.Average(turn => turn.ElapsedMilliseconds);
}
