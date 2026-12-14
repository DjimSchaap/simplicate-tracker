using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace SimplicateTracker
{
    internal static class Theme
    {
        internal static readonly Color Ink = Color.FromArgb(25, 30, 48);
        internal static readonly Color Muted = Color.FromArgb(77, 89, 113);
        internal static readonly Color Canvas = Color.FromArgb(239, 242, 248);
        internal static readonly Color Line = Color.FromArgb(203, 211, 227);
        internal static readonly Color Accent = Color.FromArgb(74, 54, 177);
        internal static readonly Color Danger = Color.FromArgb(145, 48, 47);

        internal static Button Button(string text, bool primary)
        {
            var button = new Button
            {
                Text = text,
                AutoSize = true,
                MinimumSize = new Size(78, 35),
                Padding = new Padding(12, 0, 12, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = primary ? Accent : Color.White,
                ForeColor = primary ? Color.White : Ink,
                UseVisualStyleBackColor = false,
                Margin = new Padding(0, 0, 8, 0)
            };
            button.FlatAppearance.BorderColor = primary ? Accent : Line;
            return button;
        }

        internal static Label Label(string text, Color color, float size, FontStyle style = FontStyle.Regular)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = color,
                Font = new Font("Segoe UI", size, style),
                Margin = new Padding(0)
            };
        }
    }

    internal sealed class SettingsDialog : Form
    {
        private readonly TextBox tenant = new TextBox();
        private readonly TextBox key = new TextBox();
        private readonly TextBox secret = new TextBox { UseSystemPasswordChar = true };
        private readonly ComboBox employee = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        private readonly CheckBox roundToFiveMinutes = new CheckBox
        {
            Text = "Round time entries to the nearest 5 minutes",
            AutoSize = true,
            Margin = new Padding(0, 3, 0, 0)
        };
        private readonly Label message = Theme.Label("Use your own Simplicate API key and secret.", Theme.Muted, 9.5f);
        private readonly Button lookup = Theme.Button("Find employees", false);
        private readonly Button save = Theme.Button("Save settings", true);
        private bool findingEmployees;

        internal ConnectionSettings Settings { get; private set; }
        internal bool RoundToFiveMinutes { get { return roundToFiveMinutes.Checked; } }

        internal SettingsDialog(ConnectionSettings existing, bool roundAutomatically = false)
        {
            Text = "Tracker settings";
            Font = new Font("Segoe UI", 10);
            ForeColor = Theme.Ink;
            BackColor = Color.White;
            ClientSize = new Size(510, 449);
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            roundToFiveMinutes.Checked = roundAutomatically;

            if (existing != null)
            {
                tenant.Text = existing.Tenant;
                key.Text = existing.Key;
                secret.Text = existing.Secret;
                var previousEmployee = new Employee { Id = existing.EmployeeId, Name = existing.EmployeeName };
                employee.Items.Add(previousEmployee);
                employee.SelectedItem = previousEmployee;
            }

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(23), ColumnCount = 1, RowCount = 8 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
            for (int i = 0; i < 3; i++)
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 61));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            grid.Controls.Add(Theme.Label(existing == null ? "Connect to Simplicate" : "Tracker settings", Theme.Ink, 19, FontStyle.Bold), 0, 0);
            grid.Controls.Add(Field("Simplicate workspace", tenant), 0, 1);
            grid.Controls.Add(Field("API key", key), 0, 2);
            grid.Controls.Add(Field("API secret", secret), 0, 3);

            var employeeControls = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = new Padding(0) };
            employeeControls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            employeeControls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            employee.Dock = DockStyle.Fill;
            employee.Margin = new Padding(0, 5, 9, 0);
            employee.AccessibleName = "Simplicate employee";
            lookup.Margin = new Padding(0);
            employeeControls.Controls.Add(employee, 0, 0);
            employeeControls.Controls.Add(lookup, 1, 0);
            grid.Controls.Add(Field("Employee name or ID", employeeControls), 0, 4);
            grid.Controls.Add(roundToFiveMinutes, 0, 5);
            message.AutoSize = false;
            message.Dock = DockStyle.Fill;
            grid.Controls.Add(message, 0, 6);

            var cancel = Theme.Button("Cancel", false);
            cancel.DialogResult = DialogResult.Cancel;
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0) };
            save.Margin = new Padding(0, 0, 0, 0);
            actions.Controls.Add(save);
            actions.Controls.Add(cancel);
            grid.Controls.Add(actions, 0, 7);
            Controls.Add(grid);
            CancelButton = cancel;
            AcceptButton = save;

            tenant.TextChanged += ConnectionChanged;
            key.TextChanged += ConnectionChanged;
            secret.TextChanged += ConnectionChanged;
            lookup.Click += async (sender, args) => await FindEmployeesAsync();
            save.Click += (sender, args) => Complete();
            FormClosing += (sender, args) => { if (findingEmployees && args.CloseReason == CloseReason.UserClosing) args.Cancel = true; };
        }

        private void ConnectionChanged(object sender, EventArgs args)
        {
            if (employee.Items.Count == 0)
                return;
            employee.Items.Clear();
            employee.Text = string.Empty;
        }

        private async System.Threading.Tasks.Task FindEmployeesAsync()
        {
            findingEmployees = true;
            lookup.Enabled = save.Enabled = tenant.Enabled = key.Enabled = secret.Enabled = employee.Enabled = false;
            SetMessage("Looking up employees…", false);

            try
            {
                using (var api = NewClient())
                {
                    var employees = await api.GetEmployeesAsync();
                    employee.Items.Clear();
                    employee.Items.AddRange(employees.OrderBy(result => result.Name).Cast<object>().ToArray());
                    employee.SelectedIndex = employees.Count == 1 ? 0 : -1;
                    if (employees.Count == 0)
                        SetMessage("No employees were returned. Enter your Simplicate employee ID.", true);
                    else
                        SetMessage("Select your own employee record.", false);
                }
            }
            catch (Exception error)
            {
                SetMessage(error.Message + " You can also enter your employee ID directly.", true);
            }
            finally
            {
                findingEmployees = false;
                lookup.Enabled = save.Enabled = tenant.Enabled = key.Enabled = secret.Enabled = employee.Enabled = true;
            }
        }

        private void Complete()
        {
            try
            {
                string host = SimplicateApi.NormalizeTenant(tenant.Text);
                RequireCredentials();
                var selected = employee.SelectedItem as Employee;
                string input = employee.Text.Trim();
                if (selected == null || !string.Equals(selected.ToString(), input, StringComparison.Ordinal))
                    selected = employee.Items.Cast<Employee>().FirstOrDefault(candidate =>
                        string.Equals(candidate.Name, input, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(candidate.Id, input, StringComparison.Ordinal));

                string id = selected == null ? input : selected.Id;
                if (!id.StartsWith("employee:", StringComparison.Ordinal) || id.Length == 9 || id.Any(char.IsWhiteSpace))
                    throw new InvalidOperationException("Select your employee or enter an ID starting with employee:.");

                Settings = new ConnectionSettings
                {
                    Tenant = host,
                    Key = key.Text.Trim(),
                    Secret = secret.Text.Trim(),
                    EmployeeId = id,
                    EmployeeName = selected == null ? string.Empty : selected.Name
                };
                DialogResult = DialogResult.OK;
            }
            catch (Exception error)
            {
                SetMessage(error.Message, true);
            }
        }

        private SimplicateApi NewClient()
        {
            RequireCredentials();
            return new SimplicateApi(tenant.Text, key.Text.Trim(), secret.Text.Trim());
        }

        private void RequireCredentials()
        {
            if (!SimplicateApi.IsCredential(key.Text) || !SimplicateApi.IsCredential(secret.Text))
                throw new InvalidOperationException("Enter the API key and secret without spaces or line breaks.");
        }

        private void SetMessage(string text, bool error)
        {
            message.ForeColor = error ? Theme.Danger : Theme.Muted;
            message.Text = text;
        }

        internal static Panel Field(string title, Control field)
        {
            var panel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 4) };
            var label = Theme.Label(title, Theme.Muted, 9.5f, FontStyle.Bold);
            label.Dock = DockStyle.Top;
            label.AutoSize = false;
            label.Height = 19;
            field.Dock = DockStyle.Fill;
            field.AccessibleName = title;
            panel.Controls.Add(field);
            panel.Controls.Add(label);
            return panel;
        }
    }

    internal sealed class EditDialog : Form
    {
        private readonly TextBox startTime = new TextBox { Font = new Font("Segoe UI", 14) };
        private readonly TextBox endTime = new TextBox { Font = new Font("Segoe UI", 14) };
        private readonly TextBox note = new TextBox { Multiline = true, MaxLength = 1000, ScrollBars = ScrollBars.Vertical };
        private readonly Label message = Theme.Label(string.Empty, Theme.Danger, 9.5f);
        private readonly Button save = Theme.Button("Save changes", true);
        private readonly Button cancel = Theme.Button("Cancel", false);
        private bool saving;

        internal EditDialog(HourEntry entry, Func<DateTime?, DateTime?, string, System.Threading.Tasks.Task> commit)
        {
            Text = "Correct time entry";
            Font = new Font("Segoe UI", 10);
            ForeColor = Theme.Ink;
            BackColor = Color.White;
            ClientSize = new Size(484, 346);
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            string originalStart = entry.IsTimeDefined ? DisplayTime(entry.StartDate) : string.Empty;
            string originalEnd = entry.IsTimeDefined ? DisplayTime(entry.EndDate) : string.Empty;
            startTime.Text = originalStart;
            endTime.Text = originalEnd;
            note.Text = entry.Note ?? string.Empty;

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(23), ColumnCount = 1, RowCount = 7 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 36, 30, 55, 24 })
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            grid.Controls.Add(Theme.Label("Correct time entry", Theme.Ink, 19, FontStyle.Bold), 0, 0);
            var detail = Theme.Label(entry.WorkDate.ToString("ddd, d MMM yyyy") + "  ·  " + entry.ProjectName + "  ·  " + entry.TypeName, Theme.Muted, 9.5f);
            detail.AutoSize = false;
            detail.Dock = DockStyle.Fill;
            detail.AutoEllipsis = true;
            grid.Controls.Add(detail, 0, 1);

            var times = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), ColumnCount = 2, RowCount = 1 };
            times.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            times.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            Panel startField = SettingsDialog.Field("Start time", startTime);
            startField.Margin = new Padding(0, 0, 12, 4);
            times.Controls.Add(startField, 0, 0);
            times.Controls.Add(SettingsDialog.Field("End time", endTime), 1, 0);
            grid.Controls.Add(times, 0, 2);
            grid.Controls.Add(Theme.Label("24-hour time · End at 00:00 for midnight", Theme.Muted, 9.5f), 0, 3);
            grid.Controls.Add(SettingsDialog.Field("Description", note), 0, 4);
            message.AutoSize = false;
            message.Dock = DockStyle.Fill;
            grid.Controls.Add(message, 0, 5);

            cancel.DialogResult = DialogResult.Cancel;
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0) };
            save.Margin = new Padding(0);
            actions.Controls.Add(save);
            actions.Controls.Add(cancel);
            grid.Controls.Add(actions, 0, 6);
            Controls.Add(grid);
            CancelButton = cancel;
            AcceptButton = save;

            save.Click += async (sender, args) =>
            {
                DateTime? start = null;
                DateTime? end = null;
                string enteredStart = startTime.Text.Trim();
                string enteredEnd = endTime.Text.Trim();
                if (enteredStart != originalStart || enteredEnd != originalEnd || entry.Minutes <= 0)
                {
                    TimeSpan startClock;
                    TimeSpan endClock;
                    if (!TryClock(enteredStart, false, out startClock) || !TryClock(enteredEnd, true, out endClock))
                    {
                        message.ForeColor = Theme.Danger;
                        message.Text = "Enter both times in 24-hour format, such as 09:00 and 10:30.";
                        return;
                    }
                    if (endClock <= startClock)
                    {
                        message.ForeColor = Theme.Danger;
                        message.Text = "End time must be after start time on this date.";
                        return;
                    }
                    start = entry.WorkDate.Date.Add(startClock);
                    end = entry.WorkDate.Date.Add(endClock);
                }

                saving = true;
                cancel.Enabled = save.Enabled = startTime.Enabled = endTime.Enabled = note.Enabled = false;
                message.Text = "Saving changes…";
                message.ForeColor = Theme.Muted;
                try
                {
                    await commit(start, end, note.Text);
                    saving = false;
                    DialogResult = DialogResult.OK;
                }
                catch (Exception error)
                {
                    message.ForeColor = Theme.Danger;
                    message.Text = error.Message;
                }
                finally
                {
                    saving = false;
                    cancel.Enabled = save.Enabled = startTime.Enabled = endTime.Enabled = note.Enabled = true;
                }
            };
            FormClosing += (sender, args) => { if (saving && args.CloseReason == CloseReason.UserClosing) args.Cancel = true; };
        }

        private static string DisplayTime(string value)
        {
            DateTime timestamp;
            if (!SimplicateApi.TryCalendarMinute(value, out timestamp))
                return string.Empty;

            return timestamp.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        private static bool TryClock(string value, bool isEnd, out TimeSpan time)
        {
            DateTime parsed;
            bool valid = DateTime.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed);
            time = valid && isEnd && parsed.TimeOfDay == TimeSpan.Zero ? TimeSpan.FromDays(1) : parsed.TimeOfDay;
            return valid;
        }
    }
}
