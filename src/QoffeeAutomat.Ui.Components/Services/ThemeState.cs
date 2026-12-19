namespace QoffeeAutomat.Ui.Components.Services;

/// <summary>What the user chose for the colour theme (PLAN.md T722).</summary>
public enum ThemePreference
{
    /// <summary>Follow the <c>prefers-color-scheme</c> setting of the system (the default).</summary>
    System = 0,

    /// <summary>Always light, whatever the system says.</summary>
    Light = 1,

    /// <summary>Always dark, whatever the system says.</summary>
    Dark = 2,
}

/// <summary>
/// The colour theme of the UI: the preference of the user (System, Light, Dark) and the last known setting of the system.
/// <see cref="IsDarkMode"/> is what <c>MudThemeProvider</c> shows. A change of the system setting only matters while the
/// preference is <see cref="ThemePreference.System"/>. The root component and the components that show the theme listen to
/// <see cref="Changed"/>; the choice is kept in the browser under <see cref="StorageKey"/>.
/// </summary>
public sealed class ThemeState
{
    /// <summary>The key under which the chosen theme is remembered in the browser.</summary>
    public const string StorageKey = "qoffeeautomat.theme";

    /// <summary>Raised when <see cref="Preference"/> or the effective <see cref="IsDarkMode"/> changed.</summary>
    public event EventHandler? Changed;

    /// <summary>The theme the user chose; <see cref="ThemePreference.System"/> until they choose.</summary>
    public ThemePreference Preference { get; private set; } = ThemePreference.System;

    /// <summary>The last known <c>prefers-color-scheme: dark</c> setting of the system.</summary>
    public bool SystemIsDark { get; private set; }

    /// <summary>True when the UI is dark now: the choice of the user, or the system setting for System.</summary>
    public bool IsDarkMode => Preference switch
    {
        ThemePreference.Dark => true,
        ThemePreference.Light => false,
        _ => SystemIsDark,
    };

    /// <summary>
    /// The value of <c>data-theme</c> on the root element: <c>light</c> or <c>dark</c> for an explicit choice, <c>null</c>
    /// (no attribute) when the system decides.
    /// </summary>
    public string? DataTheme => Preference switch
    {
        ThemePreference.Dark => "dark",
        ThemePreference.Light => "light",
        _ => null,
    };

    /// <summary>The text under which a preference is stored.</summary>
    /// <param name="preference">The preference.</param>
    /// <returns><c>system</c>, <c>light</c> or <c>dark</c>.</returns>
    public static string ToStorageValue(ThemePreference preference) => preference switch
    {
        ThemePreference.Dark => "dark",
        ThemePreference.Light => "light",
        _ => "system",
    };

    /// <summary>Reads a stored text.</summary>
    /// <param name="value">The stored text, possibly <c>null</c> or something unknown.</param>
    /// <returns>The preference; <see cref="ThemePreference.System"/> for anything that is not <c>light</c> or <c>dark</c>.</returns>
    public static ThemePreference ParseStorageValue(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "dark" => ThemePreference.Dark,
        "light" => ThemePreference.Light,
        _ => ThemePreference.System,
    };

    /// <summary>Changes the preference.</summary>
    /// <param name="preference">The new preference.</param>
    public void SetPreference(ThemePreference preference)
    {
        if (preference == Preference)
        {
            return;
        }

        Preference = preference;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Records the system setting (at start and whenever the system changes it).</summary>
    /// <param name="isDark">True when the system prefers dark.</param>
    public void SetSystemDarkMode(bool isDark)
    {
        if (isDark == SystemIsDark)
        {
            return;
        }

        bool before = IsDarkMode;
        SystemIsDark = isDark;
        if (IsDarkMode != before)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
