using System.Windows;

namespace NextTransfer.App.Services;

/// <summary>Applies the WPF Fluent theme; <see cref="ThemeMode.System"/> follows the Windows light/dark setting live.</summary>
public static class ThemeService
{
    public static void Apply(ThemeChoice choice) =>
        Application.Current.ThemeMode = choice switch
        {
            ThemeChoice.Light => ThemeMode.Light,
            ThemeChoice.Dark => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
}
