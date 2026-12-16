using System.ComponentModel;
using System.Diagnostics;

namespace InterviewHarness.Web.Services;

/// <summary>Cosa lanciare: eseguibile, argomenti (uno per elemento, mai concatenati), cartella e variabili d'ambiente in più.</summary>
public sealed record UnityLaunch(
    string ExePath,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment);

/// <summary>Il processo Unity avviato: la dashboard chiede solo se è ancora aperto.</summary>
public interface IRunningUnity
{
    bool HasExited { get; }
}

/// <summary>Avvio dell'applicazione Unity: vero (processo), finto in --demo, sostituibile nei test.</summary>
public interface IUnityLauncher
{
    /// <summary>True = lancia davvero un eseguibile (serve unity_exe valido).</summary>
    bool RequiresExecutable { get; }

    /// <exception cref="UnityLaunchException">Il processo non è partito (messaggio in italiano).</exception>
    IRunningUnity Start(UnityLaunch launch);
}

public sealed class UnityLaunchException : Exception
{
    public UnityLaunchException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Lancio vero: niente shell, argomenti con ArgumentList. Unity resta aperto anche se si chiude la dashboard.</summary>
public sealed class ProcessUnityLauncher : IUnityLauncher
{
    public bool RequiresExecutable => true;

    public IRunningUnity Start(UnityLaunch launch)
    {
        var info = new ProcessStartInfo(launch.ExePath)
        {
            UseShellExecute = false,
            WorkingDirectory = launch.WorkingDirectory,
        };
        foreach (string argument in launch.Arguments) info.ArgumentList.Add(argument);
        foreach (var (name, value) in launch.Environment) info.Environment[name] = value;
        try
        {
            var process = Process.Start(info) ?? throw new UnityLaunchException("Il sistema non ha avviato l'applicazione Unity.");
            return new RunningProcess(process);
        }
        catch (Win32Exception ex)
        {
            string reason = ex.NativeErrorCode switch
            {
                2 or 3 => "l'eseguibile non esiste più nel percorso indicato",
                5 => "accesso negato all'eseguibile",
                193 or 216 => "il file non è un programma Windows valido",
                _ => "il sistema ha rifiutato l'avvio",
            };
            throw new UnityLaunchException($"Non riesco ad avviare l'applicazione Unity: {reason}.", ex);
        }
    }

    private sealed class RunningProcess : IRunningUnity
    {
        private readonly Process _process;
        public RunningProcess(Process process) { _process = process; }

        public bool HasExited
        {
            get
            {
                try { return _process.HasExited; }
                catch (InvalidOperationException) { return true; }
            }
        }
    }
}

/// <summary>--demo: non lancia nulla. "Avviato" subito, "terminato" dopo qualche secondo. Nessuna finestra, nessun suono.</summary>
public sealed class DemoUnityLauncher : IUnityLauncher
{
    private readonly TimeSpan _duration;
    public DemoUnityLauncher(TimeSpan duration) { _duration = duration; }

    public bool RequiresExecutable => false;

    public IRunningUnity Start(UnityLaunch launch) => new Simulated(DateTime.UtcNow + _duration);

    private sealed class Simulated : IRunningUnity
    {
        private readonly DateTime _end;
        public Simulated(DateTime end) { _end = end; }
        public bool HasExited => DateTime.UtcNow >= _end;
    }
}
