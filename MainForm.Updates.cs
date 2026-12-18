using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private readonly GitHubUpdates releaseUpdates;
        private readonly Action<string, Uri, string> launchUpdate;
        private readonly string updateDownloadRoot;
        private readonly CancellationTokenSource updateLifetime = new CancellationTokenSource();
        private readonly DispatcherTimer updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        private readonly Version currentVersion = typeof(MainForm).Assembly.GetName().Version;
        private NativeMenuItem trayCheckForUpdates;
        private NativeMenuItem trayInstallUpdate;
        private UpdateRelease availableUpdate;
        private bool checkingUpdates;

        private void AddUpdateMenuItems(NativeMenu menu)
        {
            trayCheckForUpdates = new NativeMenuItem("Check for updates");
            trayCheckForUpdates.Click += async (_, _) =>
            {
                RestoreWindow();
                SetSimpleMode(false);
                await CheckForUpdatesAsync(true);
            };
            trayInstallUpdate = new NativeMenuItem("Install update");
            trayInstallUpdate.Click += async (_, _) =>
            {
                RestoreWindow();
                await RunAsync(InstallUpdateAsync);
            };
            menu.Add(trayCheckForUpdates);
            menu.Add(trayInstallUpdate);
            installUpdate.Click += async (_, _) => await RunAsync(InstallUpdateAsync);
        }

        private void UpdateInstallerAvailability()
        {
            bool offered = availableUpdate != null;
            trayCheckForUpdates.IsEnabled = !busy && !checkingUpdates;
            trayInstallUpdate.IsVisible = offered;
            trayInstallUpdate.IsEnabled = offered && !busy && !checkingUpdates;
            installUpdate.IsVisible = offered;
            installUpdate.IsEnabled = trayInstallUpdate.IsEnabled;
            if (offered)
            {
                string version = "v" + availableUpdate.Version.ToString(3);
                trayInstallUpdate.Header = (OperatingSystem.IsMacOS() ? "Download DMG " : "Install update ") + version;
                installUpdate.Content = trayInstallUpdate.Header;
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
                if (lifetime.IsCancellationRequested || exited)
                    return;

                availableUpdate = found;
                if (requested)
                {
                    if (found == null)
                        SetStatus("The tracker is up to date (v" + currentVersion.ToString(3) + ").");
                    else if (OperatingSystem.IsMacOS())
                        await OpenMacDownloadAsync(found);
                    else
                        SetStatus("An update is available.");
                }
            }
            catch (Exception error)
            {
                if (requested && !lifetime.IsCancellationRequested && !exited)
                    SetStatus(error.Message, true);
            }
            finally
            {
                checkingUpdates = false;
                if (!lifetime.IsCancellationRequested && !exited)
                    UpdateInstallerAvailability();
            }
        }

        private async Task OpenMacDownloadAsync(UpdateRelease release)
        {
            // GitHubUpdates validates the repository, tag and architecture-specific URL.
            if (!await Launcher.LaunchUriAsync(release.DownloadUrl))
                throw new InvalidOperationException("Could not open the DMG in your browser. Download it from GitHub Releases.");
            if (!exited)
                SetStatus("Check your browser for the DMG. Quit the tracker, replace it in Applications and reopen it. Running timers keep counting.");
        }

        private async Task InstallUpdateAsync()
        {
            UpdateRelease release = availableUpdate;
            if (release == null || checkingUpdates || exited)
                return;

            if (OperatingSystem.IsMacOS())
            {
                await OpenMacDownloadAsync(release);
                return;
            }

            string version = "v" + release.Version.ToString(3);
            string instructions = "The tracker will close when Windows Setup opens.";
            if (state.ActiveTimer != null)
                instructions += " Your timer will keep counting. Reopen the tracker after setup to continue.";
            if (!await Prompt.ShowAsync(this, "Install " + version + "? " + instructions, "Install tracker update", confirm: true))
                return;

            SetStatus("Downloading update " + version + "…");
            string directory = Path.Combine(updateDownloadRoot, "simplicate-tracker-update-" + Guid.NewGuid().ToString("N"));
            CancellationToken lifetime = updateLifetime.Token;
            string installer = null;
            bool installerStarted = false;
            try
            {
                installer = await releaseUpdates.DownloadInstallerAsync(release, directory, lifetime);
                if (lifetime.IsCancellationRequested || exited)
                    return;

                if (state.ActiveTimer != null)
                    store.Save(state);

                SetStatus("Opening the installer for " + version + "…");
                if (launchUpdate != null)
                    launchUpdate(installer, release.DownloadUrl, release.Sha256);
                else if (OperatingSystem.IsWindows())
                    WindowsUpdateInstaller.Start(installer, release.DownloadUrl, release.Sha256);
                else
                    throw new PlatformNotSupportedException("The update installer requires Windows.");
                installerStarted = true;
                exited = true;
                Close();
            }
            finally
            {
                if (!installerStarted)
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
