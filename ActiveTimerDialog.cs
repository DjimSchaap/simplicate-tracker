using System;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace SimplicateTracker
{
    internal sealed class ActiveTimerDialog : TrackerDialog
    {
        private readonly CalendarDatePicker datePicker = new CalendarDatePicker
        {
            SelectedDateFormat = CalendarDatePickerFormat.Custom,
            CustomDateFormatString = "ddd, d MMM yyyy",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        private readonly TextBox startTime = new TextBox { Watermark = "HH:mm" };
        private readonly DateTimeOffset originalStart;

        internal DateTimeOffset StartedAt { get; private set; }

        internal ActiveTimerDialog(DateTimeOffset originalStart) : base("Edit timer start", 390, "Save start")
        {
            this.originalStart = originalStart;
            DateTimeOffset localStart = TimeZoneInfo.ConvertTime(originalStart, TrackerClock.Amsterdam);
            datePicker.SelectedDate = localStart.Date;
            startTime.Text = localStart.ToString("HH:mm", CultureInfo.InvariantCulture);

            Fields.Children.Add(Field("Start date (Amsterdam)", datePicker));
            Fields.Children.Add(Field("Start time (24-hour HH:mm)", startTime));
            Opened += (_, _) => startTime.Focus(NavigationMethod.Tab);
            SaveButton.Click += (sender, args) => Complete();
            datePicker.SelectedDateChanged += (sender, args) => SetMessage(string.Empty);
            startTime.TextChanged += (sender, args) => SetMessage(string.Empty);
        }

        private void Complete()
        {
            if (!datePicker.SelectedDate.HasValue)
            {
                ShowError(datePicker, "Choose a start date.");
                return;
            }

            DateTimeOffset selected;
            string error;
            if (!TryResolveStart(datePicker.SelectedDate.Value.Date, startTime.Text, originalStart, DateTimeOffset.UtcNow, out selected, out error))
            {
                ShowError(startTime, error);
                return;
            }

            StartedAt = selected;
            Close(true);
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
