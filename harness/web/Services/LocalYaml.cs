using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace InterviewHarness.Web.Services;

/// <summary>
/// Modifica settings.local.yaml riga per riga: cambia, aggiunge o toglie solo le chiavi indicate
/// e lascia com'è tutto il resto (commenti, altre chiavi, ordine). I numeri restano numeri.
/// </summary>
public static partial class LocalYaml
{
    [GeneratedRegex(@"^(?<key>[A-Za-z_][A-Za-z0-9_]*)\s*:")]
    private static partial Regex TopKey();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-]*$")]
    private static partial Regex PlainString();

    public static string Apply(string existing, IReadOnlyList<(string Key, object? Value)> values, string marker)
    {
        var lines = existing.Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        if (!lines.Any(l => l == marker))
            lines.Insert(lines.TakeWhile(l => l.StartsWith('#')).Count(), marker);

        foreach (var (key, value) in values)
        {
            int start = lines.FindIndex(l => TopKey().Match(l) is { Success: true } m && m.Groups["key"].Value == key);
            int end = start;
            if (start >= 0)
                while (end + 1 < lines.Count && lines[end + 1].Length > 0 && (lines[end + 1][0] == ' ' || lines[end + 1][0] == '\t' || lines[end + 1].TrimStart().StartsWith("- ", StringComparison.Ordinal) && !TopKey().IsMatch(lines[end + 1])))
                    end++;
            var block = value == null ? new List<string>() : Format(key, value);
            if (start >= 0)
            {
                lines.RemoveRange(start, end - start + 1);
                lines.InsertRange(start, block);
            }
            else lines.AddRange(block);
        }
        return string.Join("\n", lines) + "\n";
    }

    private static List<string> Format(string key, object value) => value switch
    {
        int n => new List<string> { $"{key}: {n.ToString(CultureInfo.InvariantCulture)}" },
        IEnumerable<string> list when list.Any() => new List<string> { $"{key}:" }.Concat(list.Select(item => $"  - {Scalar(item)}")).ToList(),
        IEnumerable<string> => new List<string> { $"{key}: []" },
        _ => new List<string> { $"{key}: {Scalar(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "")}" },
    };

    /// <summary>Stringhe semplici senza virgolette; vuote o con caratteri speciali tra virgolette doppie.</summary>
    private static string Scalar(string text)
    {
        if (PlainString().IsMatch(text) && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
            && text is not ("true" or "false" or "null" or "yes" or "no" or "on" or "off"))
            return text;
        var sb = new StringBuilder("\"");
        foreach (char c in text) sb.Append(c is '"' or '\\' ? "\\" + c : c.ToString());
        return sb.Append('"').ToString();
    }
}
