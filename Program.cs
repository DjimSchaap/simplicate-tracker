using System;
using System.IO;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;

namespace SimplicateTracker
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // Keep the 1.x activation event and mutex so pinned Windows shortcuts reopen the running tracker.
            using var activation = OperatingSystem.IsWindows() ? new WindowActivation() : null;
            string name = OperatingSystem.IsWindows() ? @"Local\Simplicate.TimeTracker.App" : "Simplicate.TimeTracker." + Environment.UserName;
            using var instance = new Mutex(true, name, out bool firstInstance);
            bool startHidden = Array.IndexOf(args, LoginStartup.Argument) >= 0;
            if (!firstInstance)
            {
                if (OperatingSystem.IsWindows() && !startHidden)
                    activation.Signal();
                return 0;
            }

            try
            {
                return AppBuilder.Configure(() => new App(activation, startHidden))
                    .UsePlatformDetect()
                    .StartWithClassicDesktopLifetime(args);
            }
            finally
            {
                instance.ReleaseMutex();
            }
        }
    }

    internal sealed partial class App : Application
    {
        private readonly WindowActivation activation;
        private readonly bool startHidden;

        internal App(WindowActivation activation, bool startHidden = false)
        {
            this.activation = activation;
            this.startHidden = startHidden;
        }

        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        public override void OnFrameworkInitializationCompleted()
        {
            var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime;
            try
            {
                string root = OperatingSystem.IsMacOS()
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
                    : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var store = new TrackerStore(Path.Combine(root, "SimplicateTimeTracker"));
                var state = store.Load();
                ThemePalette.Apply(state.Appearance);
                var window = new MainForm(store, state);
                if (startHidden && state.Settings != null)
                {
                    // The desktop lifetime shows MainWindow automatically before the dispatcher starts.
                    Dispatcher.UIThread.Post(async () =>
                    {
                        desktop.MainWindow = window;
                        await window.InitializeTrackerAsync();
                    });
                }
                else
                {
                    desktop.MainWindow = window;
                }
                if (OperatingSystem.IsWindows())
                    activation.Listen(window.RestoreWindow);
                if (this.TryGetFeature<IActivatableLifetime>() is { } lifetime)
                {
                    lifetime.Activated += (_, args) =>
                    {
                        if (args.Kind == ActivationKind.Reopen)
                            window.RestoreWindow();
                    };
                }
            }
            catch (Exception error)
            {
                desktop.MainWindow = Prompt.Create("The tracker could not open. " + error.Message, "Simplicate Time Tracker");
            }
            base.OnFrameworkInitializationCompleted();
        }
    }
}
