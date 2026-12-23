using Koda.Core;
using Microsoft.UI.Xaml;

namespace Koda.Helpers;

/// <summary>
/// The shell's own chrome: the theme the listener chose, applied to the window.
/// </summary>
public static class ShellChrome
{
    public static void SetTheme(Theme theme)
    {
        if (App.Settings.Theme != theme) App.Settings.Update(settings => settings.Theme = theme);
        ApplyTheme();
    }

    internal static ElementTheme SelectedTheme => App.Settings.Theme switch
    {
        Theme.Light => ElementTheme.Light,
        Theme.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    public static void ApplyTheme() => App.Shell?.ApplyTheme(SelectedTheme);
}
