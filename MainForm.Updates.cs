using System;
using System.Diagnostics;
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
        private readonly DispatcherTimer updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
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
            bool running = state.ActiveTimer != null;
            trayCheckForUpdates.IsEnabled = !busy && !checkingUpdates;
            trayInstallUpdate.IsVisible = offered;
            trayInstallUpdate.IsEnabled = offered && !running && !busy && !checkingUpdates;
            installUpdate.IsVisible = offered;
            installUpdate.IsEnabled = trayInstallUpdate.IsEnabled;
            if (offered)
            {
                string version = "v" + availableUpdate.Version.ToString(3);
                trayInstallUpdate.Header = "Install update " + version;
                installUpdate.Content = running ? version + " available after stopping" : trayInstallUpdate.Header;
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
                    else if (state.ActiveTimer != null)
                        SetStatus("An update is available. Stop the timer before installing it.");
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

        private static async Task OpenMacUpdateAsync(string path, CancellationToken token)
        {
            // Validate Apple's notarization ticket before opening the verified release image in Finder.
            var assess = new ProcessStartInfo("/usr/sbin/spctl")
            {
                UseShellExecute = false,
                ArgumentList = { "--assess", "--type", "open", "--context", "context:primary-signature", path }
            };
            using var check = Process.Start(assess);
            if (check == null)
                throw new InvalidOperationException("macOS could not start the disk image check.");
            await check.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(30));
            if (check.ExitCode != 0)
                throw new InvalidOperationException("macOS could not verify the downloaded disk image.");

            using var open = Process.Start(new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false, ArgumentList = { path } });
            if (open == null)
                throw new InvalidOperationException("macOS could not start Finder.");
            await open.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(15));
            if (open.ExitCode != 0)
                throw new InvalidOperationException("macOS could not open the downloaded disk image.");
        }

        private async Task InstallUpdateAsync()
        {
            UpdateRelease release = availableUpdate;
            if (release == null || state.ActiveTimer != null)
                return;

            string version = "v" + release.Version.ToString(3);
            string instructions = OperatingSystem.IsMacOS()
                ? "The tracker will close. Drag the new app into Applications and choose Replace."
                : "The tracker will close when Windows Setup opens.";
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

                SetStatus("Opening the installer for " + version + "…");
                if (launchUpdate != null)
                    launchUpdate(installer, release.DownloadUrl, release.Sha256);
                else if (OperatingSystem.IsWindows())
                    WindowsUpdateInstaller.Start(installer, release.DownloadUrl, release.Sha256);
                else
                    await OpenMacUpdateAsync(installer, lifetime);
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
