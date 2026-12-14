using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Forms.VisualStyles;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private readonly TextBox projects = new TextBox { AccessibleName = "Search projects", BorderStyle = BorderStyle.None };
        private readonly Panel projectEditor = new Panel();
        private readonly Button showProjects = new Button { AccessibleName = "Browse projects", FlatStyle = FlatStyle.Flat };
        private readonly ListBox projectResults = new ListBox
        {
            AccessibleName = "Project search results", IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle,
            TabStop = false, Visible = false
        };
        private List<Project> projectCatalog = new List<Project>();
        private bool searchingProjects;
        private string committedProjectId;

        private Control CreateProjectEditor()
        {
            showProjects.FlatAppearance.BorderSize = 0;
            projectEditor.Controls.Add(projects);
            projectEditor.Controls.Add(showProjects);
            projectEditor.Layout += (sender, args) => LayoutProjectEditor();
            options.SizeChanged += (sender, args) => projectEditor.PerformLayout();
            projectEditor.Paint += PaintProjectFrame;
            showProjects.Paint += PaintProjectArrow;
            projectEditor.Enter += (sender, args) => projectEditor.Invalidate();
            projectEditor.Leave += (sender, args) => projectEditor.Invalidate();
            projectEditor.EnabledChanged += (sender, args) => projectEditor.Invalidate();
            projects.MouseEnter += (sender, args) => projectEditor.Invalidate();
            projects.MouseLeave += (sender, args) => projectEditor.Invalidate();
            showProjects.MouseEnter += (sender, args) => projectEditor.Invalidate();
            showProjects.MouseLeave += (sender, args) => projectEditor.Invalidate();
            projectResults.VisibleChanged += (sender, args) =>
            {
                projectEditor.Invalidate();
                showProjects.Invalidate();
            };
            return projectEditor;
        }

        private Rectangle ProjectFrame()
        {
            return new Rectangle(0, 0, projectEditor.ClientSize.Width, options.Height);
        }

        private void LayoutProjectEditor()
        {
            Rectangle frame = ProjectFrame();
            int arrowWidth = Math.Min(frame.Width, SystemInformation.VerticalScrollBarWidth);
            int inset = Math.Max(2, frame.Height / 8);
            int editHeight = projects.PreferredHeight;
            showProjects.SetBounds(frame.Width - arrowWidth, 0, arrowWidth, frame.Height);
            projects.SetBounds(inset, Math.Max(0, (frame.Height - editHeight) / 2),
                Math.Max(0, frame.Width - arrowWidth - 2 * inset), editHeight);
            projectEditor.Invalidate();
            PositionProjectResults();
        }

        private void PaintProjectFrame(object sender, PaintEventArgs args)
        {
            Rectangle frame = ProjectFrame();
            if (frame.Width == 0)
                return;

            if (ComboBoxRenderer.IsSupported)
            {
                bool active = projectEditor.ContainsFocus || projectResults.Visible || frame.Contains(projectEditor.PointToClient(MousePosition));
                ComboBoxState style = !projectEditor.Enabled ? ComboBoxState.Disabled : active ? ComboBoxState.Hot : ComboBoxState.Normal;
                ComboBoxRenderer.DrawTextBox(args.Graphics, frame, style);
            }
            else
            {
                args.Graphics.FillRectangle(projectEditor.Enabled ? SystemBrushes.Window : SystemBrushes.Control, frame);
                ControlPaint.DrawBorder3D(args.Graphics, frame, Border3DStyle.Sunken);
            }
        }

        private void PaintProjectArrow(object sender, PaintEventArgs args)
        {
            Rectangle face = showProjects.ClientRectangle;
            bool hot = face.Contains(showProjects.PointToClient(MousePosition));
            bool pressed = projectResults.Visible || (showProjects.Capture && hot && (MouseButtons & MouseButtons.Left) != 0);
            if (ComboBoxRenderer.IsSupported)
            {
                ComboBoxState style = !showProjects.Enabled ? ComboBoxState.Disabled : pressed ? ComboBoxState.Pressed : hot ? ComboBoxState.Hot : ComboBoxState.Normal;
                ComboBoxRenderer.DrawDropDownButton(args.Graphics, face, style);
            }
            else
            {
                ButtonState style = !showProjects.Enabled ? ButtonState.Inactive : pressed ? ButtonState.Pushed : ButtonState.Normal;
                ControlPaint.DrawComboButton(args.Graphics, face, style);
            }

            if (showProjects.Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(args.Graphics, Rectangle.Inflate(face, -3, -3));
        }

        private void InitializeProjectPicker()
        {
            Controls.Add(projectResults);
            projects.Enter += (sender, args) => OpenProjectResults();
            projects.MouseDown += (sender, args) =>
            {
                if (args.Button == MouseButtons.Left)
                    OpenProjectResults();
            };
            projects.TextChanged += (sender, args) => FilterProjects();
            projects.PreviewKeyDown += PreviewProjectKey;
            projectResults.PreviewKeyDown += PreviewProjectKey;
            projects.KeyDown += HandleProjectKey;
            projectResults.KeyDown += HandleProjectKey;
            showProjects.Click += (sender, args) =>
            {
                if (projectResults.Visible)
                    HideProjectResults();
                else
                    ShowProjectResults();
            };
            showProjects.PreviewKeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Up || args.KeyCode == Keys.Down || args.KeyCode == Keys.Escape)
                    args.IsInputKey = true;
            };
            showProjects.KeyDown += (sender, args) =>
            {
                if (args.KeyCode != Keys.Enter)
                    HandleProjectKey(sender, args);
            };
            projectResults.MouseClick += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left || !projectResults.Visible)
                    return;

                int index = projectResults.IndexFromPoint(args.Location);
                if (index >= 0 && projectResults.GetItemRectangle(index).Contains(args.Location))
                    CommitProject((Project)projectResults.Items[index]);
            };
            projectEditor.Leave += ProjectPickerFocusLeft;
            projectResults.Leave += ProjectPickerFocusLeft;
            Deactivate += (sender, args) => HideProjectResults();
            VisibleChanged += (sender, args) => { if (!Visible) HideProjectResults(); };
            Disposed += (sender, args) => Application.RemoveMessageFilter(this);
        }

        private void LoadProjects(DateTime firstDay, DateTime lastDay)
        {
            RunningTimer running = state.ActiveTimer;
            string wanted = committedProjectId ?? (running == null ? null : running.ProjectId);
            projectCatalog = bookingCatalog.Projects(firstDay, lastDay).OrderBy(project => project.Name).ThenBy(project => project.Number).ToList();
            if (searchingProjects)
            {
                if (projectResults.Visible)
                    ShowProjectResults();
                return;
            }

            Project restored = projectCatalog.FirstOrDefault(project => project.Id == wanted);
            if (restored == null && running != null)
            {
                RestoreActiveBooking();
                return;
            }
            if (restored == null && projectCatalog.Count == 1)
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
            if (running != null && (restored == null || !MatchesBooking(running, options.SelectedItem as BookingOption)))
                RestoreActiveBooking();
            else
                SetCommittedProject(restored);
            if (running == null && restored != null && optionsProjectId != restored.Id)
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
                projects.Text = selected == null ? string.Empty : selected.ToString();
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
            if (!busy && !updatingPickers && !projectResults.Visible)
                ShowProjectResults();
        }

        private void ShowProjectResults()
        {
            string query = searchingProjects ? projects.Text.Trim() : string.Empty;
            projectResults.BeginUpdate();
            try
            {
                projectResults.Items.Clear();
                projectResults.Items.AddRange(MatchingProjects(query).Cast<object>().ToArray());
            }
            finally
            {
                projectResults.EndUpdate();
            }

            if (!Visible || projectResults.Items.Count == 0)
            {
                HideProjectResults();
                return;
            }

            if (!projectResults.Visible)
            {
                Application.AddMessageFilter(this);
                projectResults.Show();
                projectResults.BringToFront();
            }
            PositionProjectResults();
        }

        private void PositionProjectResults()
        {
            if (!projectResults.Visible)
                return;

            Point top = PointToClient(projectEditor.PointToScreen(new Point(0, ProjectFrame().Bottom)));
            int height = Math.Min(8, projectResults.Items.Count) * projectResults.ItemHeight;
            int borderHeight = projectResults.Height - projectResults.ClientSize.Height;
            projectResults.SetBounds(top.X, top.Y, projectEditor.Width, height + borderHeight);
        }

        private void HideProjectResults()
        {
            bool wasUpdating = updatingPickers;
            updatingPickers = true;
            try
            {
                projectResults.Hide();
                Application.RemoveMessageFilter(this);
            }
            finally
            {
                updatingPickers = wasUpdating;
            }
        }

        private void ProjectPickerFocusLeft(object sender, EventArgs args)
        {
            if (!projectResults.Visible || !IsHandleCreated)
                return;

            // Focus leaves the editor before Windows delivers the click that focuses the results.
            BeginInvoke((Action)(() =>
            {
                if (!IsDisposed && !projectEditor.ContainsFocus && !projectResults.ContainsFocus)
                    HideProjectResults();
            }));
        }

        bool IMessageFilter.PreFilterMessage(ref Message message)
        {
            const int leftButtonDown = 0x0201;
            const int rightButtonDown = 0x0204;
            const int middleButtonDown = 0x0207;
            const int nonClientLeftButtonDown = 0x00A1;
            if (message.Msg == leftButtonDown || message.Msg == rightButtonDown ||
                message.Msg == middleButtonDown || message.Msg == nonClientLeftButtonDown)
            {
                Control target = Control.FromChildHandle(message.HWnd);
                if (target != projectResults && target != projectEditor && (target == null || !projectEditor.Contains(target)))
                    HideProjectResults();
            }
            return false;
        }

        private void PreviewProjectKey(object sender, PreviewKeyDownEventArgs args)
        {
            if (args.KeyCode == Keys.Up || args.KeyCode == Keys.Down ||
                ((searchingProjects || projectResults.Visible) && (args.KeyCode == Keys.Enter || args.KeyCode == Keys.Escape)))
                args.IsInputKey = true;
        }

        private void HandleProjectKey(object sender, KeyEventArgs args)
        {
            if (busy)
                return;

            if (args.KeyCode == Keys.Escape && (searchingProjects || projectResults.Visible))
            {
                args.SuppressKeyPress = true;
                if (searchingProjects)
                    CancelProjectSearch();
                else
                    HideProjectResults();
            }
            else if (args.KeyCode == Keys.Up || args.KeyCode == Keys.Down)
            {
                args.SuppressKeyPress = true;
                if (!projectResults.Visible)
                    ShowProjectResults();
                if (projectResults.Items.Count != 0)
                {
                    int current = projectResults.SelectedIndex;
                    if (args.KeyCode == Keys.Down)
                        projectResults.SelectedIndex = Math.Min(current + 1, projectResults.Items.Count - 1);
                    else
                        projectResults.SelectedIndex = current < 0 ? projectResults.Items.Count - 1 : Math.Max(0, current - 1);
                }
            }
            else if (args.KeyCode == Keys.Enter && (searchingProjects || projectResults.Visible))
            {
                args.SuppressKeyPress = true;
                var highlighted = projectResults.Visible ? projectResults.SelectedItem as Project : null;
                CommitProject(highlighted ?? (searchingProjects ? FindProjectForEnter(projects.Text.Trim()) : null));
            }
        }
    }
}
