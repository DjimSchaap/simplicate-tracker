using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private DateTime weekStart;
        private List<HourEntry> weekHours;
        private Task<List<HourEntry>> overviewRead;
        private bool settingWeek;
        private bool ShowingWeek => overviewTabs.SelectedIndex == 1;
        private RunningTimer displayedTimer;
        private int displayedMinutes;
        private string weekRange;
        private string weekSummary;

        private static DateTime MondayOf(DateTime date) =>
            ISOWeek.ToDateTime(ISOWeek.GetYear(date), ISOWeek.GetWeekOfYear(date), DayOfWeek.Monday);

        private void InitializeWeek()
        {
            SetWeek(currentDay);
            weekViewport.AddHandler(KeyDownEvent, ScrollWeek, RoutingStrategies.Tunnel);
            showWeekend.IsChecked = !state.HideWeekend;
            showWeekend.IsCheckedChanged += (_, _) => ToggleWeekend();
            overviewTabs.SelectionChanged += async (_, _) =>
            {
                if (!busy)
                    await NavigateOverviewAsync();
            };
            weekNumber.SelectionChanged += async (_, _) =>
            {
                if (!settingWeek && weekNumber.SelectedIndex >= 0)
                    await SelectWeekAsync(ISOWeek.ToDateTime(ISOWeek.GetYear(weekStart), weekNumber.SelectedIndex + 1, DayOfWeek.Monday));
            };
            weekYear.SelectionChanged += async (_, _) =>
            {
                if (settingWeek || weekYear.SelectedItem is not int year)
                    return;
                int number = Math.Min(ISOWeek.GetWeekOfYear(weekStart), ISOWeek.GetWeeksInYear(year));
                await SelectWeekAsync(ISOWeek.ToDateTime(year, number, DayOfWeek.Monday));
            };
            previousWeek.Click += async (_, _) => await SelectWeekAsync(weekStart.AddDays(-7));
            nextWeek.Click += async (_, _) => await SelectWeekAsync(weekStart.AddDays(7));
            thisWeek.Click += async (_, _) => await SelectWeekAsync(MondayOf(currentDay));
        }

        private void ScrollWeek(object sender, KeyEventArgs args)
        {
            if (args.KeyModifiers != KeyModifiers.None || args.Key is not (Key.PageUp or Key.PageDown))
                return;

            var step = weekScroll.Viewport.Height * (args.Key == Key.PageDown ? 1 : -1);
            weekScroll.Offset = new Vector(0, weekScroll.Offset.Y + step);
            args.Handled = true;
        }

        private void ToggleWeekend()
        {
            bool hide = showWeekend.IsChecked != true;
            if (state.HideWeekend == hide)
                return;
            state.HideWeekend = hide;
            try
            {
                store.Save(state);
            }
            catch (Exception error)
            {
                state.HideWeekend = !hide;
                showWeekend.IsChecked = !state.HideWeekend;
                SetStatus("Could not save weekend preference. " + error.Message, true);
                return;
            }
            RenderWeek();
        }

        private void SetWeek(DateTime date)
        {
            var monday = MondayOf(date);
            if (monday == weekStart)
                return;

            weekStart = monday;
            weekHours = null;
            overviewRead = null;
            weekScroll.Offset = Vector.Zero;
            settingWeek = true;
            try
            {
                int year = ISOWeek.GetYear(monday);
                if (!Equals(weekYear.SelectedItem, year) || weekYear.SelectedIndex == 0 || weekYear.SelectedIndex == weekYear.ItemCount - 1)
                {
                    int firstYear = Math.Max(1, year - 10);
                    int lastYear = Math.Min(9998, year + 10);
                    weekYear.ItemsSource = Enumerable.Range(firstYear, lastYear - firstYear + 1).ToArray();
                    weekYear.SelectedItem = year;
                }
                int count = ISOWeek.GetWeeksInYear(year);
                if (weekNumber.ItemCount != count)
                    weekNumber.ItemsSource = Enumerable.Range(1, count).Select(number => $"Week {number}").ToArray();
                weekNumber.SelectedIndex = ISOWeek.GetWeekOfYear(monday) - 1;
                previousWeek.IsEnabled = monday > DateTime.MinValue;
                nextWeek.IsEnabled = year < 9998 || weekNumber.SelectedIndex + 1 < count;
            }
            finally
            {
                settingWeek = false;
            }
        }

        private Task SelectWeekAsync(DateTime monday)
        {
            if (busy || monday == weekStart)
                return Task.CompletedTask;
            SetWeek(monday);
            return NavigateOverviewAsync();
        }

        private void OpenWeekDay(object sender, RoutedEventArgs args)
        {
            if (busy || sender is not Button { Tag: DateTime date } || date > currentDay)
                return;

            settingDate = true;
            try
            {
                workDate.SelectedDate = date;
            }
            finally
            {
                settingDate = false;
            }
            overviewTabs.SelectedIndex = 0;
        }

        private async Task NavigateOverviewAsync()
        {
            // Navigation is read-only. Keep the timer and its pickers usable while loading.
            overviewRead = null;
            thisWeek.IsEnabled = weekStart != MondayOf(currentDay);
            try
            {
                if (ShowingWeek)
                {
                    if (weekHours == null && api != null)
                        await LoadOverviewAsync();
                    else
                        RenderWeek();
                }
                else if (weekHours != null && SelectedDay >= weekStart && SelectedDay < weekStart.AddDays(7))
                {
                    ApplyDay(SelectedDay, weekHours.Where(hour => hour.WorkDate == SelectedDay).ToList());
                }
                else if (loadedDate != SelectedDay && api != null)
                {
                    RenderEntries();
                    await LoadDayAsync();
                }
                else
                    RenderEntries();
            }
            catch (Exception error)
            {
                SetStatus(error.Message, true);
            }
        }

        private Task LoadOverviewAsync() => ReadOverviewAsync(ShowingWeek);

        private async Task ReadOverviewAsync(bool weekly)
        {
            DateTime date = weekly ? weekStart : SelectedDay;
            var read = weekly ? api.GetWeekHoursAsync(state.Settings.EmployeeId, date)
                              : api.GetHoursAsync(state.Settings.EmployeeId, date);
            overviewRead = read;
            if (weekly && weekHours == null)
                RenderWeek();
            try
            {
                var result = await read;
                // A faster navigation or post-save refresh may have superseded this read.
                if (overviewRead != read || exited)
                    return;
                if (weekly)
                {
                    weekHours = result;
                    loadedDate = null;
                }
                else
                {
                    weekHours = null;
                    ApplyDay(date, result);
                }
            }
            catch (Exception) when (overviewRead != read || exited)
            {
                // The old request no longer owns either view.
            }
            finally
            {
                if (overviewRead == read)
                {
                    overviewRead = null;
                    if (weekly && !exited)
                        RenderWeek();
                }
            }
        }

        private void UpdateLiveWeek()
        {
            if (!ShowingWeek || busy)
                return;

            var timer = state.ActiveTimer;
            int minutes = DaySummary.ActiveMinutes(currentDay, timer, DateTimeOffset.UtcNow);
            if (displayedTimer != timer || displayedMinutes != minutes)
                RenderWeek();
        }

        private void RenderWeek()
        {
            if (!ShowingWeek)
                return;

            var now = DateTimeOffset.UtcNow;
            displayedTimer = state.ActiveTimer;
            displayedMinutes = DaySummary.ActiveMinutes(currentDay, displayedTimer, now);
            // A rounded handoff can be in the future. Display the real timer start like Daily overview.
            var liveTimer = displayedTimer?.Copy();
            if (liveTimer != null)
                liveTimer.CalendarStartUtcTicks = null;
            int dayCount = state.HideWeekend ? 5 : 7;
            weekBoard.MinWidth = 94 * dayCount;
            var lastDay = weekStart.AddDays(dayCount - 1);
            string startFormat = lastDay.Year == weekStart.Year ? "d MMM" : "d MMM yyyy";
            string range = weekStart.ToString(startFormat) + " – " + lastDay.ToString("d MMM yyyy");
            bool loaded = weekHours != null;
            var saved = (weekHours ?? []).ToLookup(hour => hour.WorkDate);
            var pending = state.Pending.ToLookup(entry => entry.WorkDate);
            var days = new List<WeekDay>();
            int target = 0;
            int savedMinutes = 0;
            int pendingMinutes = 0;
            int activeMinutes = 0;
            bool usedFallback = false;

            for (int index = 0; index < dayCount; index++)
            {
                var date = weekStart.AddDays(index);
                int? schedule = bookingCatalog?.ScheduledMinutes(date);
                // The fallback is a working-day target. Honour explicit weekend shifts and days off.
                int goal = schedule ?? (index < 5 ? FallbackDayMinutes : 0);
                usedFallback |= !schedule.HasValue;
                target += goal;
                int booked = saved[date].Sum(hour => hour.Minutes);
                savedMinutes += booked;
                pendingMinutes += pending[date].Sum(entry => entry.Minutes);
                var items = saved[date].Select(hour => WeekItem.From(hour)).ToList();
                foreach (var entry in pending[date])
                {
                    string label = !entry.HasBooking ? "Unassigned" : TrackerSync.NeedsCheck(entry) ? "Check save" : "Pending";
                    items.Add(WeekItem.From(TrackerSync.ToHourEntry(entry), label));
                }
                var active = DaySummary.ActiveRange(date, liveTimer, now);
                if (active != null)
                {
                    active.ProjectName = displayedTimer.ProjectName;
                    active.ServiceName = displayedTimer.ServiceName;
                    active.TypeName = displayedTimer.TypeName;
                    active.Note = displayedTimer.Note;
                    active.Minutes = DaySummary.ActiveMinutes(date, displayedTimer, now);
                    activeMinutes += active.Minutes;
                    items.Add(WeekItem.From(active, date == currentDay ? "Running" : "In progress", date == currentDay));
                }
                string savedLabel = loaded ? FormatMinutes(booked) + " saved" : "Saved total unavailable";
                string hint = $"{date:dddd, d MMMM yyyy} · {savedLabel} · {FormatMinutes(goal)} target";
                days.Add(new WeekDay(date, date.ToString("ddd d"), loaded ? FormatMinutes(booked) : "—",
                    hint, date == currentDay, date <= currentDay, items.OrderBy(item => item.Start).ToList()));
            }

            ShowWeekDays(days);
            weekEmpty.IsVisible = days.All(day => day.Entries.Count == 0);
            weekEmpty.Text = loaded ? "No time entries for these days." : overviewRead != null ? "Loading week…" :
                api == null ? "Connect Simplicate in Settings to see weekly entries." : "Week unavailable. Choose Refresh to retry.";
            string summary = loaded ? FormatMinutes(savedMinutes) + " saved" : "Saved total unavailable";
            if (pendingMinutes > 0)
                summary += "   ·   " + FormatMinutes(pendingMinutes) + " pending";
            if (activeMinutes > 0)
                summary += "   ·   " + FormatMinutes(activeMinutes) + " running";
            weekRange = range;
            weekSummary = summary;
            UpdateWeekSummary();
            weekProgress.IsVisible = loaded && target > 0;
            weekProgressLabel.IsVisible = loaded;
            weekProgress.Maximum = Math.Max(1, target);
            weekProgress.Value = Math.Min(savedMinutes, target);
            weekProgressLabel.Text = ProgressText(savedMinutes, target);
            string source = usedFallback ? "Missing schedule data uses the daily target Monday to Friday." : "Simplicate schedule.";
            ToolTip.SetTip(weekProgress, source + " Saved hours include leave.");
            ToolTip.SetTip(weekProgressLabel, source);
        }

        private void ShowWeekDays(List<WeekDay> days)
        {
            // A live minute tick rebuilds the cards. Keep keyboard users on the same day or entry.
            var focused = (FocusManager?.GetFocusedElement() as Button)?.DataContext;
            weekHeaders.ItemsSource = days;
            weekColumns.ItemsSource = days;
            if (focused is not (WeekDay or WeekItem))
                return;

            Dispatcher.UIThread.Post(() =>
            {
                if (!ShowingWeek || FocusManager?.GetFocusedElement() != null)
                    return;

                var host = focused is WeekDay ? weekHeaders : weekColumns;
                var match = host.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    (focused, button.DataContext) switch
                    {
                        (WeekDay before, WeekDay after) => before.Date == after.Date,
                        (WeekItem before, WeekItem after) => before == after ||
                            (before.IsRunning && after.IsRunning && before.Start == after.Start),
                        _ => false
                    });
                match?.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }

        private void UpdateWeekSummary()
        {
            if (weekSummary == null)
                return;
            var full = weekRange + "    ·    " + weekSummary;
            weekTotal.Text = narrow ? weekSummary : full;
            ToolTip.SetTip(weekTotal, full);
            AutomationProperties.SetName(weekTotal, full);
        }

        private sealed record WeekDay(DateTime Date, string Heading, string Total, string Hint, bool IsToday,
            bool CanOpen, List<WeekItem> Entries);

        private sealed record WeekItem(DateTime Start, string Time, string Project, string Description, string Duration,
            string Detail, bool IsRunning)
        {
            public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

            internal static WeekItem From(HourEntry hour, string status = null, bool running = false)
            {
                var start = OverviewTime(hour, hour.StartDate);
                string time = start.HasValue ? FormatOverviewTime(hour, hour.StartDate) + " – " +
                    (running ? "now" : FormatOverviewTime(hour, hour.EndDate)) : "Untimed";
                string project = !string.IsNullOrWhiteSpace(hour.ProjectName) ? hour.ProjectName :
                    hour.IsLeave ? "Leave" : !string.IsNullOrWhiteSpace(hour.TypeName) ? hour.TypeName : "Unassigned";
                string description = string.IsNullOrWhiteSpace(hour.Note) ? hour.TypeName : hour.Note;
                string duration = FormatMinutes(hour.Minutes);
                if (status != null)
                    duration += " · " + status;
                string detail = string.Join("\n", new[] { hour.WorkDate.ToString("dddd, d MMMM yyyy"), time + " · " + duration, project, hour.ServiceName, hour.TypeName, hour.Note }
                    .Where(line => !string.IsNullOrWhiteSpace(line)).Distinct());
                return new WeekItem(start ?? DateTime.MaxValue, time, project,
                    description == project ? null : description?.Replace("\r", "").Replace("\n", " "), duration, detail, running);
            }
        }
    }
}
