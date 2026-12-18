using System;
using System.Collections.Generic;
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
        private (ConnectionSettings Settings, ProjectBookingCatalog Catalog, List<FavouriteBooking> Saved, DateTime Date, bool CanStart) sidebarState;
        private Button sidebarPin;

        private void InitializeFavourites()
        {
            var menu = new Flyout();
            menu.Opening += (_, _) => menu.Content = FavouriteList(menu);
            favourites.Flyout = menu;
        }

        private FavouriteBooking CurrentFavourite()
        {
            var project = SelectedProject();
            var option = options.SelectedItem as BookingOption;
            if (!IsAvailableBooking(project, option))
                return null;

            return new FavouriteBooking(new HourTypeChoice(state.Settings.Tenant, state.Settings.EmployeeId, project.Id,
                option.ServiceId, option.TypeId), project.Name, option.ServiceName, option.TypeName, note.Text ?? string.Empty);
        }

        private void UpdatePinButton()
        {
            if (HasSidebar && sidebarPin != null)
                UpdatePinButton(sidebarPin);
        }

        private void UpdatePinButton(Button pin)
        {
            var current = CurrentFavourite();
            bool pinned = current != null && state.Favourites?.Any(item => item.Choice == current.Choice && item.Note == current.Note) == true;
            pin.Content = current == null ? "Choose a project and hour type to pin" :
                pinned ? "Current booking is pinned" : "+ Pin current booking";
            pin.IsEnabled = current != null && !pinned;
        }

        private bool CanStartFavourite => state.ActiveTimer?.HasBooking != true || CanStop();

        private void RefreshSidebar()
        {
            if (!HasSidebar)
                return;
            sidebarBookings.IsEnabled = api != null && !busy;
            var key = (state.Settings, bookingCatalog, state.Favourites, currentDay, CanStartFavourite);
            if (sidebarState != key || sidebarPin == null)
            {
                sidebarState = key;
                sidebarPin = PopulateFavourites(sidebarBookings, null);
            }
            UpdatePinButton();
        }

        private Control FavouriteList(Flyout menu)
        {
            var panel = new StackPanel { Width = 370, Spacing = 8 };
            UpdatePinButton(PopulateFavourites(panel, menu));
            return new ScrollViewer { Content = panel, MaxHeight = 394 };
        }

        private Button PopulateFavourites(StackPanel panel, Flyout menu)
        {
            panel.Children.Clear();
            var pin = new Button { Classes = { "favourite" }, HorizontalAlignment = HorizontalAlignment.Stretch };
            pin.Click += async (_, _) =>
            {
                menu?.Hide();
                var current = CurrentFavourite();
                if (current != null)
                    await RunAsync(() => ChangeFavouriteAsync(current, true));
            };
            panel.Children.Add(pin);

            var saved = (state.Favourites ?? []).Where(item => state.Settings != null &&
                item.Choice.Tenant == state.Settings.Tenant && item.Choice.EmployeeId == state.Settings.EmployeeId);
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
                    FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
                };
                ThemePalette.SetText(details, "Muted");
                labels.Children.Add(details);

                var start = new Button
                {
                    Classes = { "favourite" },
                    Content = labels, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    IsEnabled = optionToday != null && CanStartFavourite
                };
                AutomationProperties.SetName(start, "Start " + item.ProjectName + " " + details.Text);
                ToolTip.SetShowOnDisabled(start, true);
                ToolTip.SetTip(start, optionToday == null ? "This booking is unavailable today." : details.Text);
                start.Click += async (_, _) =>
                {
                    menu?.Hide();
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
                    menu?.Hide();
                    await RunAsync(() => ChangeFavouriteAsync(item, false));
                };
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                Grid.SetColumn(remove, 1);
                row.Children.Add(start);
                row.Children.Add(remove);
                panel.Children.Add(row);
            }
            if (menu == null && panel.Children.Count == 1)
            {
                var hint = new TextBlock
                {
                    Text = "Pinned bookings let you reuse the project, hour type and description in one click.",
                    TextWrapping = TextWrapping.Wrap, FontSize = 13
                };
                ThemePalette.SetText(hint, "Muted");
                panel.Children.Add(hint);
            }
            return pin;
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
