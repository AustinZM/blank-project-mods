using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace BPModManager
{
    // A newer copy of this program, attached to the latest release as
    // "Blank.Project.Mod.Manager-<version>.zip" (tools/pack_manager.py).
    public class ManagerRelease
    {
        public Version Version;
        public string DownloadUrl;
        public string Sha256;          // GitHub's own checksum of the file

        public static Version VersionFromName(string assetName)
        {
            var m = System.Text.RegularExpressions.Regex.Match(assetName ?? "", @"^Blank.Project.Mod.Manager-(\d+\.\d+\.\d+)\.zip$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? new Version(m.Groups[1].Value) : null;
        }
    }

    // Replaces the running program: Windows lets a running .exe be renamed, not overwritten, so it steps
    // aside as ".old", which the new copy deletes when it starts.
    public static class SelfUpdater
    {
        public static Version Current => ThreeParts(typeof(SelfUpdater).Assembly.GetName().Version);

        private static Version ThreeParts(Version v) => new Version(v.Major, v.Minor, Math.Max(0, v.Build));

        public static bool IsNewer(ManagerRelease release) => release != null && release.Version > Current;

        // Puts the new version in place of the program at exePath. The caller then starts it and exits.
        // If anything fails, the old one stays as it was.
        public static async Task Apply(ManagerRelease release, string exePath, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(release.Sha256)) throw new ModException("the download has no checksum.");
            byte[] zipBytes;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromMinutes(1));
                using (var response = await ModSource.Http.GetAsync(release.DownloadUrl, cts.Token))
                {
                    response.EnsureSuccessStatusCode();
                    zipBytes = await response.Content.ReadAsByteArrayAsync();
                }
            }
            using (var sha = SHA256.Create())
            {
                string got = string.Concat(sha.ComputeHash(zipBytes).Select(b => b.ToString("x2")));
                if (!got.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) throw new ModException("the download didn't match its checksum.");
            }

            string newExe = exePath + ".new", oldExe = exePath + ".old", config = exePath + ".config";
            try
            {
                byte[] configBytes = null;
                using (var zip = new ZipArchive(new MemoryStream(zipBytes)))
                {
                    ZipArchiveEntry Entry(string ending) => zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(ending, StringComparison.OrdinalIgnoreCase));
                    (Entry(".exe") ?? throw new ModException("the download has no program in it.")).ExtractToFile(newExe, true);
                    if (Entry(".exe.config") is ZipArchiveEntry entry)
                    {
                        using (var input = entry.Open())
                        using (var memory = new MemoryStream())
                        {
                            input.CopyTo(memory);
                            configBytes = memory.ToArray();
                        }
                    }
                }
                // Otherwise a wrongly named file would be installed again at every start.
                if (!Version.TryParse(FileVersionInfo.GetVersionInfo(newExe).FileVersion, out Version found) || ThreeParts(found) <= Current)
                    throw new ModException("the download isn't a newer version.");

                if (File.Exists(oldExe)) File.Delete(oldExe);
                File.Move(exePath, oldExe);
                try { File.Move(newExe, exePath); }
                catch
                {
                    File.Move(oldExe, exePath);
                    throw;
                }
                if (configBytes != null) try { File.WriteAllBytes(config, configBytes); } catch { }
            }
            finally
            {
                try { if (File.Exists(newExe)) File.Delete(newExe); } catch { }
            }
        }

        // The copy an update left behind; it may still be closing.
        public static async Task CleanUp(string exePath)
        {
            for (int attempt = 0; attempt < 20 && File.Exists(exePath + ".old"); attempt++)
            {
                try { File.Delete(exePath + ".old"); return; } catch { }
                await Task.Delay(500);
            }
        }
    }
}
