using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InterviewHarness.Config;
using InterviewHarness.Llm;
using InterviewHarness.Session;

namespace InterviewHarness.Exchange
{
    /// <summary>Adatta il flusso della harness ai messaggi consumati da Unity.</summary>
    public sealed class InterviewController
    {
        private readonly HarnessConfig _config;
        private readonly ILlmClient _client;
        private readonly string _runsDirectory;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1);
        private InterviewSession? _session;
        private InterviewEnd? _end;
        private string _version = ExchangeVocabulary.Version;

        public TurnRecord? LastTurn { get; private set; }
        public string? RunPath { get; private set; }
        public string? StorageError { get; private set; }
        public (string Id, string Label)[] Positions => _config.LoadPositions().Select(position => (position.Id, position.Title)).ToArray();
        public (string Id, string Label)[] Recruiters => _config.Recruiters.Personas.Select(persona => (persona.Id, persona.Name)).ToArray();
        public (string Id, string Label)[] Difficulties => _config.Recruiters.DifficultyLevels.Select(level => (level.Id, level.Name)).ToArray();

        public InterviewController(HarnessConfig config, ILlmClient client, string runsDirectory)
        {
            _config = config;
            _client = client;
            _runsDirectory = runsDirectory;
        }

        public async Task<RecruiterTurn> StartAsync(SessionStart message, CancellationToken ct = default)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            string version = message.Version;
            if (message.Type != "session_start" ||
                (version != ExchangeVocabulary.Version && version != ExchangeVocabulary.LegacyVersion))
                throw new HarnessException("Messaggio session_start o versione del contratto non validi.");

            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_session != null && _end == null)
                    throw new HarnessException("Il colloquio corrente deve essere terminato o azzerato.");
                var session = new InterviewSession(_config, _client, SessionSetup.FromMessage(_config, message));
                var turn = await session.StartAsync(ct).ConfigureAwait(false);
                _session = session;
                _end = null;
                _version = version;
                RunPath = Path.Combine(_runsDirectory, Guid.NewGuid().ToString("N") + ".json");
                return CompleteTurn(turn);
            }
            finally { _gate.Release(); }
        }

        public async Task<RecruiterTurn> RespondAsync(CandidateTurn message, CancellationToken ct = default)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (message.Type != "candidate_turn" || message.Version != _version)
                    throw new HarnessException("Il messaggio candidate_turn deve usare la versione della sessione.");
                var turn = await RequireSession().RespondAsync(message, ct).ConfigureAwait(false);
                return CompleteTurn(turn);
            }
            finally { _gate.Release(); }
        }

        public async Task<InterviewEnd> EndAsync(CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var session = RequireSession();
                if (!session.IsFinished)
                    throw new HarnessException("Attendi la battuta conclusiva prima di richiedere il feedback.");
                if (_end == null)
                {
                    _end = await session.EndAsync(ct).ConfigureAwait(false);
                    _end.Version = _version;
                }
                SaveRun();
                return _end;
            }
            finally { _gate.Release(); }
        }

        public async Task ResetAsync(CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                _session = null;
                _end = null;
                LastTurn = null;
                RunPath = null;
                StorageError = null;
            }
            finally { _gate.Release(); }
        }

        private InterviewSession RequireSession() => _session ??
            throw new HarnessException("Avvia il colloquio prima di continuare.");

        private RecruiterTurn CompleteTurn(RecruiterTurn turn)
        {
            turn.Version = _version;
            var turns = RequireSession().Turns;
            LastTurn = turns[turns.Count - 1];
            SaveRun();
            return turn;
        }

        private void SaveRun()
        {
            var session = RequireSession();
            string path = RunPath!;
            string temporaryPath = path + ".tmp";
            try
            {
                Directory.CreateDirectory(_runsDirectory);
                var report = new { version = _version, transcript = session.Transcript, turns = session.Turns, feedback = _end?.Feedback };
                File.WriteAllText(temporaryPath, ExchangeSerializer.ToJson(report, indented: true));
                if (File.Exists(path)) File.Replace(temporaryPath, path, null);
                else File.Move(temporaryPath, path);
                StorageError = null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                StorageError = "Impossibile salvare la trascrizione o il feedback sul dispositivo.";
            }
        }
    }
}
