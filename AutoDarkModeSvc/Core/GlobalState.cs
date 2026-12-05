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
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using AutoDarkModeLib;
using AutoDarkModeLib.Configs;
using AutoDarkModeSvc.Handlers;
using AutoDarkModeSvc.Handlers.ThemeFiles;
using AutoDarkModeSvc.Modules;

namespace AutoDarkModeSvc.Core;

public class GlobalState
{
    // ### Fields ###

    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    private static readonly GlobalState state = new();

    private Theme requestedTheme = Theme.Unknown;
    private WardenModule Warden { get; set; }
    private NotifyIcon NotifyIcon { get; set; }
    private bool configIsUpdating;
    private bool geolocatorIsUpdating;

    // ### Constructor ###

    public static GlobalState Instance()
    {
        return state;
    }

    protected GlobalState()
    {
        PostponeManager = new(this);
    }

    // ### Properties ###

    /// <summary>
    /// The theme that Auto Dark Mode has set last and that reflects the current theme state within the Service.
    /// The internal theme may be pending for a short time before a theme switch is fully applied.
    /// </summary>
    public Theme InternalTheme
    {
        get => requestedTheme;
        set
        {
            requestedTheme = value;
            try
            {
                UpdateNotifyIcon(AdmConfigBuilder.Instance());
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "failed updating tray icon theme status:");
            }
        }
    }

    public Theme ForcedTheme { get; set; } = Theme.Unknown;
    public string UnmanagedActiveThemePath { get; set; } = string.Empty;
    public ThemeFile ManagedThemeFile { get; } = new(Helper.ManagedThemePath);
    public PostponeManager PostponeManager { get; }
    public NightLight NightLight { get; } = new();
    public AmbientLightState AmbientLight { get; } = new();
    public WeatherState Weather { get; } = new();
    public SystemIdleModuleState SystemIdleModuleState { get; } = new();
    public bool InitSyncSwitchPerformed { get; set; }
    public Dictionary<string, string> LearnedThemeNames { get; } = new();
    public EventWaitHandle ConfigIsUpdatingWaitHandle { get; } = new ManualResetEvent(true);
    public SwitchApproach SwitchApproach { get; } = new();

    public bool ConfigIsUpdating
    {
        get => configIsUpdating;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
        set => configIsUpdating = value;
    }

    public bool GeolocatorIsUpdating
    {
        get => geolocatorIsUpdating;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)]
        set => geolocatorIsUpdating = value;
    }

    /// <summary>
    /// Setting this value to true will skip the next config reload event when it has been saved.
    /// The setting will return to false after the first save.
    /// </summary>
    public bool SkipConfigFileReload { get; set; }

    public string CurrentWallpaperPath { get; set; }

    // ### Methods ###

    /// <summary>
    /// Refreshes the internal unmanaged theme path.
    ///
    /// Without this, ADM cannot determine whether the applied theme is correct.
    /// An UnmanagedOriginalName entry is added to each unmanaged light/dark theme file.
    /// This identifies the source theme and prevents unnecessary theme switches.
    /// Appending this extra parameter is done in ThemeHandler.ApplyTheme
    /// </summary>
    /// <param name="config">current adm config object</param>
    public void RefreshThemes(AdmConfig config)
    {
        if (config.WindowsThemeMode.Enabled)
        {
            try
            {
                UnmanagedActiveThemePath = RegistryHandler.GetActiveThemePath();

                // For unmanaged with flags we need to set the UnmanagedActiveThemePath to our internal names.
                // This is because when using apply flags, the theme is reported as custom. However, our UnmanagedOriginalName
                // persists because we have set it originally when applying the theme, so if we read that then we are aware of the origin theme.
                if (config.WindowsThemeMode.ApplyFlags != null && config.WindowsThemeMode.ApplyFlags.Count > 0)
                {
                    string customPath = Path.Combine(Helper.UserThemesFolderPath, "Custom.theme");
                    bool unmanagedCustom = UnmanagedActiveThemePath.Equals(customPath);
                    if (unmanagedCustom)
                    {
                        UnmanagedActiveThemePath = "";
                        // retrieve theme names from configuration file and then compare them to the custom path
                        (_, _, string displayNameLight) = ThemeFile.GetDisplayNameFromRaw(config.WindowsThemeMode.LightThemePath);
                        (_, _, string displayNameDark) = ThemeFile.GetDisplayNameFromRaw(config.WindowsThemeMode.DarkThemePath);
                        string sourceThemeNameCustom = ThemeFile.GetOriginalNameFromRaw(customPath);
                        if (sourceThemeNameCustom == displayNameDark)
                        {
                            UnmanagedActiveThemePath = Helper.UnmanagedDarkThemePath;
                        }
                        else if (sourceThemeNameCustom == displayNameLight)
                        {
                            UnmanagedActiveThemePath = Helper.UnmanagedLightThemePath;
                        }
                        Logger.Debug($"refresh theme state with apply flags enabled, active theme: {(UnmanagedActiveThemePath == string.Empty ? "undefined" : UnmanagedActiveThemePath)}");
                    }
                }
                // For unmanaged without ApplyFlags
                else
                {
                    bool unmanagedLight = UnmanagedActiveThemePath.Equals(Helper.UnmanagedLightThemePath);
                    bool unmanagedDark = UnmanagedActiveThemePath.Equals(Helper.UnmanagedDarkThemePath);

                    // Check if an unmanaged theme is active. If so, extract the original name from the theme path.
                    // This way, we know which origin theme is active and don't have to switch.
                    if (unmanagedLight)
                    {
                        string displayNameUnmanaged = ThemeFile.GetOriginalNameFromRaw(Helper.UnmanagedLightThemePath);
                        (_, _, string displayNameSource) = ThemeFile.GetDisplayNameFromRaw(config.WindowsThemeMode.LightThemePath);
                        if (displayNameUnmanaged != displayNameSource)
                        {
                            Logger.Debug($"detected change in unmanaged light theme, new origin: {config.WindowsThemeMode.LightThemePath}");
                            UnmanagedActiveThemePath = "";
                        }
                    }
                    if (unmanagedDark)
                    {
                        string displayNameUnmanaged = ThemeFile.GetOriginalNameFromRaw(Helper.UnmanagedDarkThemePath);
                        (_, _, string displayNameSource) = ThemeFile.GetDisplayNameFromRaw(config.WindowsThemeMode.DarkThemePath);
                        if (displayNameUnmanaged != displayNameSource)
                        {
                            Logger.Debug($"detected change in unmanaged dark theme, new origin: {config.WindowsThemeMode.DarkThemePath}");
                            UnmanagedActiveThemePath = "";
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "could not retrieve active theme path: ");
            }
        }
        else
        {
            // We're only reading here, so we can't apply the theme fix safely
            ManagedThemeFile.SyncWithActiveTheme(patch: false, keepDisplayNameAndGuid: false, logging: true);
        }
    }

    public void SetWarden(WardenModule warden)
    {
        Warden = warden;
    }

    public void SetNotifyIcon(NotifyIcon icon)
    {
        NotifyIcon ??= icon;
    }

    public void UpdateNotifyIcon(AdmConfigBuilder builder)
    {
        if (NotifyIcon == null) return;

        string themeState = "";
        if (InternalTheme != Theme.Unknown)
        {
            themeState = InternalTheme switch
            {
                Theme.Light => Strings.Resources.Light,
                _ => Strings.Resources.Dark,
            };
        }

        if (builder.Config.AutoThemeSwitchingEnabled)
        {
            if (PostponeManager.IsUserDelayed || PostponeManager.IsSkipNextSwitch || PostponeManager.IsGracePeriod)
            {
                NotifyIcon.Icon = Properties.Resources.AutoDarkModeIconPausedTray;
                NotifyIcon.Text = $"Auto Dark Mode\n{themeState} - {Strings.Resources.Paused}";
            }
            else
            {
                NotifyIcon.Icon = Properties.Resources.AutoDarkModeIconTray;
                NotifyIcon.Text = $"Auto Dark Mode\n{themeState} - {Strings.Resources.Enabled}";
            }
        }
        else
        {
            NotifyIcon.Icon = Properties.Resources.AutoDarkModeIconDisabledTray;
            NotifyIcon.Text = !string.IsNullOrEmpty(themeState)
                ? $"Auto Dark Mode\n{themeState} - {Strings.Resources.Disabled}"
                : $"Auto Dark Mode\nDisabled";
        }
    }
}

public class NightLight
{
    // ### Properties ###

    /// <summary>
    /// The theme that Windows Night Light is currently requesting to be set
    /// </summary>
    public Theme Requested { get; set; } = Theme.Unknown;
}

public class AmbientLightState
{
    // ### Properties ###

    /// <summary>
    /// The theme that the ambient light sensor is currently requesting to be set
    /// </summary>
    public Theme Requested { get; set; } = Theme.Unknown;

    private double _lastLuxReading = -1;

    /// <summary>
    /// The last lux reading from the ambient light sensor (for re-evaluation on config change)
    /// </summary>
    public double LastLuxReading
    {
        get => _lastLuxReading;
        set
        {
            _lastLuxReading = value;
            LastLuxReadingTime = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// When <see cref="LastLuxReading"/> was taken
    /// </summary>
    public DateTime LastLuxReadingTime { get; private set; }

    /// <summary>
    /// When the webcam is sampled next, null while it is not sampled
    /// </summary>
    public DateTime? NextSampleTime { get; set; }

    /// <summary>
    /// Callback to sample the webcam without waiting for <see cref="NextSampleTime"/>
    /// </summary>
    public Action CheckNowCallback { get; set; } = () => { };

    /// <summary>
    /// Callback to trigger re-evaluation of lux against current thresholds
    /// </summary>
    public Action ReEvaluateCallback { get; set; } = () => { };

    /// <summary>
    /// Callback to measure the light level anew after a pause
    /// </summary>
    public Action ResumeCallback { get; set; } = () => { };
}

public class WeatherState
{
    /// <summary>
    /// Whether the weather currently blocks so much daylight that the dark theme is requested
    /// </summary>
    public bool IsGloomy { get; set; }

    /// <summary>
    /// Whether the sun is above the horizon at the location, the weather condition only applies during the day
    /// </summary>
    public bool IsDaytime { get; set; }

    /// <summary>
    /// The last part of the clear sky daylight (0 to 1) the weather let through, null if there is no reading for today
    /// </summary>
    public double? Daylight { get; set; }
}

public class SystemIdleModuleState
{
    // ### Properties ###

    public bool SystemIsIdle { get; set; }
}

public class SwitchApproach
{
    // ### Fields ###

    private List<IAutoDarkModeModule> Dependencies { get; } = new();

    // ### Properties ###

    public bool ThemeSwitchApproaching { get; set; }

    public bool DependenciesPresent => Dependencies.Count > 0;

    // ### Methods ###

    public void AddDependency(IAutoDarkModeModule module)
    {
        if (!Dependencies.Contains(module))
        {
            Dependencies.Add(module);
        }
    }

    public void RemoveDependency(IAutoDarkModeModule module)
    {
        Dependencies.Remove(module);
    }

    public async Task TriggerDependencyModules()
    {
        foreach (var module in Dependencies)
        {
            await module.Fire();
        }
    }
}
