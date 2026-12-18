using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace SimplicateTracker
{
    internal static class Accessibility
    {
        internal static void SetStatus(TextBlock target, string text, bool error = false)
        {
            AutomationProperties.SetLiveSetting(target, error ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
            ThemePalette.SetText(target, error ? "Danger" : "Muted");
            target.Text = text;
        }

        internal static void NameEditor(Control control, string name)
        {
            AutomationProperties.SetName(control, name);
            if (control is not TemplatedControl editor)
                return;

            // Keyboard focus lands on the embedded editor of a date, number or autocomplete field.
            editor.TemplateApplied += (_, args) =>
            {
                if (args.NameScope.Find<TextBox>("PART_TextBox") is TextBox textBox)
                    AutomationProperties.SetName(textBox, name);
            };
        }
    }
}
