using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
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
        private static readonly IBrush Muted = Brush.Parse("#6C7489");
        private static readonly IBrush Danger = Brush.Parse("#B71C1C");
        private DateTime SelectedDay => workDate.SelectedDate?.Date ?? currentDay;
        private bool started;

        private SimplicateApi api;
        private ProjectBookingCatalog bookingCatalog;
        private List<HourEntry> remote = new List<HourEntry>();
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
            currentDay = TrackerClock.Today(DateTimeOffset.UtcNow);
            workDate.DisplayDateEnd = currentDay;
            workDate.SelectedDate = currentDay;
            RestoreActiveBooking();
            RenderEntries();
            UpdateClock();
            UpdateAvailability();

            settings.Click += async (sender, args) => await RunAsync(ConfigureAsync);
            startStop.Click += async (sender, args) => await RunAsync(state.ActiveTimer == null ? (Func<Task>)StartAsync : StopAsync);
            editStart.Click += async (sender, args) => await RunAsync(EditStartAsync);
            discardTimer.Click += async (_, _) => await RunAsync(DiscardTimerAsync);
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
                    await RunAsync(RefreshDayAsync);
            };
            Opened += async (_, _) =>
            {
                if (started)
                    return;
                started = true;
                updateTimer.Start();
                await Task.WhenAll(RunAsync(ConnectAtStartupAsync), CheckForUpdatesAsync(false));
            };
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
            var dialog = new SettingsDialog(state.Settings, state.RoundToFiveMinutes);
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
            state.Settings = next;
            state.RoundToFiveMinutes = dialog.RoundToFiveMinutes;
            try
            {
                store.Save(state);
            }
            catch
            {
                state.Settings = prior;
                state.RoundToFiveMinutes = priorRounding;
                if (replacement != null)
                    replacement.Dispose();
                throw;
            }
            if (!reconnect)
            {
                SetStatus("Settings saved.");
                return;
            }
            if (api != null)
                api.Dispose();
            api = replacement;

            remote.Clear();
            loadedDate = null;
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
            await Task.WhenAll(LoadProjectsAndOptionsAsync(), LoadDayAsync());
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

        private async Task LoadDayAsync()
        {
            DateTime requested = SelectedDay;
            List<HourEntry> result = await api.GetHoursAsync(state.Settings.EmployeeId, requested);
            loadedDate = requested;
            remote = result;
            RenderEntries();
        }

        private async Task ChangeDayAsync()
        {
            DateTime today = TrackerClock.Today(DateTimeOffset.UtcNow);
            bool followToday = SelectedDay == currentDay;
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
                await Task.WhenAll(LoadProjectsAndOptionsAsync(), followToday ? LoadDayAsync() : Task.FromResult(0));
            else
                RenderEntries();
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
            if (running == null || project == null || MatchesBooking(running, option))
                return true;

            bool projectOnly = !running.HasBooking && option == null &&
                project.Id == optionsProjectId && project.Id != running.ProjectId;
            if (!projectOnly && !IsAvailableBooking(project, option))
                return true;

            try
            {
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

            ChangeActiveTimer(next => next.StartedAt = startedAt);
            if (newDay != previousDay && bookingCatalog != null)
                LoadBookingChoicesForCurrentDates();
            SetStatus("Timer start updated.");
        }

        private void ChangeActiveTimer(Action<RunningTimer> editTimer)
        {
            RunningTimer current = state.ActiveTimer;
            var next = new RunningTimer
            {
                StartedAt = current.StartedAt,
                ProjectId = current.ProjectId,
                ProjectName = current.ProjectName,
                ServiceId = current.ServiceId,
                ServiceName = current.ServiceName,
                TypeId = current.TypeId,
                TypeName = current.TypeName,
                Note = current.Note
            };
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
                store.Save(state);
            }
            catch
            {
                state.ActiveTimer = prior;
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

            SaveActiveTimer(null);
            note.Text = string.Empty;
            if (bookingCatalog != null)
                LoadBookingChoicesForCurrentDates();
            SetStatus("Timer discarded.");
        }

        private async Task StopAsync()
        {
            RunningTimer running = state.ActiveTimer;
            if (running == null)
                return;
            if (!CanStop())
                throw new InvalidOperationException("Finish selecting the project and hour type before stopping the timer.");

            List<PendingEntry> stopped = TrackerClock.Split(running, DateTimeOffset.UtcNow);
            state.ActiveTimer = null;
            state.Pending.AddRange(stopped);
            try
            {
                store.Save(state);
            }
            catch
            {
                state.ActiveTimer = running;
                state.Pending.RemoveRange(state.Pending.Count - stopped.Count, stopped.Count);
                throw;
            }

            if (bookingCatalog != null)
                LoadBookingChoicesForCurrentDates();
            UpdateClock();
            RenderEntries();
            if (stopped.Count == 0)
            {
                SetStatus("The timer stopped before any elapsed time was recorded.");
                return;
            }
            if (api == null)
            {
                SaveIssue("Time kept on this device. Connect to Simplicate to sync it.");
                return;
            }

            SetStatus("Timer stopped. Saving to Simplicate…");
            var sync = new TrackerSync(store, state, api);
            string saveError = null;
            foreach (PendingEntry pending in stopped)
            {
                try
                {
                    await sync.SaveAsync(pending);
                }
                catch (Exception error)
                {
                    if (saveError == null)
                        saveError = error.Message;
                }
            }

            try
            {
                await LoadDayAsync();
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
                SetStatus("Saved " + FormatMinutes(stopped.Sum(item => item.Minutes)) + " to Simplicate.");
            else
                SaveIssue("Unsynced time kept on this device. " + saveError);
        }

        private async Task SyncSelectedAsync()
        {
            var pending = SelectedItem() as PendingEntry;
            if (pending == null || api == null)
                return;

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
                Status = TrackerSync.NeedsCheck(item) ? "Check save" : item.Status == "Rejected" ? "Rejected" : "Pending sync",
                Detail = item.Error
            }).Concat(saved.Select(item => new
            {
                Hour = item, Tag = (object)item, Status = item.IsEditable ? "Saved" : "Read only", Detail = item.EditReason
            })).OrderBy(item => OverviewTime(item.Hour, item.Hour.StartDate) ?? DateTime.MaxValue)
                .ThenBy(item => OverviewTime(item.Hour, item.Hour.EndDate) ?? DateTime.MaxValue)
                .ThenBy(item => item.Hour.ProjectName);

            entries.Items.Clear();
            foreach (var item in rows)
                AddRow(item.Hour, item.Tag, item.Status, item.Detail, selectedId);

            bool hasEntries = entries.Items.Count != 0;
            entries.IsVisible = hasEntries;
            empty.IsVisible = !hasEntries;
            if (state.Settings == null)
                empty.Text = "Connect Simplicate in Settings to see your time entries here.";
            else if (loadedDate == visible)
                empty.Text = "No time entries for this day.";
            else
                empty.Text = "Time entries have not been loaded for this day.";

            string savedTotal = loadedDate == visible ? FormatMinutes(saved.Sum(item => item.Minutes)) + " saved" : "Saved total unavailable";
            string pendingToday = local.Count == 0 ? string.Empty : "   ·   " + FormatMinutes(local.Sum(item => item.Minutes)) + " pending for this day";
            int pendingOtherDays = state.Pending.Count - local.Count;
            string pendingOther = pendingOtherDays == 0 ? string.Empty : "   ·   " + pendingOtherDays + " unsynced on other dates";
            total.Text = savedTotal + pendingToday + pendingOther;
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
            var cells = new Grid { ColumnDefinitions = new ColumnDefinitions("56,56,74,3*,2.5*,3.5*,98") };
            for (int i = 0; i < values.Length; i++)
            {
                var cell = new TextBlock
                {
                    Text = values[i], TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0)
                };
                if (i == 6)
                    cell.Foreground = tag is PendingEntry ? Danger : Muted;
                Grid.SetColumn(cell, i);
                cells.Children.Add(cell);
            }
            var row = new ListBoxItem { Content = cells, Tag = tag };
            ToolTip.SetTip(row, string.Join("\n", new[] { booking, description, detail }.Where(value => !string.IsNullOrWhiteSpace(value))));
            AutomationProperties.SetName(row, string.Join(" ", values));
            entries.Items.Add(row);
            if (selectedId != null && EntryKey(tag) == selectedId)
                entries.SelectedItem = row;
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
            workDate.IsEnabled = !busy;
            refresh.IsEnabled = !busy && connected;
            projectEditor.IsEnabled = !busy && connected;
            if (!projectEditor.IsEnabled)
                HideProjectResults();
            options.IsEnabled = !busy && connected && hasSelectableOptions && project != null && optionsProjectId == project.Id;
            note.IsEnabled = !busy && (running || connected);
            editStart.IsVisible = running;
            editStart.IsEnabled = !busy && (unassigned || canStop);
            discardTimer.IsVisible = unassigned;
            discardTimer.IsEnabled = !busy && unassigned;
            runningIndicator.IsVisible = running;
            startStop.Content = running ? "Stop and save" : "Start";
            startStop.IsEnabled = !busy && (running ? canStop : connected);
            trayStop.IsEnabled = !busy && canStop;

            object selected = SelectedItem();
            var pending = selected as PendingEntry;
            var saved = selected as HourEntry;
            edit.IsEnabled = !busy && ((pending != null && !TrackerSync.NeedsCheck(pending)) || (connected && saved != null && saved.IsEditable));
            syncButton.IsVisible = pending != null;
            syncButton.IsEnabled = !busy && connected && pending != null;
            syncButton.Content = pending != null && TrackerSync.NeedsCheck(pending) ? "Check save" : "Sync entry";
            discard.IsVisible = pending != null;
            discard.IsEnabled = !busy && pending != null;
            roundDay.IsEnabled = !busy && connected;
            UpdateInstallerAvailability();
        }

        private void UpdateClock()
        {
            RunningTimer active = state.ActiveTimer;
            if (active == null)
            {
                elapsed.Text = "00:00:00";
                activity.Text = state.Settings == null ? "Connect Simplicate to start" : "Ready";
                tray.ToolTipText = availableUpdate == null ? Title : "Update available · v" + availableUpdate.Version.ToString(3);
                return;
            }

            TimeSpan span = DateTimeOffset.UtcNow - active.StartedAt;
            if (span < TimeSpan.Zero)
                span = TimeSpan.Zero;
            elapsed.Text = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", (long)span.TotalHours, span.Minutes, span.Seconds);
            activity.Text = string.Join("  ·  ", new[] { active.ProjectName ?? "No project selected", active.TypeName, active.Note }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            tray.ToolTipText = "Simplicate timer  " + elapsed.Text;
        }

        private static string FormatMinutes(int minutes)
        {
            return minutes < 60 ? minutes + "m" : minutes / 60 + "h " + (minutes % 60).ToString("00", CultureInfo.InvariantCulture) + "m";
        }

        private void SetReadyStatus()
        {
            if (state.ActiveTimer != null && !CanStop())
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
            status.Foreground = error ? Danger : Muted;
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
