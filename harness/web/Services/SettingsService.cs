using System.Text.RegularExpressions;
using InterviewHarness.Config;
using YamlDotNet.Serialization;

namespace InterviewHarness.Web.Services;

public sealed class SettingsUpdate
{
    public string Model { get; set; } = "";
    public string TurnEffort { get; set; } = "";
    public string FeedbackEffort { get; set; } = "";
    public int TurnTimeoutSeconds { get; set; }
    public int TtsTimeoutSeconds { get; set; }
    public List<string> TtsModels { get; set; } = new();
    public string TtsVoice { get; set; } = "";
    public string TranscriptionModel { get; set; } = "";
}

/// <summary>
/// Impostazioni: legge i valori effettivi (settings.yaml + settings.local.yaml) e scrive SOLO in
/// settings.local.yaml (escluso da git), togliendo le chiavi tornate uguali a settings.yaml.
/// </summary>
public sealed partial class SettingsService
{
    public static readonly string[] Efforts = { "low", "medium", "high", "xhigh" };
    private static readonly string[] EditableKeys =
    {
        "model", "turn_effort", "feedback_effort", "turn_timeout_seconds", "tts_timeout_seconds",
        "tts_models", "tts_model", "tts_voice", "transcription_model",
    };

    private readonly HarnessHost _host;

    public SettingsService(HarnessHost host) { _host = host; }

    private string ConfigDir => Path.Combine(_host.RootDir, "config");
    public string LocalPath => Path.Combine(ConfigDir, "settings.local.yaml");

    [GeneratedRegex(@"^[a-z0-9][a-z0-9.\-]{1,80}$")]
    private static partial Regex ModelName();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z\-]{1,40}$")]
    private static partial Regex VoiceName();

    public object Read()
    {
        var s = _host.Config.Settings;
        var local = ReadLocal();
        return new
        {
            valori = new
            {
                model = s.Model,
                turnEffort = s.TurnEffort,
                feedbackEffort = s.FeedbackEffort,
                turnTimeoutSeconds = s.TurnTimeoutSeconds,
                ttsTimeoutSeconds = s.TtsTimeoutSeconds,
                ttsModels = s.EffectiveTtsModels(),
                ttsVoice = s.TtsVoice,
                transcriptionModel = s.TranscriptionModel,
                language = s.Language,
                transcriptionTimeoutSeconds = s.TranscriptionTimeoutSeconds,
                maxGuardRetries = s.MaxGuardRetries,
            },
            sovrascritte = local.Keys.OrderBy(k => k).ToList(),
            fileLocale = "harness/config/settings.local.yaml",
            efforts = Efforts,
            chiavePresente = _host.HasApiKey,
            demo = _host.Demo,
        };
    }

    public object Write(SettingsUpdate update)
    {
        var errors = Validate(update);
        if (errors.Count > 0) throw new ApiException(400, string.Join(" ", errors));

        var defaults = HarnessConfig.ReadYaml<InterviewHarness.Config.Settings>(Path.Combine(ConfigDir, "settings.yaml"));
        var models = update.TtsModels.Select(m => m.Trim()).ToList();

        // null = la chiave torna come in settings.yaml e si toglie dal file locale.
        var values = new List<(string Key, object? Value)>
        {
            ("model", Differs(update.Model.Trim(), defaults.Model)),
            ("turn_effort", Differs(update.TurnEffort, defaults.TurnEffort)),
            ("feedback_effort", Differs(update.FeedbackEffort, defaults.FeedbackEffort)),
            ("turn_timeout_seconds", Differs(update.TurnTimeoutSeconds, defaults.TurnTimeoutSeconds)),
            ("tts_timeout_seconds", Differs(update.TtsTimeoutSeconds, defaults.TtsTimeoutSeconds)),
            ("tts_voice", Differs(update.TtsVoice.Trim(), defaults.TtsVoice)),
            ("transcription_model", Differs(update.TranscriptionModel.Trim(), defaults.TranscriptionModel)),
            ("tts_models", models.SequenceEqual(defaults.EffectiveTtsModels()) ? null : models),
            ("tts_model", null), // tts_models lo sostituisce: evita valori in conflitto
        };

        SaveLocal(values);
        return Read();
    }

    /// <summary>Scrive una sola chiave in settings.local.yaml (null = la toglie), lasciando il resto com'è.</summary>
    public void SaveLocalValue(string key, object? value) => SaveLocal(new List<(string, object?)> { (key, value) });

    private void SaveLocal(IReadOnlyList<(string Key, object? Value)> values)
    {
        lock (_writeGate)
        {
            string existing = File.Exists(LocalPath) ? File.ReadAllText(LocalPath) : "";
            // Copia di sicurezza la prima volta che la dashboard riscrive un file scritto a mano.
            if (existing.Length > 0 && !existing.Contains(Marker, StringComparison.Ordinal))
                File.WriteAllText(BackupPath, existing);
            WriteLocal(LocalYaml.Apply(existing, values, Marker));
        }
        _host.Reload();
    }

    private readonly object _writeGate = new();

    /// <summary>Valore di una chiave in settings.local.yaml, se c'è, altrimenti in settings.yaml (stringa vuota se assente).</summary>
    public string ReadString(string key)
    {
        if (ReadLocal().TryGetValue(key, out var local) && local is string localText) return localText;
        string path = Path.Combine(ConfigDir, "settings.yaml");
        if (!File.Exists(path)) return "";
        var values = new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
        return values != null && values.TryGetValue(key, out var value) && value is string text ? text : "";
    }

    /// <summary>Riga di commento che la dashboard aggiunge al file la prima volta che lo scrive.</summary>
    public const string Marker = "# Valori scritti anche dalla dashboard (harness/web): le altre righe restano come sono.";

    public string BackupPath => LocalPath + ".bak";

    private static object? Differs<T>(T value, T baseline) => Equals(value, baseline) ? null : value;

    public static List<string> Validate(SettingsUpdate u)
    {
        var errors = new List<string>();
        if (!ModelName().IsMatch(u.Model?.Trim() ?? "")) errors.Add("Il modello deve essere un nome come gemini-3.8-flash.");
        if (!Efforts.Contains(u.TurnEffort)) errors.Add("L'effort delle battute deve essere low, medium, high o xhigh.");
        if (!Efforts.Contains(u.FeedbackEffort)) errors.Add("L'effort del feedback deve essere low, medium, high o xhigh.");
        if (u.TurnTimeoutSeconds is < 5 or > 300) errors.Add("Il timeout delle battute deve essere tra 5 e 300 secondi.");
        if (u.TtsTimeoutSeconds is < 5 or > 300) errors.Add("Il timeout della voce deve essere tra 5 e 300 secondi.");
        var models = (u.TtsModels ?? new List<string>()).Select(m => (m ?? "").Trim()).ToList();
        if (models.Count > 8) errors.Add("Al massimo 8 modelli per la voce.");
        if (models.Any(m => !ModelName().IsMatch(m))) errors.Add("Ogni modello della voce deve essere un nome come gemini-3.8-flash-tts.");
        if (models.Distinct().Count() != models.Count) errors.Add("Un modello della voce compare due volte.");
        if (!VoiceName().IsMatch(u.TtsVoice?.Trim() ?? "")) errors.Add("La voce deve essere un nome come Sulafat.");
        string transcription = u.TranscriptionModel?.Trim() ?? "";
        if (transcription.Length > 0 && !ModelName().IsMatch(transcription))
            errors.Add("Il modello di trascrizione deve essere vuoto (stesso del colloquio) o un nome come gemini-3.8-flash.");
        return errors;
    }

    private Dictionary<string, object> ReadLocal()
    {
        if (!File.Exists(LocalPath)) return new Dictionary<string, object>();
        var values = new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(File.ReadAllText(LocalPath));
        return values ?? new Dictionary<string, object>();
    }

    private void WriteLocal(string content)
    {
        string temporary = LocalPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, LocalPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    /// <summary>Le chiavi modificabili dalla dashboard (per i test).</summary>
    public static IReadOnlyList<string> Editable => EditableKeys;
}
