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

    // Moves an installed mod to a newer release of it made for the same game version, downloading only
    // what changed: files already right are kept, and a changed file is rebuilt from the chunks the
    // installed files already have plus byte ranges of the new release's .bpmod (its files are stored
    // uncompressed, and the release's index gives where each one starts).
    public static class ModUpdater
    {
        private class Piece { public string Source; public long Offset; public int Size; public string Name; public bool Remote; }

        private class Plan { public ModFile File; public List<Piece> Pieces; }

        public static string Update(GameInstall game, ModRelease release, Action<string, double> progress)
        {
            if (!game.ModInstalled) throw new ModException("No mod is installed.");
            if (GameInstall.GameRunning()) throw new ModException("Close Blank Project first.");
            InstallState state = game.ReadState();

            progress("Reading the new mod's file list...", 0);
            string indexText;
            using (var response = ModSource.Http.GetAsync(release.IndexUrl).GetAwaiter().GetResult())
            {
                response.EnsureSuccessStatusCode();
                indexText = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            }
            ModManifest manifest = Json.Parse<ModManifest>(indexText);
            if (manifest.BaseVersion != state.BaseVersion)
                throw new ModException($"The new mod is for game version {manifest.BaseVersion}, but the installed one is for {state.BaseVersion}. Restore the original game, update it with the launcher, then install the new mod.");
            if (GameInstall.ReadVersionFile(game.VersionFilePath).Version != GameInstall.PinnedVersion)
                throw new ModException("The launcher has changed the game since the mod was installed. Restore the original game first.");

            var installed = new HashSet<string>(state.Replaced.Concat(state.Added), StringComparer.OrdinalIgnoreCase);
            string staging = Path.Combine(game.BackupFolder, "update");
            if (Directory.Exists(staging)) Directory.Delete(staging, true);

            // What each changed file is made of: chunks found in the installed files, or ranges to download.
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

                    var plan = new Plan { File = file, Pieces = new List<Piece>() };
                    var chunks = Chunker.Parse(file.Chunks);
                    if (chunks.Count == 0)
                    {
                        plan.Pieces.Add(new Piece { Remote = true, Offset = file.DataOffset, Size = (int)file.Size });
                    }
                    else
                    {
                        // The installed file at the same path, or the bundle it replaces (same name before
                        // the content hash), usually holds most of the new one.
                        foreach (string source in installed.Where(p => p.Equals(file.Path, StringComparison.OrdinalIgnoreCase) || Stem(p) == Stem(file.Path)))
                            AddToPool(game.Full(source), pool, pooled, sha);
                        long offset = 0;
                        foreach (var chunk in chunks)
                        {
                            plan.Pieces.Add(pool.TryGetValue(chunk.Key, out Piece local)
                                ? local
                                : new Piece { Remote = true, Offset = file.DataOffset + offset, Size = chunk.Value, Name = chunk.Key });
                            offset += chunk.Value;
                        }
                    }
                    plans.Add(plan);
                }
            }

            // Build every changed file in the staging folder; nothing in the game changes until all check out.
            long toDownload = plans.Sum(p => p.Pieces.Where(x => x.Remote).Sum(x => (long)x.Size)), downloaded = 0;
            long toBuild = Math.Max(1, plans.Sum(p => p.File.Size)), built = 0;
            var errors = new ConcurrentQueue<string>();
            Parallel.ForEach(plans, new ParallelOptions { MaxDegreeOfParallelism = 4 }, (plan, loop) =>
            {
                if (!errors.IsEmpty) { loop.Stop(); return; }
                try
                {
                    string path = Path.Combine(staging, plan.File.Path.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                    {
                        for (int i = 0; i < plan.Pieces.Count;)
                        {
                            Piece piece = plan.Pieces[i];
                            if (!piece.Remote)
                            {
                                CopyLocal(piece, output);
                                i++;
                                continue;
                            }
                            // Neighbouring remote chunks are one range of the package.
                            int last = i;
                            long length = piece.Size;
                            while (last + 1 < plan.Pieces.Count && plan.Pieces[last + 1].Remote && plan.Pieces[last + 1].Offset == piece.Offset + length)
                                length += plan.Pieces[++last].Size;
                            DownloadRange(release.DownloadUrl, piece.Offset, length, output);
                            long now = Interlocked.Add(ref downloaded, length);
                            progress($"Downloading changes ({now / 1048576.0:0.0} of {toDownload / 1048576.0:0.0} MB)...", 0.1 + 0.6 * now / Math.Max(1, toDownload));
                            i = last + 1;
                        }
                    }
                    if (new FileInfo(path).Length != plan.File.Size || GameInstall.Sha256(path) != plan.File.Sha256)
                        throw new ModException("The rebuilt " + Path.GetFileName(plan.File.Path) + " didn't match the new mod. Try again, or restore the original game and install the new mod fresh.");
                    Interlocked.Add(ref built, plan.File.Size);
                }
                catch (Exception ex)
                {
                    errors.Enqueue(ex is ModException ? ex.Message : "Couldn't update " + Path.GetFileName(plan.File.Path) + ": " + ex.Message);
                    loop.Stop();
                }
            });
            if (errors.TryDequeue(out string error))
            {
                try { Directory.Delete(staging, true); } catch { }
                throw new ModException(error);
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
                File.Move(Path.Combine(staging, path.Replace('/', Path.DirectorySeparatorChar)), target);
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
                state.Added.Remove(path);
                Json.Write(game.StatePath, state);
            }

            // Official bundles the new version uses that aren't here yet (the ones already here are kept
            // once their checksum matches).
            ModInstaller.FetchOfficial(game, manifest, state, (text, fraction) => progress(text, 0.8 + 0.2 * Math.Max(0, fraction - 0.2) / 0.8));

            state.ModName = manifest.Name;
            state.ModVersion = manifest.ModVersion;
            state.InstalledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            Json.Write(game.StatePath, state);
            progress("Updated.", 1);
            return $"Updated to {manifest.Name} {manifest.ModVersion}: downloaded {downloaded / 1048576.0:0.0} MB.";
        }

        // "dir/name_<32 hex>.bundle" -> "dir/name"; other files keep their path.
        private static string Stem(string path)
        {
            var m = System.Text.RegularExpressions.Regex.Match(path, @"^(.*)_[0-9a-f]{32}\.bundle$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return (m.Success ? m.Groups[1].Value : path).ToLowerInvariant();
        }

        private static void AddToPool(string path, Dictionary<string, Piece> pool, HashSet<string> pooled, SHA256 sha)
        {
            if (!pooled.Add(path) || !File.Exists(path)) return;
            byte[] data = File.ReadAllBytes(path);
            foreach (var cut in Chunker.Cut(data))
            {
                string name = Chunker.Name(sha, data, cut.Key, cut.Value);
                if (!pool.ContainsKey(name)) pool[name] = new Piece { Source = path, Offset = cut.Key, Size = cut.Value, Name = name };
            }
        }

        private static void CopyLocal(Piece piece, Stream output)
        {
            var buffer = new byte[piece.Size];
            using (var input = new FileStream(piece.Source, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                input.Position = piece.Offset;
                int read = 0;
                while (read < buffer.Length)
                {
                    int n = input.Read(buffer, read, buffer.Length - read);
                    if (n <= 0) throw new EndOfStreamException("A local file changed while updating: " + piece.Source);
                    read += n;
                }
            }
            output.Write(buffer, 0, buffer.Length);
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
