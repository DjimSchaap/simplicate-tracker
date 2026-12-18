using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace SimplicateTracker
{
    internal sealed partial class MainForm
    {
        private void InitializeEntryKeys()
        {
            AutomationProperties.SetHelpText(entries,
                "Use the arrow keys to select an entry. Enter edits an entry or fills a gap. Tab moves to the timer button when available.");
            entries.AddHandler(KeyDownEvent, HandleEntryKey, RoutingStrategies.Tunnel);
        }

        private async void HandleEntryKey(object sender, KeyEventArgs args)
        {
            // A ListBox normally takes one Tab stop. Allow one extra stop for the current row's action.
            if (args.Key == Key.Tab && args.KeyModifiers == KeyModifiers.Shift && args.Source is Button button)
            {
                args.Handled = button.FindAncestorOfType<ListBoxItem>()?.Focus(NavigationMethod.Tab) == true;
                return;
            }

            if (busy || args.KeyModifiers != KeyModifiers.None || args.Source is not ListBoxItem { Content: EntryCells cells } row)
                return;

            if (args.Key == Key.Tab)
            {
                args.Handled = cells.Play.IsEffectivelyEnabled && cells.Play.Focus(NavigationMethod.Tab);
            }
            else if (args.Key == Key.Space)
            {
                args.Handled = true;
                entries.SelectedItem = row;
                var details = new SelectableTextBlock
                {
                    Text = AutomationProperties.GetName(row), TextWrapping = TextWrapping.Wrap, MaxWidth = 340, Focusable = true
                };
                var popup = new Flyout { Content = new ScrollViewer { MaxHeight = 300, Content = details } };
                popup.ShowAt(row);
            }
            else if (args.Key == Key.Enter)
            {
                args.Handled = true;
                // Tab can focus the first row before the ListBox selects it.
                entries.SelectedItem = row;
                if (edit.IsEnabled)
                    await RunAsync(EditAsync);
            }
        }
    }
}
