using System.Windows;

namespace AC_Controller;

internal sealed class ThemePalette : ResourceDictionary
{
    public static void Apply(Window window, bool darkMode)
    {
        var dictionaries = window.Resources.MergedDictionaries;
        var previous = dictionaries.OfType<ThemePalette>().FirstOrDefault();
        var name = darkMode ? "Dark" : "Light";
        var palette = new ThemePalette
        {
            Source = new Uri($"/AC_Controller;component/Themes/{name}.xaml", UriKind.Relative)
        };
        if (previous is null)
            dictionaries.Add(palette);
        else
            dictionaries[dictionaries.IndexOf(previous)] = palette;
    }
}
