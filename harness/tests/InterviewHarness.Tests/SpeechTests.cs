using System.Text;
using InterviewHarness.Llm;
using InterviewHarness.Speech;
using Newtonsoft.Json.Linq;
using Xunit;

namespace InterviewHarness.Tests;

public class SpeechTests
{
    [Fact]
    public void Wav_IntestazioneCorretta()
    {
        var pcm = new byte[] { 1, 0, 2, 0, 3, 0, 4, 0 };
        byte[] wav = Wav.FromPcm16(pcm, 16000);

        Assert.Equal(44 + pcm.Length, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(36 + pcm.Length, BitConverter.ToInt32(wav, 4));
        Assert.Equal("WAVEfmt ", Encoding.ASCII.GetString(wav, 8, 8));
        Assert.Equal(1, BitConverter.ToInt16(wav, 22));          // mono
        Assert.Equal(16000, BitConverter.ToInt32(wav, 24));      // frequenza
        Assert.Equal(32000, BitConverter.ToInt32(wav, 28));      // byte al secondo
        Assert.Equal(16, BitConverter.ToInt16(wav, 34));         // bit per campione
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(pcm.Length, BitConverter.ToInt32(wav, 40));
        Assert.Equal(pcm, wav.Skip(44).ToArray());
    }

    [Fact]
    public void Wav_DaCampioniFloat_ELivelloDiPicco()
    {
        byte[] wav = Wav.FromSamples(new[] { 0f, 0.5f, -1f, 2f }, 16000);
        var pcm = wav.Skip(44).ToArray();

        Assert.Equal(0, BitConverter.ToInt16(pcm, 0));
        Assert.Equal(16384, BitConverter.ToInt16(pcm, 2));
        Assert.Equal(-32767, BitConverter.ToInt16(pcm, 4));
        Assert.Equal(32767, BitConverter.ToInt16(pcm, 6));       // valori oltre 1 limitati
        Assert.Equal(1.0, Wav.PeakLevel(pcm), 3);
        Assert.Equal(0.0, Wav.PeakLevel(new byte[100]));
    }

    [Fact]
    public void RichiestaGemini_ConAudio_HaTestoEDatiInline()
    {
        var audio = new byte[] { 10, 20, 30 };
        var body = GeminiLlmClient.BuildRequestBody(new LlmRequest
        {
            Model = "m",
            Messages = { new LlmMessage(LlmRole.User, "Trascrivi.") { Audio = audio, AudioMimeType = "audio/wav" } },
        });

        var parts = (JArray)body["contents"]![0]!["parts"]!;
        Assert.Equal(2, parts.Count);
        Assert.Equal("Trascrivi.", (string?)parts[0]["text"]);
        Assert.Equal("audio/wav", (string?)parts[1]["inlineData"]!["mimeType"]);
        Assert.Equal(Convert.ToBase64String(audio), (string?)parts[1]["inlineData"]!["data"]);
    }

    [Fact]
    public void RichiestaGemini_SenzaAudio_RestaSoloTesto()
    {
        var body = GeminiLlmClient.BuildRequestBody(new LlmRequest
        {
            Model = "m",
            Messages = { new LlmMessage(LlmRole.User, "Ciao") },
        });
        var parts = (JArray)body["contents"]![0]!["parts"]!;
        Assert.Single(parts);
        Assert.Null(parts[0]["inlineData"]);
    }

    [Fact]
    public async Task Trascrizione_InviaAudioERestituisceIlTesto()
    {
        var llm = new FakeLlmClient("{\"transcript\": \"  Ho fatto un chatbot\\nper la scuola.  \"}");
        var transcriber = new SpeechTranscriber(TestData.Config, llm);
        byte[] wav = Wav.FromPcm16(new byte[3200], 16000);

        string text = await transcriber.TranscribeAsync(wav);

        Assert.Equal("Ho fatto un chatbot per la scuola.", text);
        var request = Assert.Single(llm.Requests);
        Assert.Equal("transcription", request.Purpose);
        Assert.Equal(TestData.Config.Settings.Model, request.Model);
        Assert.Equal(SpeechTranscriber.Schema, request.JsonSchema);
        Assert.Contains("italiano", request.System);
        Assert.DoesNotContain("{{", request.System);
        Assert.Same(wav, request.Messages.Single().Audio);
    }

    [Fact]
    public async Task Trascrizione_AudioVuotoNonChiamaGemini()
    {
        var llm = new FakeLlmClient();
        var transcriber = new SpeechTranscriber(TestData.Config, llm);

        Assert.Equal("", await transcriber.TranscribeAsync(Array.Empty<byte>()));
        Assert.Empty(llm.Requests);
    }

    [Fact]
    public async Task Trascrizione_AudioTroppoLungo_ErroreLeggibile()
    {
        var transcriber = new SpeechTranscriber(TestData.Config, new FakeLlmClient());
        var ex = await Assert.ThrowsAsync<HarnessException>(() =>
            transcriber.TranscribeAsync(new byte[SpeechTranscriber.MaxAudioBytes + 1]));
        Assert.Contains("troppo lunga", ex.Message);
    }

    [Fact]
    public void Trascrizione_RispostaNonValida_ErroreLeggibile()
    {
        Assert.Throws<HarnessException>(() => SpeechTranscriber.Parse("non json"));
        Assert.Equal("", SpeechTranscriber.Parse("{\"transcript\": \"\"}"));
    }

    [Fact]
    public void RegistrazioneMassima_StaNelLimiteDellaTrascrizione()
    {
        // 5 minuti a 16 kHz, 16 bit mono (limite della CLI) devono restare sotto MaxAudioBytes.
        long bytes = 44 + 5L * 60 * 16000 * 2;
        Assert.True(bytes < SpeechTranscriber.MaxAudioBytes);
    }
}
