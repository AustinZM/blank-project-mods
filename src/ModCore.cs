using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace BPModManager
{
    // mod.json, at the root of a mod package. Files are stored under "files/" with the same relative
    // paths they have in the game folder.
    public class ModManifest
    {
        public string Name;
        public string ModVersion;
        public string BaseVersion;     // the live game version the mod was made against (game.version)
        public string Notes;
        public List<ModFile> Files = new List<ModFile>();
        // Unchanged content bundles: downloaded from the official patch server at install (verified
        // against Sha256), so the modded game itself never downloads anything.
        public string OfficialBaseUrl;
        public List<ModFile> OfficialFiles = new List<ModFile>();
        // Only in a small release's index (.parts.json, tools/make_parts.py): the published files the
        // mod's parts are in. An empty Url is the release's own .bpdata.
        public int Format;
        public List<ModSourceFile> Sources;
    }

    public class ModSourceFile
    {
        public string Name;
        public string Url;
        public long Size;
    }

    public class ModFile
    {
        public string Path;            // relative to the game folder, forward slashes
        public long Size;
        public string Sha256;
        public bool Added;             // true: not in the live game (removed again on restore)
        // Only in a release's index (the .index.json beside its .bpmod), for updates: where the file's
        // bytes start in the .bpmod (stored uncompressed) and its chunks ("name:size,...", see Chunker).
        public long DataOffset;
        public string Chunks;
        // In a small release's index, instead of DataOffset: "source:offset:length,..." in file order.
        public string Parts;
    }

    // Written next to the game folder while a mod is installed: what to undo.
    public class InstallState
    {
        public string ModName;
        public string ModVersion;
        public string BaseVersion;
        public string InstalledAt;
        public List<string> Replaced = new List<string>();   // backed up in the backup folder
        public List<string> Added = new List<string>();      // deleted on restore
    }

    // The launcher's Patching/game.version: the game version and every file's size and checksum.
    public class GameVersionFile
    {
        public string Version;
        public Dictionary<string, string> Checksums = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public class GameInstall
    {
        // The launcher only offers a game patch when the server's version is higher than this
        // (Version.RequirePatch compares each part), so with the mod installed it never patches over it.
        public const string PinnedVersion = "999.999.999";
        public const string GameExe = "BlankProject.exe";

        public readonly string LauncherFolder;   // ...\Blank Project Launcher
        public string GameFolder => Path.Combine(LauncherFolder, "Game");
        public string VersionFilePath => Path.Combine(LauncherFolder, "Blank Project Launcher_Data", "Patching", "game.version");
        public string BackupFolder => Path.Combine(LauncherFolder, "Mod Backup");
        public string StatePath => Path.Combine(BackupFolder, "install-state.json");
        public string BackupVersionFilePath => Path.Combine(BackupFolder, "game.version");

        public GameInstall(string launcherFolder) { LauncherFolder = launcherFolder; }

        public static readonly string DefaultLauncherFolder = @"C:\Games\Blank Project Launcher";

        public bool LooksValid(out string why)
        {
            if (!File.Exists(Path.Combine(GameFolder, GameExe))) { why = "No Game\\" + GameExe + " in this folder."; return false; }
            if (!File.Exists(VersionFilePath)) { why = "No launcher version file (Blank Project Launcher_Data\\Patching\\game.version)."; return false; }
            why = null;
            return true;
        }

        public bool ModInstalled => File.Exists(StatePath);

        public InstallState ReadState() => Json.Read<InstallState>(StatePath);

        public static GameVersionFile ReadVersionFile(string path)
        {
            var raw = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(File.ReadAllText(path)) as Dictionary<string, object>;
            var result = new GameVersionFile { Version = raw != null && raw.TryGetValue("Version", out object v) ? v as string : null };
            if (raw != null && raw.TryGetValue("Files", out object files) && files is System.Collections.IEnumerable list)
            {
                foreach (var entry in list.OfType<Dictionary<string, object>>())
                {
                    if (entry.TryGetValue("Path", out object p) && entry.TryGetValue("Checksum", out object c) && p is string ps && c is string cs)
                        result.Checksums[Norm(ps)] = cs.ToLowerInvariant();
                }
            }
            return result;
        }

        // Whether this install's game is open. A copy running from another folder doesn't matter; one
        // whose folder Windows won't tell counts as this one.
        public bool GameRunning()
        {
            string exe = Path.GetFullPath(Path.Combine(GameFolder, GameExe));
            foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(GameExe)))
            {
                using (process)
                {
                    string path = ProcessPath(process.Id);
                    if (path == null || string.Equals(Path.GetFullPath(path), exe, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        private static string ProcessPath(int id)
        {
            const int queryLimitedInformation = 0x1000;
            IntPtr handle = OpenProcess(queryLimitedInformation, false, id);
            if (handle == IntPtr.Zero) return null;
            try
            {
                var path = new StringBuilder(32768);
                int length = path.Capacity;
                return QueryFullProcessImageName(handle, 0, path, ref length) ? path.ToString() : null;
            }
            finally { CloseHandle(handle); }
        }

        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int id);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr handle, int flags, StringBuilder path, ref int length);

        public static string Norm(string relative) => relative.Replace('\\', '/').TrimStart('/');

        public string Full(string relative) => Path.Combine(GameFolder, relative.Replace('/', Path.DirectorySeparatorChar));

        public static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("x2")));
        }

        // Only the version value changes; the rest of the file stays byte for byte.
        public static void SetVersion(string path, string version)
        {
            string text = File.ReadAllText(path);
            var re = new Regex("(\"Version\"\\s*:\\s*\")([^\"]*)(\")");
            if (!re.IsMatch(text)) throw new InvalidDataException("game.version has no Version field.");
            File.WriteAllText(path, re.Replace(text, m => m.Groups[1].Value + version + m.Groups[3].Value, 1), new UTF8Encoding(false));
        }
    }

    public static class Json
    {
        private static JavaScriptSerializer Serializer => new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        public static T Read<T>(string path) => Serializer.Deserialize<T>(File.ReadAllText(path));
        public static T Parse<T>(string text) => Serializer.Deserialize<T>(text);
        public static void Write(string path, object value) => File.WriteAllText(path, Serializer.Serialize(value), new UTF8Encoding(false));
    }

    public class ModException : Exception { public ModException(string message) : base(message) { } }

    public static class ModInstaller
    {
        public static ModManifest ReadManifest(ZipArchive zip)
        {
            var entry = zip.GetEntry("mod.json") ?? throw new ModException("This file isn't a Blank Project mod package (no mod.json).");
            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
                return Json.Parse<ModManifest>(reader.ReadToEnd());
        }

        // Back up what the mod replaces, copy the mod in, pin the launcher's game version. Any failure
        // puts everything back as it was.
        public static void Install(GameInstall game, string packagePath, Action<string, double> progress)
        {
            using (var zip = ZipFile.OpenRead(packagePath))
            {
                Install(game, ReadManifest(zip), () => { }, (file, target) =>
                {
                    var entry = zip.GetEntry("files/" + file.Path) ?? throw new ModException("The mod package is missing " + file.Path + ".");
                    entry.ExtractToFile(target, true);
                }, progress);
            }
        }

        // prepare runs after the checks and before anything in the game changes; place puts one mod file
        // at its path.
        internal static void Install(GameInstall game, ModManifest manifest, Action prepare, Action<ModFile, string> place, Action<string, double> progress)
        {
            if (game.ModInstalled) throw new ModException("A mod is already installed. Restore the original game first.");
            if (game.GameRunning()) throw new ModException("Close Blank Project first.");

            GameVersionFile live = GameInstall.ReadVersionFile(game.VersionFilePath);
            if (live.Version == GameInstall.PinnedVersion)
                throw new ModException("The launcher's game version is pinned but no mod record was found. Use the launcher's repair option first.");
            if (live.Version != manifest.BaseVersion)
                throw new ModException($"This mod is for game version {manifest.BaseVersion}, but this game is {live.Version}. Update the game with the launcher, then get the mod made for that version.");

            // Every file the mod replaces must be the official one, or the backup would keep a
            // broken or already modded file.
            progress("Checking game files...", 0);
            var replaced = manifest.Files.Where(f => !f.Added).ToList();
            for (int i = 0; i < replaced.Count; i++)
            {
                string path = game.Full(replaced[i].Path);
                if (!File.Exists(path)) throw new ModException("Missing game file: " + replaced[i].Path + ". Use the launcher's repair option, then try again.");
                if (live.Checksums.TryGetValue(GameInstall.Norm(replaced[i].Path), out string expected) && GameInstall.Sha256(path) != expected)
                    throw new ModException("This game file doesn't match the official one: " + replaced[i].Path + ". Use the launcher's repair option, then try again.");
                progress("Checking game files...", 0);
            }

            prepare();
            if (game.GameRunning()) throw new ModException("Close Blank Project first.");

            var state = new InstallState
            {
                ModName = manifest.Name, ModVersion = manifest.ModVersion, BaseVersion = manifest.BaseVersion,
                InstalledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            };
            if (Directory.Exists(game.BackupFolder)) Directory.Delete(game.BackupFolder, true);
            Directory.CreateDirectory(game.BackupFolder);
            File.Copy(game.VersionFilePath, game.BackupVersionFilePath);

            try
            {
                long total = Math.Max(1, manifest.Files.Sum(f => f.Size));
                long done = 0;
                foreach (ModFile file in manifest.Files)
                {
                    string target = game.Full(file.Path);
                    bool exists = File.Exists(target);
                    if (exists)
                    {
                        string backup = Path.Combine(game.BackupFolder, "files", file.Path.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(backup));
                        File.Copy(target, backup, true);
                        state.Replaced.Add(file.Path);
                    }
                    else
                    {
                        state.Added.Add(file.Path);
                    }
                    // Recorded before the copy so a failure part-way still undoes this file.
                    Json.Write(game.StatePath, state);

                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    place(file, target);
                    done += file.Size;
                    progress("Installing " + Path.GetFileName(file.Path), 0.2 * done / total);
                }

                FetchOfficial(game, manifest, state, progress);

                GameInstall.SetVersion(game.VersionFilePath, GameInstall.PinnedVersion);
                Json.Write(game.StatePath, state);
                progress("Installed.", 1);
            }
            catch
            {
                progress("Install failed, putting the original files back...", 0);
                try { Restore(game, (s, p) => { }); } catch { }
                throw;
            }
        }

        // The unchanged official bundles, four at a time, each checked against the mod's checksum.
        // A copy already in place or saved by an earlier install is used if it checks out. Returns the number of bytes
        // downloaded.
        internal static long FetchOfficial(GameInstall game, ModManifest manifest, InstallState state, Action<string, double> progress)
        {
            var files = manifest.OfficialFiles ?? new List<ModFile>();
            if (files.Count == 0) return 0;
            foreach (ModFile file in files)
            {
                if (!File.Exists(game.Full(file.Path)) && !state.Added.Contains(file.Path)) state.Added.Add(file.Path);
            }
            Json.Write(game.StatePath, state);

            long total = Math.Max(1, files.Sum(f => f.Size)), done = 0, downloaded = 0;
            var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var options = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 };
            System.Threading.Tasks.Parallel.ForEach(files, options, (file, loop) =>
            {
                if (!errors.IsEmpty) { loop.Stop(); return; }
                string target = game.Full(file.Path);
                try
                {
                    if (!(File.Exists(target) && new FileInfo(target).Length == file.Size && GameInstall.Sha256(target) == file.Sha256))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        string url = manifest.OfficialBaseUrl + ModCache.ServerPath(file.Path);
                        for (int attempt = 1; !ModCache.TryGet(file, target + ".part"); attempt++)
                        {
                            ModSource.DownloadTo(url, target + ".part");
                            System.Threading.Interlocked.Add(ref downloaded, file.Size);
                            if (GameInstall.Sha256(target + ".part") == file.Sha256) break;
                            if (attempt == 3) throw new ModException("Downloaded content didn't match: " + Path.GetFileName(file.Path));
                        }
                        if (File.Exists(target)) File.Delete(target);
                        File.Move(target + ".part", target);
                    }
                    ModCache.Keep(file, target);
                }
                catch (Exception ex)
                {
                    try { if (File.Exists(target + ".part")) File.Delete(target + ".part"); } catch { }
                    errors.Enqueue(ex is ModException ? ex.Message : "Couldn't download " + Path.GetFileName(file.Path) + " from the official server: " + ex.Message);
                    loop.Stop();
                    return;
                }
                long now = System.Threading.Interlocked.Add(ref done, file.Size);
                long got = System.Threading.Interlocked.Read(ref downloaded);
                progress($"Getting game content{(got > 0 ? " from the official server" : "")} ({now / 1048576} of {total / 1048576} MB)...", 0.2 + 0.78 * now / total);
            });
            if (errors.TryDequeue(out string error)) throw new ModException(error);
            return downloaded;
        }

        // Put the backed-up files back, delete what the mod added, unpin the version. If the launcher
        // repaired or updated the game since (its version file is no longer pinned), the backup is out of
        // date: only the mod's added files are removed and the launcher's files are kept.
        public static string Restore(GameInstall game, Action<string, double> progress)
        {
            if (!game.ModInstalled) throw new ModException("No mod is installed.");
            if (game.GameRunning()) throw new ModException("Close Blank Project first.");
            InstallState state = game.ReadState();

            GameVersionFile current = GameInstall.ReadVersionFile(game.VersionFilePath);
            bool launcherTookOver = current.Version != GameInstall.PinnedVersion && File.Exists(game.BackupVersionFilePath)
                && current.Version != GameInstall.ReadVersionFile(game.BackupVersionFilePath).Version;

            int steps = state.Replaced.Count + state.Added.Count, step = 0;
            if (!launcherTookOver)
            {
                foreach (string file in state.Replaced)
                {
                    string backup = Path.Combine(game.BackupFolder, "files", file.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(backup)) File.Copy(backup, game.Full(file), true);
                    progress("Restoring " + Path.GetFileName(file), (double)++step / Math.Max(1, steps));
                }
            }
            foreach (string file in state.Added)
            {
                string path = game.Full(file);
                if (File.Exists(path)) File.Delete(path);
                RemoveEmptyFolders(Path.GetDirectoryName(path), game.GameFolder);
                progress("Removing " + Path.GetFileName(file), (double)++step / Math.Max(1, steps));
            }
            if (!launcherTookOver && File.Exists(game.BackupVersionFilePath))
                File.Copy(game.BackupVersionFilePath, game.VersionFilePath, true);

            // Check the result against the launcher's own list before throwing the backup away.
            GameVersionFile official = GameInstall.ReadVersionFile(game.VersionFilePath);
            var bad = new List<string>();
            foreach (string file in state.Replaced)
            {
                string path = game.Full(file);
                if (official.Checksums.TryGetValue(GameInstall.Norm(file), out string expected) && (!File.Exists(path) || GameInstall.Sha256(path) != expected))
                    bad.Add(file);
            }
            if (bad.Count > 0)
                throw new ModException("These files still don't match the official game: " + string.Join(", ", bad.Take(5)) + (bad.Count > 5 ? "..." : "") +
                    "\nThe backup was kept in \"" + game.BackupFolder + "\". Use the launcher's repair option to fix them.");

            Directory.Delete(game.BackupFolder, true);
            progress("Restored.", 1);
            return launcherTookOver
                ? "The launcher had already updated or repaired the game, so its files were kept and only the mod's extra files were removed."
                : "The original game files are back. The launcher will now update the game as normal.";
        }

        internal static void RemoveEmptyFolders(string folder, string stopAt)
        {
            string stop = Path.GetFullPath(stopAt).TrimEnd('\\');
            while (!string.IsNullOrEmpty(folder) && Path.GetFullPath(folder).TrimEnd('\\').Length > stop.Length
                   && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
                folder = Path.GetDirectoryName(folder);
            }
        }
    }
}
