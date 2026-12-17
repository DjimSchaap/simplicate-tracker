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
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SimplicateTracker
{
    internal sealed partial class MainForm : Window
    {
        private readonly TrackerStore store;
        private readonly TrackerState state;
        private readonly TrayIcon tray;
        private readonly NativeMenuItem trayStop = new NativeMenuItem("Stop and save");
        private readonly DispatcherTimer tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        private DateTime SelectedDay => workDate.SelectedDate?.Date ?? currentDay;
        private bool started;

        private SimplicateApi api;
        private ProjectBookingCatalog bookingCatalog;
        private List<HourEntry> remote = new List<HourEntry>();
        private readonly List<(Button Play, HourEntry Hour)> rowTimers = new();
        private DateTime? loadedDate;
        private DateTime currentDay;
        private bool exited;
        private bool busy;
        private bool updatingPickers;
        private bool settingDate;
        private string optionsProjectId;
        private DateTime optionsStartDate;
        private DateTime optionsDate;
        private BookingOption savedBookingOption;

        internal MainForm(TrackerStore store, TrackerState state, GitHubUpdates updates = null,
            Action<string, Uri, string> launchUpdate = null, string updateDownloadRoot = null)
        {
            this.store = store;
            this.state = state;
            releaseUpdates = updates ?? new GitHubUpdates();
            this.launchUpdate = launchUpdate;
            this.updateDownloadRoot = updateDownloadRoot ?? System.IO.Path.GetTempPath();
            InitializeComponent();

            var open = new NativeMenuItem("Open time tracker");
            open.Click += (_, _) => RestoreWindow();
            trayStop.Click += async (_, _) => await RunAsync(StopAsync);
            var quit = new NativeMenuItem("Quit");
            quit.Click += async (_, _) => await QuitAsync();
            var menu = new NativeMenu { open, trayStop, new NativeMenuItemSeparator() };
            AddUpdateMenuItems(menu);
            menu.Add(new NativeMenuItemSeparator());
            menu.Add(quit);
            tray = new TrayIcon { ToolTipText = Title, Icon = Icon, Menu = menu, IsVisible = true };
            tray.Clicked += (_, _) => RestoreWindow();
            TrayIcon.SetIcons(Application.Current, new TrayIcons { tray });

            InitializeProjectPicker();
            InitializeDescriptionPicker();
            InitializeFavourites();
            currentDay = TrackerClock.Today(DateTimeOffset.UtcNow);
            workDate.DisplayDateEnd = currentDay;
            workDate.SelectedDate = currentDay;
            InitializeWeek();
            ApplyTimerLayout();
            RestoreActiveBooking();
            RenderEntries();
            UpdateClock();
            UpdateAvailability();

            settings.Click += async (sender, args) => await RunAsync(ConfigureAsync);
            startStop.Click += ToggleTimer;
            compactStartStop.Click += ToggleTimer;
            foldTimer.Click += (_, _) => ToggleTimerDetails();
            editStart.Click += async (sender, args) => await RunAsync(EditStartAsync);
            discardTimer.Click += async (_, _) => await RunAsync(DiscardTimerAsync);
            interrupt.Click += async (_, _) => await RunAsync(InterruptAsync);
            addEntry.Click += async (_, _) => await RunAsync(() => BookEntryAsync());
            deleteEntry.Click += async (_, _) => await RunAsync(DeleteEntryAsync);
            pendingDates.Click += (_, _) => ShowNextPendingDay();
            refresh.Click += async (sender, args) => await RunAsync(RefreshAsync);
            roundDay.Click += async (sender, args) => await RunAsync(RoundDayAsync);
            edit.Click += async (sender, args) => await RunAsync(EditAsync);
            syncButton.Click += async (sender, args) => await RunAsync(SyncSelectedAsync);
            discard.Click += async (sender, args) => await RunAsync(DiscardSelectedAsync);
            entries.DoubleTapped += async (_, _) => { if (edit.IsEnabled) await RunAsync(EditAsync); };
            entries.SelectionChanged += (_, _) => UpdateAvailability();
            options.SelectionChanged += (_, _) =>
            {
                if (!updatingPickers && !busy)
                    ApplySelectedBooking();
                UpdateAvailability();
            };
            note.PropertyChanged += (_, args) =>
            {
                if (args.Property == TextBox.TextProperty)
                    SaveActiveNote();
            };
            workDate.SelectedDateChanged += async (_, _) =>
            {
                if (!workDate.SelectedDate.HasValue)
                {
                    workDate.SelectedDate = loadedDate ?? currentDay;
                    return;
                }
                if (!settingDate && !busy)
                {
                    SetWeek(SelectedDay);
                    await RunAsync(RefreshDayAsync);
                }
            };
            Opened += async (_, _) => await InitializeTrackerAsync();
            PropertyChanged += (_, args) =>
            {
                if (args.Property == WindowStateProperty && WindowState == WindowState.Minimized && OperatingSystem.IsWindows())
                    Hide();
            };
            Closing += (_, args) =>
            {
                if (!exited && args.CloseReason == WindowCloseReason.WindowClosing)
                {
                    args.Cancel = true;
                    Hide();
                }
            };
            Closed += (_, _) =>
            {
                exited = true;
                overviewRead = null;
                updateLifetime.Cancel();
                updateTimer.Stop();
                releaseUpdates.Dispose();
                updateLifetime.Dispose();
                tick.Stop();
                tray.Dispose();
                api?.Dispose();
            };
            tick.Tick += async (sender, args) =>
            {
                UpdateClock();
                if (!busy && TrackerClock.Today(DateTimeOffset.UtcNow) != currentDay)
                    await RunAsync(ChangeDayAsync);
            };
            updateTimer.Tick += async (sender, args) => await CheckForUpdatesAsync(false);
            tick.Start();
        }

        internal async Task InitializeTrackerAsync()
        {
            if (started)
                return;
            started = true;
            updateTimer.Start();
            await Task.WhenAll(RunAsync(ConnectAtStartupAsync), CheckForUpdatesAsync(false));
        }

        private async Task RunAsync(Func<Task> action)
        {
            if (busy)
                return;

            busy = true;
            UpdateAvailability();
            try
            {
                await action();
            }
            catch (Exception error)
            {
                SetStatus(error.Message, true);
            }
            finally
            {
                busy = false;
                if (!exited)
                {
                    RenderWeek();
                    UpdateClock();
                    UpdateAvailability();
                }
            }
        }

        private async Task ConnectAtStartupAsync()
        {
            if (state.Settings == null)
            {
                SetStatus("Open Settings to connect your Simplicate workspace.");
                return;
            }

            OpenApi();
            await RefreshAsync();
        }

        private async Task ConfigureAsync()
        {
            var dialog = new SettingsDialog(state.Settings, state.RoundToFiveMinutes, state.Appearance, state.DailyTargetHours);
            if (!await dialog.ShowDialog<bool>(this))
                return;

            ConnectionSettings prior = state.Settings;
            ConnectionSettings next = dialog.Settings;
            if (prior != null && (state.ActiveTimer != null || state.Pending.Count != 0) &&
                (prior.Tenant != next.Tenant || prior.EmployeeId != next.EmployeeId))
                throw new InvalidOperationException("Finish the running timer and resolve unsynced entries before changing the workspace or employee.");

            bool reconnect = api == null || prior == null || prior.Tenant != next.Tenant || prior.EmployeeId != next.EmployeeId ||
                prior.Key != next.Key || prior.Secret != next.Secret;
            var replacement = reconnect ? new SimplicateApi(next.Tenant, next.Key, next.Secret) : null;
            bool priorRounding = state.RoundToFiveMinutes;
            var priorAppearance = state.Appearance;
            var priorTarget = state.DailyTargetHours;
            state.Settings = next;
            state.RoundToFiveMinutes = dialog.RoundToFiveMinutes;
            state.Appearance = dialog.Appearance;
            state.DailyTargetHours = dialog.DailyTargetHours;
            try
            {
                dialog.SavePreferences(() => store.Save(state));
            }
            catch
            {
                state.Settings = prior;
                state.RoundToFiveMinutes = priorRounding;
                state.Appearance = priorAppearance;
                state.DailyTargetHours = priorTarget;
                if (replacement != null)
                    replacement.Dispose();
                throw;
            }
            if (!reconnect)
            {
                UpdateDayProgress();
                SetStatus("Settings saved.");
                return;
            }
            if (api != null)
                api.Dispose();
            api = replacement;

            remote.Clear();
            loadedDate = null;
            weekHours = null;
            overviewRead = null;
            if (prior == null || prior.Tenant != next.Tenant || prior.EmployeeId != next.EmployeeId)
                note.Text = string.Empty;
            ClearPickers();
            RenderEntries();
            await RefreshAsync();
        }

        private void OpenApi()
        {
            if (api != null)
                api.Dispose();
            ConnectionSettings config = state.Settings;
            api = new SimplicateApi(config.Tenant, config.Key, config.Secret);
        }

        private async Task RefreshAsync()
        {
            if (api == null)
            {
                SetStatus("Open Settings to connect your Simplicate workspace.");
                return;
            }

            SetStatus("Refreshing from Simplicate…");
            await Task.WhenAll(LoadProjectsAndOptionsAsync(), LoadOverviewAsync());
        }

        private async Task RefreshDayAsync()
        {
            RenderEntries();
            if (api == null)
                return;
            SetStatus("Loading time entries…");
            await LoadDayAsync();
            SetReadyStatus();
        }

        private async Task LoadProjectsAndOptionsAsync()
        {
            try
            {
                bookingCatalog = await api.GetProjectBookingCatalogAsync(state.Settings.EmployeeId);
                LoadBookingChoicesForCurrentDates();
            }
            catch (Exception error)
            {
                ClearPickers();
                if (state.ActiveTimer == null)
                    throw;
                RestoreActiveBooking();
                throw new InvalidOperationException(error.Message + " The timer is still running.", error);
            }
        }

        private void LoadBookingChoicesForCurrentDates()
        {
            DateTime day = TrackerClock.Today(DateTimeOffset.UtcNow);
            RunningTimer running = state.ActiveTimer;
            DateTime firstDay = running == null ? day : TrackerClock.Today(running.StartedAt);
            LoadProjects(firstDay, day);
            LoadOptions();
        }

        private void LoadOptions(bool selectOnlyOption = false)
        {
            var project = SelectedProject();
            if (project == null || bookingCatalog == null)
            {
                if (!searchingProjects)
                {
                    options.Items.Clear();
                    optionsProjectId = null;
                    savedBookingOption = null;
                }
                SetReadyStatus();
                return;
            }

            var previous = options.SelectedItem as BookingOption;
            options.Items.Clear();
            optionsProjectId = null;
            savedBookingOption = null;

            DateTime day = TrackerClock.Today(DateTimeOffset.UtcNow);
            RunningTimer running = state.ActiveTimer;
            DateTime firstDay = running == null ? day : TrackerClock.Today(running.StartedAt);
            List<BookingOption> result = bookingCatalog.Options(project.Id, firstDay, day);

            bool isCurrentProject = running?.HasBooking == true && project.Id == running.ProjectId;
            if (running != null && !isCurrentProject && result.Count == 0)
            {
                RestoreActiveBooking();
                SetStatus("No hour types are available for that project on the tracked dates. The timer kept its current booking.", true);
                return;
            }

            updatingPickers = true;
            try
            {
                foreach (var choice in result.OrderBy(option => option.ServiceName).ThenBy(option => option.TypeName))
                    options.Items.Add(choice);
                optionsProjectId = project.Id;
                optionsStartDate = firstDay;
                optionsDate = day;
                if (isCurrentProject)
                {
                    var restored = result.FirstOrDefault(option => MatchesBooking(running, option));
                    if (restored == null)
                    {
                        savedBookingOption = SavedBooking(running);
                        options.Items.Insert(0, savedBookingOption);
                        restored = savedBookingOption;
                    }
                    options.SelectedItem = restored;
                }
                else if (previous != null && previous.ProjectId == project.Id)
                {
                    options.SelectedItem = result.FirstOrDefault(option => option.ServiceId == previous.ServiceId && option.TypeId == previous.TypeId);
                }
                if (options.SelectedIndex < 0 && (running == null || selectOnlyOption))
                    options.SelectedItem = state.RememberedOption(project.Id, result);
                if (options.SelectedIndex < 0 && result.Count == 1 && (running == null || selectOnlyOption))
                    options.SelectedIndex = 0;
            }
            finally
            {
                updatingPickers = false;
            }

            if (!selectOnlyOption || ApplySelectedBooking())
                SetReadyStatus();
        }

        private void RestoreActiveBooking()
        {
            RunningTimer running = state.ActiveTimer;
            if (running == null)
                return;

            updatingPickers = true;
            try
            {
                var project = projectCatalog.FirstOrDefault(candidate => candidate.Id == running.ProjectId);
                SetCommittedProject(project ?? (running.HasBooking ? RecordedProject(running) : null));
                options.Items.Clear();
                optionsProjectId = null;
                savedBookingOption = null;
                if (running.HasBooking)
                {
                    savedBookingOption = SavedBooking(running);
                    options.Items.Add(savedBookingOption);
                    options.SelectedItem = savedBookingOption;
                }
                note.Text = running.Note ?? string.Empty;
            }
            finally
            {
                updatingPickers = false;
            }
        }

        private static Project RecordedProject(RunningTimer running)
        {
            return new Project { Id = running.ProjectId, Name = running.ProjectName ?? running.ProjectId };
        }

        private static BookingOption SavedBooking(RunningTimer running)
        {
            return new BookingOption
            {
                ProjectId = running.ProjectId,
                ServiceId = running.ServiceId,
                ServiceName = running.ServiceName ?? running.ServiceId,
                TypeId = running.TypeId,
                TypeName = running.TypeName ?? running.TypeId
            };
        }

        private void ClearPickers()
        {
            updatingPickers = true;
            bookingCatalog = null;
            projectCatalog.Clear();
            SetCommittedProject(null);
            options.Items.Clear();
            optionsProjectId = null;
            savedBookingOption = null;
            updatingPickers = false;
        }

        private Task LoadDayAsync() => ReadOverviewAsync(false);

        private void ApplyDay(DateTime requested, List<HourEntry> result)
        {
            loadedDate = requested;
            remote = result;
            RenderEntries();
            if (state.RememberDay(requested, result))
                store.Save(state);
        }

        private async Task ChangeDayAsync()
        {
            DateTime today = TrackerClock.Today(DateTimeOffset.UtcNow);
            bool followToday = SelectedDay == currentDay;
            if (weekStart == MondayOf(currentDay))
                SetWeek(today);
            currentDay = today;
            settingDate = true;
            try
            {
                workDate.DisplayDateEnd = today;
                if (followToday)
                    workDate.SelectedDate = today;
            }
            finally
            {
                settingDate = false;
            }
            if (api != null)
                await Task.WhenAll(LoadProjectsAndOptionsAsync(), ShowingWeek || followToday ? LoadOverviewAsync() : Task.CompletedTask);
            else
                RenderEntries();
        }

        private async void ToggleTimer(object sender, RoutedEventArgs args) =>
            await RunAsync(state.ActiveTimer == null ? StartAsync : StopAsync);

        private void ToggleTimerDetails()
        {
            state.TimerCollapsed = !state.TimerCollapsed;
            try
            {
                store.Save(state);
            }
            catch (Exception error)
            {
                state.TimerCollapsed = !state.TimerCollapsed;
                SetStatus("Could not save timer layout. " + error.Message, true);
                return;
            }
            ApplyTimerLayout();
            UpdateClock();
        }

        private void ApplyTimerLayout()
        {
            bool collapsed = state.TimerCollapsed;
            if (collapsed)
            {
                HideProjectResults();
                options.IsDropDownOpen = false;
                descriptionPopup.IsOpen = false;
            }
            timerDetails.IsVisible = !collapsed;
            compactStartStop.IsVisible = collapsed;
            timerHeader.CornerRadius = collapsed ? new CornerRadius(9) : new CornerRadius(9, 9, 0, 0);
            foldChevron.RenderTransform = new RotateTransform(collapsed ? 180 : 0);
            string action = collapsed ? "Show timer details" : "Hide timer details";
            ToolTip.SetTip(foldTimer, action);
            AutomationProperties.SetName(foldTimer, action);
        }

        private async Task StartAsync()
        {
            if (api == null || state.ActiveTimer != null)
                return;

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (SelectedProject() != null && optionsDate != TrackerClock.Today(now))
            {
                await LoadProjectsAndOptionsAsync();
                now = DateTimeOffset.UtcNow;
            }
            var project = SelectedProject();
            var option = options.SelectedItem as BookingOption;
            if (option != null && project != null && !IsAvailableBooking(project, option))
                throw new InvalidOperationException("Refresh the available hour types for this project.");

            var timer = new RunningTimer
            {
                StartedAt = now,
                Note = note.Text
            };
            if (project != null)
                SetBooking(timer, project, option);
            SaveActiveTimer(timer);
            RenderEntries();

            if (project == null)
            {
                // A partially typed search can still have the previous project's options.
                SetCommittedProject(null);
                LoadOptions();
                return;
            }
            if (!timer.HasBooking)
                SetReadyStatus();
            else
                SetStatus(OperatingSystem.IsMacOS() ? "Timer running. Reopen the tracker from the menu bar." : "Timer running. Reopen the tracker from the tray.");
        }

        private static void SetBooking(RunningTimer timer, Project project, BookingOption option)
        {
            timer.ProjectId = project.Id;
            timer.ProjectName = project.Name;
            timer.ServiceId = option?.ServiceId;
            timer.ServiceName = option?.ServiceName;
            timer.TypeId = option?.TypeId;
            timer.TypeName = option?.TypeName;
        }

        private bool ApplySelectedBooking()
        {
            RunningTimer running = state.ActiveTimer;
            var project = SelectedProject();
            var option = options.SelectedItem as BookingOption;
            if (project == null || (running != null && MatchesBooking(running, option)))
                return true;

            bool projectOnly = running?.HasBooking == false && option == null &&
                project.Id == optionsProjectId && project.Id != running.ProjectId;
            if (!projectOnly && !IsAvailableBooking(project, option))
                return true;

            try
            {
                if (running == null)
                {
                    if (state.RememberedOption(project.Id, new[] { option }) == null)
                        SaveWithOption(project.Id, option.ServiceId, option.TypeId);
                    return true;
                }
                ChangeActiveTimer(next => SetBooking(next, project, option));
                if (projectOnly)
                    SetReadyStatus();
                else
                    SetStatus("Booking updated for the running timer.");
                return true;
            }
            catch (Exception error)
            {
                RestoreActiveBooking();
                SetStatus("The booking could not be saved on this device. " + error.Message, true);
                return false;
            }
        }

        private void SaveActiveNote()
        {
            RunningTimer running = state.ActiveTimer;
            if (updatingPickers || running == null || note.Text == (running.Note ?? string.Empty))
                return;

            try
            {
                ChangeActiveTimer(next => next.Note = note.Text);
            }
            catch (Exception error)
            {
                updatingPickers = true;
                note.Text = running.Note ?? string.Empty;
                updatingPickers = false;
                SetStatus("The description could not be saved on this device. " + error.Message, true);
            }
        }

        private async Task EditStartAsync()
        {
            RunningTimer running = state.ActiveTimer;
            if (running == null || (running.HasBooking && !CanStop()))
                return;

            var dialog = new ActiveTimerDialog(running.StartedAt);
            if (!await dialog.ShowDialog<bool>(this))
                return;
            DateTimeOffset startedAt = dialog.StartedAt;
            if (startedAt == running.StartedAt)
                return;

            DateTime previousDay = TrackerClock.Today(running.StartedAt);
            DateTime newDay = TrackerClock.Today(startedAt);
            if (running.HasBooking && newDay < previousDay)
            {
                if (bookingCatalog == null)
                    throw new InvalidOperationException("Refresh the available projects before moving the timer start to an earlier date.");
                var result = bookingCatalog.Options(running.ProjectId, newDay, TrackerClock.Today(DateTimeOffset.UtcNow));
                if (!result.Any(option => MatchesBooking(running, option)))
                    throw new InvalidOperationException("The timer's project and hour type cannot be used for the earlier date.");
            }

            ChangeActiveTimer(next =>
            {
                next.StartedAt = startedAt;
                next.CalendarStartUtcTicks = null;
            });
            if (newDay != previousDay && bookingCatalog != null)
                LoadBookingChoicesForCurrentDates();
            RenderEntries();
            SetStatus("Timer start updated.");
        }

        private void ChangeActiveTimer(Action<RunningTimer> editTimer)
        {
            var next = state.ActiveTimer.Copy();
            editTimer(next);
            SaveActiveTimer(next);
            UpdateClock();
        }

        private void SaveActiveTimer(RunningTimer next)
        {
            RunningTimer prior = state.ActiveTimer;
            state.ActiveTimer = next;
            try
            {
                if (next?.HasBooking == true && (prior == null || prior.ProjectId != next.ProjectId ||
                    prior.ServiceId != next.ServiceId || prior.TypeId != next.TypeId))
                    SaveWithOption(next.ProjectId, next.ServiceId, next.TypeId);
                else
                    store.Save(state);
            }
            catch
            {
                state.ActiveTimer = prior;
                throw;
            }
        }

        private void SaveWithOption(string projectId, string serviceId, string typeId)
        {
            var prior = state.HourTypes;
            state.RememberOption(projectId, serviceId, typeId);
            try
            {
                store.Save(state);
            }
            catch
            {
                state.HourTypes = prior;
                throw;
            }
        }

        private async Task DiscardTimerAsync()
        {
            if (state.ActiveTimer == null || state.ActiveTimer.HasBooking)
                return;
            if (!await Prompt.ShowAsync(this, "Discard the running timer and its description? You will lose the elapsed time.",
                "Discard timer", confirm: true))
                return;

            await ChangeTimerAsync(ResumeInterruptedTimer(), null, discardCurrent: true);
        }

        private BookingOption BookingForToday(HourEntry hour, DateTime today)
        {
            if (bookingCatalog == null || hour.IsLeave || string.IsNullOrEmpty(hour.ProjectId) || hour.Note?.Length > note.MaxLength)
                return null;

            return bookingCatalog.Options(hour.ProjectId, today, today)
                .FirstOrDefault(option => option.ServiceId == hour.ServiceId && option.TypeId == hour.TypeId);
        }

        private Task StartFromEntryAsync(HourEntry hour)
        {
            var now = DateTimeOffset.UtcNow;
            var today = TrackerClock.Today(now);
            var option = BookingForToday(hour, today);
            var project = bookingCatalog?.Projects(today, today).FirstOrDefault(candidate => candidate.Id == hour.ProjectId);
            if (api == null || project == null || option == null)
                throw new InvalidOperationException("This entry is unavailable for tracking today. Refresh the available projects.");

            var next = new RunningTimer { StartedAt = now, Note = hour.Note ?? string.Empty };
            SetBooking(next, project, option);
            return ChangeTimerAsync(next, state.InterruptedTimer);
        }

        private Task InterruptAsync()
        {
            if (state.InterruptedTimer != null || !CanStop())
                return Task.CompletedTask;
            return ChangeTimerAsync(new RunningTimer { StartedAt = DateTimeOffset.UtcNow, Note = string.Empty }, state.ActiveTimer);
        }

        private RunningTimer ResumeInterruptedTimer()
        {
            if (state.InterruptedTimer == null)
                return null;

            var resume = state.InterruptedTimer.Copy();
            resume.StartedAt = DateTimeOffset.UtcNow;
            resume.CalendarStartUtcTicks = null;
            var today = TrackerClock.Today(resume.StartedAt);
            if (bookingCatalog != null && !bookingCatalog.Options(resume.ProjectId, today, today).Any(option => MatchesBooking(resume, option)))
            {
                // A service may have expired while the interruption crossed midnight.
                resume.ServiceId = resume.TypeId = null;
                resume.ServiceName = resume.TypeName = null;
            }
            return resume;
        }

        private Task StopAsync() => ChangeTimerAsync(ResumeInterruptedTimer(), null);

        private async Task ChangeTimerAsync(RunningTimer next, RunningTimer interrupted, bool discardCurrent = false)
        {
            RunningTimer running = state.ActiveTimer;
            if (running == null && next == null)
                return;
            if (running?.HasBooking == true && !CanStop())
                throw new InvalidOperationException("Finish selecting the project and hour type before stopping the timer.");

            // Use one boundary and one encrypted write before starting any network requests.
            var stopped = running == null || discardCurrent
                ? new List<PendingEntry>()
                : TrackerClock.Split(running, next?.StartedAt ?? DateTimeOffset.UtcNow);
            if (stopped.Count > 0)
                next?.FollowEntry(stopped[^1].EndDate);
            var previousInterruption = state.InterruptedTimer;
            state.InterruptedTimer = interrupted;
            state.Pending.AddRange(stopped);
            try
            {
                SaveActiveTimer(next);
            }
            catch
            {
                state.InterruptedTimer = previousInterruption;
                state.Pending.RemoveRange(state.Pending.Count - stopped.Count, stopped.Count);
                throw;
            }

            if (next != null)
                RestoreActiveBooking();
            else if (discardCurrent || running?.HasBooking == false)
                note.Text = string.Empty;
            if (bookingCatalog != null)
                LoadBookingChoicesForCurrentDates();
            UpdateClock();
            RenderEntries();
            if (stopped.Count == 0)
            {
                if (discardCurrent)
                    SetStatus(next == null ? "Timer discarded." : "Interruption discarded. Previous timer resumed.");
                else
                    SetStatus(next == null ? "The timer stopped before any elapsed time was recorded." : "Timer started.");
                return;
            }
            if (!running.HasBooking)
            {
                string message = next == null ? "Time saved locally." : "Previous timer resumed. Interruption saved locally.";
                SetStatus(message + " Select the unassigned entry and choose Assign entry.");
                return;
            }
            if (api == null)
            {
                SaveIssue("Time kept on this device. Connect to Simplicate to sync it.");
                return;
            }

            SetStatus(next == null ? "Timer stopped. Saving to Simplicate…" : "Timer switched. Saving the previous entry…");
            var sync = new TrackerSync(store, state, api);
            string saveError = null;
            foreach (PendingEntry pending in stopped)
            {
                try
                {
                    await sync.SaveAsync(pending, pending == stopped[^1] ? next : null);
                }
                catch (Exception error)
                {
                    if (saveError == null)
                        saveError = error.Message;
                }
            }

            try
            {
                await LoadOverviewAsync();
            }
            catch (Exception error)
            {
                RenderEntries();
                if (saveError == null)
                {
                    SetStatus("Time saved. Overview could not refresh. " + error.Message, true);
                    return;
                }
            }

            if (saveError == null)
            {
                string saved = "Saved " + FormatMinutes(stopped.Sum(item => item.Minutes)) + " to Simplicate.";
                if (interrupted != null && previousInterruption == null)
                    saved += " Interruption started.";
                if (interrupted == null && previousInterruption != null)
                    saved += " Previous timer resumed.";
                SetStatus(saved);
            }
            else
                SaveIssue("Unsynced time kept on this device. " + saveError);
        }

        private async Task SyncSelectedAsync()
        {
            var pending = SelectedItem() as PendingEntry;
            if (pending == null || api == null)
                return;
            if (!pending.HasBooking)
            {
                await BookEntryAsync(pending);
                return;
            }

            var sync = new TrackerSync(store, state, api);
            try
            {
                if (TrackerSync.NeedsCheck(pending))
                {
                    SetStatus("Checking Simplicate for the original save…");
                    SyncCheckResult result = await sync.CheckAsync(pending);
                    if (result == SyncCheckResult.MultipleMatches || result == SyncCheckResult.NeedsCorrection)
                    {
                        SetStatus(pending.Error, true);
                        return;
                    }
                    if (result == SyncCheckResult.NotFound)
                    {
                        bool answer = await Prompt.ShowAsync(this,
                            "No matching new entry appeared in Simplicate. Check your timesheet before retrying. Try the save again?",
                            "Retry time entry", confirm: true);
                        if (!answer)
                        {
                            SetStatus(pending.Error, true);
                            return;
                        }
                        result = await sync.RetryAfterCheckAsync(pending);
                        if (result != SyncCheckResult.Saved)
                        {
                            SetStatus(pending.Error, true);
                            return;
                        }
                    }
                }
                else
                {
                    SetStatus("Saving to Simplicate…");
                    await sync.SaveAsync(pending);
                }

                await ReloadAfterSaveAsync("Time entry saved in Simplicate.");
            }
            finally
            {
                RenderEntries();
            }
        }

        private async Task EditAsync()
        {
            object selected = SelectedItem();
            var pending = selected as PendingEntry;
            var saved = selected as HourEntry;
            if ((pending == null && saved == null) || (pending != null && TrackerSync.NeedsCheck(pending)))
                return;
            if (saved != null && (!saved.IsEditable || api == null))
                return;
            if (pending?.HasBooking == false)
            {
                await BookEntryAsync(pending);
                return;
            }

            HourEntry original = saved ?? TrackerSync.ToHourEntry(pending);
            var dialog = new EditDialog(original, async (start, end, description) =>
            {
                const string timestamp = "yyyy-MM-dd HH:mm:ss";
                var correction = new HourEntry
                {
                    Id = original.Id,
                    WorkDate = original.WorkDate,
                    Minutes = start.HasValue ? (int)(end.Value - start.Value).TotalMinutes : original.Minutes,
                    Note = description,
                    IsLeave = original.IsLeave,
                    IsEditable = original.IsEditable,
                    IsTimeDefined = original.IsTimeDefined || start.HasValue,
                    StartDate = start.HasValue ? start.Value.ToString(timestamp, CultureInfo.InvariantCulture) : original.StartDate,
                    EndDate = end.HasValue ? end.Value.ToString(timestamp, CultureInfo.InvariantCulture) : original.EndDate
                };

                if (pending != null)
                {
                    EditPending(pending, correction);
                    return;
                }

                bool round = state.RoundToFiveMinutes && start.HasValue;
                if (round)
                    correction = await RoundCorrectionAsync(correction);
                await SaveCorrectionAsync(correction, saved, round);
            });
            if (!await dialog.ShowDialog<bool>(this))
                return;

            if (pending == null)
                await ReloadAfterSaveAsync("Correction saved in Simplicate.");
            else
            {
                RenderEntries();
                SetStatus("Correction kept on this device. Select Sync entry to send it to Simplicate.");
            }
        }

        private void EditPending(PendingEntry pending, HourEntry correction)
        {
            string priorStart = pending.StartDate;
            string priorEnd = pending.EndDate;
            int priorMinutes = pending.Minutes;
            string priorNote = pending.Note;
            string priorStatus = pending.Status;
            string priorError = pending.Error;
            pending.Minutes = correction.Minutes;
            pending.StartDate = correction.StartDate;
            pending.EndDate = correction.EndDate;
            pending.Note = correction.Note;
            pending.Status = "Pending";
            pending.Error = null;
            try
            {
                store.Save(state);
            }
            catch
            {
                pending.Minutes = priorMinutes;
                pending.StartDate = priorStart;
                pending.EndDate = priorEnd;
                pending.Note = priorNote;
                pending.Status = priorStatus;
                pending.Error = priorError;
                throw;
            }
        }

        private async Task SaveCorrectionAsync(HourEntry correction, HourEntry original, bool checkOverlap = false)
        {
            try
            {
                await api.UpdateHoursAsync(state.Settings.EmployeeId, correction, original,
                    checkOverlap ? TrackerSync.PendingCalendarEntries(state, correction.WorkDate) : null);
            }
            catch (SimplicateApiException error)
            {
                if (!error.WriteMayHaveSucceeded)
                    throw;
            }

            List<HourEntry> actual = await api.GetHoursAsync(state.Settings.EmployeeId, correction.WorkDate);
            HourEntry confirmed = actual.FirstOrDefault(entry => entry.Id == correction.Id);
            bool durationChanged = correction.Minutes != original.Minutes;
            bool timesChanged = !SimplicateApi.SameCalendarRange(correction, original);
            string requestedNote = SimplicateApi.NormalizeNote(correction.Note);
            bool noteChanged = requestedNote != SimplicateApi.NormalizeNote(original.Note);
            if (confirmed == null || ((durationChanged || timesChanged) && confirmed.Minutes != correction.Minutes) ||
                (timesChanged && !SimplicateApi.SameCalendarRange(confirmed, correction)) ||
                (noteChanged && SimplicateApi.NormalizeNote(confirmed.Note) != requestedNote))
                throw new InvalidOperationException("The correction could not be confirmed. Refresh the entry before trying again.");
        }

        private async Task DiscardSelectedAsync()
        {
            var pending = SelectedItem() as PendingEntry;
            if (pending == null)
                return;

            bool answer = await Prompt.ShowAsync(this,
                "Discard this entry from the app? Any entry already saved in Simplicate will still be there.",
                "Discard local entry", confirm: true);
            if (!answer)
                return;

            int position = state.Pending.IndexOf(pending);
            state.Pending.RemoveAt(position);
            try
            {
                store.Save(state);
            }
            catch
            {
                state.Pending.Insert(position, pending);
                throw;
            }
            RenderEntries();
            SetStatus("Local entry discarded.");
        }

        private async Task ReloadAfterSaveAsync(string success)
        {
            try
            {
                await LoadDayAsync();
                SetStatus(success);
            }
            catch (Exception error)
            {
                RenderEntries();
                SetStatus(success + " Overview could not refresh. " + error.Message, true);
            }
        }

        private void RenderEntries()
        {
            DateTime visible = SelectedDay;
            List<PendingEntry> local = state.Pending.Where(item => item.WorkDate == visible).ToList();
            List<HourEntry> saved = loadedDate == visible ? remote : new List<HourEntry>();
            object selected = SelectedItem();
            string selectedId = EntryKey(selected);
            var rows = local.Select(item => new
            {
                Hour = TrackerSync.ToHourEntry(item), Tag = (object)item,
                Status = !item.HasBooking ? "Unassigned" : TrackerSync.NeedsCheck(item) ? "Check save" : item.Status == "Rejected" ? "Rejected" : "Pending sync",
                Detail = item.Error
            }).Concat(saved.Select(item => new
            {
                Hour = item, Tag = (object)item, Status = item.IsEditable ? "Saved" : "Read only", Detail = item.EditReason
            })).OrderBy(item => OverviewTime(item.Hour, item.Hour.StartDate) ?? DateTime.MaxValue)
                .ThenBy(item => OverviewTime(item.Hour, item.Hour.EndDate) ?? DateTime.MaxValue)
                .ThenBy(item => item.Hour.ProjectName);

            rowTimers.Clear();
            entries.Items.Clear();
            var gaps = new Queue<(DateTime Start, DateTime End)>(DaySummary.Gaps(visible,
                saved.Concat(local.Select(TrackerSync.ToHourEntry)), state.ActiveTimer, DateTimeOffset.UtcNow));
            foreach (var item in rows)
            {
                // Only a recorded start can anchor a gap button. A running timer may still round back.
                var start = OverviewTime(item.Hour, item.Hour.StartDate);
                while (start.HasValue && gaps.Count > 0 && gaps.Peek().End <= start.Value)
                    AddGap(gaps.Dequeue());
                AddRow(item.Hour, item.Tag, item.Status, item.Detail, selectedId);
            }

            bool hasEntries = entries.Items.Count != 0;
            entries.IsVisible = hasEntries;
            empty.IsVisible = !hasEntries;
            if (state.Settings == null)
                empty.Text = "Connect Simplicate in Settings to see your time entries here.";
            else if (loadedDate == visible)
                empty.Text = "No time entries for this day.";
            else
                empty.Text = "Time entries have not been loaded for this day.";

            int pendingOtherDays = state.Pending.Count - local.Count;
            pendingDates.IsVisible = pendingOtherDays > 0;
            pendingDates.Content = pendingOtherDays + " pending on other dates";
            UpdateDayProgress();
            UpdateAvailability();
        }

        private void AddRow(HourEntry hour, object tag, string syncState, string detail, string selectedId)
        {
            string booking = string.Join(" / ", new[] { hour.ProjectName, hour.ServiceName, hour.TypeName }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            string description = (hour.Note ?? string.Empty).Replace("\r", string.Empty).Replace("\n", " ");
            var values = new[]
            {
                FormatOverviewTime(hour, hour.StartDate), FormatOverviewTime(hour, hour.EndDate), FormatMinutes(hour.Minutes),
                hour.ProjectName, hour.TypeName, description, syncState
            };
            var cells = new Grid { ColumnDefinitions = new ColumnDefinitions("50,54,54,72,3*,2.5*,3.5*,86") };
            cells.Children.Add(CreateRowTimer(hour, booking, description));
            for (int i = 0; i < values.Length; i++)
            {
                var cell = new TextBlock
                {
                    Text = values[i], TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (i == 6)
                    ThemePalette.SetText(cell, tag is PendingEntry ? "Danger" : "Muted");
                Grid.SetColumn(cell, i + 1);
                cells.Children.Add(cell);
            }

            var row = new ListBoxItem { Content = cells, Tag = tag };
            ToolTip.SetTip(row, string.Join("\n", new[] { booking, description, detail }.Where(value => !string.IsNullOrWhiteSpace(value))));
            AutomationProperties.SetName(row, string.Join(" ", values));
            entries.Items.Add(row);
            if (selectedId != null && EntryKey(tag) == selectedId)
                entries.SelectedItem = row;
        }

        private Button CreateRowTimer(HourEntry hour, string booking, string description)
        {
            var play = new Button
            {
                Classes = { "startFromEntry" },
                Margin = new Thickness(0, 0, 8, 0),
                Content = new PathIcon { Width = 11, Height = 13, Data = Geometry.Parse("M1,0 L12,7 L1,14 Z") }
            };
            AutomationProperties.SetName(play, "Start timer for " + booking + " " + description);
            ToolTip.SetShowOnDisabled(play, true);
            play.AddHandler(PointerPressedEvent, (_, args) =>
            {
                if (args.ClickCount > 1)
                    args.Handled = true;
            }, RoutingStrategies.Tunnel);
            play.DoubleTapped += (_, args) => args.Handled = true;
            play.Click += async (_, _) => await RunAsync(() => StartFromEntryAsync(hour));
            rowTimers.Add((play, hour));
            return play;
        }

        private static DateTime? OverviewTime(HourEntry hour, string value)
        {
            DateTime timestamp;
            return hour.IsTimeDefined && SimplicateApi.TryCalendarTimestamp(value, out timestamp) ? timestamp : (DateTime?)null;
        }

        private static string FormatOverviewTime(HourEntry hour, string value)
        {
            DateTime? time = OverviewTime(hour, value);
            return time.HasValue ? time.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : "—";
        }

        private static string EntryKey(object item)
        {
            var pending = item as PendingEntry;
            if (pending != null)
                return "local:" + pending.LocalId;
            var saved = item as HourEntry;
            return saved == null ? null : "remote:" + saved.Id;
        }

        private object SelectedItem()
        {
            return (entries.SelectedItem as ListBoxItem)?.Tag;
        }

        private bool IsAvailableBooking(Project project, BookingOption option)
        {
            DateTime today = TrackerClock.Today(DateTimeOffset.UtcNow);
            DateTime firstDay = state.ActiveTimer == null ? today : TrackerClock.Today(state.ActiveTimer.StartedAt);
            return api != null && project != null && option != null && !ReferenceEquals(savedBookingOption, option) &&
                optionsProjectId == project.Id && option.ProjectId == project.Id &&
                optionsDate == today && optionsStartDate == firstDay;
        }

        private bool CanStop()
        {
            RunningTimer running = state.ActiveTimer;
            var project = SelectedProject();
            return running?.HasBooking == true && project != null && running.ProjectId == project.Id &&
                MatchesBooking(running, options.SelectedItem as BookingOption);
        }

        private static bool MatchesBooking(RunningTimer running, BookingOption option)
        {
            return option != null && option.ProjectId == running.ProjectId && option.ServiceId == running.ServiceId && option.TypeId == running.TypeId;
        }

        private void UpdateAvailability()
        {
            bool running = state.ActiveTimer != null;
            bool connected = api != null;
            var project = SelectedProject();
            bool canStop = running && CanStop();
            bool unassigned = state.ActiveTimer?.HasBooking == false;
            bool hasSelectableOptions = options.Items.Count > (savedBookingOption == null ? 0 : 1);
            settings.IsEnabled = !busy;
            foldTimer.IsEnabled = !busy;
            overviewTabs.IsEnabled = !busy;
            weekControls.IsEnabled = !busy;
            showWeekend.IsEnabled = !busy;
            thisWeek.IsEnabled = weekStart != MondayOf(currentDay);
            favourites.IsEnabled = !busy && connected;
            pendingDates.IsEnabled = !busy;
            addEntry.IsEnabled = !busy && connected && bookingCatalog != null;
            workDate.IsEnabled = !busy;
            refresh.IsEnabled = !busy && connected;
            projectEditor.IsEnabled = !busy && connected;
            if (!projectEditor.IsEnabled)
                HideProjectResults();
            options.IsEnabled = !busy && connected && hasSelectableOptions && project != null && optionsProjectId == project.Id;
            note.IsEnabled = !busy && (running || connected);
            RefreshDescriptionPicker();
            editStart.IsVisible = running;
            editStart.IsEnabled = !busy && (unassigned || canStop);
            discardTimer.IsVisible = unassigned;
            discardTimer.IsEnabled = !busy && unassigned;
            runningIndicator.IsVisible = running;
            interrupt.IsVisible = running && state.InterruptedTimer == null && !unassigned;
            interrupt.IsEnabled = !busy && canStop;
            string stopLabel = unassigned ? "Stop for later" : "Stop and save";
            if (state.InterruptedTimer != null)
            {
                stopLabel = "Finish & resume";
                ToolTip.SetTip(startStop, "Resume " + state.InterruptedTimer.ProjectName + " · " + state.InterruptedTimer.TypeName);
            }
            else
                ToolTip.SetTip(startStop, null);
            ToolTip.SetTip(compactStartStop, ToolTip.GetTip(startStop));
            startStop.Content = running ? stopLabel : "Start";
            trayStop.Header = stopLabel;
            startStop.IsEnabled = !busy && (running ? unassigned || canStop : connected);
            trayStop.IsEnabled = !busy && (canStop || unassigned);
            UpdateRowTimers(!running || canStop);

            object selected = SelectedItem();
            var pending = selected as PendingEntry;
            var saved = selected as HourEntry;
            bool assigning = pending?.HasBooking == false;
            edit.Content = assigning ? "Assign entry" : "Edit entry";
            edit.IsEnabled = !busy && ((pending != null && !TrackerSync.NeedsCheck(pending) && (!assigning || bookingCatalog != null)) ||
                (connected && saved != null && saved.IsEditable));
            deleteEntry.IsVisible = saved != null;
            deleteEntry.IsEnabled = !busy && connected && saved?.IsDeletable == true;
            ToolTip.SetTip(deleteEntry, saved?.IsDeletable == false ? "Simplicate does not allow deleting this entry." : null);
            syncButton.IsVisible = pending?.HasBooking == true;
            syncButton.IsEnabled = !busy && connected && pending != null;
            syncButton.Content = pending != null && TrackerSync.NeedsCheck(pending) ? "Check save" : "Sync entry";
            discard.IsVisible = pending != null;
            discard.IsEnabled = !busy && pending != null;
            roundDay.IsEnabled = !busy && connected;
            UpdateInstallerAvailability();
        }

        private void UpdateRowTimers(bool canSwitch)
        {
            var today = TrackerClock.Today(DateTimeOffset.UtcNow);
            foreach (var (play, hour) in rowTimers)
            {
                bool available = api != null && BookingForToday(hour, today) != null;
                play.IsEnabled = !busy && canSwitch && available;
                string hint = state.ActiveTimer == null ? "Start a timer with this entry" : "Save the current timer and start this entry";
                if (!available)
                    hint = "This booking is unavailable today.";
                else if (!canSwitch)
                    hint = "Choose a project and hour type for the current timer first.";
                ToolTip.SetTip(play, hint);
            }
        }

        private void UpdateClock()
        {
            RunningTimer active = state.ActiveTimer;
            UpdateDayProgress();
            UpdateLiveWeek();
            if (active == null)
            {
                elapsed.Text = "00:00:00";
                activity.Text = IdleActivity();
                tray.ToolTipText = availableUpdate == null ? Title : "Update available · v" + availableUpdate.Version.ToString(3);
                return;
            }

            TimeSpan span = DateTimeOffset.UtcNow - active.StartedAt;
            if (span < TimeSpan.Zero)
                span = TimeSpan.Zero;
            elapsed.Text = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", (long)span.TotalHours, span.Minutes, span.Seconds);
            string prefix = state.InterruptedTimer == null ? string.Empty : "Interruption  ·  ";
            activity.Text = prefix + FormatActivity(active.ProjectName, active.TypeName, active.Note);
            tray.ToolTipText = "Simplicate timer  " + elapsed.Text;
        }

        private string IdleActivity()
        {
            if (state.Settings == null)
                return "Connect Simplicate to start";
            if (!state.TimerCollapsed)
                return "Ready";

            string project = searchingProjects || committedProjectId == null ? null : projects.Text;
            if (project == null && string.IsNullOrWhiteSpace(note.Text))
                return "Ready";
            var option = project == null ? null : options.SelectedItem as BookingOption;
            return FormatActivity(project, option?.TypeName, note.Text);
        }

        private static string FormatActivity(string project, string type, string description) =>
            string.Join("  ·  ", new[] { project ?? "No project selected", type, description }
                .Where(value => !string.IsNullOrWhiteSpace(value)));

        private static string FormatMinutes(int minutes)
        {
            return minutes < 60 ? minutes + "m" : minutes / 60 + "h " + (minutes % 60).ToString("00", CultureInfo.InvariantCulture) + "m";
        }

        private void SetReadyStatus()
        {
            if (state.ActiveTimer?.HasBooking == false)
                SetStatus("Choose a booking now or stop and assign the time later.");
            else if (state.ActiveTimer != null && !CanStop())
                SetStatus("Timer running. Choose a project and hour type before you stop and save.");
            else if (state.ActiveTimer != null && savedBookingOption != null && ReferenceEquals(options.SelectedItem, savedBookingOption))
                SetStatus("The timer is using its saved booking. Refresh to reload available hour types.");
            else if (projectCatalog.Count == 0)
                SetStatus("No projects with a bookable hour type for this employee and date.");
            else if (SelectedProject() != null && optionsProjectId != null && options.Items.Count == 0)
                SetStatus("This project has no available service and hour type for today.", true);
            else
                SetStatus("Connected to " + state.Settings.Tenant + ".");
        }

        private void SaveIssue(string message)
        {
            SetStatus(message, true);
            if (!IsVisible)
                RestoreWindow();
        }

        private void SetStatus(string message, bool error = false)
        {
            status.Text = message;
            ThemePalette.SetText(status, error ? "Danger" : "Muted");
            ToolTip.SetTip(status, message);
        }

        internal void RestoreWindow()
        {
            if (exited)
                return;
            if (!IsVisible)
                Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
        }

        private async Task QuitAsync()
        {
            if (busy)
            {
                RestoreWindow();
                SetStatus("Wait for the current operation to finish, then quit.");
                return;
            }
            if (state.ActiveTimer != null)
            {
                RestoreWindow();
                if (!await Prompt.ShowAsync(this, "The timer will keep counting when you reopen the tracker. Quit?",
                    "Timer still running", confirm: true))
                    return;
            }

            exited = true;
            Close();
        }
    }
}
