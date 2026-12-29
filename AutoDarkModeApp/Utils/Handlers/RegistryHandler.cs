#region copyright
// Copyright (C) 2025 Auto Dark Mode
// This program is free software under GNU GPL v3.0
#endregion

using Microsoft.Win32;

namespace AutoDarkModeApp.Utils.Handlers;

internal static class RegistryHandler
{
    private const string WindowsNtCurrentVersionPath = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string DwmPath = @"Software\Microsoft\Windows\DWM";
    private const string HighContrastPath = @"Control Panel\Accessibility\HighContrast";

    private const string ThemesPath = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes";

    // Cache registry values to avoid repeated access
    private static readonly Lazy<string> _osVersion = new(() => GetRegistryValue(WindowsNtCurrentVersionPath, "ReleaseId", "") ?? "");

    private static readonly Lazy<string> _ubr = new(() => GetRegistryValue(WindowsNtCurrentVersionPath, "UBR", "0") ?? "0");

    // Get windows version number, like 1607 or 1903
    public static string GetOSversion() => _osVersion.Value;

    public static string GetUbr() => _ubr.Value;

    public static bool IsDWMPrevalence()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(DwmPath);
            if (key == null)
                return true;

            object? value = key.GetValue("ColorPrevalence");
            return value is int i && i == 1;
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// Reads the current High Contrast state from the registry.
    /// Flags is a REG_SZ string; bit0 set means High Contrast is on.
    /// </summary>
    public static (bool enabled, string scheme, string flagsRaw, int? lastThemeId) GetHighContrastState()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(HighContrastPath);
            if (key == null)
                return (false, "", "", null);

            string flagsRaw = key.GetValue("Flags")?.ToString() ?? "";
            bool enabled = int.TryParse(flagsRaw, out int flags) && (flags & 1) == 1;
            string scheme = key.GetValue("High Contrast Scheme")?.ToString() ?? "";
            int? lastId = key.GetValue("LastUpdatedThemeId") is int id ? id : null;
            return (enabled, scheme, flagsRaw, lastId);
        }
        catch
        {
            return (false, "", "", null);
        }
    }

    /// <summary>
    /// Reads the path of the last applied High Contrast theme. It is kept in the registry after High Contrast
    /// is turned off and is language-independent, unlike the localized scheme name.
    /// </summary>
    public static string GetLastHighContrastThemePath()
    {
        return GetRegistryValue(ThemesPath, "LastHighContrastTheme", "");
    }

    private static string GetRegistryValue(string path, string name, string defaultValue)
    {
        try
        {
            return Registry.GetValue(path, name, defaultValue)?.ToString() ?? defaultValue;
        }
        catch
        {
            return defaultValue;
        }
    }
}
