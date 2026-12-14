using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private readonly GitHubUpdates releaseUpdates;
        private readonly Action<string, Uri, string> launchUpdate;
        private readonly string updateDownloadRoot;
        private readonly CancellationTokenSource updateLifetime = new CancellationTokenSource();
        private readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer { Interval = 6 * 60 * 60 * 1000 };
        private readonly Button installUpdate = Theme.Button("Install update", false);
        private readonly Version currentVersion = typeof(MainForm).Assembly.GetName().Version;
        private ToolStripMenuItem trayCheckForUpdates;
        private ToolStripMenuItem trayInstallUpdate;
        private UpdateRelease availableUpdate;
        private bool checkingUpdates;

        private void AddUpdateMenuItems(ContextMenuStrip menu)
        {
            trayCheckForUpdates = (ToolStripMenuItem)menu.Items.Add("Check for updates", null, async (sender, args) =>
            {
                RestoreWindow();
                await CheckForUpdatesAsync(true);
            });
            trayInstallUpdate = (ToolStripMenuItem)menu.Items.Add("Install update", null, async (sender, args) =>
            {
                RestoreWindow();
                await RunAsync(InstallUpdateAsync);
            });
            trayInstallUpdate.Visible = false;
        }

        private Control CreateStatusRow()
        {
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), ColumnCount = 2, RowCount = 1 };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            installUpdate.Margin = new Padding(8, 2, 0, 0);
            installUpdate.Visible = false;
            installUpdate.Click += async (sender, args) => await RunAsync(InstallUpdateAsync);
            footer.Controls.Add(status, 0, 0);
            footer.Controls.Add(installUpdate, 1, 0);
            return footer;
        }

        private void UpdateInstallerAvailability()
        {
            bool offered = availableUpdate != null;
            bool running = state.ActiveTimer != null;
            trayCheckForUpdates.Enabled = !busy && !checkingUpdates;
            trayInstallUpdate.Visible = offered;
            trayInstallUpdate.Enabled = offered && !running && !busy && !checkingUpdates;
            installUpdate.Visible = offered;
            installUpdate.Enabled = trayInstallUpdate.Enabled;
            if (offered)
            {
                string version = "v" + availableUpdate.Version.ToString(3);
                trayInstallUpdate.Text = "Install update " + version;
                installUpdate.Text = running ? version + " available after stopping" : trayInstallUpdate.Text;
            }
        }

        private async Task CheckForUpdatesAsync(bool requested)
        {
            if (checkingUpdates || exited)
                return;

            checkingUpdates = true;
            UpdateInstallerAvailability();
            if (requested)
                SetStatus("Checking GitHub Releases…");

            CancellationToken lifetime = updateLifetime.Token;
            try
            {
                UpdateRelease found = await releaseUpdates.FindAsync(currentVersion, lifetime);
                if (lifetime.IsCancellationRequested || exited || IsDisposed)
                    return;

                bool newlyFound = found != null && (availableUpdate == null || availableUpdate.Version != found.Version);
                availableUpdate = found;
                if (requested)
                {
                    if (found == null)
                        SetStatus("The tracker is up to date (v" + currentVersion.ToString(3) + ").");
                    else if (state.ActiveTimer != null)
                        SetStatus("An update is available. Stop the timer before installing it.");
                    else
                        SetStatus("An update is available.");
                }
                else if (newlyFound && !Visible)
                {
                    tray.ShowBalloonTip(4000, "Tracker update v" + found.Version.ToString(3),
                        "Open the tracker when you’re ready to install the update.", ToolTipIcon.Info);
                }
            }
            catch (Exception error)
            {
                if (requested && !lifetime.IsCancellationRequested && !exited && !IsDisposed)
                    SetStatus(error.Message, true);
            }
            finally
            {
                checkingUpdates = false;
                if (!lifetime.IsCancellationRequested && !exited && !IsDisposed)
                    UpdateInstallerAvailability();
            }
        }

        private async Task InstallUpdateAsync()
        {
            UpdateRelease release = availableUpdate;
            if (release == null || state.ActiveTimer != null)
                return;

            string version = "v" + release.Version.ToString(3);
            var answer = MessageBox.Show(this,
                "Install " + version + "? The tracker will close when Windows Setup opens.",
                "Install tracker update", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
                return;

            SetStatus("Downloading update " + version + "…");
            string directory = Path.Combine(updateDownloadRoot, "simplicate-tracker-update-" + Guid.NewGuid().ToString("N"));
            CancellationToken lifetime = updateLifetime.Token;
            string installer = null;
            bool started = false;
            try
            {
                installer = await releaseUpdates.DownloadInstallerAsync(release, directory, lifetime);
                if (lifetime.IsCancellationRequested || exited || IsDisposed)
                    return;

                SetStatus("Opening Windows Setup for " + version + "…");
                launchUpdate(installer, release.DownloadUrl, release.Sha256);
                started = true;
                exited = true;
                Close();
            }
            finally
            {
                if (!started)
                {
                    try
                    {
                        if (installer != null)
                            File.Delete(installer);
                        if (Directory.Exists(directory))
                            Directory.Delete(directory);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
    }
}
