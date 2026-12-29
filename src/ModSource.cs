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
        public string IndexUrl;        // the release's index, for small updates (null on releases before 0.3.2)
        public bool Beta;              // "(Beta)" in the title, or GitHub's pre-release mark (managers up to 1.4 leave those out)
        public bool Small;             // only the new parts are in it (.bpdata); the rest is in earlier releases

        public Version ModVersion => VersionFromTag(Tag);

        public static Version VersionFromTag(string tag) => System.Version.TryParse((tag ?? "").TrimStart('v', 'V'), out Version v) ? v : null;

        // The game version the mod is made for, from the asset name make_mod.py gives it
        // ("...-game-1.0.31.bpmod" or ".bpdata"), so a mismatch is caught before the download. Null if the name
        // doesn't say; the package's own manifest is still checked at install.
        public string GameVersion => GameVersionFrom(AssetName);

        public static string GameVersionFrom(string fileName)
        {
            var m = System.Text.RegularExpressions.Regex.Match(fileName ?? "", @"-game-(\d+(?:\.\d+)+)\.(?:bpmod|bpdata|parts\.json|index\.json)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }
    }

    // Mods are published as GitHub releases of this repository: a full one has a .bpmod (zip) and its
    // .index.json, a small one a .bpdata (only what earlier releases don't have) and its .parts.json.
    public static class ModSource
    {
        public const string Repository = "AustinZM/blank-project-mods";
        internal static readonly HttpClient Http;

        // Where the launcher asks for the live game version when Play is clicked.
        private const string LivePatchUrl = "https://game.blankproject.dev/public/patch/recent?application=game";

        // The live game version, set by CheckLive. Null until the server has answered.
        public static string Live { get; private set; }

        // The mod manager attached to the newest release that isn't marked as a pre-release, set by Recent. Null if it has none.
        public static ManagerRelease Manager { get; private set; }

        static ModSource()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("BlankProjectModManager/1.0");
        }

        // Asks the game's server for the live version. What it said before is kept if it can't be reached.
        public static async Task CheckLive(CancellationToken ct)
        {
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(10));
                    var response = await Http.GetAsync(LivePatchUrl, cts.Token);
                    response.EnsureSuccessStatusCode();
                    var patch = Json.Parse<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());
                    if (patch.TryGetValue("Version", out object v) && System.Version.TryParse(v as string, out _)) Live = (string)v;
                }
            }
            catch { }
        }

        // Every release with a mod for the live game in it, newest first.
        public static async Task<List<ModRelease>> Recent(CancellationToken ct)
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(20));
                Task live = CheckLive(ct);
                var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases?per_page=100", cts.Token);
                if (response.StatusCode == HttpStatusCode.NotFound) return new List<ModRelease>();
                response.EnsureSuccessStatusCode();
                string json = await response.Content.ReadAsStringAsync();
                await live;
                return Read(json, Live);
            }
        }

        // GitHub lists releases by the date of the commit they point at, which several share: sorted by version here.
        // The server turns a mod for any other game version away, so only those for the live one are kept.
        // Without a live version, the newest one there is a mod for counts as it.
        public static List<ModRelease> Read(string json, string live)
        {
            var releases = Json.Parse<List<Dictionary<string, object>>>(json)
                .Where(r => !Flag(r, "draft") && ModRelease.VersionFromTag(r["tag_name"] as string) != null)
                .OrderByDescending(r => ModRelease.VersionFromTag(r["tag_name"] as string)).ToList();
            Manager = releases.OrderBy(r => Flag(r, "prerelease")).Take(1).SelectMany(Assets)
                .Select(x => new ManagerRelease
                {
                    Version = ManagerRelease.VersionFromName(x["name"] as string),
                    DownloadUrl = x["browser_download_url"] as string,
                    Sha256 = x.TryGetValue("digest", out object d) && d is string digest && digest.StartsWith("sha256:") ? digest.Substring(7) : null,
                })
                .Where(x => x.Version != null).OrderByDescending(x => x.Version).FirstOrDefault();
            var mods = releases.Select(ReadRelease).Where(r => r != null).ToList();
            if (live == null) live = mods.Where(r => r.GameVersion != null).OrderByDescending(r => new Version(r.GameVersion)).FirstOrDefault()?.GameVersion;
            return mods.Where(r => r.GameVersion == live).ToList();
        }

        public static List<ModRelease> Listed(List<ModRelease> all, bool betas) => all.Where(r => betas || !r.Beta).ToList();

        // Stable versions and betas each have a latest one.
        public static bool IsLatest(List<ModRelease> listed, ModRelease release) => listed.First(r => r.Beta == release.Beta) == release;

        // The one to offer first: a beta only to players who have a beta, or while there is no stable version.
        public static ModRelease Suggested(List<ModRelease> listed, Version installed) =>
            (listed.Any(r => r.Beta && r.ModVersion.Equals(installed)) ? null : listed.FirstOrDefault(r => !r.Beta)) ?? listed.FirstOrDefault();

        private static bool Flag(Dictionary<string, object> release, string name) => release.TryGetValue(name, out object value) && value is bool set && set;

        private static List<Dictionary<string, object>> Assets(Dictionary<string, object> release) =>
            ((release.TryGetValue("assets", out object a) ? a as System.Collections.IEnumerable : null) ?? new object[0])
                .OfType<Dictionary<string, object>>().ToList();

        // Null if there is no mod in it.
        private static ModRelease ReadRelease(Dictionary<string, object> release)
        {
            var assets = Assets(release);
            Dictionary<string, object> Asset(string ending) =>
                assets.FirstOrDefault(x => (x["name"] as string ?? "").EndsWith(ending, StringComparison.OrdinalIgnoreCase));
            var asset = Asset(".bpdata");
            var index = Asset(".parts.json");
            bool small = asset != null && index != null;
            if (!small)
            {
                asset = Asset(".bpmod");
                index = Asset(".index.json");
            }
            if (asset == null) return null;
            return new ModRelease
            {
                Tag = release["tag_name"] as string,
                Title = release["name"] as string,
                Notes = release.TryGetValue("body", out object b) ? b as string : null,
                AssetName = asset["name"] as string,
                DownloadUrl = asset["browser_download_url"] as string,
                Size = Convert.ToInt64(asset["size"]),
                IndexUrl = index?["browser_download_url"] as string,
                Beta = Flag(release, "prerelease") || (release["name"] as string ?? "").IndexOf("(beta)", StringComparison.OrdinalIgnoreCase) >= 0,
                Small = small,
            };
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

        public static string CacheFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Blank Project Mod Manager", "Downloads");

        // The complete copy of a published file from an earlier download, or null.
        public static string Cached(string name, long size)
        {
            string path = Path.Combine(CacheFolder, Path.GetFileName(name));
            return File.Exists(path) && new FileInfo(path).Length == size ? path : null;
        }

        // Into the download cache, reusing a complete copy from before.
        public static async Task<string> Download(string name, string url, long size, Action<double> progress, CancellationToken ct)
        {
            string cached = Cached(name, size);
            if (cached != null) return cached;
            Directory.CreateDirectory(CacheFolder);
            string path = Path.Combine(CacheFolder, Path.GetFileName(name));

            string partial = path + ".part";
            using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? size;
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
            if (new FileInfo(partial).Length != size) throw new ModException("The download of " + name + " ended early. Try again.");
            if (File.Exists(path)) File.Delete(path);
            File.Move(partial, path);
            return path;
        }
    }
}
