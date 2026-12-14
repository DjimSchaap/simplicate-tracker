using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SimplicateTracker
{
    internal sealed partial class MainForm : Form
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
        private readonly Button editStart = Theme.Button("Edit start", false);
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
        private DateTime optionsStartDate;
        private DateTime optionsDate;
        private BookingOption savedBookingOption;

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
            RestoreActiveBooking();
            RenderEntries();
            UpdateClock();
            UpdateAvailability();

            settings.Click += async (sender, args) => await RunAsync(ConfigureAsync);
            startStop.Click += async (sender, args) => await RunAsync(state.ActiveTimer == null ? (Func<Task>)StartAsync : StopAsync);
            editStart.Click += async (sender, args) => await RunAsync(EditStartAsync);
            refresh.Click += async (sender, args) => await RunAsync(RefreshAsync);
            roundDay.Click += async (sender, args) => await RunAsync(RoundDayAsync);
            edit.Click += async (sender, args) => await RunAsync(EditAsync);
            syncButton.Click += async (sender, args) => await RunAsync(SyncSelectedAsync);
            discard.Click += async (sender, args) => await RunAsync(DiscardSelectedAsync);
            entries.DoubleClick += async (sender, args) => { if (edit.Enabled) await RunAsync(EditAsync); };
            entries.SelectedIndexChanged += (sender, args) => UpdateAvailability();
            entries.SizeChanged += (sender, args) => ResizeColumns();
            options.SelectedIndexChanged += (sender, args) =>
            {
                if (!updatingPickers && !busy)
                    ApplySelectedBooking();
                UpdateAvailability();
            };
            note.TextChanged += (sender, args) => SaveActiveNote();
            projects.TextUpdate += (sender, args) =>
            {
                if (state.ActiveTimer != null && !CanStop())
                    SetStatus("Select a project and hour type to finish changing your booking.");
                UpdateAvailability();
            };
            projects.KeyDown += async (sender, args) =>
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
                    if (!busy && optionsProjectId != matching[0].Id)
                        await RunAsync(() => LoadOptionsAsync(true));
                }
            };
            projects.SelectedIndexChanged += async (sender, args) =>
            {
                if (!updatingPickers && !busy)
                    await RunAsync(() => LoadOptionsAsync(true));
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
                Dock = DockStyle.Fill, ColumnCount = 3, BackColor = Color.FromArgb(32, 29, 65),
                Padding = new Padding(17, 0, 17, 0), Margin = new Padding(0)
            };
            clockBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            clockBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            clockBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            elapsed.Font = new Font("Consolas", 30, FontStyle.Regular);
            elapsed.Anchor = AnchorStyles.Left;
            clockBar.Controls.Add(elapsed, 0, 0);
            activity.Dock = DockStyle.Fill;
            activity.TextAlign = ContentAlignment.MiddleRight;
            activity.AutoSize = false;
            activity.AutoEllipsis = true;
            clockBar.Controls.Add(activity, 1, 0);
            editStart.Anchor = AnchorStyles.Right;
            editStart.Margin = new Padding(12, 0, 0, 0);
            editStart.AccessibleName = "Edit timer start";
            clockBar.Controls.Add(editStart, 2, 0);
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
            var overviewActions = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), ColumnCount = 2, RowCount = 1 };
            overviewActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            overviewActions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            overviewActions.Controls.Add(actions, 0, 0);
            roundDay.Margin = new Padding(0, 9, 0, 0);
            overviewActions.Controls.Add(roundDay, 1, 0);
            overview.Controls.Add(overviewActions, 0, 3);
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
            using (var dialog = new SettingsDialog(state.Settings, state.RoundToFiveMinutes))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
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
                await LoadProjectsAsync();
            }
            catch (Exception error)
            {
                if (state.ActiveTimer == null)
                    throw;
                RestoreActiveBooking();
                throw new InvalidOperationException(error.Message + " The timer kept its current booking.", error);
            }

            await LoadOptionsAsync();
        }

        private async Task LoadProjectsAsync()
        {
            var selected = projects.SelectedItem as Project;
            RunningTimer running = state.ActiveTimer;
            string wanted = selected != null ? selected.Id : running == null ? null : running.ProjectId;
            List<Project> result = await api.GetProjectsAsync();
            if (running != null && !result.Any(project => project.Id == running.ProjectId))
                result.Add(new Project { Id = running.ProjectId, Name = running.ProjectName });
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

        private async Task LoadOptionsAsync(bool selectOnlyOption = false)
        {
            var project = projects.SelectedItem as Project;
            var previous = options.SelectedItem as BookingOption;
            options.Items.Clear();
            optionsProjectId = null;
            savedBookingOption = null;
            if (project == null || api == null)
                return;

            DateTime day = TrackerClock.Today(DateTimeOffset.UtcNow);
            RunningTimer running = state.ActiveTimer;
            DateTime firstDay = running == null ? day : TrackerClock.Today(running.StartedAt);
            SetStatus("Loading services and hour types…");
            List<BookingOption> result;
            try
            {
                result = await GetOptionsForDatesAsync(project.Id, firstDay, day);
            }
            catch (Exception error)
            {
                if (state.ActiveTimer == null)
                    throw;
                RestoreActiveBooking();
                throw new InvalidOperationException(error.Message + " The timer kept its current booking.", error);
            }

            bool isCurrentProject = running != null && project.Id == running.ProjectId;
            if (running != null && !isCurrentProject && result.Count == 0)
            {
                RestoreActiveBooking();
                SetStatus("No hour types are available for that project on the tracked dates. The timer kept its current booking.", true);
                return;
            }

            updatingPickers = true;
            try
            {
                options.Items.AddRange(result.OrderBy(option => option.ServiceName).ThenBy(option => option.TypeName).Cast<object>().ToArray());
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

        private async Task<List<BookingOption>> GetOptionsForDatesAsync(string projectId, DateTime firstDay, DateTime lastDay)
        {
            if (firstDay == lastDay)
                return await api.GetBookingOptionsAsync(projectId, firstDay);

            // A service's registration dates form a continuous period. Check both ends of a multi-day timer.
            var results = await Task.WhenAll(api.GetBookingOptionsAsync(projectId, firstDay), api.GetBookingOptionsAsync(projectId, lastDay));
            return results[0].Where(first => results[1].Any(last => last.ServiceId == first.ServiceId && last.TypeId == first.TypeId)).ToList();
        }

        private void RestoreActiveBooking()
        {
            RunningTimer running = state.ActiveTimer;
            if (running == null)
                return;

            updatingPickers = true;
            try
            {
                var project = projects.Items.Cast<Project>().FirstOrDefault(candidate => candidate.Id == running.ProjectId);
                if (project == null)
                {
                    project = new Project { Id = running.ProjectId, Name = running.ProjectName };
                    projects.Items.Add(project);
                }
                projects.SelectedItem = project;
                projects.Text = project.ToString();
                options.Items.Clear();
                optionsProjectId = null;
                savedBookingOption = SavedBooking(running);
                options.Items.Add(savedBookingOption);
                options.SelectedItem = savedBookingOption;
                note.Text = running.Note ?? string.Empty;
            }
            finally
            {
                updatingPickers = false;
            }
        }

        private static BookingOption SavedBooking(RunningTimer running)
        {
            return new BookingOption
            {
                ProjectId = running.ProjectId,
                ServiceId = running.ServiceId,
                ServiceName = running.ServiceName,
                TypeId = running.TypeId,
                TypeName = running.TypeName
            };
        }

        private void ClearPickers()
        {
            updatingPickers = true;
            projects.Items.Clear();
            projects.Text = string.Empty;
            options.Items.Clear();
            optionsProjectId = null;
            savedBookingOption = null;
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
            if (!IsAvailableBooking(project, option))
                throw new InvalidOperationException("Select a project, service, and hour type first.");

            SaveActiveTimer(new RunningTimer
            {
                StartedAt = now,
                ProjectId = project.Id,
                ProjectName = project.Name,
                ServiceId = option.ServiceId,
                ServiceName = option.ServiceName,
                TypeId = option.TypeId,
                TypeName = option.TypeName,
                Note = note.Text
            });
            SetStatus("Timer running. You can close the window and reopen it from the tray.");
        }

        private bool ApplySelectedBooking()
        {
            RunningTimer running = state.ActiveTimer;
            var project = projects.SelectedItem as Project;
            var option = options.SelectedItem as BookingOption;
            if (running == null || MatchesBooking(running, option) || !IsAvailableBooking(project, option))
                return true;

            try
            {
                ChangeActiveTimer(next =>
                {
                    next.ProjectId = project.Id;
                    next.ProjectName = project.Name;
                    next.ServiceId = option.ServiceId;
                    next.ServiceName = option.ServiceName;
                    next.TypeId = option.TypeId;
                    next.TypeName = option.TypeName;
                });
                SetStatus("Booking updated for the running timer.");
                return true;
            }
            catch (Exception error)
            {
                RestoreActiveBooking();
                SetStatus("The booking could not be saved on this PC. " + error.Message, true);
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
                SetStatus("The description could not be saved on this PC. " + error.Message, true);
            }
        }

        private async Task EditStartAsync()
        {
            RunningTimer running = state.ActiveTimer;
            if (running == null || !CanStop())
                return;

            DateTimeOffset startedAt;
            using (var dialog = new ActiveTimerDialog(running.StartedAt))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                startedAt = dialog.StartedAt;
            }
            if (startedAt == running.StartedAt)
                return;

            DateTime previousDay = TrackerClock.Today(running.StartedAt);
            DateTime newDay = TrackerClock.Today(startedAt);
            if (newDay < previousDay)
            {
                if (api == null)
                    throw new InvalidOperationException("Connect to Simplicate to move the timer start to an earlier date.");
                var result = await GetOptionsForDatesAsync(running.ProjectId, newDay, TrackerClock.Today(DateTimeOffset.UtcNow));
                if (!result.Any(option => MatchesBooking(running, option)))
                    throw new InvalidOperationException("The timer's project and hour type cannot be used for the earlier date.");
            }

            ChangeActiveTimer(next => next.StartedAt = startedAt);
            if (newDay != previousDay && api != null)
                await LoadOptionsAsync();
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

        private bool IsAvailableBooking(Project project, BookingOption option)
        {
            DateTime today = TrackerClock.Today(DateTimeOffset.UtcNow);
            DateTime firstDay = state.ActiveTimer == null ? today : TrackerClock.Today(state.ActiveTimer.StartedAt);
            return api != null && project != null && option != null && !ReferenceEquals(savedBookingOption, option) &&
                optionsProjectId == project.Id && option.ProjectId == project.Id && projects.Text == project.ToString() &&
                optionsDate == today && optionsStartDate == firstDay;
        }

        private bool CanStop()
        {
            RunningTimer running = state.ActiveTimer;
            var project = projects.SelectedItem as Project;
            return running != null && project != null && running.ProjectId == project.Id && projects.Text == project.ToString() &&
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
            var project = projects.SelectedItem as Project;
            bool canStop = running && CanStop();
            settings.Enabled = !busy;
            workDate.Enabled = !busy;
            refresh.Enabled = !busy && connected;
            projects.Enabled = !busy && connected;
            options.Enabled = !busy && connected && options.Items.Count != 0 && project != null &&
                optionsProjectId == project.Id && projects.Text == project.ToString();
            note.Enabled = !busy && (running || connected);
            editStart.Visible = running;
            editStart.Enabled = !busy && canStop;
            startStop.Text = running ? "Stop and save" : "Start";
            startStop.Enabled = !busy && (running ? canStop : IsAvailableBooking(project, options.SelectedItem as BookingOption));
            trayStop.Enabled = !busy && canStop;

            object selected = SelectedItem();
            var pending = selected as PendingEntry;
            var saved = selected as HourEntry;
            edit.Enabled = !busy && ((pending != null && !TrackerSync.NeedsCheck(pending)) || (connected && saved != null && saved.IsEditable));
            syncButton.Visible = pending != null;
            syncButton.Enabled = !busy && connected && pending != null;
            syncButton.Text = pending != null && TrackerSync.NeedsCheck(pending) ? "Check save" : "Sync entry";
            discard.Visible = pending != null;
            discard.Enabled = !busy && pending != null;
            roundDay.Enabled = !busy && connected;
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
            if (state.ActiveTimer != null && !CanStop())
                SetStatus("Select a project and hour type to finish changing your booking.");
            else if (state.ActiveTimer != null && savedBookingOption != null && ReferenceEquals(options.SelectedItem, savedBookingOption))
                SetStatus("The timer is using its saved booking. Refresh to reload available hour types.");
            else if (projects.Items.Count == 0)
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
