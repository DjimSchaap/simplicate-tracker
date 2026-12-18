using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace SimplicateTracker
{
    internal abstract class TrackerDialog : Window
    {
        private readonly TextBlock message = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        private readonly Button cancel = new Button { Content = "Cancel", IsCancel = true };
        protected readonly StackPanel Fields = new StackPanel { Spacing = 12 };
        protected readonly Button SaveButton = new Button { IsDefault = true, Classes = { "accent" } };

        protected TrackerDialog(string title, double width, string saveText)
        {
            Title = title;
            Width = width;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            CanResize = false;
            ShowInTaskbar = false;
            SaveButton.Content = saveText;
            cancel.Click += (sender, args) => Close(false);
            Closing += (sender, args) =>
            {
                if (!Fields.IsEnabled && args.CloseReason == WindowCloseReason.WindowClosing)
                    args.Cancel = true;
            };

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Spacing = 8,
                Children = { cancel, SaveButton }
            };
            var heading = new TextBlock { Text = title, FontSize = 21, FontWeight = FontWeight.SemiBold };
            ThemePalette.SetText(heading, "Heading");
            Content = new ScrollViewer
            {
                Content = new StackPanel
                {
                    Margin = new Thickness(24),
                    Spacing = 14,
                    Children =
                    {
                        heading,
                        Fields,
                        message,
                        actions
                    }
                }
            };
        }

        protected static StackPanel Field(string title, Control field)
        {
            Accessibility.NameEditor(field, title);
            var caption = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            ThemePalette.SetText(caption, "Muted");
            return new StackPanel
            {
                Spacing = 5,
                Children = { caption, field }
            };
        }

        protected void AddTimeFields(TextBox startTime, TextBox endTime, string hint = "24-hour time · End at 00:00 for midnight")
        {
            var times = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
            var startField = Field("Start time", startTime);
            var endField = Field("End time", endTime);
            AutomationProperties.SetHelpText(startTime, hint);
            AutomationProperties.SetHelpText(endTime, hint);
            startField.Margin = new Thickness(0, 0, 12, 0);
            Grid.SetColumn(endField, 1);
            times.Children.Add(startField);
            times.Children.Add(endField);
            Fields.Children.Add(times);
            Fields.Children.Add(new TextBlock { Text = hint, FontSize = 13, TextWrapping = TextWrapping.Wrap });
            Opened += (_, _) => startTime.Focus(NavigationMethod.Tab);
        }

        protected void SetBusy(bool busy)
        {
            Fields.IsEnabled = SaveButton.IsEnabled = cancel.IsEnabled = !busy;
        }

        protected void SetMessage(string text, bool error = false) => Accessibility.SetStatus(message, text, error);

        protected void ShowError(Control field, string text)
        {
            field.Focus(NavigationMethod.Tab);
            SetMessage(text, true);
        }

        protected bool ReadTimeRange(TextBox startTime, TextBox endTime, out TimeSpan start, out TimeSpan end)
        {
            bool validStart = TryClock(startTime.Text?.Trim(), false, out start);
            bool validEnd = TryClock(endTime.Text?.Trim(), true, out end);
            if (!validStart || !validEnd)
            {
                ShowError(validStart ? endTime : startTime, "Enter both times in 24-hour format, such as 09:00 and 10:30.");
                return false;
            }
            if (end <= start)
            {
                ShowError(endTime, "End time must be after start time on this date.");
                return false;
            }
            return true;
        }

        internal static bool TryClock(string value, bool isEnd, out TimeSpan time)
        {
            DateTime parsed;
            bool valid = DateTime.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed);
            time = valid && isEnd && parsed.TimeOfDay == TimeSpan.Zero ? TimeSpan.FromDays(1) : parsed.TimeOfDay;
            return valid;
        }
    }

    internal sealed class SettingsDialog : TrackerDialog
    {
        private readonly TextBox tenant = new TextBox { Watermark = "company.simplicate.app" };
        private readonly TextBox key = new TextBox();
        private readonly TextBox secret = new TextBox { PasswordChar = '●' };
        private readonly AutoCompleteBox employee = new AutoCompleteBox
        {
            FilterMode = AutoCompleteFilterMode.Contains,
            MinimumPrefixLength = 0,
            MaxDropDownHeight = 220
        };
        private readonly CheckBox roundToFiveMinutes = new CheckBox
        {
            Content = "Round time entries to the nearest 5 minutes"
        };
        private readonly ComboBox appearance = new ComboBox
        {
            ItemsSource = new[] { "System default", "Light", "Dark" },
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        private readonly NumericUpDown dailyTarget = new NumericUpDown
        {
            Minimum = 0.25m, Maximum = 24m, Increment = 0.25m, FormatString = "0.##",
            ParsingNumberStyle = NumberStyles.AllowDecimalPoint
        };
        private readonly CheckBox startup = new CheckBox { Content = "Start with computer (minimized)" };
        private readonly string originalStartup;

        internal ConnectionSettings Settings { get; private set; }
        internal bool RoundToFiveMinutes { get { return roundToFiveMinutes.IsChecked == true; } }
        internal string Appearance => appearance.SelectedIndex == 0 ? null : appearance.SelectedItem as string;
        internal decimal DailyTargetHours => dailyTarget.Value.Value;

        internal SettingsDialog(ConnectionSettings existing, bool roundAutomatically = false,
            string currentAppearance = null, decimal? dailyTargetHours = null)
            : base(existing == null ? "Connect to Simplicate" : "Tracker settings", 540, "Save settings")
        {
            roundToFiveMinutes.IsChecked = roundAutomatically;
            appearance.SelectedItem = currentAppearance is "Light" or "Dark" ? currentAppearance : "System default";
            dailyTarget.Value = dailyTargetHours ?? 8m;
            try
            {
                originalStartup = LoginStartup.Read();
                startup.IsChecked = originalStartup != null;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException)
            {
                startup.IsEnabled = false;
                startup.Content = "Start with computer is unavailable for this account";
            }
            if (existing != null)
            {
                tenant.Text = existing.Tenant;
                key.Text = existing.Key;
                secret.Text = existing.Secret;
                var previousEmployee = new Employee { Id = existing.EmployeeId, Name = existing.EmployeeName };
                employee.ItemsSource = new[] { previousEmployee };
                employee.SelectedItem = previousEmployee;
            }

            var lookup = new Button { Content = "Find employees", Margin = new Thickness(8, 0, 0, 0) };
            var employeeControls = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            Accessibility.NameEditor(employee, "Simplicate employee");
            Grid.SetColumn(lookup, 1);
            employeeControls.Children.Add(employee);
            employeeControls.Children.Add(lookup);

            Fields.Children.Add(Field("Simplicate workspace", tenant));
            Fields.Children.Add(Field("API key", key));
            Fields.Children.Add(Field("API secret", secret));
            Fields.Children.Add(Field("Employee name or ID", employeeControls));
            var preferences = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*") };
            var theme = Field("Appearance", appearance);
            theme.Margin = new Thickness(0, 0, 12, 0);
            var target = Field("Daily hours if schedule is unavailable", dailyTarget);
            Grid.SetColumn(target, 1);
            preferences.Children.Add(theme);
            preferences.Children.Add(target);
            Fields.Children.Add(preferences);
            Fields.Children.Add(new StackPanel { Children = { roundToFiveMinutes, startup } });
            SetMessage("Use your own Simplicate API key and secret.");

            Opened += (_, _) => tenant.Focus(NavigationMethod.Tab);
            tenant.PropertyChanged += ConnectionChanged;
            key.PropertyChanged += ConnectionChanged;
            secret.PropertyChanged += ConnectionChanged;
            lookup.Click += async (sender, args) => await FindEmployeesAsync();
            SaveButton.Click += (sender, args) => Complete();
        }

        internal void SavePreferences(Action saveState)
        {
            bool enabled = startup.IsChecked == true;
            bool changed = startup.IsEnabled && enabled != (originalStartup != null);
            if (changed)
                LoginStartup.Write(enabled ? LoginStartup.Registration() : null);
            try
            {
                saveState();
            }
            catch
            {
                if (changed)
                    LoginStartup.Write(originalStartup);
                throw;
            }
            ThemePalette.Apply(Appearance);
        }

        private void ConnectionChanged(object sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property != TextBox.TextProperty || employee.ItemsSource == null)
                return;
            employee.SelectedItem = null;
            employee.ItemsSource = null;
            employee.Text = string.Empty;
        }

        private async Task FindEmployeesAsync()
        {
            if (!ReadConnection(out string host))
                return;

            bool showResults;
            SetBusy(true);
            SetMessage("Looking up employees…");
            try
            {
                using (var api = new SimplicateApi(host, key.Text.Trim(), secret.Text.Trim()))
                {
                    var employees = await api.GetEmployeesAsync();
                    employee.SelectedItem = null;
                    employee.Text = string.Empty;
                    employee.ItemsSource = employees;
                    showResults = employees.Count > 1;
                    if (employees.Count == 1)
                        employee.SelectedItem = employees[0];
                    if (employees.Count == 0)
                        SetMessage("No employees were returned. Enter your Simplicate employee ID.", true);
                    else
                        SetMessage("Select your own employee record.");
                }
            }
            catch (Exception error)
            {
                SetMessage(error.Message + " You can also enter your employee ID directly.", true);
                return;
            }
            finally
            {
                SetBusy(false);
            }

            employee.Focus();
            employee.IsDropDownOpen = showResults;
        }

        private void Complete()
        {
            if (!ReadConnection(out string host))
                return;

            var selected = employee.SelectedItem as Employee;
            string input = (employee.Text ?? string.Empty).Trim();
            if (selected == null || !string.Equals(selected.ToString(), input, StringComparison.Ordinal))
                selected = employee.ItemsSource?.Cast<Employee>().FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, input, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(candidate.Id, input, StringComparison.Ordinal));

            string id = selected == null ? input : selected.Id;
            if (!id.StartsWith("employee:", StringComparison.Ordinal) || id.Length == 9 || id.Any(char.IsWhiteSpace))
            {
                ShowError(employee, "Select your employee or enter an ID starting with employee:.");
                return;
            }

            if (dailyTarget.Value is not decimal hours || hours < 0.25m || hours > 24m || hours % 0.25m != 0)
            {
                ShowError(dailyTarget, "Choose a daily target of 15 minutes to 24 hours, in quarter-hour increments.");
                return;
            }

            Settings = new ConnectionSettings
            {
                Tenant = host,
                Key = key.Text.Trim(),
                Secret = secret.Text.Trim(),
                EmployeeId = id,
                EmployeeName = selected == null ? string.Empty : selected.Name
            };
            Close(true);
        }

        private bool ReadConnection(out string host)
        {
            try
            {
                host = SimplicateApi.NormalizeTenant(tenant.Text);
            }
            catch (ArgumentException error)
            {
                host = null;
                ShowError(tenant, error.Message);
                return false;
            }

            bool validKey = SimplicateApi.IsCredential(key.Text);
            if (!validKey || !SimplicateApi.IsCredential(secret.Text))
            {
                ShowError(validKey ? secret : key, "Enter the API key and secret without spaces or line breaks.");
                return false;
            }
            return true;
        }
    }

    internal sealed class EditDialog : TrackerDialog
    {
        private readonly TextBox startTime = new TextBox { FontSize = 18, Watermark = "HH:mm" };
        private readonly TextBox endTime = new TextBox { FontSize = 18, Watermark = "HH:mm" };
        private readonly TextBox note = new TextBox
        {
            AcceptsReturn = true,
            MaxLength = 1000,
            Height = 96,
            TextWrapping = TextWrapping.Wrap
        };

        internal EditDialog(HourEntry entry, Func<DateTime?, DateTime?, string, Task> commit)
            : base("Correct time entry", 500, "Save changes")
        {
            string originalStart = entry.IsTimeDefined ? DisplayTime(entry.StartDate) : string.Empty;
            string originalEnd = entry.IsTimeDefined ? DisplayTime(entry.EndDate) : string.Empty;
            startTime.Text = originalStart;
            endTime.Text = originalEnd;
            note.Text = entry.Note ?? string.Empty;

            Fields.Children.Add(new TextBlock
            {
                Text = entry.WorkDate.ToString("ddd, d MMM yyyy") + "  ·  " + entry.ProjectName + "  ·  " + entry.TypeName,
                TextWrapping = TextWrapping.Wrap
            });
            AddTimeFields(startTime, endTime);
            Fields.Children.Add(Field("Description", note));

            SaveButton.Click += async (sender, args) =>
            {
                DateTime? start = null;
                DateTime? end = null;
                string enteredStart = (startTime.Text ?? string.Empty).Trim();
                string enteredEnd = (endTime.Text ?? string.Empty).Trim();
                if (enteredStart != originalStart || enteredEnd != originalEnd || entry.Minutes <= 0)
                {
                    if (!ReadTimeRange(startTime, endTime, out var startClock, out var endClock))
                        return;
                    start = entry.WorkDate.Date.Add(startClock);
                    end = entry.WorkDate.Date.Add(endClock);
                }

                SetBusy(true);
                SetMessage("Saving changes…");
                try
                {
                    await commit(start, end, note.Text ?? string.Empty);
                }
                catch (Exception error)
                {
                    SetMessage(error.Message, true);
                    return;
                }
                finally
                {
                    SetBusy(false);
                }
                Close(true);
            };
        }

        internal static string DisplayTime(string value)
        {
            DateTime timestamp;
            if (!SimplicateApi.TryCalendarMinute(value, out timestamp))
                return string.Empty;

            return timestamp.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
    }
}
