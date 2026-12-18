using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private int FallbackDayMinutes => (int)Math.Round((state.DailyTargetHours ?? 8m) * 60m);

        private static string ProgressText(int saved, int target) =>
            target == 0 ? "No scheduled hours" : $"{Math.Round(saved * 100d / target)}% of {FormatMinutes(target)}";

        private void UpdateDayProgress()
        {
            DateTime date = SelectedDay;
            int? scheduled = bookingCatalog?.ScheduledMinutes(date);
            int target = scheduled ?? FallbackDayMinutes;
            int saved = loadedDate == date ? remote.Sum(hour => hour.Minutes) : 0;
            int pending = state.Pending.Where(entry => entry.WorkDate == date).Sum(entry => entry.Minutes);
            int active = DaySummary.ActiveMinutes(date, state.ActiveTimer, DateTimeOffset.UtcNow);

            string text = loadedDate == date ? FormatMinutes(saved) + " saved" : "Saved total unavailable";
            if (pending > 0)
                text += "   ·   " + FormatMinutes(pending) + " pending";
            if (active > 0)
                text += "   ·   " + FormatMinutes(active) + " running";
            total.Text = text;

            bool loaded = loadedDate == date;
            dayProgress.IsVisible = loaded && target > 0;
            progressLabel.IsVisible = loaded;
            dayProgress.Maximum = Math.Max(1, target);
            dayProgress.Value = Math.Min(saved, target);
            progressLabel.Text = ProgressText(saved, target);
            string source = scheduled.HasValue ? "Simplicate schedule" : "Daily target from Settings";
            ToolTip.SetTip(progressLabel, source);
            ToolTip.SetTip(dayProgress, source + " · Saved hours include leave.");
        }

        private void ShowNextPendingDay()
        {
            var dates = state.Pending.Select(entry => entry.WorkDate).Distinct().OrderBy(date => date).ToList();
            if (dates.Count > 0)
                workDate.SelectedDate = dates.FirstOrDefault(date => date > SelectedDay, dates[0]);
        }

        private void AddGap((DateTime Start, DateTime End) gap)
        {
            string from = gap.Start.ToString("HH:mm", CultureInfo.InvariantCulture);
            string until = gap.End.ToString("HH:mm", CultureInfo.InvariantCulture);
            string duration = FormatMinutes((int)(gap.End - gap.Start).TotalMinutes);
            var label = new TextBlock { Text = $"+  Add {duration}    ·    {from} – {until}", FontSize = 13 };
            ThemePalette.SetText(label, "Accent");
            var fill = new Button
            {
                Content = label, Padding = new Thickness(10, 4), MinHeight = 28, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            var row = new ListBoxItem { Content = fill, MinHeight = 32 };
            string action = $"Fill gap {from} to {until}, {duration}";
            AutomationProperties.SetName(fill, action);
            AutomationProperties.SetName(row, action);
            fill.DoubleTapped += (_, args) => args.Handled = true;
            fill.Click += async (_, _) => await RunAsync(() => BookEntryAsync(null, gap));
            row.KeyDown += async (_, args) =>
            {
                if (!row.IsFocused || args.Key != Avalonia.Input.Key.Enter || args.KeyModifiers != Avalonia.Input.KeyModifiers.None)
                    return;
                args.Handled = true;
                await RunAsync(() => BookEntryAsync(null, gap));
            };
            entries.Items.Add(row);
        }

        private async Task BookEntryAsync(PendingEntry draft = null, (DateTime Start, DateTime End)? gap = null)
        {
            if (api == null || bookingCatalog == null)
                throw new InvalidOperationException("Refresh the available projects before adding time.");

            DateTime date = draft?.WorkDate ?? gap?.Start.Date ?? SelectedDay;
            PendingEntry initial = draft;
            if (gap.HasValue)
            {
                const string stamp = "yyyy-MM-dd HH:mm:ss";
                initial = new PendingEntry
                {
                    StartDate = gap.Value.Start.ToString(stamp, CultureInfo.InvariantCulture),
                    EndDate = gap.Value.End.ToString(stamp, CultureInfo.InvariantCulture)
                };
            }

            PendingEntry queued = null;
            var dialog = new BookingDialog(date, bookingCatalog, state, initial, entry =>
            {
                var blockers = TrackerSync.PendingCalendarEntries(state, date, draft);
                if (loadedDate == date)
                    blockers = blockers.Concat(remote);
                var active = DaySummary.ActiveRange(date, state.ActiveTimer, DateTimeOffset.UtcNow);
                if (active != null)
                    blockers = blockers.Append(active);
                if (TrackerRounding.Overlaps(entry, blockers))
                    throw new InvalidOperationException("This time overlaps another entry or the running timer.");

                queued = QueueBooking(entry, draft);
                return Task.CompletedTask;
            }, assigning: draft != null);

            if (!await dialog.ShowDialog<bool>(this))
                return;

            // The local queue owns the entry before any network call, including an uncertain POST.
            RenderEntries();
            try
            {
                SetStatus("Saving time to Simplicate…");
                await new TrackerSync(store, state, api).SaveAsync(queued);
                await ReloadAfterSaveAsync("Time entry saved in Simplicate.");
            }
            catch (Exception error)
            {
                RenderEntries();
                SaveIssue("Entry kept locally. " + error.Message);
            }
        }

        private PendingEntry QueueBooking(HourEntry entry, PendingEntry draft)
        {
            var queued = new PendingEntry
            {
                LocalId = draft?.LocalId ?? Guid.NewGuid().ToString("N"),
                WorkDate = entry.WorkDate,
                StartDate = entry.StartDate, EndDate = entry.EndDate, Minutes = entry.Minutes,
                ProjectId = entry.ProjectId, ProjectName = entry.ProjectName,
                ServiceId = entry.ServiceId, ServiceName = entry.ServiceName,
                TypeId = entry.TypeId, TypeName = entry.TypeName,
                Note = entry.Note, EnteredManually = true
            };
            if (!queued.HasBooking || queued.Minutes < 1)
                throw new InvalidOperationException("Select a booking and a valid time range.");
            var prior = state.Pending;
            var pending = new List<PendingEntry>(prior);
            if (draft == null)
                pending.Add(queued);
            else
                pending[pending.IndexOf(draft)] = queued;
            state.Pending = pending;
            try
            {
                SaveWithOption(queued.ProjectId, queued.ServiceId, queued.TypeId);
            }
            catch
            {
                state.Pending = prior;
                throw;
            }
            return queued;
        }

        private async Task DeleteEntryAsync()
        {
            if (api == null || SelectedItem() is not HourEntry entry || !entry.IsDeletable)
                return;

            string times = entry.IsTimeDefined
                ? FormatOverviewTime(entry, entry.StartDate) + " – " + FormatOverviewTime(entry, entry.EndDate)
                : FormatMinutes(entry.Minutes);
            string description = (entry.Note ?? string.Empty).Replace("\r", "").Replace("\n", " ");
            if (description.Length > 140)
                description = description.Substring(0, 140) + "…";
            string message = $"Delete this entry from Simplicate?\n\n{entry.WorkDate:ddd, d MMM yyyy}   ·   {times}\n" +
                $"{entry.ProjectName}   ·   {entry.ServiceName}   ·   {entry.TypeName}\n{description}\n\nThis cannot be undone.";
            if (!await Prompt.ShowAsync(this, message, "Delete time entry", confirm: true))
                return;

            SetStatus("Deleting time entry…");
            try
            {
                await api.DeleteHoursAsync(state.Settings.EmployeeId, entry);
            }
            catch (SimplicateApiException error) when (error.WriteMayHaveSucceeded)
            {
                // Check the outcome of an uncertain deletion without repeating it.
            }
            try
            {
                await LoadDayAsync();
            }
            catch (Exception error)
            {
                SetStatus("Refresh to check whether the entry was deleted. " + error.Message, true);
                return;
            }

            if (remote.Any(hour => hour.Id == entry.Id))
                SetStatus("Simplicate still lists this entry. Refresh to check its status.", true);
            else
                SetStatus("Time entry deleted from Simplicate.");
        }
    }
}
