using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Speech.Synthesis;
using InterviewHarness;
using InterviewHarness.Config;
using InterviewHarness.Llm;
using InterviewHarness.Speech;
using NAudio.Wave;

/// <summary>
/// Colloquio a voce da terminale (solo Windows):
/// - speech to text: registra dal microfono e trascrive con Gemini (SpeechTranscriber);
/// - text to speech: legge le battute del recruiter con una voce di Windows nella lingua del colloquio.
/// Se manca il microfono o la voce, la chat scritta resta sempre disponibile.
/// </summary>
[SupportedOSPlatform("windows")]
sealed class VoiceChat : IDisposable
{
    public const int SampleRate = 16000;
    public static readonly TimeSpan MaxRecording = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MinRecording = TimeSpan.FromMilliseconds(700);
    /// <summary>Sotto questo picco la registrazione è considerata silenzio (microfono spento o muto).</summary>
    private const double SilencePeak = 0.02;

    private readonly SpeechSynthesizer? _synth;
    private readonly SpeechTranscriber _transcriber;
    private readonly int _deviceNumber;

    public bool CanListen { get; }
    public bool CanSpeak => _synth != null;

    private VoiceChat(SpeechTranscriber transcriber, SpeechSynthesizer? synth, bool canListen, int deviceNumber)
    {
        _transcriber = transcriber;
        _synth = synth;
        CanListen = canListen;
        _deviceNumber = deviceNumber;
    }

    /// <summary>Prepara microfono e voce; stampa cosa non è disponibile. Null se non c'è né l'uno né l'altra.</summary>
    public static VoiceChat? Create(HarnessConfig config, ILlmClient llm)
    {
        bool canListen = false;
        int device = -1; // WAVE_MAPPER = il microfono predefinito di Windows
        try
        {
            if (WaveInEvent.DeviceCount > 0)
            {
                canListen = true;
                Note("Microfono: quello predefinito di Windows (Impostazioni > Sistema > Audio > Input).");
            }
            else Note("Nessun microfono trovato: rispondi scrivendo.");
        }
        catch (Exception ex)
        {
            Note($"Microfono non disponibile ({ex.Message}): rispondi scrivendo.");
        }

        SpeechSynthesizer? synth = null;
        try
        {
            string language = config.Settings.Language;
            var voice = new SpeechSynthesizer().GetInstalledVoices()
                .Where(v => v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName.Equals(language, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(v => v.VoiceInfo.Gender == VoiceGender.Female)
                .Select(v => v.VoiceInfo)
                .FirstOrDefault();
            if (voice != null)
            {
                synth = new SpeechSynthesizer();
                synth.SelectVoice(voice.Name);
                synth.SetOutputToDefaultAudioDevice();
                Note($"Voce del recruiter: {voice.Name}.");
            }
            else Note($"Nessuna voce di Windows per la lingua '{language}': le battute del recruiter saranno solo scritte " +
                      "(Impostazioni > Ora e lingua > Voce per aggiungerne una).");
        }
        catch (Exception ex)
        {
            synth?.Dispose();
            synth = null;
            Note($"Voce sintetica non disponibile ({ex.Message}): le battute saranno solo scritte.");
        }

        if (!canListen && synth == null) return null;
        return new VoiceChat(new SpeechTranscriber(config, llm), synth, canListen, device);
    }

    /// <summary>Legge la battuta senza bloccare: il candidato può interromperla premendo Invio.</summary>
    public void Say(string text)
    {
        if (_synth == null || string.IsNullOrWhiteSpace(text)) return;
        _synth.SpeakAsyncCancelAll();
        _synth.SpeakAsync(text);
    }

    public void StopSpeaking() => _synth?.SpeakAsyncCancelAll();

    /// <summary>Aspetta che la voce finisca di leggere (al massimo <paramref name="max"/>).</summary>
    public void WaitSpeaking(TimeSpan max)
    {
        if (_synth == null) return;
        var watch = Stopwatch.StartNew();
        while (_synth.State == SynthesizerState.Speaking && watch.Elapsed < max) Thread.Sleep(100);
    }

    /// <summary>
    /// Registra finché il candidato non preme Invio, poi trascrive con Gemini.
    /// Restituisce null (dopo aver spiegato il motivo) se non è stato sentito niente o la trascrizione non riesce.
    /// </summary>
    public async Task<string?> ListenAsync(Func<Func<Task<string>>, string, Task<string>> waiting)
    {
        StopSpeaking();
        byte[] pcm;
        TimeSpan duration;
        try
        {
            (pcm, duration) = Record();
        }
        catch (Exception ex)
        {
            Warn($"Registrazione non riuscita ({ex.Message}). Riprova oppure scrivi la risposta.");
            return null;
        }

        if (duration < MinRecording)
        {
            Warn("Registrazione troppo breve: premi Invio, parla, e premi di nuovo Invio quando hai finito.");
            return null;
        }
        if (Wav.PeakLevel(pcm) < SilencePeak)
        {
            Warn("Non ho sentito niente: controlla che il microfono sia acceso e non sia disattivato. Puoi anche scrivere la risposta.");
            return null;
        }

        string text;
        try
        {
            byte[] wav = Wav.FromPcm16(pcm, SampleRate);
            text = await waiting(() => _transcriber.TranscribeAsync(wav), "sto trascrivendo la tua risposta");
        }
        catch (HarnessException ex)
        {
            Warn(ex.Message + " Riprova a parlare oppure scrivi la risposta.");
            return null;
        }
        if (text.Length == 0)
        {
            Warn("Non ho capito la risposta. Riprova a parlare (più vicino al microfono) oppure scrivila.");
            return null;
        }
        return text;
    }

    /// <summary>Registrazione PCM 16 kHz mono fino a Invio, con tempo e livello del microfono a schermo.</summary>
    private (byte[] Pcm, TimeSpan Duration) Record()
    {
        var buffer = new MemoryStream();
        double level = 0;
        Exception? deviceError = null;
        using var stopped = new ManualResetEventSlim();
        using var waveIn = new WaveInEvent
        {
            DeviceNumber = _deviceNumber,
            WaveFormat = new WaveFormat(SampleRate, 16, 1),
            BufferMilliseconds = 100,
        };
        waveIn.DataAvailable += (_, e) =>
        {
            lock (buffer) buffer.Write(e.Buffer, 0, e.BytesRecorded);
            level = Wav.PeakLevel(e.Buffer, 0, e.BytesRecorded);
        };
        waveIn.RecordingStopped += (_, e) => { deviceError = e.Exception; stopped.Set(); };

        while (Console.KeyAvailable) Console.ReadKey(intercept: true);
        waveIn.StartRecording();
        var watch = Stopwatch.StartNew();
        bool limitReached = false;
        while (!stopped.IsSet)
        {
            int bars = (int)Math.Round(Math.Min(1.0, level * 3) * 10);
            string time = watch.Elapsed.ToString(@"m\:ss", CultureInfo.InvariantCulture);
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Write($"\r● Ti ascolto {time}  ");
            Console.ResetColor();
            Console.Write($"[{new string('|', bars)}{new string(' ', 10 - bars)}]  premi Invio quando hai finito ");
            if (Console.KeyAvailable && Console.ReadKey(intercept: true).Key == ConsoleKey.Enter) break;
            if (watch.Elapsed >= MaxRecording) { limitReached = true; break; }
            Thread.Sleep(100);
        }
        var duration = watch.Elapsed;
        waveIn.StopRecording();
        stopped.Wait(TimeSpan.FromSeconds(2));
        Console.Write("\r" + new string(' ', 78) + "\r");
        if (deviceError != null) throw deviceError;
        if (limitReached) Note($"Raggiunto il limite di {MaxRecording.TotalMinutes:0} minuti: la registrazione è stata chiusa.");
        lock (buffer) return (buffer.ToArray(), duration);
    }

    public void Dispose() => _synth?.Dispose();

    private static void Note(string text)
    {
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine(text);
        Console.ResetColor();
    }

    private static void Warn(string text)
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine(text);
        Console.ResetColor();
    }
}
