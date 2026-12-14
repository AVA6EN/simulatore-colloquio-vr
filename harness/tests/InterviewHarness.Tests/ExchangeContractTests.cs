using InterviewHarness.Exchange;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace InterviewHarness.Tests;

/// <summary>
/// Il contratto in docs/formato-scambio (schemi JSON ed esempi) deve coincidere con il codice:
/// se si aggiunge un'emozione, un gesto, un percorso o un criterio, questi test indicano cosa aggiornare.
/// </summary>
public class ExchangeContractTests
{
    private static string ContractDir => Path.Combine(Path.GetDirectoryName(TestData.Config.RootDir)!, "docs", "formato-scambio");

    private static JObject Schema(string name) => JObject.Parse(File.ReadAllText(Path.Combine(ContractDir, "schemi", name + ".schema.json")));

    private static string Example(string name) => File.ReadAllText(Path.Combine(ContractDir, "esempi", name + ".json"));

    private static string[] Enum(JToken node) => node["enum"]!.Select(v => (string)v!).ToArray();

    [Fact]
    public void SchemaDellaBattuta_HaGliStessiVocaboliDelCodiceEDelleFasi()
    {
        var properties = Schema("recruiter_turn")["properties"]!;
        Assert.Equal(ExchangeVocabulary.Emotions, Enum(properties["emotion"]!));
        Assert.Equal(ExchangeVocabulary.Gestures, Enum(properties["gesture"]!));
        Assert.Equal(TestData.Config.Phases.Select(p => p.Id), Enum(properties["phase"]!));
    }

    [Fact]
    public void Schemi_UsanoLaVersioneCorrenteEGliIdConfigurati()
    {
        foreach (var name in new[] { "session_start", "candidate_turn", "recruiter_turn", "interview_end" })
            Assert.Equal(ExchangeVocabulary.Version, (string?)Schema(name)["properties"]!["version"]!["const"]);

        Assert.Equal(TestData.Config.LoadPositions().Select(p => p.Id).OrderBy(id => id),
            Enum(Schema("session_start")["properties"]!["position_id"]!).OrderBy(id => id));

        var criterion = Schema("interview_end")["properties"]!["feedback"]!["properties"]!["criteria"]!["items"]!["properties"]!;
        Assert.Equal(TestData.Config.Evaluation.Criteria.Select(c => c.Id), Enum(criterion["id"]!));
    }

    [Fact]
    public void Esempi_SiLegonoConIMessaggiDellaLibreriaEUsanoValoriAmmessi()
    {
        var start = JsonConvert.DeserializeObject<SessionStart>(Example("session_start"))!;
        Assert.NotNull(Session.SessionSetup.FromMessage(TestData.Config, start));

        var turn = JsonConvert.DeserializeObject<RecruiterTurn>(Example("recruiter_turn"))!;
        Assert.Contains(turn.Emotion, ExchangeVocabulary.Emotions);
        Assert.Contains(turn.Gesture, ExchangeVocabulary.Gestures);
        Assert.Equal(ExchangeVocabulary.Version, turn.Version);

        var candidate = JsonConvert.DeserializeObject<CandidateTurn>(Example("candidate_turn"))!;
        Assert.False(string.IsNullOrWhiteSpace(candidate.Text));

        var end = JsonConvert.DeserializeObject<InterviewEnd>(Example("interview_end"))!;
        var weights = TestData.Config.Evaluation.Criteria.ToDictionary(c => c.Id, c => c.Weight);
        double weighted = end.Feedback.Criteria.Sum(c => c.Score * weights[c.Id]);
        Assert.Equal(Math.Round(weighted, 1), end.Feedback.OverallScore, 1);
    }
}
