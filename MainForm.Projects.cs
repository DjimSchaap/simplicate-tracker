using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private List<Project> projectCatalog = new List<Project>();
        private bool searchingProjects;
        private string committedProjectId;

        private void InitializeProjectPicker()
        {
            projects.GotFocus += (_, _) =>
            {
                if (updatingPickers)
                    return;
                OpenProjectResults();
                if (!searchingProjects)
                    Dispatcher.UIThread.Post(projects.SelectAll);
            };
            projects.AddHandler(PointerPressedEvent, (_, _) => OpenProjectResults(), RoutingStrategies.Tunnel);
            showProjects.Click += (_, _) =>
            {
                if (projectPopup.IsOpen)
                {
                    HideProjectResults();
                    return;
                }
                projects.Focus();
                OpenProjectResults();
            };
            projects.PropertyChanged += (_, args) =>
            {
                if (args.Property == TextBox.TextProperty)
                    FilterProjects();
            };
            projects.AddHandler(KeyDownEvent, HandleProjectKey, RoutingStrategies.Tunnel);
            projectResults.AddHandler(KeyDownEvent, HandleProjectKey, RoutingStrategies.Tunnel);
            projectResults.Tapped += (_, args) =>
            {
                if (args.Source is Control source && (source is ListBoxItem || source.FindAncestorOfType<ListBoxItem>() != null))
                    CommitProject(projectResults.SelectedItem as Project);
            };
            projects.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (!projects.IsKeyboardFocusWithin && !projectResults.IsKeyboardFocusWithin)
                    HideProjectResults();
            });
            Deactivated += (_, _) => HideProjectResults();
        }

        private void LoadProjects(DateTime firstDay, DateTime lastDay)
        {
            RunningTimer running = state.ActiveTimer;
            string wanted = committedProjectId ?? (running == null ? null : running.ProjectId);
            projectCatalog = bookingCatalog.Projects(firstDay, lastDay).OrderBy(project => project.Name).ThenBy(project => project.Number).ToList();
            if (searchingProjects)
            {
                if (projectPopup.IsOpen)
                    ShowProjectResults();
                return;
            }

            Project restored = projectCatalog.FirstOrDefault(project => project.Id == wanted);
            if (restored == null && running?.HasBooking == true)
            {
                RestoreActiveBooking();
                return;
            }
            if (restored == null && running == null && projectCatalog.Count == 1)
                restored = projectCatalog[0];
            SetCommittedProject(restored);
        }

        private void FilterProjects()
        {
            if (updatingPickers || busy)
                return;

            searchingProjects = true;
            ShowProjectResults();
            if (projectResults.Items.Count == 0 && !string.IsNullOrWhiteSpace(projects.Text))
                SetStatus("No projects match your search.");
            else
                SetReadyStatus();
            UpdateAvailability();
        }

        private IEnumerable<Project> MatchingProjects(string term)
        {
            return projectCatalog.Where(project => term.Length == 0 ||
                (project.ToString() ?? string.Empty).IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private Project FindProjectForEnter(string term)
        {
            if (term.Length == 0)
                return null;

            var exact = projectCatalog.Where(project =>
                string.Equals(project.ToString(), term, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(project.Name, term, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(project.Number, term, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            if (exact.Count != 0)
                return exact.Count == 1 ? exact[0] : null;

            var partial = MatchingProjects(term).Take(2).ToList();
            return partial.Count == 1 ? partial[0] : null;
        }

        private void CommitProject(Project project)
        {
            if (project == null || busy)
                return;

            SetCommittedProject(project);
            if (optionsProjectId != project.Id)
                LoadOptions(true);
            else
                SetReadyStatus();
            UpdateAvailability();
        }

        private void CancelProjectSearch()
        {
            RunningTimer running = state.ActiveTimer;
            string restoreId = running == null ? committedProjectId : running.ProjectId;
            var restored = projectCatalog.FirstOrDefault(project => project.Id == restoreId);
            if (running?.HasBooking == true && (restored == null || !MatchesBooking(running, options.SelectedItem as BookingOption)))
                RestoreActiveBooking();
            else
                SetCommittedProject(restored);
            if (running?.HasBooking != true && restored != null && optionsProjectId != restored.Id)
                LoadOptions();
            else
                SetReadyStatus();
            UpdateAvailability();
        }

        private void SetCommittedProject(Project selected)
        {
            searchingProjects = false;
            committedProjectId = selected == null ? null : selected.Id;
            HideProjectResults();
            bool wasUpdating = updatingPickers;
            updatingPickers = true;
            try
            {
                projects.Text = selected?.ToString() ?? string.Empty;
                projects.ClearSelection();
                projects.CaretIndex = projects.Text.Length;
            }
            finally
            {
                updatingPickers = wasUpdating;
            }
        }

        private Project SelectedProject()
        {
            if (searchingProjects || committedProjectId == null)
                return null;

            Project selected = projectCatalog.FirstOrDefault(project => project.Id == committedProjectId);
            RunningTimer running = state.ActiveTimer;
            if (selected == null && running != null && committedProjectId == running.ProjectId)
                selected = RecordedProject(running);
            return selected != null && projects.Text == selected.ToString() ? selected : null;
        }

        private void OpenProjectResults()
        {
            if (!busy && !updatingPickers && !projectPopup.IsOpen)
                ShowProjectResults();
        }

        private void ShowProjectResults()
        {
            string query = searchingProjects ? (projects.Text ?? string.Empty).Trim() : string.Empty;
            var matches = MatchingProjects(query).ToList();
            projectResults.SelectedIndex = -1;
            projectResults.ItemsSource = matches;
            if (!IsVisible || matches.Count == 0)
            {
                HideProjectResults();
                return;
            }

            projectResults.Height = Math.Min(8, matches.Count) * 34;
            projectPopup.IsOpen = true;
            projectResults.ScrollIntoView(0);
        }

        private void HideProjectResults()
        {
            // Closing the popup can return focus to the editor while the list is being detached.
            bool wasUpdating = updatingPickers;
            updatingPickers = true;
            try
            {
                if (projectResults.IsKeyboardFocusWithin)
                    projects.Focus();
                projectPopup.IsOpen = false;
            }
            finally
            {
                updatingPickers = wasUpdating;
            }
        }

        private void HandleProjectKey(object sender, KeyEventArgs args)
        {
            if (busy)
                return;

            if (args.Key == Key.Tab)
                HideProjectResults();
            else if (args.Key == Key.Escape && (searchingProjects || projectPopup.IsOpen))
            {
                args.Handled = true;
                if (searchingProjects)
                    CancelProjectSearch();
                else
                    HideProjectResults();
            }
            else if (args.Key == Key.Up || args.Key == Key.Down)
            {
                args.Handled = true;
                if (!projectPopup.IsOpen)
                    ShowProjectResults();
                if (projectResults.Items.Count != 0)
                {
                    int current = projectResults.SelectedIndex;
                    if (args.Key == Key.Down)
                        projectResults.SelectedIndex = Math.Min(current + 1, projectResults.Items.Count - 1);
                    else
                        projectResults.SelectedIndex = current < 0 ? projectResults.Items.Count - 1 : Math.Max(0, current - 1);
                }
            }
            else if (args.Key == Key.Enter && (searchingProjects || projectPopup.IsOpen))
            {
                args.Handled = true;
                var highlighted = projectPopup.IsOpen ? projectResults.SelectedItem as Project : null;
                CommitProject(highlighted ?? (searchingProjects ? FindProjectForEnter((projects.Text ?? string.Empty).Trim()) : null));
            }
        }
    }
}
