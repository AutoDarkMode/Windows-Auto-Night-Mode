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
using AutoDarkModeLib;
using AutoDarkModeLib.ComponentSettings.Base;
using AutoDarkModeSvc.Events;
using AutoDarkModeSvc.Handlers;
using AutoDarkModeSvc.Handlers.IThemeManager2;

namespace AutoDarkModeSvc.SwitchComponents.Base;

/// <summary>
/// Switches the High Contrast scheme to the configured light/dark scheme on every theme switch.
/// High Contrast is never enabled or disabled by this component: schemes are only switched while the user
/// has High Contrast enabled. Applying a High Contrast theme is what enables High Contrast, and applying a
/// theme that carries no HighContrast entry (ADMTheme, the unmanaged light/dark themes, the DWM refresh theme)
/// disables it, so Auto Dark Mode must not apply its own theme files while High Contrast is on.
/// </summary>
internal class HighContrastSwitch : BaseComponent<HighContrastSwitchSettings>
{
    /// <summary>
    /// The scheme currently in use, or null if High Contrast is off / the scheme is unknown.
    /// </summary>
    private HcScheme? currentScheme;

    public override bool ThemeHandlerCompatibility => true;

    public HighContrastSwitch() : base() { }

    protected override void EnableHook()
    {
        RefreshScheme();
    }

    protected override void UpdateSettingsState()
    {
        RefreshScheme();
    }

    private void RefreshScheme()
    {
        currentScheme = RegistryHandler.IsHighContrastEnabled() ? RegistryHandler.GetCurrentHighContrastScheme() : null;
    }

    protected override bool ComponentNeedsUpdate(SwitchEventArgs e)
    {
        if (!RegistryHandler.IsHighContrastEnabled())
        {
            // High Contrast is off. Applying an HC theme is what turns High Contrast on, so this is the user's
            // decision and not Auto Dark Mode's. Reset the tracked scheme so the next switch after the user
            // enables High Contrast pulls the scheme in line with the active theme.
            currentScheme = null;
            return false;
        }
        // Re-read the active scheme on every check. The user can switch schemes in the Windows settings at any
        // time, which leaves our tracked scheme stale and would make us skip a switch we are supposed to perform.
        currentScheme = RegistryHandler.GetCurrentHighContrastScheme();
        return currentScheme != TargetScheme(e.Theme);
    }

    protected override void HandleSwitch(SwitchEventArgs e)
    {
        if (!RegistryHandler.IsHighContrastEnabled())
        {
            Logger.Debug("High Contrast is off, no scheme switch performed");
            currentScheme = null;
            return;
        }

        HcScheme? target = TargetScheme(e.Theme);
        if (target is null)
        {
            Logger.Debug($"theme {Enum.GetName(typeof(Theme), e.Theme)} has no High Contrast scheme assigned");
            return;
        }

        if (target == currentScheme)
        {
            Logger.Debug($"High Contrast scheme {HighContrastHelper.GetEnglishName(target.Value)} already active");
            return;
        }

        List<string> names = HighContrastHelper.GetDisplayNames(target.Value);
        if (Settings.Component.DelegateToApp && AppDelegationHandler.TryApplyScheme(target.Value))
        {
            currentScheme = target;
            Logger.Info($"High Contrast scheme switched to {HighContrastHelper.GetEnglishName(target.Value)} for {Enum.GetName(typeof(Theme), e.Theme)} mode, applied by the App process");
            return;
        }

        Tm2ApplyResult result = Tm2Handler.SetThemeByNames(names, HighContrastHelper.GetThemeFilePath(target.Value));
        switch (result)
        {
            case Tm2ApplyResult.Applied:
                currentScheme = target;
                Logger.Info($"High Contrast scheme switched to {HighContrastHelper.GetEnglishName(target.Value)} for {Enum.GetName(typeof(Theme), e.Theme)} mode");
                break;
            case Tm2ApplyResult.NotFound:
                Logger.Warn($"none of the High Contrast theme names [{string.Join(", ", names)}] is in the IThemeManager2 theme list");
                break;
            default:
                Logger.Warn($"could not apply the High Contrast scheme {HighContrastHelper.GetEnglishName(target.Value)}");
                break;
        }
    }

    /// <summary>
    /// The scheme that corresponds to a theme, or null if the theme is neither light nor dark.
    /// </summary>
    private HcScheme? TargetScheme(Theme theme)
    {
        switch (theme)
        {
            case Theme.Light:
                return Settings.Component.LightScheme;
            case Theme.Dark:
                return Settings.Component.DarkScheme;
            default:
                return null;
        }
    }
}
