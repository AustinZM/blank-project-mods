using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace BPModManager
{
    public class ModRelease
    {
        public string Tag;
        public string Title;
        public string Notes;
        public string AssetName;
        public string DownloadUrl;
        public long Size;
        public string IndexUrl;        // the release's .index.json, for small updates (null on releases before 0.3.2)

        public Version ModVersion => System.Version.TryParse((Tag ?? "").TrimStart('v', 'V'), out Version v) ? v : null;

        // The game version the mod is made for, from the asset name make_mod.py gives it
        // ("...-game-1.0.31.bpmod"), so a mismatch is caught before the download. Null if the name
        // doesn't say; the package's own manifest is still checked at install.
        public string GameVersion
        {
            get
            {
                var m = System.Text.RegularExpressions.Regex.Match(AssetName ?? "", @"-game-(\d+(?:\.\d+)+)\.bpmod$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                return m.Success ? m.Groups[1].Value : null;
            }
        }
    }

    // Mods are published as GitHub releases of this repository, one .bpmod (zip) asset each.
    public static class ModSource
    {
        public const string Repository = "AustinZM/blank-project-mods";
        internal static readonly HttpClient Http;

        static ModSource()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("BlankProjectModManager/1.0");
        }

        public static async Task<ModRelease> Latest(CancellationToken ct)
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(20));
                var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", cts.Token);
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                var release = Json.Parse<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());
                var asset = (release.TryGetValue("assets", out object a) ? a as System.Collections.IEnumerable : null)?
                    .OfType<Dictionary<string, object>>()
                    .FirstOrDefault(x => (x["name"] as string ?? "").EndsWith(".bpmod", StringComparison.OrdinalIgnoreCase));
                if (asset == null) return null;
                var index = (release["assets"] as System.Collections.IEnumerable)
                    .OfType<Dictionary<string, object>>()
                    .FirstOrDefault(x => (x["name"] as string ?? "").EndsWith(".index.json", StringComparison.OrdinalIgnoreCase));
                return new ModRelease
                {
                    Tag = release["tag_name"] as string,
                    Title = release["name"] as string,
                    Notes = release.TryGetValue("body", out object b) ? b as string : null,
                    AssetName = asset["name"] as string,
                    DownloadUrl = asset["browser_download_url"] as string,
                    Size = Convert.ToInt64(asset["size"]),
                    IndexUrl = index?["browser_download_url"] as string,
                };
            }
        }

        // One file, synchronously (the installer runs on a worker thread).
        public static void DownloadTo(string url, string path)
        {
            using (var response = Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
            {
                response.EnsureSuccessStatusCode();
                using (var input = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                    input.CopyTo(output, 1 << 20);
            }
        }

        // Into the download cache, reusing a complete copy from before.
        public static async Task<string> Download(ModRelease release, Action<double> progress, CancellationToken ct)
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Blank Project Mod Manager", "Downloads");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, release.AssetName);
            if (File.Exists(path) && new FileInfo(path).Length == release.Size) return path;

            string partial = path + ".part";
            using (var response = await Http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? release.Size;
                using (var input = await response.Content.ReadAsStreamAsync())
                using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    var buffer = new byte[1 << 20];
                    long done = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
                    {
                        await output.WriteAsync(buffer, 0, read, ct);
                        done += read;
                        progress((double)done / Math.Max(1, total));
                    }
                }
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(partial, path);
            return path;
        }
    }
}
