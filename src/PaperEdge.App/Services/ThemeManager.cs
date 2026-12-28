using System;
using System.Windows;
using PaperEdge.Core;
using Microsoft.Win32;

namespace PaperEdge.App.Services;

/// <summary>Swaps the first merged dictionary (Light/Dark) so every DynamicResource updates.</summary>
public sealed class ThemeManager
{
    private const string LightSource = "Themes/Light.xaml";
    private const string DarkSource = "Themes/Dark.xaml";

    public AppTheme CurrentSetting { get; private set; } = AppTheme.System;
    public bool IsDarkResolved { get; private set; }

    public void Apply(AppTheme setting)
    {
        CurrentSetting = setting;
        var dark = setting switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => IsSystemDark(),
        };
        ApplyResources(dark);
    }

    /// <summary>Re-checks the Windows theme when following the system. Returns true if the theme flipped.</summary>
    public bool RefreshIfSystem()
    {
        if (CurrentSetting != AppTheme.System) return false;
        var dark = IsSystemDark();
        if (dark == IsDarkResolved) return false;
        ApplyResources(dark);
        return true;
    }

    private void ApplyResources(bool dark)
    {
        IsDarkResolved = dark;
        var app = Application.Current;
        if (app is null) return;

        var dictionaries = app.Resources.MergedDictionaries;
        var dictionary = new ResourceDictionary
        {
            Source = new Uri(dark ? DarkSource : LightSource, UriKind.Relative),
        };

        if (dictionaries.Count > 0) dictionaries[0] = dictionary;
        else dictionaries.Add(dictionary);
    }

    public static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("AppsUseLightTheme");
            if (value is int number) return number == 0;
        }
        catch
        {
            // Fall through to light theme.
        }
        return false;
    }
}
