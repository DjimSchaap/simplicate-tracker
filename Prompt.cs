using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace SimplicateTracker
{
    internal static class Prompt
    {
        internal static Task<bool> ShowAsync(Window owner, string message, string title, bool confirm = false)
        {
            return Create(message, title, confirm).ShowDialog<bool>(owner);
        }

        internal static Window Create(string message, string title, bool confirm = false)
        {
            var window = new Window
            {
                Title = title, Width = 430, SizeToContent = SizeToContent.Height, CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right
            };
            if (confirm)
            {
                var cancel = new Button { Content = "No", IsCancel = true, IsDefault = true, MinWidth = 80 };
                cancel.Click += (_, _) => window.Close(false);
                actions.Children.Add(cancel);
            }

            var accept = new Button { Content = confirm ? "Yes" : "OK", IsDefault = !confirm, IsCancel = !confirm, MinWidth = 80, Classes = { "accent" } };
            accept.Click += (_, _) => window.Close(true);
            actions.Children.Add(accept);
            var firstAction = actions.Children[0];
            AutomationProperties.SetHelpText(firstAction, message);
            window.Opened += (_, _) => firstAction.Focus(NavigationMethod.Tab);
            window.Content = new StackPanel
            {
                Margin = new Thickness(22), Spacing = 20,
                Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, actions }
            };
            return window;
        }
    }
}
