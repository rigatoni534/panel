using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace Cyrix.Infrastructure;

public static class ThemeService
{
    private const string LightPath = "pack://application:,,,/Cyrix;component/Theme/Light.xaml";
    private const string DarkPath = "pack://application:,,,/Cyrix;component/Theme/Dark.xaml";

    public static bool IsDark { get; private set; }

    public static event Action? Changed;

    public static void Initialize()
    {
        IsDark = !SystemPrefersLightTheme();
        Apply();
    }

    public static void Toggle()
    {
        IsDark = !IsDark;
        Apply();
        Changed?.Invoke();
    }

    private static void Apply()
    {
        try
        {
            ApplicationThemeManager.Apply(
                IsDark ? ApplicationTheme.Dark : ApplicationTheme.Light,
                WindowBackdropType.None,
                updateAccent: false);
        }
        catch
        {
            // Theming must never prevent the app from starting.
        }

        var app = System.Windows.Application.Current;
        if (app is null)
        {
            return;
        }

        var dictionaries = app.Resources.MergedDictionaries;
        for (var index = dictionaries.Count - 1; index >= 0; index--)
        {
            var source = dictionaries[index].Source?.OriginalString ?? string.Empty;
            if (source.EndsWith("/Theme/Light.xaml", StringComparison.OrdinalIgnoreCase) ||
                source.EndsWith("/Theme/Dark.xaml", StringComparison.OrdinalIgnoreCase))
            {
                dictionaries.RemoveAt(index);
            }
        }

        dictionaries.Add(new System.Windows.ResourceDictionary
        {
            Source = new Uri(IsDark ? DarkPath : LightPath),
        });

        try
        {
            AccentService.Apply(IsDark);
        }
        catch
        {
            // Accent colors must never prevent the app from starting.
        }
    }

    private static bool SystemPrefersLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");

            return key?.GetValue("AppsUseLightTheme") is int value ? value != 0 : true;
        }
        catch
        {
            return true;
        }
    }
}
