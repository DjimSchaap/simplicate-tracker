using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private enum LayoutMode { Compact, Standard, Expanded }

        private LayoutMode layout;
        private bool narrow;
        private bool IsCompact => layout == LayoutMode.Compact;
        private bool HasSidebar => layout == LayoutMode.Expanded;

        private void InitializeLayout()
        {
            Accessibility.NameEditor(workDate, "Overview date");
            entryColumns.ColumnDefinitions = new ColumnDefinitions(DayColumns);
            InitializeEntryKeys();
            ArrangeTracker(Width, true);
            SizeChanged += (_, args) =>
            {
                if (!simpleView.IsVisible)
                    ArrangeTracker(args.NewSize.Width);
            };
        }

        // Reposition the existing editors. A resize must never reload bookings or change a draft.
        private void ArrangeTracker(double width, bool initial = false)
        {
            var next = width switch
            {
                < 860 => LayoutMode.Compact,
                < 1260 => LayoutMode.Standard,
                _ => LayoutMode.Expanded
            };
            bool useShortLabels = width < 720;
            if (!initial && next == layout && narrow == useShortLabels)
                return;

            bool changeRows = IsCompact != (next == LayoutMode.Compact);
            layout = next;
            narrow = useShortLabels;
            shell.Classes.Set("compact", IsCompact);
            shell.Classes.Set("sidebar", HasSidebar);
            shell.Classes.Set("narrow", narrow);
            shell.Margin = IsCompact ? new Thickness(12, 9, 12, 5) : new Thickness(22, 16, 22, 9);
            titleBar.Margin = new Thickness(0, 0, 0, IsCompact ? 8 : 15);
            appHeading.FontSize = narrow ? 17 : IsCompact ? 20 : 22;
            overviewBody.Margin = IsCompact ? new Thickness(10, 8, 10, 9) : new Thickness(16, 12, 16, 14);

            Grid.SetColumn(timerPane, HasSidebar ? 0 : 1);
            Grid.SetRowSpan(timerPane, HasSidebar ? 2 : 1);
            timerPane.Width = HasSidebar ? 358 : double.NaN;
            timerPane.Margin = HasSidebar ? new Thickness(0, 0, 18, 0) : new Thickness(0, 0, 0, IsCompact ? 10 : 16);
            timerPane.VerticalScrollBarVisibility = HasSidebar ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            favouriteSidebar.IsVisible = HasSidebar;
            favourites.IsVisible = !HasSidebar;
            RefreshSidebar();

            timerHeader.Padding = IsCompact ? new Thickness(12, 7) : new Thickness(16, 12);
            elapsed.FontSize = HasSidebar ? 29 : IsCompact ? 26 : 34;
            ArrangeActivity();
            ArrangeBookingFields(layout);

            dailyTab.Content = narrow ? "Day" : "Daily overview";
            weeklyTab.Content = narrow ? "Week" : "Weekly overview";
            refreshLabel.IsVisible = !narrow;
            refreshIcon.IsVisible = narrow;
            weekControls.Spacing = narrow ? 3 : 5;
            UpdateWeekSummary();
            columnHeadings.IsVisible = !IsCompact;
            if (changeRows)
                LayoutDayRows();
        }

        private void ArrangeActivity()
        {
            bool splitActions = narrow && state.TimerCollapsed && state.ActiveTimer != null;
            bool secondLine = HasSidebar || (IsCompact && state.TimerCollapsed);
            if (HasSidebar)
                Place(timerActions, 2, 0, 4);
            else if (splitActions)
                Place(timerActions, 1, 2, 2);
            else
                Place(timerActions, 0, 2);
            timerActions.Margin = new Thickness(0, HasSidebar ? 10 : splitActions ? 5 : 0, 0, 0);

            activity.IsVisible = !narrow || state.TimerCollapsed;
            Place(activity, secondLine ? 1 : 0, secondLine ? 0 : 1, splitActions ? 2 : secondLine ? 4 : 1);
            activity.Margin = secondLine ? new Thickness(0, 5, splitActions ? 8 : 0, 0) : new Thickness(12, 0, 12, 0);
            activity.TextAlignment = secondLine ? TextAlignment.Left : TextAlignment.Right;
            activity.TextWrapping = HasSidebar ? TextWrapping.Wrap : TextWrapping.NoWrap;
            activity.MaxLines = HasSidebar ? 2 : 1;
        }

        private void ArrangeBookingFields(LayoutMode mode)
        {
            bool compact = mode == LayoutMode.Compact;
            timerDetails.Margin = compact ? new Thickness(12, 8, 12, 11) : new Thickness(16, 12, 16, 16);
            timerDetails.ColumnDefinitions = new ColumnDefinitions(mode switch
            {
                LayoutMode.Expanded => "*",
                LayoutMode.Compact => "*,*",
                _ => "*,1.15*,1.85*"
            });
            if (mode == LayoutMode.Expanded)
            {
                Place(optionField, 1, 0);
                Place(bookingEnd, 2, 0);
                Place(startStop, 1, 0);
                optionField.Margin = bookingEnd.Margin = new Thickness(0, 12, 0, 0);
                startStop.Margin = new Thickness(0, 16, 0, 0);
                return;
            }

            Place(optionField, 0, 1);
            Place(bookingEnd, compact ? 1 : 0, compact ? 0 : 2, compact ? 2 : 1);
            Place(startStop, 0, 1);
            optionField.Margin = new Thickness(compact ? 10 : 12, 0, 0, 0);
            bookingEnd.Margin = compact ? new Thickness(0, 7, 0, 0) : new Thickness(12, 0, 0, 0);
            startStop.Margin = new Thickness(12, 0, 0, 0);
        }

        private static void Place(Control control, int row, int column, int span = 1)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            Grid.SetColumnSpan(control, span);
        }
    }
}
