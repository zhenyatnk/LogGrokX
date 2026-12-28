using System;
using System.Windows.Media;
using AvalonDock.Themes;

namespace LogGrokX.Theming;

internal static class DockThemes
{
    [ThreadStatic] private static Vs2013LightTheme? _light;
    [ThreadStatic] private static Vs2013DarkTheme? _dark;

    private static Vs2013LightTheme Light => _light ??= new();
    private static Vs2013DarkTheme Dark => _dark ??= new();

    internal static Theme GetTheme(bool isDark) => isDark ? Dark : Light;

    internal static void ApplyAccentColor()
    {
        DockThemeResources.ApplyAccentColor(Light.ThemeResourceDictionary);
        DockThemeResources.ApplyAccentColor(Dark.ThemeResourceDictionary);
    }

    internal static void ApplyAccentColor(Color color)
    {
        DockThemeResources.ApplyAccentColor(Light.ThemeResourceDictionary, color);
        DockThemeResources.ApplyAccentColor(Dark.ThemeResourceDictionary, color);
    }
}
