using System;
using System.IO;
using System.Xml.Linq;
using Microsoft.Win32;

namespace SimplicateTracker
{
    internal static class LoginStartup
    {
        internal const string Argument = "--startup";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "SimplicateTimeTracker";
        private const string AgentLabel = "com.github.DjimSchaap.simplicate-tracker.login";
        private static string AgentPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "LaunchAgents", AgentLabel + ".plist");

        internal static string Read()
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(RunName) as string;
            }
            if (OperatingSystem.IsMacOS() && File.Exists(AgentPath))
                return File.ReadAllText(AgentPath);
            return null;
        }

        internal static string Registration()
        {
            string executable = Environment.ProcessPath;
            if (string.IsNullOrEmpty(executable) || Path.GetFileNameWithoutExtension(executable) == "dotnet")
                throw new InvalidOperationException("Open the installed tracker to enable automatic startup.");
            if (OperatingSystem.IsWindows())
            {
                string command = "\"" + executable + "\" " + Argument;
                if (command.Length > 260)
                    throw new InvalidOperationException("The tracker path is too long for Windows sign-in. Install it in a shorter path.");
                return command;
            }
            if (!OperatingSystem.IsMacOS())
                throw new PlatformNotSupportedException("Automatic startup requires Windows or macOS.");
            if (executable.StartsWith("/Volumes/", StringComparison.Ordinal) || executable.Contains("/AppTranslocation/"))
                throw new InvalidOperationException("Move the tracker into Applications and reopen it before enabling automatic startup.");
            return MacAgent(executable);
        }

        internal static string MacAgent(string executable)
        {
            return new XElement("plist", new XAttribute("version", "1.0"),
                new XElement("dict",
                    new XElement("key", "Label"), new XElement("string", AgentLabel),
                    new XElement("key", "ProgramArguments"),
                    new XElement("array", new XElement("string", executable), new XElement("string", Argument)),
                    new XElement("key", "RunAtLoad"), new XElement("true"),
                    new XElement("key", "LimitLoadToSessionType"), new XElement("string", "Aqua"))).ToString();
        }

        internal static void Write(string registration)
        {
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (registration == null)
                    key.DeleteValue(RunName, throwOnMissingValue: false);
                else
                    key.SetValue(RunName, registration, RegistryValueKind.String);
                return;
            }

            if (!OperatingSystem.IsMacOS())
                throw new PlatformNotSupportedException("Automatic startup requires Windows or macOS.");
            if (registration == null)
            {
                File.Delete(AgentPath);
                return;
            }
            string directory = Path.GetDirectoryName(AgentPath);
            Directory.CreateDirectory(directory);
            string staged = Path.Combine(directory, Path.GetRandomFileName());
            try
            {
                File.WriteAllText(staged, registration);
                File.Move(staged, AgentPath, true);
            }
            finally
            {
                File.Delete(staged);
            }
        }
    }
}
