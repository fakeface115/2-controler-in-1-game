using System.Windows;

namespace TwdHotseat.App.Services;

public static class ThemeManager
{
    private static readonly Uri DarkUri = new("Themes/ThemeDark.xaml", UriKind.Relative);
    private static readonly Uri LightUri = new("Themes/ThemeLight.xaml", UriKind.Relative);

    public static bool IsDark { get; private set; } = true;

    public static void ApplyTheme(bool isDark)
    {
        IsDark = isDark;
        var app = Application.Current;
        if (app is null) return;

        var dicts = app.Resources.MergedDictionaries;
        var targetUri = isDark ? DarkUri : LightUri;

        // Replace only the palette dictionary (index 0), keeping shared Styles.xaml intact
        var newPalette = new ResourceDictionary { Source = targetUri };
        if (dicts.Count > 0)
            dicts[0] = newPalette;
        else
            dicts.Add(newPalette);
    }
}
