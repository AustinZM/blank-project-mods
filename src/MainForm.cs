using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BPModManager
{
    public class MainForm : Form
    {
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Blank Project Mod Manager", "launcher-folder.txt");

        // There once the player has unticked "Show beta versions".
        private static readonly string BetaPath = Path.Combine(Path.GetDirectoryName(SettingsPath), "hide-betas.txt");

        private readonly TextBox folderBox = new TextBox { Dock = DockStyle.Fill, ReadOnly = true };
        private readonly Button browseButton = new Button { Text = "Browse...", AutoSize = true };
        private readonly Label gameLabel = new Label { AutoSize = true };
        private readonly Label modLabel = new Label { AutoSize = true };
        private readonly ComboBox versionBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, Anchor = AnchorStyles.Left };
        private readonly CheckBox betaBox = new CheckBox { Text = "Show beta versions", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(12, 3, 3, 3), Enabled = false };
        private readonly Label versionLabel = new Label { AutoSize = true };
        private readonly GroupBox notesGroup = new GroupBox { Text = "Mod notes", Dock = DockStyle.Fill };
        private readonly TextBox notesBox = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        private readonly Button installButton = new Button { Text = "Install Latest Mod", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
        private readonly Button fileButton = new Button { Text = "Install From File...", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
        private readonly Button restoreButton = new Button { Text = "Restore Original Game", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
        private readonly ProgressBar progressBar = new ProgressBar { Dock = DockStyle.Fill, Maximum = 1000 };
        private readonly Label statusLabel = new Label { AutoSize = true, Text = " " };

        private GameInstall game;
        private List<ModRelease> all = new List<ModRelease>();        // newest first
        private List<ModRelease> releases = new List<ModRelease>();   // those in the list
        private bool? betas;                                           // the player's click on the box since the start
        private bool busy;
        private bool filling;
        private bool looked;                                           // GitHub has answered

        public MainForm()
        {
            Text = "Blank Project Mod Manager " + SelfUpdater.Current;
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(620, 500);
            Size = new Size(680, 600);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var folderRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true };
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            folderRow.Controls.Add(new Label { Text = "Launcher folder:", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            folderRow.Controls.Add(folderBox, 1, 0);
            folderRow.Controls.Add(browseButton, 2, 0);
            layout.Controls.Add(folderRow);

            var info = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 4) };
            info.Controls.Add(gameLabel);
            info.Controls.Add(modLabel);
            // The list grows to its font only once it is shown, after the row has taken its height.
            var versionRow = new TableLayoutPanel { AutoSize = true, MinimumSize = new Size(0, 32), ColumnCount = 3, Margin = new Padding(0, 6, 0, 4) };
            versionRow.Controls.Add(new Label { Text = "Mod version:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 4, 3, 0) }, 0, 0);
            versionRow.Controls.Add(versionBox, 1, 0);
            versionRow.Controls.Add(betaBox, 2, 0);
            info.Controls.Add(versionRow);
            info.Controls.Add(versionLabel);
            layout.Controls.Add(info);

            notesGroup.Controls.Add(notesBox);
            layout.Controls.Add(notesGroup);

            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 4) };
            buttons.Controls.AddRange(new Control[] { installButton, fileButton, restoreButton });
            layout.Controls.Add(buttons);

            var progressRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
            progressRow.Controls.Add(progressBar);
            progressRow.Controls.Add(statusLabel);
            layout.Controls.Add(progressRow);
            Controls.Add(layout);
            ListReleases();

            browseButton.Click += (s, e) => Browse();
            versionBox.SelectedIndexChanged += (s, e) => { if (!filling) RefreshState(); };
            betaBox.Click += (s, e) => ChooseBetas();
            installButton.Click += async (s, e) => await InstallChosen();
            fileButton.Click += async (s, e) => await InstallFromFile();
            restoreButton.Click += async (s, e) => await RestoreOriginal();
            Shown += async (s, e) => { SetFolder(LoadFolder()); await CheckReleases(); await UpdateManager(); };
            Task.Run(() => SelfUpdater.CleanUp(Application.ExecutablePath));
        }

        private static string LoadFolder()
        {
            try { if (File.Exists(SettingsPath)) return File.ReadAllText(SettingsPath).Trim(); } catch { }
            return GameInstall.DefaultLauncherFolder;
        }

        private void SetFolder(string folder)
        {
            folderBox.Text = folder;
            game = new GameInstall(folder);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                File.WriteAllText(SettingsPath, folder);
            }
            catch { }
            RefreshState();
        }

        private void Browse()
        {
            using (var dialog = new FolderBrowserDialog { Description = "Choose the Blank Project Launcher folder (the one with Blank Project Launcher.exe and the Game folder).", SelectedPath = folderBox.Text })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) SetFolder(dialog.SelectedPath);
            }
        }

        // Saved only when unticked: ticked is how it starts anyway.
        private void ChooseBetas()
        {
            betas = betaBox.Checked;
            try
            {
                if (betaBox.Checked) File.Delete(BetaPath);
                else File.WriteAllText(BetaPath, "Don't show beta versions");
            }
            catch { }
            ListReleases();
            versionBox.SelectedIndex = -1;   // the suggested one of the new list
            RefreshState();
        }

        private void ListReleases()
        {
            betaBox.Checked = betas ?? !File.Exists(BetaPath);
            releases = ModSource.Listed(all, betaBox.Checked);
        }

        private void RefreshState()
        {
            bool valid = game.LooksValid(out string why);
            if (!valid)
            {
                gameLabel.Text = "Game: not found. " + why;
                modLabel.Text = "Choose the Blank Project Launcher folder with Browse.";
            }
            else
            {
                string version = "?";
                try { version = GameInstall.ReadVersionFile(game.VersionFilePath).Version; } catch { }
                if (game.ModInstalled)
                {
                    InstallState state = null;
                    try { state = game.ReadState(); } catch { }
                    gameLabel.Text = "Game: version " + (state?.BaseVersion ?? "?") + " (the launcher sees " + version + " while the mod is installed)";
                    modLabel.Text = "Installed mod: " + (state == null ? "unknown" : $"{state.ModName} {state.ModVersion}, installed {state.InstalledAt}");
                }
                else
                {
                    gameLabel.Text = "Game: version " + version;
                    modLabel.Text = "Installed mod: none (original game)";
                }
            }
            FillVersions(valid);
            ModRelease chosen = Chosen;
            string problem = valid && chosen != null ? Problem(chosen) : null;
            versionLabel.ForeColor = problem == null ? SystemColors.ControlText : Color.Firebrick;
            versionLabel.Text = problem ?? (!valid ? " " : chosen != null ? Explain(chosen) : NoneText());
            notesGroup.Text = chosen == null ? "Mod notes" : "Notes for " + chosen.Title;
            notesBox.Text = chosen?.Notes?.Replace("**", "").Replace("`", "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine) ?? "";
            UpdateButtons(valid);
        }

        private ModRelease Chosen => versionBox.SelectedIndex >= 0 && versionBox.SelectedIndex < releases.Count ? releases[versionBox.SelectedIndex] : null;

        // The list keeps its choice; at first that is the suggested version.
        private void FillVersions(bool valid)
        {
            Version installed = valid ? Installed(out _) : null;
            var names = releases.Select(r =>
            {
                string note = string.Join(", ", new[] { ModSource.IsLatest(releases, r) ? "latest" : null, r.ModVersion.Equals(installed) ? "installed" : null }.Where(x => x != null));
                return r.ModVersion + (r.Beta ? " Beta" : " Stable") + (note == "" ? "" : " (" + note + ")");
            }).ToArray();
            int choice = versionBox.SelectedIndex >= 0 ? versionBox.SelectedIndex : releases.IndexOf(ModSource.Suggested(releases, installed));
            filling = true;
            versionBox.Items.Clear();
            versionBox.Items.AddRange(names);
            if (names.Length > 0) versionBox.SelectedIndex = Math.Min(choice, names.Length - 1);
            filling = false;
        }

        // The installed mod's version, and its record. The version is null if there is none, or if it is another mod
        // (from a file, with a version that is no number).
        private Version Installed(out InstallState state)
        {
            state = null;
            if (!game.ModInstalled) return null;
            try { state = game.ReadState(); } catch { return null; }
            return Version.TryParse(state?.ModVersion, out Version v) ? v : null;
        }

        // Why the chosen version can't go on now, or null if it can. Checked before anything is downloaded.
        private string Problem(ModRelease chosen)
        {
            if (game.ModInstalled)
            {
                Installed(out InstallState state);
                if (state == null) return "The record of the installed mod can't be read. Use the launcher's repair option, then try again.";
                if (chosen.GameVersion != state.BaseVersion)
                    return $"Made for game version {chosen.GameVersion ?? "?"}, but your installed mod is for {state.BaseVersion}." + Environment.NewLine
                        + "Click \"Restore Original Game\"" + (Newer(chosen.GameVersion, state.BaseVersion) ? ", update the game with the launcher, then install this one." : " first.");
                return chosen.IndexUrl == null ? "This version can only be installed on the original game. Click \"Restore Original Game\" first." : null;
            }
            string modFor = chosen.GameVersion, have = GameVersionText();
            if (have == null) return "The game's version couldn't be read. Use the launcher's repair option, then try again.";
            if (modFor == null || modFor == have) return null;
            string problem = $"Made for game version {modFor}, but your game is {have}." + Environment.NewLine;
            return problem + (Newer(have, modFor) ? $"A mod for {have} hasn't been released yet. Play the original game until it is." : "Update the game with the launcher first.");
        }

        private static bool Newer(string a, string b) => Version.TryParse(a, out Version x) && Version.TryParse(b, out Version y) && x > y;

        private string Explain(ModRelease chosen)
        {
            string about = "For game version " + (chosen.GameVersion ?? "?") + ". ";
            Version installed = Installed(out InstallState state);
            if (state != null && installed == null) return about + $"Replaces your installed mod ({state.ModName}).";
            if (installed == null) return about + (chosen.Small ? "" : $"{chosen.Size / 1048576.0:0} MB download.");
            int order = chosen.ModVersion.CompareTo(installed);
            return about + (order > 0 ? "Newer than your installed mod: only the parts that differ are downloaded."
                : order < 0 ? "Older than your installed mod: only the parts that differ are downloaded." + Environment.NewLine + "A battle you left unfinished may start over from its first wave."
                : "You have this version. Reinstalling puts right any missing or changed files.");
        }

        // No mod for the live game version: usually a game update has just come out.
        private string NoneText()
        {
            if (!looked) return " ";
            if (all.Count > 0) return "There is no stable version for the live game yet. Tick \"Show beta versions\" to see the betas.";
            if (ModSource.Live == null) return " ";
            return $"There is no mod for the live game version ({ModSource.Live}) yet." + Environment.NewLine
                + (game.ModInstalled ? "Click \"Restore Original Game\", update with the launcher and play the original game until there is." : "Play the original game until there is.");
        }

        private void UpdateButtons(bool valid)
        {
            ModRelease chosen = Chosen;
            installButton.Text = InstallText(valid, chosen);
            installButton.Enabled = !busy && valid && chosen != null && Problem(chosen) == null;
            versionBox.Enabled = !busy && releases.Count > 0;
            betaBox.Enabled = !busy && looked;
            fileButton.Enabled = !busy && valid && !game.ModInstalled;
            restoreButton.Enabled = !busy && valid && game.ModInstalled;
            browseButton.Enabled = !busy;
        }

        // The game's update notice and the release notes name "Update Mod" and "Install Latest Mod": the suggested version keeps them.
        private string InstallText(bool valid, ModRelease chosen)
        {
            Version installed = valid && chosen != null ? Installed(out _) : null;
            bool suggested = chosen == null || chosen == ModSource.Suggested(releases, installed);
            if (installed == null) return suggested ? "Install Latest Mod" : "Install " + chosen.ModVersion;
            int order = chosen.ModVersion.CompareTo(installed);
            return order == 0 ? "Reinstall " + chosen.ModVersion : order < 0 ? "Go Back to " + chosen.ModVersion : suggested ? "Update Mod" : "Update to " + chosen.ModVersion;
        }

        private async Task CheckReleases()
        {
            Status("Checking for mods...", 0);
            try
            {
                all = await ModSource.Recent(CancellationToken.None);
                looked = true;
                ListReleases();
                Status(all.Count == 0 && ModSource.Live == null ? "No published mod found." : " ", 0);
            }
            catch (Exception ex)
            {
                Status("Couldn't check for mods: " + ex.Message, 0);
            }
            RefreshState();
        }

        // At start: a newer mod manager on the latest release replaces this one and starts in its place.
        // If that fails (no write access to the folder, say), this one goes on working.
        private async Task UpdateManager()
        {
            if (busy || !SelfUpdater.IsNewer(ModSource.Manager)) return;
            busy = true;
            RefreshState();
            Status("Updating the mod manager to " + ModSource.Manager.Version + "...", 0);
            try
            {
                await SelfUpdater.Apply(ModSource.Manager, Application.ExecutablePath, CancellationToken.None);
                System.Diagnostics.Process.Start(Application.ExecutablePath);
                Application.Exit();
            }
            catch (Exception ex)
            {
                busy = false;
                RefreshState();
                Status("Couldn't update the mod manager: " + ex.Message, 0);
            }
        }

        private string GameVersionText()
        {
            try { return GameInstall.ReadVersionFile(game.VersionFilePath).Version; } catch { return null; }
        }

        private async Task InstallChosen()
        {
            ModRelease chosen = Chosen;
            if (chosen == null) return;
            // The game may have changed since the window was drawn (the launcher updated it, say).
            string problem = Problem(chosen);
            if (problem != null)
            {
                RefreshState();
                MessageBox.Show(this, problem, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            await Run(async () =>
            {
                await StillLive(chosen);
                if (game.ModInstalled)
                {
                    string updated = await Task.Run(() => ModUpdater.Update(game, chosen, Status));
                    await CleanUp(chosen);
                    return updated;
                }
                const string done = "The mod is installed. Start the game from the launcher as usual.\n\nWhen a game update comes out, the game will tell you; come back here and click \"Restore Original Game\" before updating.";
                if (chosen.Small)
                {
                    await Task.Run(() => ModUpdater.Install(game, chosen, Status));
                    await CleanUp(chosen);
                    return done;
                }
                string path = await ModSource.Download(chosen.AssetName, chosen.DownloadUrl, chosen.Size, p => Status("Downloading " + chosen.AssetName + "...", p), CancellationToken.None);
                await Task.Run(() => ModInstaller.Install(game, path, Status));
                return done;
            });
            if (ModSource.Live != null && chosen.GameVersion != ModSource.Live) await CheckReleases();
        }

        // Downloads saved for mods that can't be used any more.
        private Task CleanUp(ModRelease chosen)
        {
            Status("Removing old downloads...", 1);
            return Task.Run(() => ModCache.CleanUp(chosen, ModSource.Live));
        }

        // The game may have been updated since the list was made.
        private async Task StillLive(ModRelease chosen)
        {
            Status("Checking the live game version...", 0);
            await ModSource.CheckLive(CancellationToken.None);
            if (ModSource.Live != null && chosen.GameVersion != ModSource.Live)
                throw new ModException($"The live game is now version {ModSource.Live}, but this mod is for {chosen.GameVersion ?? "?"}, so it couldn't connect. Nothing was changed.");
        }

        private async Task InstallFromFile()
        {
            string path;
            using (var dialog = new OpenFileDialog { Filter = "Blank Project mod (*.bpmod)|*.bpmod|All files|*.*", Title = "Choose a mod package" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                path = dialog.FileName;
            }
            await Run(async () =>
            {
                await Task.Run(() => ModInstaller.Install(game, path, Status));
                return "The mod is installed. Start the game from the launcher as usual.";
            });
        }

        private async Task RestoreOriginal()
        {
            if (MessageBox.Show(this, "Put the original game files back and remove the mod?", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            await Run(() => Task.Run(() => ModInstaller.Restore(game, Status)));
        }

        private async Task Run(Func<Task<string>> work)
        {
            busy = true;
            UpdateButtons(true);
            try
            {
                string done = await work();
                MessageBox.Show(this, done, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (UnauthorizedAccessException ex)
            {
                MessageBox.Show(this, "Windows didn't allow changing a game file:\n" + ex.Message + "\n\nTry running the mod manager as administrator.", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex is ModException ? ex.Message : ex.ToString(), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                busy = false;
                Status(" ", 0);
                RefreshState();
            }
        }

        private void Status(string text, double fraction)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => Status(text, fraction))); return; }
            statusLabel.Text = text;
            progressBar.Value = (int)(Math.Max(0, Math.Min(1, fraction)) * progressBar.Maximum);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
