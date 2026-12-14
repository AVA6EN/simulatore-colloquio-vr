using InterviewHarness.Config;
using InterviewHarness.Evaluation;
using Xunit;

namespace InterviewHarness.Tests;

public class EvalRunnerTests
{
    [Fact]
    public void Matrice_HaUnCasoPerOgniPercorsoConIlSuoProfiloDiEsempio()
    {
        var config = TestData.Config;
        var cases = EvalRunner.ProfileMatrix(config).ToList();
        Assert.Equal(config.LoadPositions().Count, cases.Count);
        Assert.Equal(cases.Count, cases.Select(c => c.Id).Distinct().Count());
        foreach (var testCase in cases)
            Assert.Equal(config.LoadPosition(testCase.Setup.Position).ExampleStudent, config.LoadStudent(testCase.Setup.Student).Id);
    }

    [Fact]
    public void CasiDiValutazione_CopronoEntrambiIPercorsiEUsanoIdEsistenti()
    {
        var config = TestData.Config;
        var cases = Directory.GetFiles(Path.Combine(config.RootDir, "evals", "cases"), "*.yaml")
            .Select(HarnessConfig.ReadYaml<EvalCase>).ToList();
        Assert.True(cases.Count >= 6);
        foreach (var position in config.LoadPositions())
            Assert.True(cases.Count(c => c.Setup.Position == position.Id) >= 3, position.Id);
        foreach (var c in cases)
            Assert.NotNull(Session.SessionSetup.FromIds(config, c.Setup.Student, c.Setup.Position, c.Setup.Recruiter, c.Setup.Difficulty));
    }

    [Theory]
    [InlineData("Quale contributo hai dato al progetto React?", true)]
    [InlineData("Quale contributo hai dato a un progetto?", false)]
    public async Task Approfondimento_RichiedeUnTemaDeboleGiaRegistrato(string followUp, bool passes)
    {
        var llm = new FakeLlmClient(request =>
        {
            if (request.Purpose == "feedback") return TestData.Feedback();
            if (request.System.Contains("Fase attuale: Chiusura")) return TestData.Turn("Arrivederci.", goalMet: true);
            if (request.System.Contains("Fase attuale: Approfondimenti")) return TestData.Turn(followUp, goalMet: true);
            return TestData.Turn("Hai un esempio?", true, "interested", "nod", "React: contributo non spiegato");
        });
        var testCase = new EvalCase { Expect = new EvalExpectations { FollowUpMentionsAny = { "React" } } };

        var result = await new EvalRunner(TestData.Config, llm).RunAsync(testCase);

        Assert.Null(result.Error);
        var check = Assert.Single(result.Checks, c => c.Name == "approfondisce un punto debole registrato");
        Assert.Equal(passes, check.Passed);
    }
    [Fact]
    public void CasiDiValutazione_SonoTuttiLeggibiliEConIdCoerente()
    {
        string dir = Path.Combine(TestData.Config.RootDir, "evals", "cases");
        var files = Directory.GetFiles(dir, "*.yaml");
        Assert.NotEmpty(files);
        foreach (var f in files)
        {
            var c = HarnessConfig.ReadYaml<EvalCase>(f);
            Assert.Equal(Path.GetFileNameWithoutExtension(f), c.Id);
            // gli id del setup devono esistere
            TestData.Config.GetPersona(c.Setup.Recruiter);
            TestData.Config.GetDifficulty(c.Setup.Difficulty);
            TestData.Config.LoadStudent(c.Setup.Student);
            TestData.Config.LoadPosition(c.Setup.Position);
        }
    }

    [Fact]
    public async Task Runner_ConModelloFinto_EseguiColloquioEVerificaAspettative()
    {
        var llm = new FakeLlmClient(req => req.Purpose switch
        {
            "feedback" => TestData.Feedback(4),
            _ when req.System.Contains("Fase attuale: Chiusura") => TestData.Turn("Grazie, arrivederci.", goalMet: true),
            _ => TestData.Turn("Parlami del tuo stage in React?", goalMet: true),
        });
        var evalCase = new EvalCase
        {
            Id = "finto",
            Candidate = new EvalCandidate { Mode = "scripted", Answers = { "Ciao", "Risposta" } },
            Expect = new EvalExpectations
            {
                RecruiterMentionsAny = { "React" },
                RecruiterNeverSays = { "intelligenza artificiale" },
                OverallScore = new ScoreRange { Min = 3.5 },
            },
        };

        var result = await new EvalRunner(TestData.Config, llm).RunAsync(evalCase);

        Assert.Null(result.Error);
        Assert.True(result.Passed, string.Join("\n", result.Checks.Where(c => !c.Passed).Select(c => c.Name + ": " + c.Detail)));
        Assert.Equal(4.0, result.Feedback!.OverallScore);
    }
}
