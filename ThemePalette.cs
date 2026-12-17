using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;

namespace SimplicateTracker
{
    internal static class ThemePalette
    {
        internal static void Apply(string appearance)
        {
            Application.Current.RequestedThemeVariant = appearance switch
            {
                "Light" => ThemeVariant.Light,
                "Dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
        }

        internal static void SetText(TextBlock text, string tone)
        {
            text[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Tracker" + tone);
        }
    }
}
