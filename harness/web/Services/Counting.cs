using System.Collections.Concurrent;
using System.Net;
using InterviewHarness.Llm;

namespace InterviewHarness.Web.Services;

/// <summary>Richieste Gemini fatte dalla dashboard in questa esecuzione, per tipo e per modello della voce.</summary>
public sealed class RequestCounters
{
    private readonly ConcurrentDictionary<string, int> _byKind = new();
    private readonly ConcurrentDictionary<string, int> _byTtsModel = new();
    private int _rateLimited;

    public DateTime StartedAt { get; } = DateTime.Now;

    public void Add(string kind) => _byKind.AddOrUpdate(kind, 1, (_, n) => n + 1);
    public void AddTts(string model) => _byTtsModel.AddOrUpdate(model, 1, (_, n) => n + 1);
    public void AddRateLimited() => Interlocked.Increment(ref _rateLimited);

    public int Get(string kind) => _byKind.TryGetValue(kind, out int n) ? n : 0;
    public int GetTts(string model) => _byTtsModel.TryGetValue(model, out int n) ? n : 0;

    public object Snapshot() => new
    {
        modello = Get(Kinds.Model),
        trascrizione = Get(Kinds.Transcription),
        voce = Get(Kinds.Voice),
        totale = _byKind.Values.Sum(),
        limitiRaggiunti = Volatile.Read(ref _rateLimited),
        avvio = StartedAt,
    };

    public static class Kinds
    {
        public const string Model = "modello";
        public const string Transcription = "trascrizione";
        public const string Voice = "voce";

        public static string FromPurpose(string? purpose) =>
            purpose == "transcription" ? Transcription : Model;
    }
}

/// <summary>Annota lo scopo della chiamata (per il contatore HTTP) e, in demo, conta le chiamate simulate.</summary>
public sealed class CountingLlmClient : ILlmClient, IDisposable
{
    internal static readonly AsyncLocal<string?> CurrentPurpose = new();

    private readonly ILlmClient _inner;
    private readonly RequestCounters _counters;
    private readonly bool _countCalls;

    public CountingLlmClient(ILlmClient inner, RequestCounters counters, bool countCalls)
    {
        _inner = inner;
        _counters = counters;
        _countCalls = countCalls;
    }

    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        string? previous = CurrentPurpose.Value;
        CurrentPurpose.Value = request.Purpose;
        try
        {
            if (_countCalls) _counters.Add(RequestCounters.Kinds.FromPurpose(request.Purpose));
            return await _inner.CompleteAsync(request, cancellationToken);
        }
        finally
        {
            CurrentPurpose.Value = previous;
        }
    }

    public void Dispose() => (_inner as IDisposable)?.Dispose();
}

/// <summary>Conta ogni richiesta HTTP verso Gemini (tentativi compresi). Non registra mai intestazioni o corpi.</summary>
public sealed class CountingHandler : DelegatingHandler
{
    private readonly RequestCounters _counters;
    private readonly string? _kind;

    public CountingHandler(HttpMessageHandler inner, RequestCounters counters, string? kind) : base(inner)
    {
        _counters = counters;
        _kind = kind;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string kind = _kind ?? RequestCounters.Kinds.FromPurpose(CountingLlmClient.CurrentPurpose.Value);
        _counters.Add(kind);
        if (kind == RequestCounters.Kinds.Voice) _counters.AddTts(ModelOf(request.RequestUri));
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode == (HttpStatusCode)429) _counters.AddRateLimited();
        return response;
    }

    /// <summary>".../models/gemini-3.8-flash-tts:generateContent" → "gemini-3.8-flash-tts".</summary>
    public static string ModelOf(Uri? uri)
    {
        string last = uri?.AbsolutePath.Split('/').LastOrDefault() ?? "";
        int colon = last.IndexOf(':');
        return Uri.UnescapeDataString(colon >= 0 ? last[..colon] : last);
    }
}
