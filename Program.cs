using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Simplicate Time Tracker")]
[assembly: System.Reflection.AssemblyDescription("Windows tray time tracker for Simplicate")]
[assembly: System.Reflection.AssemblyProduct("Simplicate Time Tracker")]
[assembly: System.Reflection.AssemblyVersion("1.3.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.3.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace SimplicateTracker
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            try
            {
                bool firstInstance;
                // Open the signal before taking the mutex so launches during startup can queue an activation.
                using (var activation = new WindowActivation())
                using (var instance = new Mutex(true, @"Local\Simplicate.TimeTracker.App", out firstInstance))
                {
                    if (!firstInstance)
                    {
                        activation.Signal();
                        return;
                    }

                    try
                    {
                        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimplicateTimeTracker");
                        var store = new TrackerStore(directory);
                        TrackerState state = store.Load();
                        using (var form = new MainForm(store, state))
                        {
                            form.Shown += (sender, args) => activation.Listen(form, form.RestoreWindow);
                            Application.Run(form);
                        }
                    }
                    finally
                    {
                        activation.Dispose();
                        instance.ReleaseMutex();
                    }
                }
            }
            catch (Exception error)
            {
                MessageBox.Show("The time tracker could not open. " + error.Message,
                    "Simplicate Time Tracker", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
