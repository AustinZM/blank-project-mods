using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BPModManager
{
    public class MainForm : Form
    {
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Blank Project Mod Manager", "launcher-folder.txt");

        private readonly TextBox folderBox = new TextBox { Dock = DockStyle.Fill, ReadOnly = true };
        private readonly Button browseButton = new Button { Text = "Browse...", AutoSize = true };
        private readonly Label gameLabel = new Label { AutoSize = true };
        private readonly Label modLabel = new Label { AutoSize = true };
        private readonly Label latestLabel = new Label { AutoSize = true };
        private readonly TextBox notesBox = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        private readonly Button installButton = new Button { Text = "Install Latest Mod", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
        private readonly Button fileButton = new Button { Text = "Install From File...", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
        private readonly Button restoreButton = new Button { Text = "Restore Original Game", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
        private readonly ProgressBar progressBar = new ProgressBar { Dock = DockStyle.Fill, Maximum = 1000 };
        private readonly Label statusLabel = new Label { AutoSize = true, Text = " " };

        private GameInstall game;
        private ModRelease latest;
        private bool busy;

        public MainForm()
        {
            Text = "Blank Project Mod Manager " + SelfUpdater.Current;
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(620, 460);
            Size = new Size(680, 520);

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
            info.Controls.Add(latestLabel);
            layout.Controls.Add(info);

            var notesGroup = new GroupBox { Text = "Mod notes", Dock = DockStyle.Fill };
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

            browseButton.Click += (s, e) => Browse();
            installButton.Click += async (s, e) => await InstallLatest();
            fileButton.Click += async (s, e) => await InstallFromFile();
            restoreButton.Click += async (s, e) => await RestoreOriginal();
            Shown += async (s, e) => { SetFolder(LoadFolder()); await CheckLatest(); await UpdateManager(); };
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
            latestLabel.Text = latest == null ? "Latest mod: (not loaded)" : $"Latest mod: {latest.Title} for game {latest.GameVersion ?? "?"}" + (latest.Small ? "" : $" ({latest.Size / 1048576.0:0} MB download)");
            string mismatch = valid && latest != null && !game.ModInstalled ? LatestMismatch() : null;
            latestLabel.ForeColor = mismatch == null ? SystemColors.ControlText : Color.Firebrick;
            if (mismatch != null) latestLabel.Text += Environment.NewLine + "Doesn't match your game: " + GameVersionText() + ".";
            if (valid && UpdateAvailable()) latestLabel.Text += Environment.NewLine + "An update for your installed mod: only the changed parts are downloaded.";
            notesBox.Text = latest?.Notes?.Replace("**", "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine) ?? "";
            UpdateButtons(valid);
        }

        private void UpdateButtons(bool valid)
        {
            bool update = valid && UpdateAvailable();
            installButton.Text = update ? "Update Mod" : "Install Latest Mod";
            installButton.Enabled = !busy && valid && latest != null && (!game.ModInstalled || update);
            fileButton.Enabled = !busy && valid && !game.ModInstalled;
            restoreButton.Enabled = !busy && valid && game.ModInstalled;
            browseButton.Enabled = !busy;
        }

        private async Task CheckLatest()
        {
            Status("Checking for mods...", 0);
            try
            {
                latest = await ModSource.Latest(CancellationToken.None);
                Status(latest == null ? "No published mod found." : " ", 0);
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

        // The latest release is a newer version of the installed mod, for the same game version, and
        // publishes the index that small updates need.
        private bool UpdateAvailable()
        {
            if (latest?.IndexUrl == null || latest.ModVersion == null || !game.ModInstalled) return false;
            try
            {
                InstallState state = game.ReadState();
                return latest.GameVersion == state.BaseVersion && Version.TryParse(state.ModVersion, out Version installed) && latest.ModVersion > installed;
            }
            catch { return false; }
        }

        private string GameVersionText()
        {
            try { return GameInstall.ReadVersionFile(game.VersionFilePath).Version; } catch { return null; }
        }

        // Why the latest mod can't go on this game, or null if it can. Checked before anything is downloaded.
        private string LatestMismatch()
        {
            string modFor = latest.GameVersion;
            if (modFor == null) return null;
            string gameVersion = GameVersionText();
            if (gameVersion == null) return "The game's version couldn't be read. Use the launcher's repair option, then try again.";
            if (gameVersion == modFor) return null;
            bool gameNewer = Version.TryParse(gameVersion, out Version g) && Version.TryParse(modFor, out Version m) && g > m;
            return gameNewer
                ? $"The latest mod is made for game version {modFor}, but your game is {gameVersion}.\n\nA mod for {gameVersion} hasn't been released yet. Play the original game until it is, then click \"Install Latest Mod\" again."
                : $"The latest mod is made for game version {modFor}, but your game is {gameVersion}.\n\nUpdate the game with the launcher first, then come back and click \"Install Latest Mod\".";
        }

        private async Task InstallLatest()
        {
            if (latest == null) return;
            if (game.ModInstalled)
            {
                if (UpdateAvailable()) await Run(() => Task.Run(() => ModUpdater.Update(game, latest, Status)));
                return;
            }
            string mismatch = LatestMismatch();
            if (mismatch != null)
            {
                MessageBox.Show(this, mismatch, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            await Run(async () =>
            {
                const string done = "The mod is installed. Start the game from the launcher as usual.\n\nWhen a game update comes out, the game will tell you; come back here and click \"Restore Original Game\" before updating.";
                if (latest.Small)
                {
                    await Task.Run(() => ModUpdater.Install(game, latest, Status));
                    return done;
                }
                string path = await ModSource.Download(latest.AssetName, latest.DownloadUrl, latest.Size, p => Status("Downloading " + latest.AssetName + "...", p), CancellationToken.None);
                await Task.Run(() => ModInstaller.Install(game, path, Status));
                return done;
            });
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
