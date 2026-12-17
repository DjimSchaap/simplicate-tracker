using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private void InitializeDescriptionPicker()
        {
            note.GotFocus += (_, _) => OpenDescriptionPicker();
            note.AddHandler(PointerPressedEvent, (_, _) => OpenDescriptionPicker(), RoutingStrategies.Tunnel);
            note.AddHandler(KeyDownEvent, HandleDescriptionKey, RoutingStrategies.Tunnel);
            note.LostFocus += (_, _) => descriptionPopup.IsOpen = false;
            note.PropertyChanged += (_, args) =>
            {
                if (args.Property == TextBox.TextProperty)
                    descriptionPopup.IsOpen = false;
            };
            showDescriptions.Click += (_, _) =>
            {
                if (descriptionPopup.IsOpen)
                {
                    descriptionPopup.IsOpen = false;
                    return;
                }
                note.Focus();
                OpenDescriptionPicker();
            };
            descriptionResults.Tapped += (_, args) =>
            {
                if (args.Source is Control source && (source is ListBoxItem || source.FindAncestorOfType<ListBoxItem>() != null))
                    ChooseDescription();
            };
            Deactivated += (_, _) => descriptionPopup.IsOpen = false;
        }

        private void RefreshDescriptionPicker()
        {
            var descriptions = state.DescriptionsFor(SelectedProject()?.Id);
            showDescriptions.IsVisible = descriptions.Count > 0;
            showDescriptions.IsEnabled = note.IsEnabled;
            descriptionPopup.IsOpen = false;
            descriptionResults.ItemsSource = descriptions;
            descriptionResults.Height = descriptions.Count * 34;
        }

        private void OpenDescriptionPicker()
        {
            if (busy || updatingPickers || descriptionPopup.IsOpen || descriptionResults.Items.Count == 0)
                return;

            descriptionResults.SelectedIndex = -1;
            descriptionPopup.IsOpen = true;
        }

        private void HandleDescriptionKey(object sender, KeyEventArgs args)
        {
            if (args.Key == Key.Up || args.Key == Key.Down)
            {
                OpenDescriptionPicker();
                if (!descriptionPopup.IsOpen)
                    return;

                int current = descriptionResults.SelectedIndex;
                int last = descriptionResults.Items.Count - 1;
                if (args.Key == Key.Down)
                    descriptionResults.SelectedIndex = Math.Min(current + 1, last);
                else
                    descriptionResults.SelectedIndex = current < 0 ? last : Math.Max(0, current - 1);
                args.Handled = true;
            }
            else if (descriptionPopup.IsOpen && args.Key == Key.Enter)
            {
                ChooseDescription();
                args.Handled = true;
            }
            else if (descriptionPopup.IsOpen && (args.Key == Key.Escape || args.Key == Key.Tab))
            {
                descriptionPopup.IsOpen = false;
                args.Handled = args.Key == Key.Escape;
            }
        }

        private void ChooseDescription()
        {
            var description = descriptionResults.SelectedItem as string;
            descriptionPopup.IsOpen = false;
            if (description == null)
                return;

            note.Text = description;
            note.CaretIndex = note.Text.Length;
            note.ClearSelection();
        }
    }
}
