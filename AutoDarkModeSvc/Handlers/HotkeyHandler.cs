#region copyright
// Copyright (C) 2025 Auto Dark Mode
// This program is free software under GNU GPL v3.0
#endregion
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AutoDarkModeLib;
using AutoDarkModeLib.Configs;
using AutoDarkModeSvc.Core;

namespace AutoDarkModeSvc.Handlers;

internal static class HotkeyHandler
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    public static Service Service { get; set; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private static List<HotkeyInternal> Registered { get; } = [];

    public static void RegisterAllHotkeys(AdmConfigBuilder builder)
    {
        Logger.Debug("registering hotkeys");
        try
        {
            GlobalState state = GlobalState.Instance();

            if (builder.Config.Hotkeys.ForceDark != null) Register(builder.Config.Hotkeys.ForceDark, () =>
            {
                Logger.Info("hotkey signal received: forcing dark theme");
                state.ForcedTheme = Theme.Dark;
                ThemeHandler.EnforceNoMonitorUpdates(builder, state, Theme.Dark);
                ThemeManager.UpdateTheme(new(SwitchSource.Manual, Theme.Dark));
            });

            if (builder.Config.Hotkeys.ForceLight != null) Register(builder.Config.Hotkeys.ForceLight, () =>
            {
                Logger.Info("hotkey signal received: forcing light theme");
                state.ForcedTheme = Theme.Light;
                ThemeHandler.EnforceNoMonitorUpdates(builder, state, Theme.Light);
                ThemeManager.UpdateTheme(new(SwitchSource.Manual, Theme.Light));
            });

            if (builder.Config.Hotkeys.NoForce != null) Register(builder.Config.Hotkeys.NoForce, () =>
            {
                Logger.Info("hotkey signal received: stop forcing specific theme");
                state.ForcedTheme = Theme.Unknown;
                ThemeHandler.EnforceNoMonitorUpdates(builder, state, Theme.Light);
                ThemeManager.RequestSwitch(new(SwitchSource.Manual));
            });

            if (builder.Config.Hotkeys.ToggleTheme != null) Register(builder.Config.Hotkeys.ToggleTheme, () =>
            {
                Logger.Info("hotkey signal received: toggle theme");
                ThemeManager.SwitchThemeAutoPauseAndNotify();
            });


            if (builder.Config.Hotkeys.ToggleAutoThemeSwitch != null) Register(builder.Config.Hotkeys.ToggleAutoThemeSwitch, () =>
            {
                Logger.Info("hotkey signal received: toggle automatic theme switch");
                AdmConfig old = builder.Config;
                state.SkipConfigFileReload = true;
                builder.Config.AutoThemeSwitchingEnabled = !builder.Config.AutoThemeSwitchingEnabled;
                builder.Save();
                ToastHandler.InvokeAutoSwitchToggleToast();
            });


            if (builder.Config.Hotkeys.TogglePostpone != null) Register(builder.Config.Hotkeys.TogglePostpone, () =>
            {
                if (builder.Config.AutoThemeSwitchingEnabled)
                {
                    if (state.PostponeManager.IsSkipNextSwitch)
                    {
                        state.PostponeManager.RemoveSkipNextSwitch();
                        ToastHandler.InvokePauseAutoSwitchToast();
                        Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(o => ThemeManager.RequestSwitch(new(SwitchSource.Manual)));
                    }
                    else
                    {
                        state.PostponeManager.AddSkipNextSwitch();
                        ToastHandler.InvokePauseAutoSwitchToast();
                    }
                }
            });

        }
        catch (Exception ex)
        {
            Logger.Error(ex, "could not register hotkeys:");
        }
    }

    public static void UnregisterAllHotkeys()
    {
        Logger.Debug("removing hotkeys");
        Registered.ForEach(hk => Unregister(hk.Id));
        Registered.Clear();
    }

    public static HotkeyInternal GetRegistered(uint modifiers, uint keyCode)
    {
        return Registered.Find(hk => hk.Modifiers == modifiers && hk.KeyCode == keyCode);
    }

    private static void Register(string hotkeyString, Action action)
    {
        if (Service == null)
        {
            Logger.Error("service not instantiated while trying to register hotkey");
            return;
        }

        try
        {
            var parsed = HotkeyStringConverter.Parse(hotkeyString);
            if (parsed == null)
            {
                Logger.Error($"invalid hotkey format: {hotkeyString}");
                return;
            }

            var (modifiers, keyCode) = parsed.Value;

            HotkeyInternal mappedHotkey = new()
            {
                StringCode = hotkeyString,
                Modifiers = modifiers,
                KeyCode = keyCode,
                Action = action,
            };

            Registered.Add(mappedHotkey);

            bool registered = (bool)Service.Invoke(new Func<bool>(() => RegisterHotKey(Service.Handle, 0, modifiers, keyCode)));
            if (!registered)
            {
                Logger.Warn($"RegisterHotKey failed for hotkey {hotkeyString} (win32 error: {Marshal.GetLastWin32Error()})");
                Registered.Remove(mappedHotkey);
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex, $"Failed to register hotkey: {hotkeyString}");
        }
    }

    private static void Unregister(int id)
    {
        if (Service == null)
        {
            Logger.Error("service not instantiated while trying to unregister hotkey");
        }
        HotkeyInternal mappedHotkey = Registered.Find(hk => hk.Id == id);
        if (mappedHotkey != null)
        {
            Service.Invoke(new Action(() => UnregisterHotKey(Service.Handle, mappedHotkey.Id)));
        }
    }
}

public class HotkeyInternal
{
    public int Id { get; set; }
    public string StringCode { get; set; }
    public uint Modifiers { get; set; }
    public uint KeyCode { get; set; }
    public Action Action { get; set; }
}
