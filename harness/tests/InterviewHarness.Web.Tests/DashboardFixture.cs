using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using InterviewHarness.Config;
using InterviewHarness.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace InterviewHarness.Web.Tests;

/// <summary>
/// Dashboard in memoria su una COPIA temporanea della harness (config, prompt, dati, casi di eval):
/// settings.local.yaml e runs/ dei test non toccano il repository. Nessuna chiamata reale a Gemini.
/// </summary>
public sealed class Dashboard : IDisposable
{
    public const string SecretKey = "CHIAVE-SEGRETA-DI-TEST-9f3a";

    private readonly WebApplicationFactory<Program> _factory;

    public string Root { get; }
    public HttpClient Http { get; }

    public Dashboard(bool demo = true, bool withKey = false, HttpMessageHandler? llm = null, HttpMessageHandler? tts = null,
                     string? localSettings = null, bool tools = true, IUnityLauncher? launcher = null,
                     TimeSpan? demoUnityDuration = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "harness-dashboard-test-" + Guid.NewGuid().ToString("N"));
        string source = HarnessConfig.FindHarnessRoot(AppContext.BaseDirectory);
        foreach (string folder in new[] { "config", "prompts", "data", "evals" })
            CopyDirectory(Path.Combine(source, folder), Path.Combine(Root, folder));
        File.Delete(Path.Combine(Root, "config", "settings.local.yaml")); // mai le impostazioni locali di chi esegue i test
        if (localSettings != null) File.WriteAllText(Path.Combine(Root, "config", "settings.local.yaml"), localSettings);

        var options = new HarnessHostOptions
        {
            RootDir = Root,
            Demo = demo,
            ReadKeyFromEnvironment = false,
            ApiKeyOverride = withKey ? SecretKey : null,
            LlmHandler = llm,
            TtsHandler = tts,
            Tools = tools,
            ReadUnityExeFromEnvironment = false,
            DemoUnityDuration = demoUnityDuration ?? TimeSpan.FromSeconds(8),
        };
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(options);
                if (launcher != null) services.AddSingleton(launcher);
            }));
        Http = _factory.CreateClient();
    }

    public string RunsDir => Path.Combine(Root, "runs");

    public async Task<JsonElement> Get(string path) => await Read(await Http.GetAsync(path));

    public async Task<JsonElement> Post(string path, object? body = null) =>
        await Read(await Http.PostAsJsonAsync(path, body ?? new { }));

    public static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"{(int)response.StatusCode}: {text}", null, response.StatusCode);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Risposta della voce che passa alla riserva: 200 con JSON, non audio.</summary>
    public static async Task<JsonElement> ReadFallback(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Stato ed errore di una chiamata che deve fallire.</summary>
    public static async Task<(HttpStatusCode Status, string Error)> Failure(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.False(response.IsSuccessStatusCode, text);
        return (response.StatusCode, JsonDocument.Parse(text).RootElement.GetProperty("errore").GetString() ?? "");
    }

    private static void CopyDirectory(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (string dir in Directory.GetDirectories(from)) CopyDirectory(dir, Path.Combine(to, Path.GetFileName(dir)));
    }

    public void Dispose()
    {
        Http.Dispose();
        _factory.Dispose();
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
    }
}

/// <summary>Server HTTP finto: risponde con la funzione data e registra gli URL chiamati.</summary>
public sealed class FakeHttp : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
    public List<string> Urls { get; } = new();

    public FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> respond) { _respond = respond; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Urls) Urls.Add(request.RequestUri!.ToString());
        return Task.FromResult(_respond(request));
    }

    public static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
