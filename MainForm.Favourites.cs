using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private void InitializeFavourites()
        {
            var menu = new Flyout();
            menu.Opening += (_, _) => menu.Content = FavouriteList(menu);
            favourites.Flyout = menu;
        }

        private Control FavouriteList(Flyout menu)
        {
            var panel = new StackPanel { Width = 370, Spacing = 8 };
            var project = SelectedProject();
            var option = options.SelectedItem as BookingOption;
            var saved = (state.Favourites ?? []).Where(item => item.Choice.Tenant == state.Settings.Tenant &&
                item.Choice.EmployeeId == state.Settings.EmployeeId).ToList();
            var current = IsAvailableBooking(project, option)
                ? new FavouriteBooking(new HourTypeChoice(state.Settings.Tenant, state.Settings.EmployeeId, project.Id,
                    option.ServiceId, option.TypeId), project.Name, option.ServiceName, option.TypeName, note.Text ?? string.Empty)
                : null;
            bool pinned = current != null && saved.Any(item => item.Choice == current.Choice && item.Note == current.Note);
            var pin = new Button
            {
                Content = current == null ? "Choose a project and hour type to pin" :
                    pinned ? "Current booking is pinned" : "+ Pin current booking",
                IsEnabled = current != null && !pinned, HorizontalAlignment = HorizontalAlignment.Stretch
            };
            pin.Click += async (_, _) =>
            {
                menu.Hide();
                await RunAsync(() => ChangeFavouriteAsync(current, true));
            };
            panel.Children.Add(pin);

            var today = TrackerClock.Today(DateTimeOffset.UtcNow);
            foreach (var item in saved)
            {
                var hour = new HourEntry
                {
                    ProjectId = item.Choice.ProjectId, ServiceId = item.Choice.ServiceId,
                    TypeId = item.Choice.TypeId, Note = item.Note
                };
                var optionToday = BookingForToday(hour, today);
                var labels = new StackPanel { Spacing = 2 };
                labels.Children.Add(new TextBlock
                {
                    Text = item.ProjectName, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis
                });
                var details = new TextBlock
                {
                    Text = string.Join("  ·  ", new[] { item.ServiceName, item.TypeName, item.Note }
                        .Where(value => !string.IsNullOrWhiteSpace(value))),
                    FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
                };
                ThemePalette.SetText(details, "Muted");
                labels.Children.Add(details);

                var start = new Button
                {
                    Content = labels, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    IsEnabled = optionToday != null && (state.ActiveTimer == null || CanStop() || !state.ActiveTimer.HasBooking)
                };
                AutomationProperties.SetName(start, "Start " + item.ProjectName + " " + details.Text);
                ToolTip.SetShowOnDisabled(start, true);
                ToolTip.SetTip(start, optionToday == null ? "This booking is unavailable today." : details.Text);
                start.Click += async (_, _) =>
                {
                    menu.Hide();
                    await RunAsync(() => UseFavouriteAsync(hour));
                };

                var remove = new Button
                {
                    Content = "×", FontSize = 18, Padding = new Thickness(8, 2), Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTip.SetTip(remove, "Unpin booking");
                AutomationProperties.SetName(remove, "Unpin " + item.ProjectName + " " + details.Text);
                remove.Click += async (_, _) =>
                {
                    menu.Hide();
                    await RunAsync(() => ChangeFavouriteAsync(item, false));
                };
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                Grid.SetColumn(remove, 1);
                row.Children.Add(start);
                row.Children.Add(remove);
                panel.Children.Add(row);
            }
            return new ScrollViewer { Content = panel, MaxHeight = 394 };
        }

        private Task UseFavouriteAsync(HourEntry hour)
        {
            var running = state.ActiveTimer;
            if (running == null || running.HasBooking)
                return StartFromEntryAsync(hour);

            // Assign the existing unbooked time, including a just-started interruption.
            var first = TrackerClock.Today(running.StartedAt);
            var today = TrackerClock.Today(DateTimeOffset.UtcNow);
            var project = bookingCatalog.Projects(first, today).FirstOrDefault(candidate => candidate.Id == hour.ProjectId);
            var option = bookingCatalog.Options(hour.ProjectId, first, today)
                .FirstOrDefault(candidate => candidate.ServiceId == hour.ServiceId && candidate.TypeId == hour.TypeId);
            if (project == null || option == null)
                throw new InvalidOperationException("This favourite is unavailable for the tracked dates.");

            ChangeActiveTimer(next =>
            {
                SetBooking(next, project, option);
                if (string.IsNullOrWhiteSpace(next.Note))
                    next.Note = hour.Note;
            });
            RestoreActiveBooking();
            LoadBookingChoicesForCurrentDates();
            SetStatus("Favourite applied to the running timer.");
            return Task.CompletedTask;
        }

        private Task ChangeFavouriteAsync(FavouriteBooking favourite, bool pin)
        {
            var previous = state.Favourites;
            var updated = previous?.ToList() ?? [];
            if (pin)
                updated.Insert(0, favourite);
            else
                updated.Remove(favourite);
            state.Favourites = updated;
            try
            {
                store.Save(state);
            }
            catch
            {
                state.Favourites = previous;
                throw;
            }
            SetStatus(pin ? "Booking added to favourites." : "Booking removed from favourites.");
            return Task.CompletedTask;
        }
    }
}
