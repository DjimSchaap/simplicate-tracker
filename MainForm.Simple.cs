using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private bool simpleCollapsed;
        private Size normalSize;
        private Size normalMinimum;
        private PixelPoint normalPosition;
        private WindowState normalState;

        private void InitializeSimpleMode()
        {
            normalMinimum = new Size(MinWidth, MinHeight);
            var shortcut = OperatingSystem.IsMacOS() ? "Cmd+Shift+M" : "Ctrl+Shift+M";
            ToolTip.SetTip(enterSimple, $"Show the timer and booking fields ({shortcut})");
            AutomationProperties.SetAcceleratorKey(enterSimple, shortcut);
            AutomationProperties.SetAcceleratorKey(leaveSimple, "Esc");
            enterSimple.Click += (_, _) => SetSimpleMode(true);
            leaveSimple.Click += (_, _) => SetSimpleMode(false);
            simpleStartStop.Click += ToggleTimer;
            simpleFold.Click += (_, _) =>
            {
                simpleCollapsed = !simpleCollapsed;
                ApplyTimerLayout();
                ShowSimpleStatus();
            };

            // Give screen readers a snapshot on demand without broadcasting each clock tick.
            simpleStartStop.GotFocus += (_, _) => AutomationProperties.SetHelpText(simpleStartStop,
                $"Elapsed time {elapsed.Text}. {activity.Text}");
            AddHandler(KeyDownEvent, HandleModeShortcut, RoutingStrategies.Tunnel);
        }

        private void HandleModeShortcut(object sender, KeyEventArgs args)
        {
            var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            bool toggle = args.Key == Key.M && args.KeyModifiers == (command | KeyModifiers.Shift);
            bool escape = simpleView.IsVisible && args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None;
            if (!toggle && !escape)
                return;

            // Let the picker close or restore its selection before Escape leaves Simple mode.
            if (escape && (projectPopup.IsOpen || descriptionPopup.IsOpen || options.IsDropDownOpen ||
                (searchingProjects && projects.IsKeyboardFocusWithin)))
                return;

            args.Handled = true;
            if (simpleView.IsVisible || enterSimple.IsEnabled)
                SetSimpleMode(!simpleView.IsVisible);
        }

        private void SetSimpleMode(bool simple)
        {
            if (simpleView.IsVisible == simple)
                return;

            CloseBookingPickers();
            titleBar.IsVisible = overview.IsVisible = footer.IsVisible = timerHeader.IsVisible = !simple;
            if (simple)
            {
                normalState = WindowState;
                normalSize = ClientSize;
                normalPosition = Position;
                simpleView.IsVisible = true;
                favouriteSidebar.IsVisible = false;
                shell.Margin = timerPane.Margin = default;
                Grid.SetColumn(timerPane, 1);
                Grid.SetRowSpan(timerPane, 1);
                timerPane.Width = double.NaN;
                timerPane.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                timerPane.Offset = Vector.Zero;
                ArrangeBookingFields(LayoutMode.Compact);
                WindowState = WindowState.Normal;
                CanResize = false;
                MinWidth = MinHeight = 0;
                Width = 520;
                Height = double.NaN;
                SizeToContent = SizeToContent.Height;
            }
            else
            {
                SizeToContent = SizeToContent.Manual;
                CanResize = true;
                MinWidth = normalMinimum.Width;
                MinHeight = normalMinimum.Height;
                Width = normalSize.Width;
                Height = normalSize.Height;
                Position = normalPosition;
                WindowState = normalState;
                simpleView.IsVisible = false;
                ArrangeTracker(normalSize.Width, true);
            }

            ApplyTimerLayout();
            UpdateClock();
            if (simple)
            {
                ShowSimpleStatus();
                leaveSimple.Focus(NavigationMethod.Tab);
            }
            else
                enterSimple.Focus(NavigationMethod.Tab);
        }

        private void ShowSimpleStatus(string message = null, bool error = false)
        {
            if (!error && state.ActiveTimer is RunningTimer active)
            {
                if (searchingProjects && projectResults.Items.Count == 0)
                    message = "No projects match your search.";
                else if (active.HasBooking && !CanStop())
                    message = "Finish selecting a project and hour type to stop.";
                else
                {
                    string prefix = state.InterruptedTimer == null ? "Running" : "Interruption";
                    message = prefix + " · " + (simpleCollapsed
                        ? FormatActivity(active.ProjectName, active.TypeName, active.Note)
                        : active.ProjectName ?? "No project selected");
                }
            }
            else if (!error && api == null)
                message = "Open Settings in Normal mode to connect to Simplicate.";
            else if (!error && simpleCollapsed && message != null && SelectedProject() is Project next)
                message += "\nNext · " + next.Name;

            AutomationProperties.SetLiveSetting(simpleSummary, error ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
            simpleSummary.FontWeight = error ? FontWeight.SemiBold : FontWeight.Normal;
            simpleSummary.MaxLines = error ? 4 : 2;
            simpleSummary.Text = message ?? IdleActivity();
        }
    }
}
