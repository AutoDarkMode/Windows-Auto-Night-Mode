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
using System.Linq;
using System.Runtime.CompilerServices;
using AutoDarkModeLib;
using AutoDarkModeSvc.Events;
using AutoDarkModeSvc.Handlers;
using AutoDarkModeSvc.Interfaces;
using AutoDarkModeSvc.SwitchComponents.Base;

namespace AutoDarkModeSvc.Core;

internal class ComponentManager
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    private static ComponentManager instance;
    public static ComponentManager Instance()
    {
        instance ??= new ComponentManager();
        return instance;
    }

    private readonly List<ISwitchComponent> Components;
    private AdmConfigBuilder Builder { get; }
    private Theme lastSorting = Theme.Unknown;

    // Components
    private readonly ISwitchComponent AppsSwitch = new AppsSwitch();
    private readonly ISwitchComponent ColorFilterSwitch = new ColorFilterSwitch();
    private readonly ISwitchComponent AccentColorSwitch = new AccentColorSwitch();
    private readonly ISwitchComponent SystemSwitch = new SystemSwitch();
    private readonly ISwitchComponent WallpaperSwitch = new WallpaperSwitch();
    private readonly ISwitchComponent ScriptSwitch = new ScriptSwitch();
    private readonly ISwitchComponent ColorizationSwitch = new ColorizationSwitch();
    private readonly ISwitchComponent CursorSwitch = new CursorSwitch();
    private readonly ISwitchComponent TouchKeyboardSwitch = new TouchKeyboardSwitch();
    private readonly ISwitchComponent TaskbarColorSwitch = new TaskbarColorSwitch();
    private readonly ISwitchComponent HighContrastSwitch = new HighContrastSwitch();

    /// <summary>
    /// Instructs all components to refresh their settings objects by injecting a new settings object
    /// from the currently available configuration instance
    /// </summary>
    public void UpdateSettings()
    {
        AppsSwitch?.RunUpdateSettingsState(Builder.Config.AppsSwitch);
        ColorFilterSwitch?.RunUpdateSettingsState(Builder.Config.ColorFilterSwitch);
        SystemSwitch?.RunUpdateSettingsState(Builder.Config.SystemSwitch);
        AccentColorSwitch?.RunUpdateSettingsState(Builder.Config.SystemSwitch);
        WallpaperSwitch?.RunUpdateSettingsState(Builder.Config.WallpaperSwitch);
        ColorizationSwitch?.RunUpdateSettingsState(Builder.Config.ColorizationSwitch);
        CursorSwitch?.RunUpdateSettingsState(Builder.Config.CursorSwitch);
        TouchKeyboardSwitch?.RunUpdateSettingsState(Builder.Config.TouchKeyboardSwitch);
        TaskbarColorSwitch?.RunUpdateSettingsState(Builder.Config.SystemSwitch);
        HighContrastSwitch?.RunUpdateSettingsState(Builder.Config.HighContrastSwitch);
    }

    public void UpdateScriptSettings()
    {
        ScriptSwitch.RunUpdateSettingsState(Builder.ScriptConfig);
    }

    /// <summary>
    /// Registers all components and handles version-specific component management
    /// </summary>
    private ComponentManager()
    {
        bool hasUbr = int.TryParse(RegistryHandler.GetUbr(), out int ubr);
        Logger.Info($"current windows build: {Environment.OSVersion.Version.Build}.{(hasUbr ? ubr : 0)}");
        Builder = AdmConfigBuilder.Instance();
        Components =
        [
            AppsSwitch,
            ColorFilterSwitch,
            SystemSwitch,
            AccentColorSwitch,
            WallpaperSwitch,
            ScriptSwitch,
            TouchKeyboardSwitch,
            TaskbarColorSwitch,
            ColorizationSwitch,
            CursorSwitch,
            HighContrastSwitch
        ];
        UpdateSettings();
        UpdateScriptSettings();
    }

    /// <summary>
    /// Calls the disable hooks for all themes incompatible with the theme mode
    /// </summary>
    public void InvokeDisableIncompatible()
    {
        Components.ForEach(c =>
        {
            if (!c.ThemeHandlerCompatibility)
            {
                c.RunDisableHook();
            }
        });
    }

    public void RunAllEnableHooks()
    {
        Components.ForEach(c => c.RunEnableHook());
    }

    /// <summary>
    /// Sets the one-time force flag for all modules
    /// </summary>
    public void ForceAll()
    {
        Components.ForEach(c => c.ForceSwitch = true);
    }

    /// <summary>
    /// Checks whether components need an update, which is true: <br/>
    /// if their <see cref="ISwitchComponent.RunComponentNeedsUpdate(Theme)"/> method returns true <br/>
    /// or the module has the force switch flag enabled <br/>
    /// or the module was disabled and is still initialized
    /// <param name="e">The switch event containing the requested theme.</param>
    /// <returns>
    /// The components that require updating, along with the required DWM refresh information.
    /// </returns>
    /// </summary>
    public (List<ISwitchComponent>, DwmRefreshType needsDwmRefresh, DwmRefreshType dwmRefreshType, int dwmRefreshDelay) GetComponentsToUpdate(SwitchEventArgs e)
    {
        List<ISwitchComponent> shouldUpdate = new();
        DwmRefreshType needsDwmRefresh = DwmRefreshType.None;
        DwmRefreshType dwmRefreshType = DwmRefreshType.None;
        int dwmRefreshDelay = 0;
        foreach (ISwitchComponent c in Components)
        {
            // Require update if theme mode is enabled, the module is enabled and compatible with theme mode
            if (c.Enabled && c.ThemeHandlerCompatibility && Builder.Config.WindowsThemeMode.Enabled)
            {
                if (!c.Initialized) c.RunEnableHook();

                if (c.RunComponentNeedsUpdate(e))
                {
                    AddComponentAndGetDwmInfo(c, shouldUpdate, ref needsDwmRefresh, ref dwmRefreshType, ref dwmRefreshDelay);
                }
            }
            // Require update if module is enabled and theme mode is disabled (previously known as classic mode)
            else if (c.Enabled && !Builder.Config.WindowsThemeMode.Enabled)
            {
                if (!c.Initialized) c.RunEnableHook();

                if (c.RunComponentNeedsUpdate(e))
                {
                    AddComponentAndGetDwmInfo(c, shouldUpdate, ref needsDwmRefresh, ref dwmRefreshType, ref dwmRefreshDelay);
                }
            }
            // Require update if the component is no longer enabled but still initialized. This will trigger the disable hook
            else if (!c.Enabled && c.Initialized)
            {
                // We don't query for DWM info because a module that is about to be disabled is no longer triggered
                shouldUpdate.Add(c);
            }
            // If the force flag is set to true, we also need to update
            else if (c.ForceSwitch)
            {
                AddComponentAndGetDwmInfo(c, shouldUpdate, ref needsDwmRefresh, ref dwmRefreshType, ref dwmRefreshDelay);
            }
        }

        if (shouldUpdate.Count > 0) Logger.Info($"components queued for update: [{string.Join(", ", shouldUpdate.Select(c => c.GetType().Name).ToArray())}]");
        return (shouldUpdate, needsDwmRefresh, dwmRefreshType, dwmRefreshDelay);
    }

    private static void AddComponentAndGetDwmInfo(
        ISwitchComponent c,
        List<ISwitchComponent> shouldUpdate,
        ref DwmRefreshType needsDwmRefresh,
        ref DwmRefreshType dwmRefreshType,
        ref int dwmRefreshDelay)
    {
        if ((int)c.NeedsDwmRefresh > (int)needsDwmRefresh)
        {
            needsDwmRefresh = c.NeedsDwmRefresh;
        }

        if ((int)c.TriggersDwmRefresh > (int)dwmRefreshType)
        {
            dwmRefreshType = c.TriggersDwmRefresh;
        }

        if (c.DwmRefreshDelay > dwmRefreshDelay)
        {
            dwmRefreshDelay = c.DwmRefreshDelay;
        }
        shouldUpdate.Add(c);
    }

    /// <summary>
    /// Runs all post-sync components in a synchronized context and sorts them prior to execution based on their priorities
    /// </summary>
    /// <param name="components">The components to be run</param>
    /// <param name="newTheme">the requested theme to switch to</param>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public void RunPostSync(List<ISwitchComponent> components, SwitchEventArgs e)
    {
        if (e.Theme == Theme.Dark && lastSorting != Theme.Dark)
        {
            components.Sort((x, y) => x.PriorityToDark.CompareTo(y.PriorityToDark));
            lastSorting = Theme.Dark;
        }
        else if (e.Theme == Theme.Light && lastSorting != Theme.Light)
        {
            components.Sort((x, y) => x.PriorityToLight.CompareTo(y.PriorityToLight));
            lastSorting = Theme.Light;
        }
        components.ForEach(c =>
        {
            if (c.HookPosition == HookPosition.PostSync)
            {
                if (Builder.Config.WindowsThemeMode.Enabled && c.ThemeHandlerCompatibility) c.Switch(e);
                else if (!Builder.Config.WindowsThemeMode.Enabled) c.Switch(e);
            }
        });
    }

    /// <summary>
    /// Runs all pre-sync components in a synchronized context and sorts them prior to execution based on their priorities
    /// </summary>
    /// <param name="components">The components to be run</param>
    /// <param name="newTheme">the requested theme to switch to</param>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public void RunPreSync(List<ISwitchComponent> components, SwitchEventArgs e)
    {
        if (e.Theme == Theme.Dark && lastSorting != Theme.Dark)
        {
            components.Sort((x, y) => x.PriorityToDark.CompareTo(y.PriorityToDark));
            lastSorting = Theme.Dark;
        }
        else if (e.Theme == Theme.Light && lastSorting != Theme.Light)
        {
            components.Sort((x, y) => x.PriorityToLight.CompareTo(y.PriorityToLight));
            lastSorting = Theme.Light;
        }
        components.ForEach(c =>
        {
            if (c.HookPosition == HookPosition.PreSync)
            {
                if (Builder.Config.WindowsThemeMode.Enabled && c.ThemeHandlerCompatibility) c.Switch(e);
                else if (!Builder.Config.WindowsThemeMode.Enabled) c.Switch(e);
            }
        });
    }

    [MethodImpl(MethodImplOptions.Synchronized)]
    public void RunCallbacks(List<ISwitchComponent> components, Theme newTheme, SwitchEventArgs e)
    {
        if (newTheme == Theme.Dark && lastSorting != Theme.Dark)
        {
            components.Sort((x, y) => x.PriorityToDark.CompareTo(y.PriorityToDark));
            lastSorting = Theme.Dark;
        }
        else if (newTheme == Theme.Light && lastSorting != Theme.Light)
        {
            components.Sort((x, y) => x.PriorityToLight.CompareTo(y.PriorityToLight));
            lastSorting = Theme.Light;
        }
        components.ForEach(c =>
        {
            c.RunCallback(e);
        });
    }


    /// <summary>
    /// Runs integrity checks for pre-sync components that must be loaded before
    /// Auto Dark Mode writes theme changes.
    /// </summary>
    /// <param name="components">The list of components to check.</param>
    /// <param name="e">The switch event containing the requested theme.</param>
    /// <param name="hookPosition">The hook position to filter components by.</param>
    /// <returns>A list of components along with a boolean indicating whether each component passed the integrity check.</returns>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public List<(ISwitchComponent, bool)> RunIntegrityChecks(List<ISwitchComponent> components, SwitchEventArgs e, HookPosition hookPosition)
    {
        List<ISwitchComponent> filtered = [.. components.Where(c => c.HookPosition == hookPosition)];
        List<(ISwitchComponent, bool)> results = [];
        if (e.Theme == Theme.Dark && lastSorting != Theme.Dark)
        {
            filtered.Sort((x, y) => x.PriorityToDark.CompareTo(y.PriorityToDark));
            lastSorting = Theme.Dark;
        }
        else if (e.Theme == Theme.Light && lastSorting != Theme.Light)
        {
            filtered.Sort((x, y) => x.PriorityToLight.CompareTo(y.PriorityToLight));
            lastSorting = Theme.Light;
        }
        filtered.ForEach(c =>
        {
            results.Add((c, c.RunVerifyOperationIntegrity(e)));
        });
        return results;
    }
}
