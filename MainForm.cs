using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SimplicateTracker
{
    internal sealed class MainForm : Form
    {
        private readonly TrackerStore store;
        private readonly TrackerState state;
        private readonly NotifyIcon tray;
        private readonly ToolStripMenuItem trayStop;
        private readonly Timer tick = new Timer { Interval = 500 };
        private readonly ComboBox projects = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDown,
            AutoCompleteMode = AutoCompleteMode.SuggestAppend,
            AutoCompleteSource = AutoCompleteSource.ListItems,
            MaxDropDownItems = 12
        };
        private readonly ComboBox options = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, MaxDropDownItems = 12 };
        private readonly TextBox note = new TextBox { MaxLength = 1000 };
        private readonly Button settings = Theme.Button("Settings", false);
        private readonly Button startStop = Theme.Button("Start", true);
        private readonly Button refresh = Theme.Button("Refresh", false);
        private readonly Button edit = Theme.Button("Edit entry", false);
        private readonly Button syncButton = Theme.Button("Sync entry", false);
        private readonly Button discard = Theme.Button("Discard local entry", false);
        private readonly Label elapsed = Theme.Label("00:00:00", Color.White, 29, FontStyle.Bold);
        private readonly Label activity = Theme.Label("Ready", Color.FromArgb(218, 223, 246), 10);
        private readonly Label total = Theme.Label(string.Empty, Theme.Muted, 10);
        private readonly Label status = Theme.Label(string.Empty, Theme.Muted, 9.5f);
        private readonly Label empty = Theme.Label(string.Empty, Theme.Muted, 11);
        private readonly DateTimePicker workDate = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "ddd, d MMM yyyy", Width = 151 };
        private readonly ListView entries = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            GridLines = false,
            HideSelection = false,
            MultiSelect = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            ShowItemToolTips = true,
            BorderStyle = BorderStyle.FixedSingle,
            AccessibleName = "Daily time entries"
        };

        private SimplicateApi api;
        private List<HourEntry> remote = new List<HourEntry>();
        private DateTime? loadedDate;
        private DateTime currentDay;
        private bool exited;
        private bool busy;
        private bool updatingPickers;
        private bool settingDate;
        private string optionsProjectId;
        private DateTime optionsDate;

        internal MainForm(TrackerStore store, TrackerState state)
        {
            this.store = store;
            this.state = state;
            Text = "Simplicate Time Tracker";
            Font = new Font("Segoe UI", 10);
            ForeColor = Theme.Ink;
            BackColor = Theme.Canvas;
            ClientSize = new Size(850, 685);
            MinimumSize = new Size(716, 637);
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterScreen;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open time tracker", null, (sender, args) => RestoreWindow());
            trayStop = (ToolStripMenuItem)menu.Items.Add("Stop and save", null, async (sender, args) => await RunAsync(StopAsync));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, (sender, args) => Quit());
            tray = new NotifyIcon { Text = Text, Icon = Icon, ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (sender, args) => { if (args.Button == MouseButtons.Left) RestoreWindow(); };

            InitializeLayout();
            currentDay = TrackerClock.Today(DateTimeOffset.UtcNow);
            workDate.MaxDate = currentDay;
            workDate.Value = currentDay;
            RenderEntries();
            UpdateClock();
            UpdateAvailability();

            settings.Click += async (sender, args) => await RunAsync(ConfigureAsync);
            startStop.Click += async (sender, args) => await RunAsync(state.ActiveTimer == null ? (Func<Task>)StartAsync : StopAsync);
            refresh.Click += async (sender, args) => await RunAsync(RefreshAsync);
            edit.Click += async (sender, args) => await RunAsync(EditAsync);
            syncButton.Click += async (sender, args) => await RunAsync(SyncSelectedAsync);
            discard.Click += async (sender, args) => await RunAsync(DiscardSelectedAsync);
            entries.DoubleClick += async (sender, args) => { if (edit.Enabled) await RunAsync(EditAsync); };
            entries.SelectedIndexChanged += (sender, args) => UpdateAvailability();
            entries.SizeChanged += (sender, args) => ResizeColumns();
            options.SelectedIndexChanged += (sender, args) => UpdateAvailability();
            projects.TextUpdate += (sender, args) => UpdateAvailability();
            projects.KeyDown += (sender, args) =>
            {
                if (args.KeyCode != Keys.Enter || busy)
                    return;
                string term = projects.Text.Trim();
                var matching = projects.Items.Cast<Project>().Where(project =>
                    string.Equals(project.ToString(), term, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(project.Name, term, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(project.Number, term, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                if (matching.Count == 1)
                {
                    projects.Text = matching[0].ToString();
                    projects.SelectedItem = matching[0];
                    UpdateAvailability();
                    args.SuppressKeyPress = true;
                }
            };
            projects.SelectedIndexChanged += async (sender, args) =>
            {
                if (!updatingPickers && !busy)
                    await RunAsync(LoadOptionsAsync);
            };
            workDate.ValueChanged += async (sender, args) =>
            {
                if (!settingDate && !busy)
                    await RunAsync(RefreshDayAsync);
            };
            Shown += async (sender, args) => await RunAsync(ConnectAtStartupAsync);
            Resize += (sender, args) => { if (WindowState == FormWindowState.Minimized) Hide(); };
            FormClosing += (sender, args) =>
            {
                if (!exited && args.CloseReason == CloseReason.UserClosing)
                {
                    args.Cancel = true;
                    Hide();
                }
            };
            FormClosed += (sender, args) =>
            {
                tick.Dispose();
                tray.Dispose();
                menu.Dispose();
                if (api != null)
                    api.Dispose();
            };
            tick.Tick += async (sender, args) =>
            {
                UpdateClock();
                if (!busy && TrackerClock.Today(DateTimeOffset.UtcNow) != currentDay)
                    await RunAsync(ChangeDayAsync);
            };
            tick.Start();
        }

        private void InitializeLayout()
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(22, 17, 22, 12) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 224));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));

            var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            heading.Controls.Add(Theme.Label("Simplicate Time Tracker", Theme.Ink, 19, FontStyle.Bold), 0, 0);
            settings.Margin = new Padding(0);
            heading.Controls.Add(settings, 1, 0);
            layout.Controls.Add(heading, 0, 0);

            var timerCard = new TableLayoutPanel
            {
                BackColor = Color.White, Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1,
                Margin = new Padding(0, 0, 0, 14), Padding = new Padding(1), CellBorderStyle = TableLayoutPanelCellBorderStyle.None
            };
            timerCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            timerCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            timerCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var clockBar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 2, BackColor = Color.FromArgb(32, 29, 65),
                Padding = new Padding(17, 0, 17, 0), Margin = new Padding(0)
            };
            clockBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 218));
            clockBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            elapsed.Font = new Font("Consolas", 30, FontStyle.Regular);
            elapsed.Anchor = AnchorStyles.Left;
            clockBar.Controls.Add(elapsed, 0, 0);
            activity.Dock = DockStyle.Fill;
            activity.TextAlign = ContentAlignment.MiddleRight;
            activity.AutoSize = false;
            activity.AutoEllipsis = true;
            clockBar.Controls.Add(activity, 1, 0);
            timerCard.Controls.Add(clockBar, 0, 0);

            var inputs = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 3, Margin = new Padding(0), Padding = new Padding(17, 13, 17, 8) };
            inputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            inputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
            inputs.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            inputs.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
            inputs.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
            var projectField = SettingsDialog.Field("Project", projects);
            projectField.Margin = new Padding(0, 0, 12, 4);
            inputs.Controls.Add(projectField, 0, 0);
            var optionField = SettingsDialog.Field("Service and hour type", options);
            inputs.Controls.Add(optionField, 1, 0);
            inputs.SetColumnSpan(optionField, 2);
            var noteField = SettingsDialog.Field("Description", note);
            noteField.Margin = new Padding(0, 0, 12, 4);
            inputs.Controls.Add(noteField, 0, 1);
            inputs.SetColumnSpan(noteField, 2);
            startStop.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            startStop.Margin = new Padding(0, 0, 0, 5);
            inputs.Controls.Add(startStop, 2, 1);
            timerCard.Controls.Add(inputs, 0, 1);
            layout.Controls.Add(timerCard, 0, 1);

            var overview = new TableLayoutPanel
            {
                BackColor = Color.White, Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
                Padding = new Padding(17, 12, 17, 10), Margin = new Padding(0)
            };
            overview.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            overview.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            overview.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            overview.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            overview.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));

            var overviewHeader = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = new Padding(0) };
            overviewHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            overviewHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            overviewHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            overviewHeader.Controls.Add(Theme.Label("Daily overview", Theme.Ink, 15, FontStyle.Bold), 0, 0);
            workDate.AccessibleName = "Overview date";
            workDate.Margin = new Padding(0, 3, 10, 0);
            overviewHeader.Controls.Add(workDate, 1, 0);
            refresh.Margin = new Padding(0);
            overviewHeader.Controls.Add(refresh, 2, 0);
            overview.Controls.Add(overviewHeader, 0, 0);
            total.Margin = new Padding(0, 3, 0, 0);
            overview.Controls.Add(total, 0, 1);

            var entryPanel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
            entries.Dock = DockStyle.Fill;
            entries.Columns.Add("Duration", 78);
            entries.Columns.Add("Project", 178);
            entries.Columns.Add("Hour type", 166);
            entries.Columns.Add("Description", 238);
            entries.Columns.Add("Status", 99);
            empty.AutoSize = false;
            empty.TextAlign = ContentAlignment.MiddleCenter;
            empty.Dock = DockStyle.Fill;
            entryPanel.Controls.Add(entries);
            entryPanel.Controls.Add(empty);
            overview.Controls.Add(entryPanel, 0, 2);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0, 9, 0, 0) };
            actions.Controls.Add(edit);
            actions.Controls.Add(syncButton);
            actions.Controls.Add(discard);
            overview.Controls.Add(actions, 0, 3);
            layout.Controls.Add(overview, 0, 2);

            status.Dock = DockStyle.Fill;
            status.AutoSize = false;
            status.TextAlign = ContentAlignment.MiddleLeft;
            status.AutoEllipsis = true;
            layout.Controls.Add(status, 0, 3);
            Controls.Add(layout);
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
                UpdateClock();
                UpdateAvailability();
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
            using (var dialog = new SettingsDialog(state.Settings))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;

                ConnectionSettings prior = state.Settings;
                ConnectionSettings next = dialog.Settings;
                if (prior != null && (state.ActiveTimer != null || state.Pending.Count != 0) &&
                    (prior.Tenant != next.Tenant || prior.EmployeeId != next.EmployeeId))
                    throw new InvalidOperationException("Finish the running timer and resolve unsynced entries before changing the workspace or employee.");

                var replacement = new SimplicateApi(next.Tenant, next.Key, next.Secret);
                state.Settings = next;
                try
                {
                    store.Save(state);
                }
                catch
                {
                    state.Settings = prior;
                    replacement.Dispose();
                    throw;
                }
                if (api != null)
                    api.Dispose();
                api = replacement;
            }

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
            await Task.WhenAll(LoadProjectsAsync(), LoadDayAsync());
            await LoadOptionsAsync();
            SetReadyStatus();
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

        private async Task LoadProjectsAsync()
        {
            var selected = projects.SelectedItem as Project;
            string wanted = selected != null ? selected.Id : state.ActiveTimer == null ? null : state.ActiveTimer.ProjectId;
            List<Project> result = await api.GetProjectsAsync();
            updatingPickers = true;
            projects.BeginUpdate();
            try
            {
                projects.Items.Clear();
                projects.Items.AddRange(result.OrderBy(project => project.Name).ThenBy(project => project.Number).Cast<object>().ToArray());
                Project restored = result.FirstOrDefault(project => project.Id == wanted);
                if (restored != null)
                    projects.SelectedItem = restored;
                else if (result.Count == 1)
                    projects.SelectedIndex = 0;
                else
                    projects.Text = string.Empty;
            }
            finally
            {
                projects.EndUpdate();
                updatingPickers = false;
            }
        }

        private async Task LoadOptionsAsync()
        {
            var project = projects.SelectedItem as Project;
            var previous = options.SelectedItem as BookingOption;
            options.Items.Clear();
            optionsProjectId = null;
            if (project == null || api == null)
                return;

            DateTime day = TrackerClock.Today(DateTimeOffset.UtcNow);
            SetStatus("Loading services and hour types…");
            List<BookingOption> result = await api.GetBookingOptionsAsync(project.Id, day);
            options.Items.AddRange(result.OrderBy(option => option.ServiceName).ThenBy(option => option.TypeName).Cast<object>().ToArray());
            optionsProjectId = project.Id;
            optionsDate = day;
            if (previous != null)
            {
                BookingOption restored = result.FirstOrDefault(option => option.ServiceId == previous.ServiceId && option.TypeId == previous.TypeId);
                if (restored != null)
                    options.SelectedItem = restored;
            }
            if (options.SelectedIndex < 0 && result.Count == 1)
                options.SelectedIndex = 0;

            if (result.Count == 0)
                SetStatus("This project has no available service and hour type for today.", true);
            else
                SetReadyStatus();
        }

        private void ClearPickers()
        {
            updatingPickers = true;
            projects.Items.Clear();
            projects.Text = string.Empty;
            options.Items.Clear();
            optionsProjectId = null;
            updatingPickers = false;
        }

        private async Task LoadDayAsync()
        {
            DateTime requested = workDate.Value.Date;
            List<HourEntry> result = await api.GetHoursAsync(state.Settings.EmployeeId, requested);
            loadedDate = requested;
            remote = result;
            RenderEntries();
        }

        private async Task ChangeDayAsync()
        {
            DateTime today = TrackerClock.Today(DateTimeOffset.UtcNow);
            bool followToday = workDate.Value.Date == currentDay;
            currentDay = today;
            settingDate = true;
            try
            {
                workDate.MaxDate = today;
                if (followToday)
                    workDate.Value = today;
            }
            finally
            {
                settingDate = false;
            }
            if (api != null)
                await Task.WhenAll(LoadOptionsAsync(), followToday ? LoadDayAsync() : Task.FromResult(0));
            else
                RenderEntries();
        }

        private async Task StartAsync()
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (optionsDate != TrackerClock.Today(now))
            {
                await LoadOptionsAsync();
                now = DateTimeOffset.UtcNow;
            }
            var project = projects.SelectedItem as Project;
            var option = options.SelectedItem as BookingOption;
            if (!CanStart(project, option))
                throw new InvalidOperationException("Select a project, service, and hour type first.");

            state.ActiveTimer = new RunningTimer
            {
                StartedAt = now,
                ProjectId = project.Id,
                ProjectName = project.Name,
                ServiceId = option.ServiceId,
                ServiceName = option.ServiceName,
                TypeId = option.TypeId,
                TypeName = option.TypeName,
                Note = note.Text.Trim()
            };

            try
            {
                store.Save(state);
            }
            catch
            {
                state.ActiveTimer = null;
                throw;
            }
            SetStatus("Timer running. You can close the window and reopen it from the tray.");
        }

        private async Task StopAsync()
        {
            RunningTimer running = state.ActiveTimer;
            if (running == null)
                return;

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

            UpdateClock();
            RenderEntries();
            if (stopped.Count == 0)
            {
                SetStatus("The timer stopped before any elapsed time was recorded.");
                return;
            }
            if (api == null)
            {
                SaveIssue("Time kept on this PC. Connect to Simplicate to sync it.");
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
                SaveIssue("Unsynced time kept on this PC. " + saveError);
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
                        var answer = MessageBox.Show(this,
                            "No matching new entry appeared in Simplicate. Check your timesheet before retrying. Try the save again?",
                            "Retry time entry", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                        if (answer != DialogResult.Yes)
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
            using (var dialog = new EditDialog(original, async (start, end, description) =>
            {
                const string timestamp = "yyyy-MM-dd HH:mm:ss";
                var correction = new HourEntry
                {
                    Id = original.Id,
                    WorkDate = original.WorkDate,
                    Minutes = start.HasValue ? (int)(end.Value - start.Value).TotalMinutes : original.Minutes,
                    Note = description,
                    IsTimeDefined = original.IsTimeDefined || start.HasValue,
                    StartDate = start.HasValue ? start.Value.ToString(timestamp, CultureInfo.InvariantCulture) : original.StartDate,
                    EndDate = end.HasValue ? end.Value.ToString(timestamp, CultureInfo.InvariantCulture) : original.EndDate
                };

                if (pending != null)
                {
                    EditPending(pending, correction);
                    return;
                }

                await SaveCorrectionAsync(correction, saved);
            }))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
            }

            if (pending == null)
                await ReloadAfterSaveAsync("Correction saved in Simplicate.");
            else
            {
                RenderEntries();
                SetStatus("Correction kept on this PC. Select Sync entry to send it to Simplicate.");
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

        private async Task SaveCorrectionAsync(HourEntry correction, HourEntry original)
        {
            try
            {
                await api.UpdateHoursAsync(state.Settings.EmployeeId, correction, original);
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

        private Task DiscardSelectedAsync()
        {
            var pending = SelectedItem() as PendingEntry;
            if (pending == null)
                return Task.FromResult(0);

            DialogResult answer = MessageBox.Show(this,
                "Discard this entry from the app? Any entry already saved in Simplicate will still be there.",
                "Discard local entry", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
                return Task.FromResult(0);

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
            return Task.FromResult(0);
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
            DateTime visible = workDate.Value.Date;
            List<PendingEntry> local = state.Pending.Where(item => item.WorkDate == visible).ToList();
            List<HourEntry> saved = loadedDate == visible ? remote : new List<HourEntry>();
            object selected = SelectedItem();
            string selectedId = EntryKey(selected);
            entries.BeginUpdate();
            try
            {
                entries.Items.Clear();
                foreach (PendingEntry item in local)
                {
                    string label = TrackerSync.NeedsCheck(item) ? "Check save" : item.Status == "Rejected" ? "Rejected" : "Pending sync";
                    AddRow(TrackerSync.ToHourEntry(item), item, label, item.Error, selectedId);
                }
                foreach (HourEntry item in saved.OrderBy(item => item.StartDate).ThenBy(item => item.ProjectName))
                    AddRow(item, item, item.IsEditable ? "Saved" : "Read only", item.EditReason, selectedId);
            }
            finally
            {
                entries.EndUpdate();
            }

            bool hasEntries = entries.Items.Count != 0;
            entries.Visible = hasEntries;
            empty.Visible = !hasEntries;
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
            var row = new ListViewItem(new[] { FormatMinutes(hour.Minutes), hour.ProjectName, hour.TypeName, description, syncState })
            {
                Tag = tag,
                ToolTipText = string.IsNullOrWhiteSpace(detail) ? booking : detail,
                UseItemStyleForSubItems = false
            };
            row.SubItems[4].ForeColor = tag is PendingEntry ? Theme.Danger : Theme.Muted;
            entries.Items.Add(row);
            if (selectedId != null && EntryKey(tag) == selectedId)
                row.Selected = true;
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
            return entries.SelectedItems.Count == 0 ? null : entries.SelectedItems[0].Tag;
        }

        private void ResizeColumns()
        {
            if (entries.Columns.Count < 5)
                return;
            int width = entries.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4;
            if (width < 380)
                return;
            int flexible = width - 177;
            entries.Columns[0].Width = 78;
            entries.Columns[1].Width = flexible * 30 / 100;
            entries.Columns[2].Width = flexible * 28 / 100;
            entries.Columns[3].Width = flexible - entries.Columns[1].Width - entries.Columns[2].Width;
            entries.Columns[4].Width = 99;
        }

        private bool CanStart(Project project, BookingOption option)
        {
            return api != null && project != null && option != null && optionsProjectId == project.Id &&
                option.ProjectId == project.Id && projects.Text == project.ToString() &&
                optionsDate == TrackerClock.Today(DateTimeOffset.UtcNow);
        }

        private void UpdateAvailability()
        {
            bool running = state.ActiveTimer != null;
            bool connected = api != null;
            settings.Enabled = !busy;
            workDate.Enabled = !busy;
            refresh.Enabled = !busy && connected;
            projects.Enabled = !busy && !running && connected;
            options.Enabled = !busy && !running && connected && options.Items.Count != 0;
            note.Enabled = !busy && !running && connected;
            startStop.Text = running ? "Stop and save" : "Start";
            startStop.Enabled = !busy && (running || CanStart(projects.SelectedItem as Project, options.SelectedItem as BookingOption));
            trayStop.Enabled = !busy && running;

            object selected = SelectedItem();
            var pending = selected as PendingEntry;
            var saved = selected as HourEntry;
            edit.Enabled = !busy && ((pending != null && !TrackerSync.NeedsCheck(pending)) || (connected && saved != null && saved.IsEditable));
            syncButton.Visible = pending != null;
            syncButton.Enabled = !busy && connected && pending != null;
            syncButton.Text = pending != null && TrackerSync.NeedsCheck(pending) ? "Check save" : "Sync entry";
            discard.Visible = pending != null;
            discard.Enabled = !busy && pending != null;
        }

        private void UpdateClock()
        {
            RunningTimer active = state.ActiveTimer;
            if (active == null)
            {
                elapsed.Text = "00:00:00";
                activity.Text = state.Settings == null ? "Connect Simplicate to start" : "Ready";
                if (tray.Text != Text)
                    tray.Text = Text;
                return;
            }

            TimeSpan span = DateTimeOffset.UtcNow - active.StartedAt;
            if (span < TimeSpan.Zero)
                span = TimeSpan.Zero;
            elapsed.Text = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", (long)span.TotalHours, span.Minutes, span.Seconds);
            activity.Text = string.Join("  ·  ", new[] { active.ProjectName, active.TypeName, active.Note }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            tray.Text = "Simplicate timer  " + elapsed.Text;
        }

        private static string FormatMinutes(int minutes)
        {
            return minutes < 60 ? minutes + "m" : minutes / 60 + "h " + (minutes % 60).ToString("00", CultureInfo.InvariantCulture) + "m";
        }

        private void SetReadyStatus()
        {
            if (projects.Items.Count == 0)
                SetStatus("No projects found for this Simplicate connection.");
            else if (projects.SelectedItem != null && optionsProjectId != null && options.Items.Count == 0)
                SetStatus("This project has no available service and hour type for today.", true);
            else
                SetStatus("Connected to " + state.Settings.Tenant + ".");
        }

        private void SaveIssue(string message)
        {
            SetStatus(message, true);
            if (!Visible)
                tray.ShowBalloonTip(4000, "Simplicate Time Tracker", "Some time is still on this PC. Open the tracker to check the save.", ToolTipIcon.Warning);
        }

        private void SetStatus(string message, bool error = false)
        {
            status.Text = message;
            status.ForeColor = error ? Theme.Danger : Theme.Muted;
            status.AccessibleDescription = message;
        }

        private void RestoreWindow()
        {
            Show();
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Activate();
        }

        private void Quit()
        {
            if (busy)
            {
                RestoreWindow();
                SetStatus("Wait for the current Simplicate request to finish, then quit.");
                return;
            }
            if (state.ActiveTimer != null && MessageBox.Show(
                "The start time is saved. The timer will still count elapsed time when you reopen the tracker. Quit?",
                "Timer still running", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            exited = true;
            Close();
        }
    }
}
