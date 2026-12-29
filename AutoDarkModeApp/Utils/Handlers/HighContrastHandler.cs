using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using AutoDarkModeLib;
using static AutoDarkModeLib.IThemeManager2.Flags;

namespace AutoDarkModeApp.Utils.Handlers;

/// <summary>
/// Applies High Contrast schemes via IThemeManager2 (SPI_SETHIGHCONTRAST is a no-op on Win11 24H2/26H2,
/// and SPI_GETHIGHCONTRAST reports off even when HC is on - registry is the only reliable source).
/// This handler never enables or disables High Contrast itself: applying an HC theme (which carries a
/// `HighContrast=` entry) implicitly turns High Contrast on, so scheme applies are a no-op while High
/// Contrast is off.
/// </summary>
internal static class HighContrastHandler
{
    [DllImport("ole32.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int CoCreateInstance(
        [In, MarshalAs(UnmanagedType.LPStruct)] Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        [In, MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.IUnknown)] out object ppv);

    /// <summary>
    /// Lists the High Contrast themes available in the IThemeManager2 theme list, as canonical scheme plus the
    /// display name the theme list reports (which follows the current UI language). Themes that do not match any
    /// built-in scheme are skipped. Used to fill the scheme selection in the UI.
    /// </summary>
    public static List<(HcScheme scheme, string displayName)> GetHighContrastSchemes()
    {
        List<(HcScheme scheme, string displayName)> schemes = new();
        var thread = new Thread(() =>
        {
            AppThemeInterfaces.IThemeManager2? manager = null;
            try
            {
                var hr = CoCreateInstance(Guid.Parse("9324da94-50ec-4a14-a770-e90ca03e7c8f"), IntPtr.Zero, 0x17,
                    typeof(AppThemeInterfaces.IThemeManager2).GUID, out var obj);
                if (obj == null)
                    return;
                manager = (AppThemeInterfaces.IThemeManager2)obj;
                manager.Init(InitializationFlags.ThemeInitNoFlags);
                manager.GetThemeCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    manager.GetTheme(i, out AppThemeInterfaces.ITheme theme);
                    string name = theme.DisplayName;
                    Marshal.ReleaseComObject(theme);
                    foreach (HcScheme scheme in HighContrastHelper.AllSchemes)
                    {
                        bool match = false;
                        foreach (string candidate in HighContrastHelper.GetDisplayNames(scheme))
                        {
                            if (name.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                            {
                                match = true;
                                break;
                            }
                        }
                        if (match)
                        {
                            schemes.Add((scheme, name));
                            break;
                        }
                    }
                }
            }
            catch
            {
                // the theme list is not available; the UI shows an empty scheme list
            }
            finally
            {
                if (manager != null) Marshal.ReleaseComObject(manager);
            }
        })
        {
            Name = "HighContrastSchemeListThread"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return schemes;
    }

    /// <summary>
    /// Applies one specific High Contrast scheme, keeping High Contrast on. Only active while High Contrast
    /// is enabled: applying an HC theme is what enables High Contrast, so this is a no-op when HC is off,
    /// and it never switches High Contrast itself. Verified in the registry after the apply - themeui writes
    /// the High Contrast values synchronously during the apply - so the return value means "the target
    /// scheme is active and High Contrast is still on", not just "the COM call returned 0".
    /// Returns true if the target scheme is active afterwards.
    /// </summary>
    public static bool ApplyScheme(HcScheme target)
    {
        var (enabled, _, _, _) = RegistryHandler.GetHighContrastState();
        if (!enabled)
            return false;

        bool ok = false;
        var thread = new Thread(() =>
        {
            AppThemeInterfaces.IThemeManager2? manager = null;
            try
            {
                var hr = CoCreateInstance(Guid.Parse("9324da94-50ec-4a14-a770-e90ca03e7c8f"), IntPtr.Zero, 0x17,
                    typeof(AppThemeInterfaces.IThemeManager2).GUID, out var obj);
                if (obj == null)
                    return;
                manager = (AppThemeInterfaces.IThemeManager2)obj;
                manager.Init(InitializationFlags.ThemeInitNoFlags);
                manager.GetCurrentTheme(out int current);

                int targetIdx = FindTheme(manager, target);
                if (targetIdx < 0 || targetIdx == current)
                    return;

                ok = manager.SetCurrentTheme(IntPtr.Zero, targetIdx, 1, (ThemeApplyFlags)0, (ThemePackFlags)0) == 0;
            }
            catch
            {
                // apply failed; the caller verifies the registry
            }
            finally
            {
                if (manager != null) Marshal.ReleaseComObject(manager);
            }
        })
        {
            Name = "HighContrastSchemeApplyThread"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (!ok)
            return false;
        var (on, _, _, _) = RegistryHandler.GetHighContrastState();
        return on && CurrentScheme() == target;
    }

    /// <summary>
    /// The canonical scheme currently in use. The theme file path of the last applied High Contrast theme is
    /// language-independent and survives High Contrast being turned off, so it is read first; the localized
    /// scheme name is the fallback.
    /// </summary>
    public static HcScheme? CurrentScheme()
    {
        HcScheme? scheme = HighContrastHelper.FromThemeFilePath(RegistryHandler.GetLastHighContrastThemePath());
        if (scheme is not null)
            return scheme;
        var (_, schemeName, _, _) = RegistryHandler.GetHighContrastState();
        return HighContrastHelper.FromSchemeName(schemeName);
    }

    private static int FindTheme(AppThemeInterfaces.IThemeManager2 manager, HcScheme scheme)
    {
        return FindThemeByNames(manager, HighContrastHelper.GetDisplayNames(scheme));
    }

    private static int FindThemeByNames(AppThemeInterfaces.IThemeManager2 manager, IEnumerable<string> names)
    {
        manager.GetThemeCount(out int count);
        for (int i = 0; i < count; i++)
        {
            manager.GetTheme(i, out AppThemeInterfaces.ITheme theme);
            string name = theme.DisplayName;
            Marshal.ReleaseComObject(theme);
            foreach (string candidate in names)
            {
                if (name.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }
        return -1;
    }
}
