using System;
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

namespace SimplicateTracker
{
    internal sealed class BookingDialog : TrackerDialog
    {
        private readonly AutoCompleteBox project = new AutoCompleteBox
        {
            Watermark = "Search projects",
            MinimumPrefixLength = 0,
            MaxDropDownHeight = 240
        };
        private readonly ComboBox options = new ComboBox
        {
            PlaceholderText = "Select an hour type",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxDropDownHeight = 240
        };
        private readonly TextBox note = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 72, MaxLength = 1000
        };
        private readonly TextBox startTime = new TextBox { FontSize = 18, Watermark = "HH:mm" };
        private readonly TextBox endTime = new TextBox { FontSize = 18, Watermark = "HH:mm" };

        internal BookingDialog(DateTime date, ProjectBookingCatalog catalog, TrackerState state,
            PendingEntry initial, Func<HourEntry, Task> save, bool assigning = false)
            : this(assigning ? initial.WorkDate : date, catalog, state,
                initial == null ? null : TrackerSync.ToHourEntry(initial), save,
                assigning ? "Assign time entry" : "Add time entry")
        {
        }

        internal BookingDialog(HourEntry saved, ProjectBookingCatalog catalog, TrackerState state, Func<HourEntry, Task> save)
            : this(saved.WorkDate, catalog, state, saved, save, "Correct time entry")
        {
        }

        private BookingDialog(DateTime date, ProjectBookingCatalog catalog, TrackerState state,
            HourEntry initial, Func<HourEntry, Task> save, string title)
            : base(title, 510, initial?.Id == null ? "Save entry" : "Save changes")
        {
            bool editing = initial?.Id != null;
            var day = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
            var projects = catalog.Projects(day, day);
            // Historical bookings may have closed since the original registration.
            if (editing && !projects.Any(item => item.Id == initial.ProjectId))
            {
                string name = string.IsNullOrWhiteSpace(initial.ProjectName) ? initial.ProjectId : initial.ProjectName;
                projects.Insert(0, new Project { Id = initial.ProjectId, Name = name });
            }

            project.ItemFilter = (text, item) => string.IsNullOrEmpty(text) ||
                text == project.SelectedItem?.ToString() || item.ToString().Contains(text, StringComparison.OrdinalIgnoreCase);
            project.ItemsSource = projects;
            var browse = DropdownButton("Browse projects");
            project.InnerRightContent = browse;
            browse.Click += (_, _) =>
            {
                bool open = !project.IsDropDownOpen;
                project.Focus();
                project.IsDropDownOpen = open;
            };
            project.GotFocus += (_, _) =>
            {
                if (!browse.IsPointerOver && string.IsNullOrEmpty(project.Text))
                    project.IsDropDownOpen = true;
            };
            project.SelectionChanged += (_, _) =>
            {
                var selected = project.SelectedItem as Project;
                var available = selected == null ? [] : catalog.Options(selected.Id, day, day);
                var seeded = available.FirstOrDefault(item => initial != null &&
                    item.ProjectId == initial.ProjectId && item.ServiceId == initial.ServiceId && item.TypeId == initial.TypeId);
                bool hasOptions = available.Count > 0;
                if (editing && selected?.Id == initial.ProjectId && seeded == null)
                {
                    seeded = new BookingOption
                    {
                        ProjectId = initial.ProjectId,
                        ServiceId = initial.ServiceId,
                        ServiceName = string.IsNullOrWhiteSpace(initial.ServiceName) ? initial.ServiceId : initial.ServiceName,
                        TypeId = initial.TypeId,
                        TypeName = string.IsNullOrWhiteSpace(initial.TypeName) ? initial.TypeId : initial.TypeName
                    };
                    available.Insert(0, seeded);
                }
                options.ItemsSource = available;
                options.IsEnabled = hasOptions;
                if (selected != null)
                    options.SelectedItem = seeded ?? (available.Count == 1 ? available[0] : state.RememberedOption(selected.Id, available));
                SetRecentDescriptions(state, selected);
            };
            options.IsEnabled = false;
            project.SelectedItem = projects.Count == 1 ? projects[0] : projects.FirstOrDefault(item => item.Id == initial?.ProjectId);
            note.Text = initial?.Note ?? string.Empty;
            string originalStart = editing && !initial.IsTimeDefined ? string.Empty : EditDialog.DisplayTime(initial?.StartDate);
            string originalEnd = editing && !initial.IsTimeDefined ? string.Empty : EditDialog.DisplayTime(initial?.EndDate);
            startTime.Text = originalStart;
            endTime.Text = originalEnd;

            bool durationOnly = initial?.Minutes > 0 && originalStart.Length == 0 && originalEnd.Length == 0;
            Fields.Children.Add(new TextBlock { Text = day.ToString("dddd, d MMMM yyyy"), FontWeight = FontWeight.SemiBold });
            if (durationOnly)
                AddTimeFields(startTime, endTime, $"Leave both times blank to keep the recorded {initial.Minutes} minutes.");
            else
                AddTimeFields(startTime, endTime);
            Fields.Children.Add(Field("Project", project));
            Fields.Children.Add(Field("Service and hour type", options));
            Fields.Children.Add(Field("Description", note));
            note.AddHandler(KeyDownEvent, ShowRecentDescriptions, RoutingStrategies.Tunnel);
            if (projects.Count == 0)
            {
                SaveButton.IsEnabled = false;
                SetMessage("No projects with a bookable hour type for this date.", true);
            }
            else
            {
                startTime.TextChanged += (_, _) => SetMessage(string.Empty);
                endTime.TextChanged += (_, _) => SetMessage(string.Empty);
                project.SelectionChanged += (_, _) => SetMessage(string.Empty);
                options.SelectionChanged += (_, _) => SetMessage(string.Empty);
            }

            SaveButton.Click += async (_, _) =>
            {
                var entry = editing ? initial.Copy() : new HourEntry { WorkDate = day, Minutes = initial?.Minutes ?? 0 };
                entry.Note = note.Text ?? string.Empty;
                // Preserve exact timestamps and duration when only the booking or note changed.
                bool keepTimes = (editing || durationOnly) && entry.Minutes > 0 &&
                    (startTime.Text ?? string.Empty).Trim() == originalStart && (endTime.Text ?? string.Empty).Trim() == originalEnd;
                if (!keepTimes && !ReadTimes(entry))
                    return;

                if (project.SelectedItem is not Project selected || selected.ToString() != project.Text)
                {
                    ShowError(project, "Select a project.");
                    return;
                }
                if (options.SelectedItem is not BookingOption option || option.ProjectId != selected.Id)
                {
                    ShowError(options, "Select a service and hour type.");
                    return;
                }

                entry.ProjectId = selected.Id;
                entry.ProjectName = selected.Name;
                entry.ServiceId = option.ServiceId;
                entry.ServiceName = option.ServiceName;
                entry.TypeId = option.TypeId;
                entry.TypeName = option.TypeName;

                SetBusy(true);
                SetMessage("Saving time entry…");
                try
                {
                    await save(entry);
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

        private void ShowRecentDescriptions(object sender, KeyEventArgs args)
        {
            if (args.Key != Key.Down || args.KeyModifiers != KeyModifiers.Alt || note.InnerRightContent is not Button button)
                return;
            args.Handled = true;
            button.Flyout.ShowAt(button);
        }

        private void SetRecentDescriptions(TrackerState state, Project selected)
        {
            var descriptions = state.DescriptionsFor(selected?.Id);
            note.InnerRightContent = null;
            AutomationProperties.SetHelpText(note, descriptions.Count > 0 ? "Press Alt+Down for recent descriptions." : string.Empty);
            if (descriptions.Count == 0)
                return;

            var menu = new MenuFlyout();
            foreach (string description in descriptions)
            {
                var item = new MenuItem
                {
                    Header = new TextBlock { Text = description, MaxWidth = 390, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis }
                };
                AutomationProperties.SetName(item, description);
                item.Click += (_, _) =>
                {
                    note.Text = description;
                    note.CaretIndex = description.Length;
                    note.Focus();
                };
                menu.Items.Add(item);
            }
            var browse = DropdownButton("Recent descriptions");
            browse.Focusable = true;
            ToolTip.SetTip(browse, "Recent descriptions (Alt+Down)");
            browse.Flyout = menu;
            note.InnerRightContent = browse;
        }

        private static Button DropdownButton(string label)
        {
            var browse = new Button
            {
                Content = new PathIcon { Width = 12, Height = 6, Data = Geometry.Parse("M0,0.65 L0.65,0 L6,5.35 L11.35,0 L12,0.65 L6,6.65 Z") },
                Height = 32, Width = 32, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Top,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Focusable = false
            };
            AutomationProperties.SetName(browse, label);
            ToolTip.SetTip(browse, label);
            return browse;
        }

        private bool ReadTimes(HourEntry entry)
        {
            if (!ReadTimeRange(startTime, endTime, out var start, out var end))
                return false;

            var first = entry.WorkDate.Add(start);
            var last = entry.WorkDate.Add(end);
            bool invalidStart = TrackerClock.Amsterdam.IsInvalidTime(first);
            if (invalidStart || TrackerClock.Amsterdam.IsInvalidTime(last))
            {
                ShowError(invalidStart ? startTime : endTime, "Choose times that exist in Amsterdam on this date.");
                return false;
            }
            const string format = "yyyy-MM-dd HH:mm:ss";
            entry.IsTimeDefined = true;
            entry.StartDate = first.ToString(format, CultureInfo.InvariantCulture);
            entry.EndDate = last.ToString(format, CultureInfo.InvariantCulture);
            entry.Minutes = (int)(end - start).TotalMinutes;
            return true;
        }
    }
}
