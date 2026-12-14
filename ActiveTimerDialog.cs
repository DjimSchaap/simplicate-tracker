using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace SimplicateTracker
{
    internal sealed class ActiveTimerDialog : Form
    {
        private readonly DateTimePicker datePicker = new DateTimePicker
        {
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "ddd, d MMM yyyy"
        };
        private readonly TextBox startTime = new TextBox();
        private readonly Label message = Theme.Label(string.Empty, Theme.Danger, 9.5f);
        private readonly Button save = Theme.Button("Save start", true);
        private readonly DateTimeOffset originalStart;

        internal DateTimeOffset StartedAt { get; private set; }

        internal ActiveTimerDialog(DateTimeOffset originalStart)
        {
            this.originalStart = originalStart;
            DateTimeOffset localStart = TimeZoneInfo.ConvertTime(originalStart, TrackerClock.Amsterdam);
            datePicker.Value = localStart.Date;
            startTime.Text = localStart.ToString("HH:mm", CultureInfo.InvariantCulture);

            Text = "Edit timer start";
            Font = new Font("Segoe UI", 10);
            ForeColor = Theme.Ink;
            BackColor = Color.White;
            ClientSize = new Size(380, 246);
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 5 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int height in new[] { 31, 49, 49 })
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            grid.Controls.Add(Theme.Label("Edit timer start", Theme.Ink, 15, FontStyle.Bold), 0, 0);
            grid.Controls.Add(SettingsDialog.Field("Start date (Amsterdam)", datePicker), 0, 1);
            grid.Controls.Add(SettingsDialog.Field("Start time (24-hour HH:mm)", startTime), 0, 2);
            message.AutoSize = false;
            message.Dock = DockStyle.Fill;
            grid.Controls.Add(message, 0, 3);

            var cancel = Theme.Button("Cancel", false);
            cancel.DialogResult = DialogResult.Cancel;
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0) };
            save.Margin = new Padding(0);
            actions.Controls.Add(save);
            actions.Controls.Add(cancel);
            grid.Controls.Add(actions, 0, 4);
            Controls.Add(grid);
            AcceptButton = save;
            CancelButton = cancel;
            save.Click += (sender, args) => Complete();
            datePicker.ValueChanged += (sender, args) => message.Text = string.Empty;
            startTime.TextChanged += (sender, args) => message.Text = string.Empty;
        }

        private void Complete()
        {
            DateTimeOffset selected;
            string error;
            if (!TryResolveStart(datePicker.Value.Date, startTime.Text, originalStart, DateTimeOffset.UtcNow, out selected, out error))
            {
                message.Text = error;
                return;
            }

            StartedAt = selected;
            DialogResult = DialogResult.OK;
        }

        internal static bool TryResolveStart(DateTime date, string input, DateTimeOffset originalStart, DateTimeOffset now,
            out DateTimeOffset selected, out string error)
        {
            selected = originalStart;
            DateTime entered;
            if (!DateTime.TryParseExact(input, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out entered))
            {
                error = "Enter a start time from 00:00 to 23:59.";
                return false;
            }

            var zone = TrackerClock.Amsterdam;
            DateTime clockTime = DateTime.SpecifyKind(date.Date + entered.TimeOfDay, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(clockTime))
            {
                error = "That time did not occur in Amsterdam because the clocks moved forward.";
                return false;
            }

            DateTimeOffset localOriginal = TimeZoneInfo.ConvertTime(originalStart, zone);
            var originalMinute = localOriginal.Date.AddHours(localOriginal.Hour).AddMinutes(localOriginal.Minute);
            if (clockTime != originalMinute)
            {
                TimeSpan offset = zone.GetUtcOffset(clockTime);
                if (zone.IsAmbiguousTime(clockTime) && Array.IndexOf(zone.GetAmbiguousTimeOffsets(clockTime), localOriginal.Offset) >= 0)
                    offset = localOriginal.Offset;

                selected = new DateTimeOffset(clockTime, offset);
            }

            if (selected > now)
            {
                error = "Choose a start time at or before the current time.";
                return false;
            }

            error = string.Empty;
            return true;
        }
    }
}
