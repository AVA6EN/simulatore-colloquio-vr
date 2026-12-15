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
/// - text to speech: legge le battute del recruiter con una voce di Gemini (GeminiTextToSpeech);
///   se Gemini non risponde passa, per il resto della sessione, alla voce di Windows e poi al solo testo.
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

    private readonly SpeechSynthesizer? _synth;   // voce di riserva (Windows)
    private readonly string? _synthName;
    private readonly ITextToSpeech? _tts;         // voce principale (Gemini)
    private readonly TextToSpeechFallback _voice;
    private readonly SpeechTranscriber _transcriber;
    private readonly int _deviceNumber;

    private readonly object _gate = new();
    private CancellationTokenSource? _speakCts;
    private Task _speaking = Task.CompletedTask;

    public bool CanListen { get; }
    public bool CanSpeak => _voice.Available || _synth != null;

    private VoiceChat(SpeechTranscriber transcriber, ITextToSpeech? tts, SpeechSynthesizer? synth, string? synthName,
                      bool canListen, int deviceNumber)
    {
        _transcriber = transcriber;
        _tts = tts;
        _synth = synth;
        _synthName = synthName;
        _voice = new TextToSpeechFallback(tts, reason => Note("\n" + (synth != null
            ? $"Voce Gemini non disponibile ({reason}): uso la voce di Windows ({synthName}) per il resto della sessione."
            : $"Voce Gemini non disponibile ({reason}): le battute del recruiter saranno solo scritte.")));
        CanListen = canListen;
        _deviceNumber = deviceNumber;
    }

    /// <summary>
    /// Prepara microfono e voce; stampa cosa non è disponibile. Null se non c'è né l'uno né l'altra.
    /// <paramref name="tts"/> è la voce Gemini (null = solo voce di Windows); VoiceChat ne diventa proprietario.
    /// </summary>
    public static VoiceChat? Create(HarnessConfig config, ILlmClient llm, ITextToSpeech? tts)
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
        string? synthName = null;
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
                synthName = voice.Name;
            }
        }
        catch (Exception ex)
        {
            synth?.Dispose();
            synth = null;
            Note($"Voce di Windows non disponibile ({ex.Message}).");
        }

        if (tts is GeminiTextToSpeech gemini)
        {
            int others = gemini.Models.Count - 1;
            Note($"Voce del recruiter: Gemini {gemini.Voice} ({gemini.Model}" +
                 (others > 0 ? $", poi altri {others} modelli a rotazione)" : ")") +
                 (synthName != null ? $", riserva: {synthName}." : ", senza voce di Windows di riserva."));
            gemini.ModelChanged += (model, reason) => Note($"\nVoce Gemini: uso {model} ({reason}).");
        }
        else if (synthName != null)
            Note($"Voce del recruiter: {synthName} (Windows).");
        else
            Note($"Nessuna voce per la lingua '{config.Settings.Language}': le battute del recruiter saranno solo scritte " +
                 "(Impostazioni > Ora e lingua > Voce per aggiungerne una di Windows).");

        if (!canListen && synth == null && tts == null) return null;
        return new VoiceChat(new SpeechTranscriber(config, llm), tts, synth, synthName, canListen, device);
    }

    /// <summary>
    /// Legge la battuta senza bloccare: l'audio si scarica mentre il testo è già a schermo
    /// e il candidato può interrompere la voce premendo Invio.
    /// </summary>
    public void Say(string text)
    {
        if (!CanSpeak || string.IsNullOrWhiteSpace(text)) return;
        StopSpeaking();
        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            _speakCts = cts;
            _speaking = Task.Run(() => SpeakAsync(text, cts.Token));
        }
    }

    /// <summary>Interrompe la voce (anche se l'audio è ancora in arrivo).</summary>
    public void StopSpeaking()
    {
        CancellationTokenSource? cts;
        Task speaking;
        lock (_gate)
        {
            cts = _speakCts;
            _speakCts = null;
            speaking = _speaking;
        }
        if (cts == null) return;
        cts.Cancel();
        // Si aspetta che il dispositivo audio sia rilasciato prima di registrare o leggere un'altra battuta.
        try { speaking.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
    }

    /// <summary>Aspetta che la voce finisca di leggere, compreso lo scaricamento dell'audio (al massimo <paramref name="max"/>).</summary>
    public void WaitSpeaking(TimeSpan max)
    {
        Task speaking;
        lock (_gate) speaking = _speaking;
        try { speaking.Wait(max); } catch (AggregateException) { }
    }

    /// <summary>Gemini, poi la voce di Windows, poi niente (il testo è già a schermo).</summary>
    private async Task SpeakAsync(string text, CancellationToken ct)
    {
        try
        {
            byte[]? wav = await _voice.TrySynthesizeAsync(text, ct);
            if (wav != null)
            {
                try
                {
                    await PlayAsync(wav, ct);
                    return;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    _voice.Fail($"riproduzione dell'audio non riuscita: {ex.Message}");
                }
            }
            if (_synth != null && !ct.IsCancellationRequested) await SpeakWindowsAsync(text, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Interrotta dal candidato (Invio) o da una nuova battuta.
        }
        catch (Exception ex)
        {
            Warn($"\nLa voce del recruiter non è riuscita a leggere la battuta ({ex.Message}): resta il testo a schermo.");
        }
    }

    /// <summary>Suona il WAV dalla memoria con NAudio; l'annullamento ferma subito la riproduzione.</summary>
    private static async Task PlayAsync(byte[] wav, CancellationToken ct)
    {
        var (pcm, rate, channels) = Wav.ReadPcm16(wav);
        using var stream = new RawSourceWaveStream(new MemoryStream(pcm), new WaveFormat(rate, 16, channels));
        using var player = new WaveOutEvent();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PlaybackStopped += (_, e) =>
        {
            if (e.Exception != null) done.TrySetException(e.Exception);
            else done.TrySetResult();
        };
        player.Init(stream);
        ct.ThrowIfCancellationRequested();
        using (ct.Register(() => player.Stop()))
        {
            player.Play();
            await done.Task;
        }
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Voce di Windows di riserva. Si aspetta l'evento SpeakCompleted e non lo stato del sintetizzatore:
    /// subito dopo SpeakAsync lo stato può essere ancora "Ready", e chi aspettava (prova-voce) usciva
    /// e chiudeva il sintetizzatore prima che la frase venisse letta.
    /// </summary>
    private async Task SpeakWindowsAsync(string text, CancellationToken ct)
    {
        var synth = _synth!;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Prompt? prompt = null;
        void Completed(object? sender, SpeakCompletedEventArgs e)
        {
            if (ReferenceEquals(e.Prompt, prompt)) done.TrySetResult();
        }
        synth.SpeakAsyncCancelAll();
        synth.SpeakCompleted += Completed;
        try
        {
            var current = prompt = synth.SpeakAsync(text);
            if (current.IsCompleted) done.TrySetResult();
            using (ct.Register(() => synth.SpeakAsyncCancel(current)))
                await done.Task;
        }
        finally
        {
            synth.SpeakCompleted -= Completed;
        }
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

    public void Dispose()
    {
        StopSpeaking();
        _synth?.Dispose();
        (_tts as IDisposable)?.Dispose();
    }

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
