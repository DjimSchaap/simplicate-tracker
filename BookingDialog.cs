using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
            : base(assigning ? "Assign time entry" : "Add time entry", 510, "Save entry")
        {
            var day = DateTime.SpecifyKind(assigning ? initial.WorkDate.Date : date.Date, DateTimeKind.Unspecified);
            var projects = catalog.Projects(day, day);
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
                options.ItemsSource = available;
                options.IsEnabled = available.Count > 0;
                if (selected != null)
                {
                    var seeded = available.FirstOrDefault(item => initial != null &&
                        item.ProjectId == initial.ProjectId && item.ServiceId == initial.ServiceId && item.TypeId == initial.TypeId);
                    options.SelectedItem = seeded ?? (available.Count == 1 ? available[0] : state.RememberedOption(selected.Id, available));
                }
                SetRecentDescriptions(state, selected);
            };
            options.IsEnabled = false;
            project.SelectedItem = projects.Count == 1 ? projects[0] : projects.FirstOrDefault(item => item.Id == initial?.ProjectId);
            note.Text = initial?.Note ?? string.Empty;
            startTime.Text = EditDialog.DisplayTime(initial?.StartDate);
            endTime.Text = EditDialog.DisplayTime(initial?.EndDate);

            var times = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
            var startField = Field("Start time", startTime);
            var endField = Field("End time", endTime);
            startField.Margin = new Thickness(0, 0, 12, 0);
            Grid.SetColumn(endField, 1);
            times.Children.Add(startField);
            times.Children.Add(endField);

            bool durationOnly = assigning && initial.Minutes > 0 && startTime.Text.Length == 0 && endTime.Text.Length == 0;
            Fields.Children.Add(new TextBlock { Text = day.ToString("dddd, d MMMM yyyy"), FontWeight = FontWeight.SemiBold });
            Fields.Children.Add(times);
            Fields.Children.Add(new TextBlock
            {
                Text = durationOnly
                    ? $"Leave both times blank to keep the recorded {initial.Minutes} minutes."
                    : "24-hour time · End at 00:00 for midnight",
                FontSize = 13, TextWrapping = TextWrapping.Wrap
            });
            Fields.Children.Add(Field("Project", project));
            Fields.Children.Add(Field("Service and hour type", options));
            Fields.Children.Add(Field("Description", note));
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
                if (project.SelectedItem is not Project selected || selected.ToString() != project.Text ||
                    options.SelectedItem is not BookingOption option || option.ProjectId != selected.Id)
                {
                    SetMessage("Select a project and hour type.", true);
                    return;
                }

                var entry = new HourEntry
                {
                    WorkDate = day,
                    ProjectId = selected.Id,
                    ProjectName = selected.Name,
                    ServiceId = option.ServiceId,
                    ServiceName = option.ServiceName,
                    TypeId = option.TypeId,
                    TypeName = option.TypeName,
                    Note = note.Text ?? string.Empty
                };
                if (durationOnly && string.IsNullOrWhiteSpace(startTime.Text) && string.IsNullOrWhiteSpace(endTime.Text))
                    entry.Minutes = initial.Minutes;
                else if (!ReadTimes(entry))
                    return;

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

        private void SetRecentDescriptions(TrackerState state, Project selected)
        {
            var descriptions = state.DescriptionsFor(selected?.Id);
            note.InnerRightContent = null;
            if (descriptions.Count == 0)
                return;

            var menu = new MenuFlyout();
            foreach (string description in descriptions)
            {
                var item = new MenuItem
                {
                    Header = new TextBlock { Text = description, MaxWidth = 390, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis }
                };
                item.Click += (_, _) =>
                {
                    note.Text = description;
                    note.CaretIndex = description.Length;
                };
                menu.Items.Add(item);
            }
            var browse = DropdownButton("Recent descriptions");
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
            if (!EditDialog.TryClock(startTime.Text?.Trim(), false, out var start) ||
                !EditDialog.TryClock(endTime.Text?.Trim(), true, out var end))
            {
                SetMessage("Enter both times in 24-hour format, such as 09:00 and 10:30.", true);
                return false;
            }
            if (end <= start)
            {
                SetMessage("End time must be after start time on this date.", true);
                return false;
            }

            var first = entry.WorkDate.Add(start);
            var last = entry.WorkDate.Add(end);
            if (TrackerClock.Amsterdam.IsInvalidTime(first) || TrackerClock.Amsterdam.IsInvalidTime(last))
            {
                SetMessage("Choose times that exist in Amsterdam on this date.", true);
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
