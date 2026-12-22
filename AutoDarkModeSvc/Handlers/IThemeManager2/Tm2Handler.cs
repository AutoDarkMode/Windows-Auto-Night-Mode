// Copyright (c) 2022 namazso <admin@namazso.eu>
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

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
using System.Runtime.InteropServices;
using System.Threading;
using AutoDarkModeLib;
using AutoDarkModeSvc.Core;
using static AutoDarkModeLib.IThemeManager2.Flags;

namespace AutoDarkModeSvc.Handlers.IThemeManager2;


public static class Tm2Handler
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    private static GlobalState state = GlobalState.Instance();

    [DllImport("ole32.dll", CallingConvention = CallingConvention.StdCall)]
    internal static extern int CoCreateInstance(
        [In, MarshalAs(UnmanagedType.LPStruct)]
        Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        [In, MarshalAs(UnmanagedType.LPStruct)]
        Guid riid,
        [MarshalAs(UnmanagedType.IUnknown)] out object ppv
    );

    private static Interfaces.IThemeManager2 InitManager()
    {
        var hr = CoCreateInstance(
                   Guid.Parse("9324da94-50ec-4a14-a770-e90ca03e7c8f"),
                   IntPtr.Zero,
                   0x17,
                   typeof(Interfaces.IThemeManager2).GUID,
                   out var obj);
        if (obj == null)
        {
            throw new ExternalException($"cannot create IThemeManager2 instance: {hr:x8}!", hr);
        }
        var manager = (Interfaces.IThemeManager2)obj;
        manager.Init(InitializationFlags.ThemeInitNoFlags);
        return manager;
    }

    /// <summary>
    /// Sets a theme via the provided theme index
    /// </summary>
    /// <param name="theme">the theme wrapper file that should be used to apply the theme, containing the index</param>
    /// <param name="manager">the theme manager com object that MUST be within the same thread as this method</param>
    /// <param name="flags">application flags to ignore certain parts of theme switching</param>
    /// <returns></returns>
    /// <exception cref="ExternalException"></exception>
    private static bool SetThemeViaIdx(Theme2Wrapper theme, Interfaces.IThemeManager2 manager, ThemeApplyFlags flags)
    {

        int res = manager.SetCurrentTheme(IntPtr.Zero, theme.Idx, 1, flags, 0);
        if (res != 0)
        {
            throw new ExternalException($"error setting theme via id, hr: {res}", res);
        }
        return true;
    }
    /// <summary>
    /// This does not work. ignores the silent flag. opens control panel when switching themes.
    /// Use at your own risk...
    /// </summary>
    /// <param name="path"></param>
    /// <param name="manager"></param>
    /// <returns></returns>
    /// <exception cref="ExternalException"></exception>
    private static bool SetThemeViaPath(string path, Interfaces.IThemeManager2 manager)
    {
        int res = manager.OpenTheme(IntPtr.Zero, path, ThemePackFlags.Silent);
        if (res != 0)
        {
            throw new ExternalException($"error setting theme via path, hr: {res}", res);
        }
        return true;
    }

    private static bool SetThemeViaAddAndSelect(string path, Interfaces.IThemeManager2 manager, ThemeApplyFlags flags)
    {
        int res = manager.AddAndSelectTheme(IntPtr.Zero, path, flags, ThemePackFlags.Silent);
        if (res != 0)
        {
            throw new ExternalException($"error setting theme via path, hr: {res}", res);
        }
        return true;
    }

    public static (bool, string) GetActiveThemeName()
    {
        bool isCustom = false;
        string displayName = null;
        Thread thread = new(() =>
        {
            Interfaces.IThemeManager2 manager = null;
            Interfaces.ITheme theme = null;
            try
            {
                manager = InitManager();
                manager.GetCurrentTheme(out int idxCurrent);
                manager.GetCustomTheme(out int idxCustom);
                if (idxCurrent == idxCustom)
                {
                    manager.UpdateCustomTheme();
                    isCustom = true;
                }
                manager.GetTheme(idxCurrent, out theme);
                displayName = theme.DisplayName;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"could not get active theme name via IThemeManager2");
            }
            finally
            {
                if (theme != null) Marshal.ReleaseComObject(theme);
                if (manager != null) Marshal.ReleaseComObject(manager);
            }
        })
        {
            Name = "COMThemeManagerThread"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            thread.Join();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "theme handler thread was interrupted");
        }
        return (isCustom, displayName);
    }

    /// <summary>
    /// Sets a theme by looking up its display name in the IThemeManager2 theme list
    /// </summary>
    /// <param name="displayName">the display name of the theme that should be applied</param>
    /// <param name="originalPath">the path of the theme file, only used for logging</param>
    /// <returns><see cref="Tm2ApplyResult.Ambiguous"/> if more than one theme carries the display name.
    /// IThemeManager2 does not expose theme file paths, so the caller must apply the theme by path in that case.</returns>
    public static Tm2ApplyResult SetTheme(string displayName, string originalPath, List<ThemeApplyFlags> flagList = null, bool suppressLogging = false)
    {
        Tm2ApplyResult result = Tm2ApplyResult.Failed;

        if (displayName == null)
        {
            return result;
        }

        ThemeApplyFlags flags = 0;
        if (flagList != null && flagList.Count > 0)
        {
            flagList.ForEach(f =>
            {
                flags |= f;
            });
        }

        Thread thread = new(() =>
        {
            Interfaces.IThemeManager2 manager = null;
            try
            {
                manager = InitManager();

                if (state.LearnedThemeNames.ContainsKey(displayName))
                {
                    Logger.Debug($"using learned theme name: {displayName}={state.LearnedThemeNames[displayName]}");
                    displayName = state.LearnedThemeNames[displayName];
                }

                List<Theme2Wrapper> themes = GetThemeList(manager);

                if (themes.Count > 0)
                {
                    // display names are not unique. User themes are listed sorted by file name, so a stray copy such as
                    // "ADMTheme (2).theme" comes before ADMTheme.theme and would be applied instead of the file we just wrote.
                    List<Theme2Wrapper> matches = themes.Where(t => t.ThemeName == displayName).ToList();
                    if (matches.Count == 1)
                    {
                        Theme2Wrapper targetTheme = matches[0];
                        // Using this enables setting themes without explicitly knowing the display name. May be useful for later
                        // success = SetThemeViaAddAndSelect(originalPath, manager, flags);
                        if (SetThemeViaIdx(targetTheme, manager, flags))
                        {
                            result = Tm2ApplyResult.Applied;
                            if (!suppressLogging) Logger.Info($"applied theme {targetTheme.ThemeName}, from origin: {originalPath} directly via IThemeManager2");
                        }
                    }
                    else if (matches.Count > 1)
                    {
                        result = Tm2ApplyResult.Ambiguous;
                        Logger.Warn($"found {matches.Count} themes named {displayName} in IThemeManager2 (indices: {string.Join(", ", matches.Select(m => m.Idx))}), " +
                            $"cannot tell which one belongs to {originalPath}");
                    }
                    else
                    {
                        result = Tm2ApplyResult.NotFound;
                    }
                }

            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"could not apply theme via IThemeManager2");
            }
            finally
            {
                if (manager != null) Marshal.ReleaseComObject(manager);
            }
        })
        {
            Name = "COMThemeManagerThread"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            thread.Join();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "theme handler thread was interrupted");
        }

        return result;

    }

    /// <summary>
    /// Applies the first theme in the IThemeManager2 theme list that carries one of the given display names.
    /// Used for High Contrast schemes: their display name is localized, and IThemeManager2 does not expose
    /// theme file paths, so a canonical scheme can only be located by matching candidate display names.
    /// </summary>
    /// <param name="displayNames">the candidate display names, in order of preference</param>
    /// <param name="originalPath">the path of the theme file, only used for logging</param>
    /// <param name="suppressLogging"></param>
    /// <returns><see cref="Tm2ApplyResult.NotFound"/> if no theme in the list carries any of the display names</returns>
    public static Tm2ApplyResult SetThemeByNames(List<string> displayNames, string originalPath, bool suppressLogging = false)
    {
        Tm2ApplyResult result = Tm2ApplyResult.Failed;

        if (displayNames == null || displayNames.Count == 0)
        {
            return result;
        }

        Thread thread = new(() =>
        {
            Interfaces.IThemeManager2 manager = null;
            try
            {
                manager = InitManager();
                List<Theme2Wrapper> themes = GetThemeList(manager);
                foreach (string displayName in displayNames)
                {
                    Theme2Wrapper targetTheme = themes.FirstOrDefault(t => t.ThemeName == displayName);
                    if (targetTheme == null)
                    {
                        continue;
                    }
                    if (SetThemeViaIdx(targetTheme, manager, 0))
                    {
                        result = Tm2ApplyResult.Applied;
                        if (!suppressLogging) Logger.Info($"applied theme {targetTheme.ThemeName}, from origin: {originalPath} directly via IThemeManager2");
                    }
                    return;
                }
                result = Tm2ApplyResult.NotFound;
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"could not apply theme via IThemeManager2");
            }
            finally
            {
                if (manager != null) Marshal.ReleaseComObject(manager);
            }
        })
        {
            Name = "COMThemeManagerThread"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            thread.Join();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "theme handler thread was interrupted");
        }

        return result;
    }

    private static List<Theme2Wrapper> GetThemeList(Interfaces.IThemeManager2 manager)
    {
        List<Theme2Wrapper> list = new();

        int count = 0;
        try
        {
            int res = manager.GetThemeCount(out count);
            if (res != 0)
            {
                throw new ExternalException($"StatusCode: {res}", res);
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex, $"exception in Source GetThemeList->GetCount: ");
            throw;
        }

        for (int i = 0; i < count; i++)
        {
            Interfaces.ITheme theme = null;
            try
            {
                manager.GetTheme(i, out theme);

                list.Add(new()
                {
                    Idx = i,
                    ThemeName = theme.DisplayName
                });
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"exception in Source GetThemeList->GetCount: ");
                throw;
            }
            finally
            {
                if (theme != null) Marshal.ReleaseComObject(theme);
            }
        }

        return list;
    }
}

public enum Tm2ApplyResult
{
    /// <summary>the theme was found once and applied</summary>
    Applied,
    /// <summary>no theme in the IThemeManager2 list carries the display name</summary>
    NotFound,
    /// <summary>several themes carry the display name, nothing was applied</summary>
    Ambiguous,
    /// <summary>the theme list was empty or an error occurred</summary>
    Failed
}

public class Theme2Wrapper
{
    public string ThemeName { get; set; }
    public int Idx { get; set; }
}

