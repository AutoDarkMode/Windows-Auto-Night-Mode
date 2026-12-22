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
namespace AutoDarkModeLib.ComponentSettings.Base;

/// <summary>
/// Settings for the HighContrastSwitch component. Schemes are stored as canonical <see cref="HcScheme"/>
/// values, which are language-independent; the localized display name of the matching theme in the
/// IThemeManager2 theme list is resolved at runtime.
/// High Contrast is never enabled or disabled by this component: schemes are only switched while
/// High Contrast is already enabled by the user.
/// </summary>
public class HighContrastSwitchSettings
{
    /// <summary>
    /// High Contrast scheme that is applied when switching to light mode.
    /// </summary>
    public HcScheme LightScheme { get; set; } = HcScheme.HcWhite;

    /// <summary>
    /// High Contrast scheme that is applied when switching to dark mode.
    /// </summary>
    public HcScheme DarkScheme { get; set; } = HcScheme.HcBlack;

    /// <summary>
    /// Ask the running Auto Dark Mode App to apply the scheme inside its own process, falling back to the
    /// service's own apply when the App is not present or the result cannot be verified. Applying an HC theme
    /// shows a system "Please Wait" screen in the process that calls IThemeManager2; measured on Win11 26H2,
    /// the App host is largely silent while the service host shows it every time, so delegating keeps the
    /// automatic day/night scheme switch quiet for the user.
    /// </summary>
    public bool DelegateToApp { get; set; } = true;
}
