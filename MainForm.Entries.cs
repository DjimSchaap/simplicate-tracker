using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private void AddRow(HourEntry hour, object tag, string syncState, string detail, string selectedId)
        {
            string booking = string.Join(" / ", new[] { hour.ProjectName, hour.ServiceName, hour.TypeName }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            string description = (hour.Note ?? string.Empty).Replace("\r", string.Empty).Replace("\n", " ");
            var play = CreateRowTimer(hour, booking, description);
            var cells = new EntryCells(play, hour, description, syncState, tag is PendingEntry, IsCompact);
            var row = new ListBoxItem { Content = cells, Tag = tag };
            row.Classes.Add("booking");
            var lines = new[] { cells.TimeSummary, booking, description, syncState, detail };
            string details = string.Join("\n", lines.Where(value => !string.IsNullOrWhiteSpace(value)));
            ToolTip.SetTip(row, details);
            AutomationProperties.SetName(row, details);
            AutomationProperties.SetHelpText(row, "Space for details. Enter to edit. Tab for the timer button when available.");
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

        private const string DayColumns = "50,56,56,78,3*,2.4*,4*,98";

        private void LayoutDayRows()
        {
            foreach (var row in entries.Items.OfType<ListBoxItem>())
            {
                if (row.Content is EntryCells cells)
                    cells.SetCompact(IsCompact);
            }
        }

        private sealed class EntryCells : Grid
        {
            public Button Play { get; }
            public string TimeSummary => from == "—" ? duration.Text : $"{from} – {end.Text} · {duration.Text}";
            private readonly TextBlock start, end, duration, project, type, description, status;
            private readonly string from;

            public EntryCells(Button play, HourEntry hour, string note, string syncState, bool pending, bool compact)
            {
                Play = play;
                Children.Add(play);
                from = FormatOverviewTime(hour, hour.StartDate);
                start = Cell(from);
                end = Cell(FormatOverviewTime(hour, hour.EndDate));
                duration = Cell(FormatMinutes(hour.Minutes));
                project = Cell(hour.ProjectName);
                type = Cell(hour.TypeName);
                description = Cell(note);
                status = Cell(syncState);
                status.Classes.Add(pending ? "attention" : "secondary");
                project.FontWeight = FontWeight.SemiBold;
                SetCompact(compact);
            }

            private TextBlock Cell(string value)
            {
                var cell = new TextBlock
                {
                    Text = value, TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center
                };
                Children.Add(cell);
                return cell;
            }

            public void SetCompact(bool compact)
            {
                ColumnDefinitions = new ColumnDefinitions(compact ? "44,*,122,96" : DayColumns);
                RowDefinitions = new RowDefinitions(compact ? "Auto,Auto" : "Auto");
                RowSpacing = compact ? 3 : 0;
                SetRowSpan(Play, compact ? 2 : 1);
                start.Text = compact && from != "—" ? from + " – " + end.Text : from;
                end.IsVisible = !compact;
                description.Classes.Set("secondary", compact);
                type.Classes.Set("secondary", compact);
                Place(start, 0, compact ? 2 : 1);
                Place(end, 0, 2);
                Place(duration, 0, 3);
                Place(project, 0, compact ? 1 : 4);
                Place(type, compact ? 1 : 0, compact ? 2 : 5);
                Place(description, compact ? 1 : 0, compact ? 1 : 6);
                Place(status, compact ? 1 : 0, compact ? 3 : 7);
            }
        }
    }
}
