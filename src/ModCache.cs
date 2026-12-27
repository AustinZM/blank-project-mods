using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BPModManager
{
    // What earlier installs downloaded, so it needn't be downloaded again: published mod files in "Downloads"
    // (ModSource) and the official server's content in "Game Content", under the server's own paths. Official file
    // names hold a hash of the content, so a copy stays good for as long as a mod asks for that name; checksums are
    // compared before anything from here is used. All of it is a convenience: nothing here may fail an install.
    public static class ModCache
    {
        private const string Marker = "/StandaloneWindows64/";

        private static string ContentFolder => Path.Combine(Path.GetDirectoryName(ModSource.CacheFolder), "Game Content");

        // The part of a content file's path that the official server and the game share.
        public static string ServerPath(string path)
        {
            int at = path.IndexOf(Marker, StringComparison.Ordinal);
            return at >= 0 ? path.Substring(at + Marker.Length) : Path.GetFileName(path);
        }

        private static string ContentPath(ModFile file) => Path.Combine(ContentFolder, ServerPath(file.Path).Replace('/', Path.DirectorySeparatorChar));

        // Copies the saved file to target if there is a good one. A bad one is thrown away.
        public static bool TryGet(ModFile file, string target)
        {
            try
            {
                string saved = ContentPath(file);
                if (!File.Exists(saved)) return false;
                if (new FileInfo(saved).Length == file.Size)
                {
                    File.Copy(saved, target, true);
                    if (GameInstall.Sha256(target) == file.Sha256) return true;
                }
                File.Delete(saved);
            }
            catch { }
            return false;
        }

        // Saves a file whose checksum has just been checked.
        public static void Keep(ModFile file, string source)
        {
            string saved = null;
            try
            {
                saved = ContentPath(file);
                if (File.Exists(saved) && new FileInfo(saved).Length == file.Size) return;
                Directory.CreateDirectory(Path.GetDirectoryName(saved));
                File.Copy(source, saved + ".part", true);
                if (File.Exists(saved)) File.Delete(saved);
                File.Move(saved + ".part", saved);
            }
            catch
            {
                try { if (saved != null) File.Delete(saved + ".part"); } catch { }
            }
        }

        // A release's file list, kept so that CleanUp knows what the release is made of.
        public static void KeepIndex(string indexUrl, string text)
        {
            try
            {
                Directory.CreateDirectory(ModSource.CacheFolder);
                File.WriteAllText(IndexPath(indexUrl), text);
            }
            catch { }
        }

        private static string IndexPath(string indexUrl) => Path.Combine(ModSource.CacheFolder, Path.GetFileName(new Uri(indexUrl).LocalPath));

        private static bool IsIndex(string name) => name.EndsWith(".parts.json", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".index.json", StringComparison.OrdinalIgnoreCase);

        // Deletes what no mod for the live game version needs. An older release stays while a mod for the live game has
        // parts in it. Runs after an install of that release: if it isn't for the live version, or its file list is
        // missing, or one can't be read, all is kept.
        public static void CleanUp(ModRelease installed, string live)
        {
            try
            {
                if (string.IsNullOrEmpty(live) || installed?.IndexUrl == null || ModRelease.GameVersionFrom(IndexPath(installed.IndexUrl)) != live || !File.Exists(IndexPath(installed.IndexUrl))) return;
                var downloads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var content = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool Live(string name) => ModRelease.GameVersionFrom(name) == live;

                string[] files = Directory.GetFiles(ModSource.CacheFolder);
                foreach (string index in files.Where(f => IsIndex(f) && Live(Path.GetFileName(f))))
                {
                    ModManifest manifest = Json.Read<ModManifest>(index);
                    foreach (ModSourceFile source in manifest.Sources ?? new List<ModSourceFile>()) downloads.Add(Path.GetFileName(source.Name));
                    foreach (ModFile file in manifest.OfficialFiles ?? new List<ModFile>()) content.Add(ContentPath(file));
                }

                foreach (string file in files.Where(f => !downloads.Contains(Path.GetFileName(f)) && !Live(Path.GetFileName(f)))) Delete(file);
                if (!Directory.Exists(ContentFolder)) return;
                foreach (string file in Directory.GetFiles(ContentFolder, "*", SearchOption.AllDirectories).Where(f => !content.Contains(f)))
                {
                    Delete(file);
                    try { ModInstaller.RemoveEmptyFolders(Path.GetDirectoryName(file), ContentFolder); } catch { }
                }
            }
            catch { }
        }

        private static void Delete(string file)
        {
            try { File.Delete(file); } catch { }
        }
    }
}
