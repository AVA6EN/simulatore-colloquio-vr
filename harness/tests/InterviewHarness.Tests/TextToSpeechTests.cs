using System.Net;
using System.Text;
using InterviewHarness.Config;
using InterviewHarness.Speech;
using Newtonsoft.Json.Linq;
using Xunit;

namespace InterviewHarness.Tests;

/// <summary>Voce Gemini (text to speech) verificata con un server HTTP finto, e catena di riserva.</summary>
public class TextToSpeechTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode code, string body)> _responses = new();
        public List<(HttpRequestMessage request, string body)> Requests { get; } = new();

        public FakeHandler(params (HttpStatusCode, string)[] responses)
        {
            foreach (var r in responses) _responses.Enqueue(r);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request, await request.Content!.ReadAsStringAsync(ct)));
            var (code, body) = _responses.Dequeue();
            return new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class FakeTts : ITextToSpeech
    {
        private readonly Func<string, byte[]> _answer;
        public int Calls { get; private set; }
        public FakeTts(Func<string, byte[]> answer) { _answer = answer; }

        public Task<byte[]> SynthesizeAsync(string text, CancellationToken cancellationToken = default)
        {
            Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_answer(text));
        }
    }

    private static string AudioResponse(byte[] data, string mimeType) => new JObject
    {
        ["candidates"] = new JArray(new JObject
        {
            ["content"] = new JObject
            {
                ["role"] = "model",
                ["parts"] = new JArray(new JObject
                {
                    ["inlineData"] = new JObject { ["mimeType"] = mimeType, ["data"] = Convert.ToBase64String(data) },
                }),
            },
            ["finishReason"] = "STOP",
        }),
    }.ToString();

    private static GeminiTextToSpeech Client(FakeHandler handler) =>
        new("chiave-finta", "gemini-3.8-flash-lite-tts", "Sulafat", TimeSpan.FromSeconds(20), new HttpClient(handler));

    [Fact]
    public void Richiesta_SoloTestoEVoce()
    {
        var body = GeminiTextToSpeech.BuildRequestBody("Buongiorno, si accomodi.", "Sulafat");

        var parts = (JArray)body["contents"]![0]!["parts"]!;
        Assert.Single(parts);
        Assert.Equal("Buongiorno, si accomodi.", (string?)parts[0]["text"]);
        Assert.Equal("user", (string?)body["contents"]![0]!["role"]);
        var config = body["generationConfig"]!;
        Assert.Equal(new[] { "AUDIO" }, config["responseModalities"]!.Select(t => (string)t!));
        Assert.Equal("Sulafat", (string?)config["speechConfig"]!["voiceConfig"]!["prebuiltVoiceConfig"]!["voiceName"]);
        Assert.Null(config["thinkingConfig"]);
        Assert.Null(body["systemInstruction"]);
    }

    [Fact]
    public async Task Sintesi_ChiamaIlModelloTtsERestituisceIlWav()
    {
        byte[] wav = Wav.FromPcm16(new byte[480], 24000);
        var handler = new FakeHandler((HttpStatusCode.OK, AudioResponse(wav, "audio/wav")));

        byte[] audio = await Client(handler).SynthesizeAsync("Ciao");

        Assert.Equal(wav, audio);
        var (request, _) = handler.Requests.Single();
        Assert.EndsWith("/models/gemini-3.8-flash-lite-tts:generateContent", request.RequestUri!.ToString());
        Assert.Equal("chiave-finta", request.Headers.GetValues("x-goog-api-key").Single());
    }

    [Fact]
    public void Risposta_PcmGrezzo_DiventaWavConLaFrequenzaIndicata()
    {
        var pcm = new byte[] { 1, 0, 2, 0, 3, 0, 4, 0 };

        byte[] wav = GeminiTextToSpeech.ParseAudio(AudioResponse(pcm, "audio/L16;codec=pcm;rate=24000"));
        var (samples, rate, channels) = Wav.ReadPcm16(wav);

        Assert.Equal(pcm, samples);
        Assert.Equal(24000, rate);
        Assert.Equal(1, channels);
    }

    [Fact]
    public void Risposta_SenzaAudio_DaErrore()
    {
        string json = "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"non posso\"}]},\"finishReason\":\"OTHER\"}]}";
        var ex = Assert.Throws<HarnessException>(() => GeminiTextToSpeech.ParseAudio(json));
        Assert.Contains("non ha restituito audio", ex.Message);
    }

    [Fact]
    public async Task QuotaEsaurita_ErroreSubitoSenzaAttendereIlRetryLungo()
    {
        string quota = "{\"error\":{\"code\":429,\"message\":\"quota\",\"details\":[{\"retryDelay\":\"40s\"}]}}";
        var handler = new FakeHandler((HttpStatusCode.TooManyRequests, quota));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var ex = await Assert.ThrowsAsync<HarnessException>(() => Client(handler).SynthesizeAsync("Ciao"));

        Assert.Contains("429", ex.Message);
        Assert.Single(handler.Requests);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ErroreTemporaneo_VieneRiprovato()
    {
        byte[] wav = Wav.FromPcm16(new byte[48], 24000);
        var handler = new FakeHandler(
            (HttpStatusCode.ServiceUnavailable, "{\"error\":{\"message\":\"overloaded\"}}"),
            (HttpStatusCode.OK, AudioResponse(wav, "audio/wav")));

        Assert.Equal(wav, await Client(handler).SynthesizeAsync("Ciao"));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Riserva_AlPrimoErroreAvvisaUnaVoltaENonRichiamaGemini()
    {
        var reasons = new List<string>();
        var tts = new FakeTts(_ => throw new HarnessException("Errore Gemini 429 (voce): quota"));
        var voice = new TextToSpeechFallback(tts, reasons.Add);

        Assert.True(voice.Available);
        Assert.Null(await voice.TrySynthesizeAsync("prima battuta"));
        Assert.Null(await voice.TrySynthesizeAsync("seconda battuta"));

        Assert.False(voice.Available);
        Assert.Equal(1, tts.Calls);
        Assert.Equal(new[] { "Errore Gemini 429 (voce): quota" }, reasons);
    }

    [Fact]
    public async Task Riserva_FunzionaFinchéGeminiRisponde_EIgnoraGliAnnullamenti()
    {
        var reasons = new List<string>();
        var tts = new FakeTts(_ => new byte[] { 1, 2, 3 });
        var voice = new TextToSpeechFallback(tts, reasons.Add);

        Assert.Equal(new byte[] { 1, 2, 3 }, await voice.TrySynthesizeAsync("Ciao"));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => voice.TrySynthesizeAsync("Ciao", cancelled.Token));

        Assert.True(voice.Available);   // interrompere la voce con Invio non è un guasto
        Assert.Empty(reasons);
        Assert.False(new TextToSpeechFallback(null, reasons.Add).Available);
    }

    [Fact]
    public void Wav_LettoConBlocchiExtraEDimensioneDatiInStreaming()
    {
        var pcm = new byte[] { 1, 0, 2, 0, 3, 0 };
        byte[] plain = Wav.FromPcm16(pcm, 24000);
        // Inserisce un blocco LIST prima di "data" e mette la dimensione dei dati a 0xFFFFFFFF.
        var list = Encoding.ASCII.GetBytes("LIST").Concat(BitConverter.GetBytes(3)).Concat(new byte[] { 9, 9, 9, 0 });
        var withList = plain.Take(36).Concat(list).Concat(plain.Skip(36)).ToArray();
        BitConverter.GetBytes(uint.MaxValue).CopyTo(withList, withList.Length - pcm.Length - 4);

        var (samples, rate, channels) = Wav.ReadPcm16(withList);

        Assert.Equal(pcm, samples);
        Assert.Equal(24000, rate);
        Assert.Equal(1, channels);
        Assert.Throws<HarnessException>(() => Wav.ReadPcm16(new byte[] { 1, 2, 3 }));
    }

    // ---- Rotazione dei modelli (quota giornaliera per modello sul piano gratuito) ----

    private static readonly string[] Rotation =
        { "gemini-3.8-flash-lite-tts", "gemini-3.8-flash-tts", "gemini-3.1-flash-tts-preview", "gemini-2.5-flash-preview-tts" };

    /// <summary>Il 429 della quota giornaliera, come lo restituisce Gemini sul piano gratuito.</summary>
    private const string DailyQuota = """
        {"error":{"code":429,"message":"You exceeded your current quota. Quota exceeded for metric: generate_content_free_tier_requests, limit: 10, model: x. Generate content requests per day limit exceeded on Free Tier.","status":"RESOURCE_EXHAUSTED",
         "details":[{"@type":"type.googleapis.com/google.rpc.QuotaFailure","violations":[{"quotaMetric":"generativelanguage.googleapis.com/generate_content_free_tier_requests","quotaId":"GenerateRequestsPerDayPerProjectPerModel-FreeTier"}]},
                    {"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"43521s"}]}}
        """;

    private const string MinuteQuota =
        "{\"error\":{\"code\":429,\"message\":\"Resource exhausted\",\"details\":[{\"retryDelay\":\"0.5s\"}]}}";

    private static (GeminiTextToSpeech Tts, List<string> Changes) Rotating(FakeHandler handler)
    {
        var tts = new GeminiTextToSpeech("k", Rotation, "Sulafat", TimeSpan.FromSeconds(30), new HttpClient(handler));
        var changes = new List<string>();
        tts.ModelChanged += (model, _) => changes.Add(model);
        return (tts, changes);
    }

    private static string ModelOf((HttpRequestMessage request, string body) sent) =>
        sent.request.RequestUri!.AbsolutePath.Split('/').Last().Split(':')[0];

    private static string Ok() => AudioResponse(Wav.FromPcm16(new byte[48], 24000), "audio/wav");

    [Fact]
    public void QuotaGiornaliera_RiconosciutaDaQuotaIdMessaggioORetryLungo()
    {
        Assert.True(GeminiTextToSpeech.IsDailyQuota(DailyQuota));
        Assert.True(GeminiTextToSpeech.IsDailyQuota("{\"error\":{\"message\":\"x\",\"details\":[{\"retryDelay\":\"40000s\"}]}}"));
        Assert.True(GeminiTextToSpeech.IsDailyQuota("{\"error\":{\"message\":\"requests per day exceeded\"}}"));
        Assert.False(GeminiTextToSpeech.IsDailyQuota(MinuteQuota));
        Assert.False(GeminiTextToSpeech.IsDailyQuota("non json"));
    }

    [Fact]
    public async Task Rotazione_QuotaGiornalieraSulPrimo_UsaIlSecondoENonRichiamaIlPrimo()
    {
        var handler = new FakeHandler(
            (HttpStatusCode.TooManyRequests, DailyQuota),
            (HttpStatusCode.OK, Ok()),
            (HttpStatusCode.OK, Ok()),
            (HttpStatusCode.OK, Ok()));
        var (tts, changes) = Rotating(handler);

        await tts.SynthesizeAsync("prima battuta");
        await tts.SynthesizeAsync("seconda battuta");
        await tts.SynthesizeAsync("terza battuta");

        Assert.Equal(new[] { Rotation[0], Rotation[1], Rotation[1], Rotation[1] }, handler.Requests.Select(ModelOf));
        Assert.True(tts.IsExhausted(Rotation[0]));
        Assert.Equal(Rotation[1], tts.Model);
        Assert.Equal(new[] { Rotation[1] }, changes);   // un solo avviso di cambio modello
        Assert.Contains("Sulafat", handler.Requests[1].body);  // stessa voce sul nuovo modello
    }

    [Fact]
    public async Task Rotazione_LimiteAlMinuto_RiprovaLoStessoModello()
    {
        var handler = new FakeHandler((HttpStatusCode.TooManyRequests, MinuteQuota), (HttpStatusCode.OK, Ok()));
        var (tts, changes) = Rotating(handler);

        await tts.SynthesizeAsync("Ciao");

        Assert.Equal(new[] { Rotation[0], Rotation[0] }, handler.Requests.Select(ModelOf));
        Assert.False(tts.IsExhausted(Rotation[0]));
        Assert.Empty(changes);
    }

    [Fact]
    public async Task Rotazione_ModelloInesistente404_VieneSaltato()
    {
        var handler = new FakeHandler(
            (HttpStatusCode.NotFound, "{\"error\":{\"code\":404,\"message\":\"models/x is not found\"}}"),
            (HttpStatusCode.OK, Ok()));
        var (tts, changes) = Rotating(handler);

        await tts.SynthesizeAsync("Ciao");

        Assert.Equal(new[] { Rotation[0], Rotation[1] }, handler.Requests.Select(ModelOf));
        Assert.True(tts.IsExhausted(Rotation[0]));
        Assert.Equal(new[] { Rotation[1] }, changes);
    }

    [Fact]
    public async Task Rotazione_TuttiEsauriti_RiservaWindowsConUnSoloAvviso()
    {
        var handler = new FakeHandler(Rotation.Select(_ => (HttpStatusCode.TooManyRequests, DailyQuota)).ToArray());
        var (tts, changes) = Rotating(handler);
        var reasons = new List<string>();
        var voice = new TextToSpeechFallback(tts, reasons.Add);

        Assert.Null(await voice.TrySynthesizeAsync("prima battuta"));
        Assert.Null(await voice.TrySynthesizeAsync("seconda battuta"));

        Assert.Equal(Rotation, handler.Requests.Select(ModelOf));   // ogni modello provato una volta sola
        Assert.All(Rotation, m => Assert.True(tts.IsExhausted(m)));
        Assert.Single(reasons);
        Assert.Contains("quota giornaliera", reasons[0]);
        Assert.Empty(changes);
        Assert.False(voice.Available);
    }

    [Fact]
    public async Task Rotazione_ChiaveNonValida_NonProvaGliAltriModelli()
    {
        var handler = new FakeHandler((HttpStatusCode.Forbidden, "{\"error\":{\"message\":\"denied\"}}"));
        var (tts, _) = Rotating(handler);

        var ex = await Assert.ThrowsAsync<HarnessException>(() => tts.SynthesizeAsync("Ciao"));

        Assert.Contains("403", ex.Message);
        Assert.Single(handler.Requests);
        Assert.False(tts.IsExhausted(Rotation[0]));
    }

    [Fact]
    public void Impostazioni_ElencoModelli_ConCompatibilitaTtsModel()
    {
        Assert.Equal(new[] { "a", "b" }, new InterviewHarness.Config.Settings { TtsModels = { "a", " ", "b" }, TtsModel = "c" }.EffectiveTtsModels());
        Assert.Equal(new[] { "c" }, new InterviewHarness.Config.Settings { TtsModel = "c" }.EffectiveTtsModels());
        Assert.Empty(new InterviewHarness.Config.Settings().EffectiveTtsModels());
        // settings.yaml del repository (senza l'eventuale settings.local.yaml di chi esegue i test)
        var repository = HarnessConfig.ReadYaml<InterviewHarness.Config.Settings>(
            Path.Combine(TestData.Config.RootDir, "config", "settings.yaml"));
        Assert.Equal(Rotation, repository.EffectiveTtsModels());
    }
}
