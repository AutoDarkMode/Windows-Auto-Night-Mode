#region copyright
//  Copyright (C) 2022 Auto Dark Mode
//
//  This program is free software: you can redistribute it and/or modify
//  it under the terms of the GNU General Public License as published by
//  the Free Software Foundation, either version 3 of the License, or
//  (at your option) any later version.
//
//  This program is distributed in the hope that it will be useful,
//  but WITHOUT ANY WARRANTY; without even the implied warranty of
//  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
//  GNU General Public License for more details.
//
//  You should have received a copy of the GNU General Public License
//  along with this program.  If not, see <https://www.gnu.org/licenses/>.
#endregion
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AutoDarkModeLib;

/// <summary>
/// Metadata for the canonical <see cref="HcScheme"/> values: theme file names, display names and MUI string ids.
/// Canonical ids are language-independent. The display name that IThemeManager2 reports follows the current UI
/// language, so both the English name and the name resolved from themeui.dll are used when a theme is looked up.
/// Note that newer Windows releases only renamed these four schemes (Aquatic=HcBlack, Desert=HcWhite,
/// Dusk=Hc1, Night sky=Hc2); the names of the renames are resources of the Settings app and are not
/// resolvable from themeui.dll, so they are never used for matching.
/// </summary>
public static class HighContrastHelper
{
    private static readonly Dictionary<HcScheme, string> FileNames = new()
    {
        { HcScheme.Hc1, "hc1" },
        { HcScheme.Hc2, "hc2" },
        { HcScheme.HcBlack, "hcblack" },
        { HcScheme.HcWhite, "hcwhite" },
    };

    private static readonly Dictionary<HcScheme, string> EnglishNames = new()
    {
        { HcScheme.Hc1, "High Contrast #1" },
        { HcScheme.Hc2, "High Contrast #2" },
        { HcScheme.HcBlack, "High Contrast Black" },
        { HcScheme.HcWhite, "High Contrast White" },
    };

    private static readonly Dictionary<HcScheme, int> MuiIds = new()
    {
        { HcScheme.Hc1, -2107 },
        { HcScheme.Hc2, -2108 },
        { HcScheme.HcBlack, -2103 },
        { HcScheme.HcWhite, -2104 },
    };

    /// <summary>
    /// The four built-in schemes, in canonical order.
    /// </summary>
    public static List<HcScheme> AllSchemes { get; } = new() { HcScheme.Hc1, HcScheme.Hc2, HcScheme.HcBlack, HcScheme.HcWhite };

    /// <summary>
    /// Name of the theme file of a scheme in %SystemRoot%\resources\Ease of Access Themes, without extension.
    /// </summary>
    public static string GetFileName(HcScheme scheme) => FileNames[scheme];

    /// <summary>
    /// Full path of the theme file of a scheme in %SystemRoot%\resources\Ease of Access Themes.
    /// IThemeManager2 applies themes by index, so this path is only used for logging.
    /// </summary>
    public static string GetThemeFilePath(HcScheme scheme) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "resources", "Ease of Access Themes", $"{FileNames[scheme]}.theme");

    /// <summary>
    /// The English display name of a scheme.
    /// </summary>
    public static string GetEnglishName(HcScheme scheme) => EnglishNames[scheme];

    /// <summary>
    /// Checks if a scheme is a light scheme. Only High Contrast White is light, the other three are dark.
    /// </summary>
    public static bool IsLight(HcScheme scheme) => scheme == HcScheme.HcWhite;

    /// <summary>
    /// Display names a scheme can carry in the IThemeManager2 theme list: the English name first,
    /// then the localized name resolved from themeui.dll. The result is used to find the theme index.
    /// </summary>
    public static List<string> GetDisplayNames(HcScheme scheme)
    {
        List<string> names = new() { EnglishNames[scheme] };
        string localized = ResolveLocalizedName(scheme);
        if (!string.IsNullOrEmpty(localized) && localized != EnglishNames[scheme])
            names.Add(localized);
        return names;
    }

    /// <summary>
    /// Resolves the canonical scheme from a High Contrast theme file path
    /// (HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\LastHighContrastTheme).
    /// </summary>
    /// <returns>the scheme, or null if the path does not refer to one of the built-in schemes</returns>
    public static HcScheme? FromThemeFilePath(string path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        string name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        foreach (HcScheme scheme in AllSchemes)
        {
            if (FileNames[scheme] == name)
                return scheme;
        }
        return null;
    }

    /// <summary>
    /// Resolves the canonical scheme from a display name, matching the English names case-insensitively.
    /// Localized names are not matched here; use <see cref="GetDisplayNames"/> to look themes up in the
    /// IThemeManager2 theme list, which is language-independent.
    /// </summary>
    /// <returns>the scheme, or null if the name is not one of the built-in schemes</returns>
    public static HcScheme? FromSchemeName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        foreach (HcScheme scheme in AllSchemes)
        {
            if (name.Equals(EnglishNames[scheme], StringComparison.OrdinalIgnoreCase))
                return scheme;
        }
        return null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvTrans);

    private static string ResolveLocalizedName(HcScheme scheme)
    {
        int muiId = MuiIds[scheme];
        StringBuilder buffer = new(256);
        int hr = SHLoadIndirectString($"@%SystemRoot%\\System32\\themeui.dll,{muiId}", buffer, buffer.Capacity, IntPtr.Zero);
        return hr == 0 ? buffer.ToString() : null;
    }
}
