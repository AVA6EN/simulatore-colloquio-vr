using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using InterviewHarness.Config;
using InterviewHarness.Exchange;
using InterviewHarness.Llm;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>Ingresso GEN AI per Unity. Le schermate possono usare Controller dopo InitializeAsync.</summary>
public sealed class GenAiInterview : MonoBehaviour
{
    private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    private GeminiLlmClient client;
    private string cachedAssets;
    private Task initialization;

    public InterviewController Controller { get; private set; }
    public CancellationToken LifetimeToken => lifetime.Token;

    public Task InitializeAsync(string apiKey = null)
    {
        if (initialization == null || initialization.IsFaulted || initialization.IsCanceled)
            initialization = InitializeCoreAsync(apiKey);
        return initialization;
    }

    private async Task InitializeCoreAsync(string apiKey)
    {
        var cancellation = lifetime.Token;
        var gemini = new GeminiLlmClient(apiKey ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY"));
        try
        {
            string root = Path.Combine(Application.streamingAssetsPath, "harness");
            if (Application.platform == RuntimePlatform.Android)
            {
                cachedAssets = await UnityAssets.InstallAsync(Application.temporaryCachePath,
                    (path, ct) => ReadAssetAsync(root.TrimEnd('/') + "/" + path, ct), cancellation);
                root = cachedAssets;
            }
            cancellation.ThrowIfCancellationRequested();
            Controller = new InterviewController(HarnessConfig.Load(root), gemini,
                Path.Combine(Application.persistentDataPath, "interview-runs"));
            client = gemini;
        }
        catch
        {
            gemini.Dispose();
            CleanupCache();
            throw;
        }
    }

    private static async Task<byte[]> ReadAssetAsync(string uri, CancellationToken cancellation)
    {
        using var request = UnityWebRequest.Get(uri);
        var operation = request.SendWebRequest();
        while (!operation.isDone)
        {
            if (cancellation.IsCancellationRequested)
            {
                request.Abort();
                cancellation.ThrowIfCancellationRequested();
            }
            await Task.Yield();
        }
        cancellation.ThrowIfCancellationRequested();
        if (request.result != UnityWebRequest.Result.Success)
            throw new InterviewHarness.HarnessException("Impossibile leggere gli StreamingAssets della harness.");
        return request.downloadHandler.data;
    }

    private void CleanupCache()
    {
        string path = cachedAssets;
        cachedAssets = null;
        if (path == null || !Directory.Exists(path)) return;
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void OnDestroy()
    {
        lifetime.Cancel();
        client?.Dispose();
        CleanupCache();
        lifetime.Dispose();
    }
}
