using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace BPModManager
{
    // Content-defined chunking, cut exactly as tools/cdc.py cuts (keep the two the same): a chunk ends
    // after a byte where the sum of Gear[] over the last 48 bytes has its low 16 bits zero, once it is
    // at least 16 KB long, and at 256 KB regardless. Edges follow the content, so a change early in a
    // file leaves the later chunks as they were.
    public static class Chunker
    {
        private const int Window = 48;
        private const uint Mask = (1u << 16) - 1;
        private const int MinSize = 16 * 1024;
        private const int MaxSize = 256 * 1024;

        private static readonly uint[] Gear = MakeGear();

        private static uint[] MakeGear()
        {
            var gear = new uint[256];
            using (var sha = SHA256.Create())
            {
                byte[] prefix = System.Text.Encoding.ASCII.GetBytes("bpmod-cdc");
                for (int i = 0; i < 256; i++)
                {
                    byte[] input = prefix.Concat(new[] { (byte)i }).ToArray();
                    gear[i] = BitConverter.ToUInt32(sha.ComputeHash(input), 0);
                }
            }
            return gear;
        }

        // (offset, size) of every chunk of data.
        public static List<KeyValuePair<int, int>> Cut(byte[] data)
        {
            var result = new List<KeyValuePair<int, int>>();
            uint sum = 0;
            int start = 0;
            for (int i = 0; i < data.Length; i++)
            {
                sum += Gear[data[i]];
                if (i >= Window) sum -= Gear[data[i - Window]];
                int end = i + 1, length = end - start;
                if ((length >= MinSize && (sum & Mask) == 0) || length == MaxSize || end == data.Length)
                {
                    result.Add(new KeyValuePair<int, int>(start, length));
                    start = end;
                }
            }
            return result;
        }

        // The chunk name used in manifests: the first 16 bytes of its SHA-256, hex.
        public static string Name(SHA256 sha, byte[] data, int offset, int size) =>
            string.Concat(sha.ComputeHash(data, offset, size).Take(16).Select(b => b.ToString("x2")));

        public static List<KeyValuePair<string, int>> Parse(string chunks) =>
            (chunks ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(c => { int at = c.IndexOf(':'); return new KeyValuePair<string, int>(c.Substring(0, at), int.Parse(c.Substring(at + 1))); })
                .ToList();
    }

    // Builds a release's files from what is already here plus what is published: chunks of installed
    // files, byte ranges of the releases it names (their files are stored uncompressed), or a complete
    // copy of one in the download cache. Everything is built and checked in a staging folder first.
    public static class ModUpdater
    {
        private const int NewestFormat = 2;

        // A stretch of a file: from a local file, or from Sources[Source] when Local is null.
        private class Piece { public string Local; public int Source; public long Offset; public long Size; }

        private class Plan { public ModFile File; public List<Piece> Pieces; }

        // A release's file list, with Sources and every file's Parts filled in for both kinds of release.
        private static ModManifest ReadIndex(ModRelease release, Action<string, double> progress)
        {
            progress("Reading the mod's file list...", 0);
            string text;
            using (var response = ModSource.Http.GetAsync(release.IndexUrl).GetAwaiter().GetResult())
            {
                response.EnsureSuccessStatusCode();
                text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
            ModManifest manifest = Json.Parse<ModManifest>(text);
            ModCache.KeepIndex(release.IndexUrl, text);
            if (manifest.Format > NewestFormat)
                throw new ModException("This mod needs a newer Blank Project Mod Manager. Get the latest one from github.com/" + ModSource.Repository + "/releases.");
            if (manifest.Sources == null || manifest.Sources.Count == 0)
            {
                manifest.Sources = new List<ModSourceFile> { new ModSourceFile { Name = release.AssetName } };
                foreach (ModFile file in manifest.Files) file.Parts = $"0:{file.DataOffset}:{file.Size}";
            }
            foreach (ModSourceFile source in manifest.Sources.Where(x => string.IsNullOrEmpty(x.Url)))
            {
                source.Url = release.DownloadUrl;
                source.Size = release.Size;
            }
            return manifest;
        }

        // A fresh install of a small release.
        public static void Install(GameInstall game, ModRelease release, Action<string, double> progress)
        {
            if (game.ModInstalled) throw new ModException("A mod is already installed. Restore the original game first.");
            if (game.GameRunning()) throw new ModException("Close Blank Project first.");
            ModManifest manifest = ReadIndex(release, progress);
            string staging = Path.Combine(game.LauncherFolder, "Mod Download");   // same drive, so files are moved in
            try
            {
                ModInstaller.Install(game, manifest,
                    () => Build(manifest, manifest.Files.Select(f => new Plan { File = f, Pieces = RemotePieces(f) }).ToList(), staging, progress),
                    (file, target) =>
                    {
                        if (File.Exists(target)) File.Delete(target);
                        File.Move(Staged(staging, file.Path), target);
                    }, progress);
            }
            finally
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
            }
        }

        // Moves an installed mod to another release of it, newer or older, made for the same game version,
        // downloading only what differs. The same release again puts right whatever isn't.
        public static string Update(GameInstall game, ModRelease release, Action<string, double> progress)
        {
            if (!game.ModInstalled) throw new ModException("No mod is installed.");
            if (game.GameRunning()) throw new ModException("Close Blank Project first.");
            InstallState state = game.ReadState();

            ModManifest manifest = ReadIndex(release, progress);
            if (manifest.BaseVersion != state.BaseVersion)
                throw new ModException($"Mod {manifest.ModVersion} is for game version {manifest.BaseVersion}, but the installed one is for {state.BaseVersion}. Restore the original game first.");
            if (GameInstall.ReadVersionFile(game.VersionFilePath).Version != GameInstall.PinnedVersion)
                throw new ModException("The launcher has changed the game since the mod was installed. Restore the original game first.");

            var installed = new HashSet<string>(state.Replaced.Concat(state.Added), StringComparer.OrdinalIgnoreCase);
            string staging = Path.Combine(game.BackupFolder, "update");

            // What each changed file is made of: chunks found in the installed files, or published parts.
            progress("Checking which files changed...", 0);
            var plans = new List<Plan>();
            var pool = new Dictionary<string, Piece>();
            var pooled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var sha = SHA256.Create())
            {
                for (int i = 0; i < manifest.Files.Count; i++)
                {
                    ModFile file = manifest.Files[i];
                    progress("Checking which files changed...", 0.1 * i / manifest.Files.Count);
                    string target = game.Full(file.Path);
                    if (installed.Contains(file.Path) && File.Exists(target) && new FileInfo(target).Length == file.Size && GameInstall.Sha256(target) == file.Sha256)
                        continue;

                    // The installed file at the same path, or the bundle it replaces (same name before
                    // the content hash), usually holds most of the new one.
                    foreach (string source in installed.Where(p => p.Equals(file.Path, StringComparison.OrdinalIgnoreCase) || Stem(p) == Stem(file.Path)))
                        AddToPool(game.Full(source), pool, pooled, sha);
                    plans.Add(new Plan { File = file, Pieces = UseLocal(RemotePieces(file), Chunker.Parse(file.Chunks), pool) });
                }
            }

            long downloaded = Build(manifest, plans, staging, (text, fraction) => progress(text, 0.1 + 0.6 * fraction));
            if (game.GameRunning())
            {
                try { Directory.Delete(staging, true); } catch { }
                throw new ModException("Close Blank Project first.");
            }

            // Put the new files in. Each change is recorded first, so Restore can always undo the result.
            progress("Installing the changed files...", 0.75);
            foreach (Plan plan in plans)
            {
                string path = plan.File.Path, target = game.Full(path);
                if (!installed.Contains(path))
                {
                    if (File.Exists(target))
                    {
                        string backup = Path.Combine(game.BackupFolder, "files", path.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(backup));
                        File.Copy(target, backup, true);
                        state.Replaced.Add(path);
                    }
                    else
                    {
                        state.Added.Add(path);
                    }
                    installed.Add(path);
                    Json.Write(game.StatePath, state);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if (File.Exists(target)) File.Delete(target);
                File.Move(Staged(staging, path), target);
            }
            try { Directory.Delete(staging, true); } catch { }

            // Files the new mod no longer has: originals back, extras gone.
            var wanted = new HashSet<string>(manifest.Files.Select(f => f.Path).Concat((manifest.OfficialFiles ?? new List<ModFile>()).Select(f => f.Path)), StringComparer.OrdinalIgnoreCase);
            foreach (string path in state.Replaced.Where(p => !wanted.Contains(p)).ToList())
            {
                string backup = Path.Combine(game.BackupFolder, "files", path.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(backup))
                {
                    File.Copy(backup, game.Full(path), true);
                    File.Delete(backup);
                }
                state.Replaced.Remove(path);
                Json.Write(game.StatePath, state);
            }
            foreach (string path in state.Added.Where(p => !wanted.Contains(p)).ToList())
            {
                string full = game.Full(path);
                if (File.Exists(full)) File.Delete(full);
                ModInstaller.RemoveEmptyFolders(Path.GetDirectoryName(full), game.GameFolder);
                state.Added.Remove(path);
                Json.Write(game.StatePath, state);
            }

            // Official bundles the new version uses that aren't here yet (the ones already here are kept
            // once their checksum matches).
            downloaded += ModInstaller.FetchOfficial(game, manifest, state, (text, fraction) => progress(text, 0.8 + 0.2 * Math.Max(0, fraction - 0.2) / 0.8));

            state.ModName = manifest.Name;
            state.ModVersion = manifest.ModVersion;
            state.InstalledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            Json.Write(game.StatePath, state);
            progress("Installed.", 1);
            return $"{manifest.Name} {manifest.ModVersion} is installed ({(downloaded == 0 ? "nothing had to be downloaded, it was all on this PC already" : $"downloaded {Math.Max(0.1, downloaded / 1048576.0):0.0} MB")}).\n\nStart the game from the launcher as usual.";
        }

        // "dir/name_<32 hex>.bundle" -> "dir/name"; other files keep their path.
        private static string Stem(string path)
        {
            var m = System.Text.RegularExpressions.Regex.Match(path, @"^(.*)_[0-9a-f]{32}\.bundle$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return (m.Success ? m.Groups[1].Value : path).ToLowerInvariant();
        }

        private static string Staged(string staging, string path) => Path.Combine(staging, path.Replace('/', Path.DirectorySeparatorChar));

        private static List<Piece> RemotePieces(ModFile file) =>
            (file.Parts ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(part =>
            {
                string[] n = part.Split(':');
                return new Piece { Source = int.Parse(n[0]), Offset = long.Parse(n[1]), Size = long.Parse(n[2]) };
            }).ToList();

        // The same file with every chunk that is in the pool taken from there instead. A chunk always
        // lies inside one part; what stays remote is joined up again.
        private static List<Piece> UseLocal(List<Piece> parts, List<KeyValuePair<string, int>> chunks, Dictionary<string, Piece> pool)
        {
            if (chunks.Count == 0) return parts;
            var result = new List<Piece>();
            int part = 0;
            long used = 0;
            foreach (var chunk in chunks)
            {
                while (used == parts[part].Size) { part++; used = 0; }
                Piece from = parts[part], last = result.LastOrDefault();
                if (pool.TryGetValue(chunk.Key, out Piece local)) result.Add(local);
                else if (last != null && last.Local == null && last.Source == from.Source && last.Offset + last.Size == from.Offset + used) last.Size += chunk.Value;
                else result.Add(new Piece { Source = from.Source, Offset = from.Offset + used, Size = chunk.Value });
                used += chunk.Value;
            }
            return result;
        }

        // Builds every plan's file in the staging folder and checks it; nothing in the game changes here.
        // Returns the number of bytes downloaded.
        private static long Build(ModManifest manifest, List<Plan> plans, string staging, Action<string, double> progress)
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);

            // A release already in the download cache is read from there. One that is mostly needed (a first
            // install) is downloaded whole into it, in one go, so a later install can use it again.
            long downloaded = 0;
            var cached = new string[manifest.Sources.Count];
            for (int i = 0; i < cached.Length; i++)
            {
                ModSourceFile source = manifest.Sources[i];
                long needed = plans.Sum(p => p.Pieces.Where(x => x.Local == null && x.Source == i).Sum(x => x.Size));
                if (needed == 0) continue;
                cached[i] = ModSource.Cached(source.Name, source.Size);
                if (cached[i] != null || needed < 100L << 20 || needed < source.Size / 2) continue;
                cached[i] = ModSource.Download(source.Name, source.Url, source.Size,
                    p => progress($"Downloading the mod ({p * source.Size / 1048576.0:0} of {source.Size / 1048576.0:0} MB)...", 0.8 * p), CancellationToken.None).GetAwaiter().GetResult();
                downloaded += source.Size;
            }

            long whole = downloaded, total = Math.Max(1, plans.Sum(p => p.File.Size)), built = 0;
            long toDownload = plans.Sum(p => p.Pieces.Where(x => x.Local == null && cached[x.Source] == null).Sum(x => x.Size)), ranges = 0;
            double from = whole > 0 ? 0.8 : 0;
            var errors = new ConcurrentQueue<string>();
            Parallel.ForEach(plans, new ParallelOptions { MaxDegreeOfParallelism = 4 }, (plan, loop) =>
            {
                if (!errors.IsEmpty) { loop.Stop(); return; }
                try
                {
                    string path = Staged(staging, plan.File.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                    {
                        foreach (Piece piece in plan.Pieces)
                        {
                            string local = piece.Local ?? cached[piece.Source];
                            if (local != null) CopyLocal(local, piece.Offset, piece.Size, output);
                            else
                            {
                                DownloadRange(manifest.Sources[piece.Source].Url, piece.Offset, piece.Size, output);
                                Interlocked.Add(ref ranges, piece.Size);
                            }
                        }
                    }
                    if (new FileInfo(path).Length != plan.File.Size || GameInstall.Sha256(path) != plan.File.Sha256)
                    {
                        // A damaged cached copy would fail every time: get it afresh on the next try.
                        foreach (string copy in plan.Pieces.Where(x => x.Local == null).Select(x => cached[x.Source]).Where(x => x != null).Distinct())
                            try { File.Delete(copy); } catch { }
                        throw new ModException("The downloaded " + Path.GetFileName(plan.File.Path) + " didn't match the mod. Try again.");
                    }
                    long now = Interlocked.Add(ref built, plan.File.Size);
                    long got = Interlocked.Read(ref ranges);
                    progress(toDownload > 0 ? $"Downloading changes ({got / 1048576.0:0.0} of {toDownload / 1048576.0:0.0} MB)..." : "Checking the mod's files...", from + (1 - from) * now / total);
                }
                catch (Exception ex)
                {
                    errors.Enqueue(ex is ModException ? ex.Message : "Couldn't get " + Path.GetFileName(plan.File.Path) + ": " + ex.Message);
                    loop.Stop();
                }
            });
            if (errors.TryDequeue(out string error))
            {
                try { Directory.Delete(staging, true); } catch { }
                throw new ModException(error);
            }
            return whole + ranges;
        }

        private static void AddToPool(string path, Dictionary<string, Piece> pool, HashSet<string> pooled, SHA256 sha)
        {
            if (!pooled.Add(path) || !File.Exists(path)) return;
            byte[] data = File.ReadAllBytes(path);
            foreach (var cut in Chunker.Cut(data))
            {
                string name = Chunker.Name(sha, data, cut.Key, cut.Value);
                if (!pool.ContainsKey(name)) pool[name] = new Piece { Local = path, Offset = cut.Key, Size = cut.Value };
            }
        }

        private static void CopyLocal(string source, long offset, long length, Stream output)
        {
            var buffer = new byte[(int)Math.Min(length, 1 << 20)];
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                input.Position = offset;
                while (length > 0)
                {
                    int n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
                    if (n <= 0) throw new EndOfStreamException("A local file is shorter than expected: " + source);
                    output.Write(buffer, 0, n);
                    length -= n;
                }
            }
        }

        private static void DownloadRange(string url, long offset, long length, Stream output)
        {
            for (int attempt = 1; ; attempt++)
            {
                long start = output.Position;
                try
                {
                    var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.Range = new RangeHeaderValue(offset, offset + length - 1);
                    using (var response = ModSource.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                    {
                        if (response.StatusCode != System.Net.HttpStatusCode.PartialContent)
                            throw new ModException("The download server doesn't support partial downloads (" + (int)response.StatusCode + ").");
                        using (var input = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                        {
                            var buffer = new byte[1 << 20];
                            long left = length;
                            int n;
                            while (left > 0 && (n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, left))) > 0)
                            {
                                output.Write(buffer, 0, n);
                                left -= n;
                            }
                            if (left != 0) throw new IOException("The download ended early.");
                        }
                    }
                    return;
                }
                catch (Exception) when (attempt < 3)
                {
                    output.SetLength(start);
                    output.Position = start;
                }
            }
        }
    }
}
