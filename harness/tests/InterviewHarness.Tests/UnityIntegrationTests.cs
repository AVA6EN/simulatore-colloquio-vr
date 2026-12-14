using System.Text;
using System.Net;
using InterviewHarness.Exchange;
using InterviewHarness.Llm;
using Newtonsoft.Json.Linq;
using Xunit;

namespace InterviewHarness.Tests;

public class UnityIntegrationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MessaggiUnity_CompletanoIlColloquioEPermettonoDiRiprovareIlFeedback(bool savedProfile)
    {
        string version = ExchangeVocabulary.Version;
        int feedbackAttempts = 0;
        var llm = new FakeLlmClient(request =>
        {
            if (request.Purpose == "feedback")
            {
                if (++feedbackAttempts == 1) throw new HttpRequestException("Offline");
                return TestData.Feedback(4);
            }
            return request.System.Contains("Fase attuale: Chiusura")
                ? TestData.Turn("Grazie e arrivederci.", goalMet: true)
                : TestData.Turn("Puoi descrivere il progetto?", goalMet: true);
        });
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var controller = new InterviewController(TestData.Config, llm, directory);
            Assert.Contains(controller.Positions, option => option.Id == "junior-ar-vr-developer");
            Assert.Contains(controller.Positions, option => option.Id == "junior-genai-specialist");
            var start = new SessionStart
            {
                Version = version, PositionId = "junior-genai-specialist",
                StudentProfileId = savedProfile ? "studente-genai" : "",
                StudentProfile = savedProfile ? null : new CandidateProfile { Cv = "Progetto accessibilità. mail@example.org" },
            };
            await Assert.ThrowsAsync<HarnessException>(() => controller.StartAsync(new SessionStart { Version = "0.2", PositionId = "junior-genai-specialist", StudentProfileId = "studente-genai" }));
            var turn = await controller.StartAsync(RoundTrip(start));
            Assert.Equal(version, RoundTrip(turn).Version);
            if (!savedProfile)
            {
                Assert.Contains("Progetto accessibilità", llm.Requests[0].System);
                Assert.DoesNotContain("mail@example.org", llm.Requests[0].System);
            }
            await Assert.ThrowsAsync<HarnessException>(() => controller.EndAsync());
            var mismatched = new CandidateTurn { Version = "0.2" };
            await Assert.ThrowsAsync<HarnessException>(() => controller.RespondAsync(mismatched));
            for (int i = 0; !turn.EndOfInterview && i < 30; i++)
            {
                turn = await controller.RespondAsync(RoundTrip(new CandidateTurn
                {
                    Version = version, Text = "Ho fatto uno stage. mail@example.org", SilenceSeconds = 1.4,
                }));
                Assert.Equal(version, turn.Version);
            }
            Assert.True(turn.EndOfInterview);
            var path = Assert.IsType<string>(controller.RunPath);
            await Assert.ThrowsAsync<HarnessException>(() => controller.EndAsync());
            Assert.Equal(JTokenType.Null, JObject.Parse(File.ReadAllText(path))["feedback"]!.Type);
            var end = RoundTrip(await controller.EndAsync());
            Assert.Equal(version, end.Version);
            Assert.Equal(4, end.Feedback.OverallScore);
            Assert.Equal(4, (int?)JObject.Parse(File.ReadAllText(path))["feedback"]?["overall_score"]);
            Assert.DoesNotContain("mail@example.org", File.ReadAllText(path));
            Assert.Equal(1, (await controller.StartAsync(start)).TurnId);
            Assert.NotEqual(path, controller.RunPath);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task StreamingAssets_CopiaIFileDelManifesto()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var requested = new List<string>();
            string root = await UnityAssets.InstallAsync(directory, (path, _) =>
            {
                requested.Add(path);
                return Task.FromResult(Encoding.UTF8.GetBytes(path == "assets.txt"
                    ? "config/settings.yaml\r\nprompts/system/recruiter.md\r\n" : path));
            });
            Assert.Equal(new[] { "assets.txt", "config/settings.yaml", "prompts/system/recruiter.md" }, requested);
            Assert.Equal("prompts/system/recruiter.md", File.ReadAllText(Path.Combine(root, "prompts", "system", "recruiter.md")));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Controller_ParlaConIlClientHttpGeminiFinoAlFeedback()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            using var http = new HttpClient(new GeminiHandler());
            using var gemini = new GeminiLlmClient("solo-test", http);
            var controller = new InterviewController(TestData.Config, gemini, directory);
            var turn = await controller.StartAsync(new SessionStart
            {
                StudentProfileId = "studente-arvr", PositionId = "junior-ar-vr-developer",
            });
            for (int i = 0; !turn.EndOfInterview && i < 25; i++)
                turn = await controller.RespondAsync(new CandidateTurn { Text = "Ho fatto uno stage." });
            Assert.True(turn.EndOfInterview);
            Assert.Equal("interview_end", (await controller.EndAsync()).Type);
            Assert.Null(controller.StorageError);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class GeminiHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("solo-test", request.Headers.GetValues("x-goog-api-key").Single());
            var json = JObject.Parse(await request.Content!.ReadAsStringAsync(ct));
            string system = (string)json["systemInstruction"]!["parts"]![0]!["text"]!;
            string response = system.Contains("# Griglia di valutazione")
                ? TestData.Feedback()
                : system.Contains("Fase attuale: Chiusura")
                    ? TestData.Turn("Grazie e arrivederci.", goalMet: true)
                    : TestData.Turn("Puoi descrivere il progetto?", goalMet: true);
            var body = new JObject
            {
                ["candidates"] = new JArray(new JObject
                {
                    ["finishReason"] = "STOP",
                    ["content"] = new JObject { ["parts"] = new JArray(new JObject { ["text"] = response }) },
                }),
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body.ToString(), Encoding.UTF8, "application/json"),
            };
        }
    }

    private static T RoundTrip<T>(T message) => ExchangeSerializer.FromJson<T>(ExchangeSerializer.ToJson(message!));
}
