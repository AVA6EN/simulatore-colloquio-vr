using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace InterviewHarness.Exchange
{
    public static class UnityAssets
    {
        private static readonly Regex AssetPath = new Regex(
            @"\A(?:config|prompts|data)/[a-zA-Z0-9_/-]+\.(?:yaml|md)\z",
            RegexOptions.CultureInvariant);

        /// <summary>Copia gli StreamingAssets in una cartella leggibile anche quando sono inclusi nell'APK.</summary>
        public static async Task<string> InstallAsync(string cacheDirectory,
            Func<string, CancellationToken, Task<byte[]>> readAsset, CancellationToken ct = default)
        {
            byte[] manifest = await readAsset("assets.txt", ct);
            string destination = Path.Combine(cacheDirectory, "interview-harness-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach (string line in Encoding.UTF8.GetString(manifest).TrimStart('\uFEFF')
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!AssetPath.IsMatch(line) || line.Contains("//"))
                        throw new HarnessException("Percorso non valido nel manifesto della harness Unity.");
                    string target = Path.Combine(destination, line);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllBytes(target, await readAsset(line, ct));
                }
                ct.ThrowIfCancellationRequested();
                return destination;
            }
            catch
            {
                if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
                throw;
            }
        }
    }
}
