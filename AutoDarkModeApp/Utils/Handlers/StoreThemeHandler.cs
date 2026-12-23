#region copyright
// TODO: Should we reduced copyright header? Made it more concise while keeping all important info
// Copyright (C) 2025 Auto Dark Mode
// This program is free software under GNU GPL v3.0
#endregion
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Windows.ApplicationModel.Store.Preview.InstallControl;
using Windows.Management.Deployment;

namespace AutoDarkModeApp.Utils.Handlers;

public static class StoreThemeHandler
{
    private static readonly string _tempFolder = Path.Combine(Path.GetTempPath(), "AutoDarkMode");

    private static readonly string _saveFolder = Path.Combine(AdmConfigBuilder.ConfigDir, "StoreThemes");

    // Downloads stop reporting their state when their manager is garbage collected
    private static readonly AppInstallManager _installManager = new();

    //  Install a Microsoft Store theme and get its wallpapers
    public static async Task<List<string>> GetWallpapersAsync(string storeLink)
    {
        var productId = Regex.Match(storeLink, @"\b9[a-z0-9]{11}\b", RegexOptions.IgnoreCase);
        if (!productId.Success)
            return [];

        using var httpClient = new HttpClient();
        var product = await httpClient.GetStringAsync($"https://displaycatalog.mp.microsoft.com/v7.0/products?bigIds={productId.Value}&market=US&languages=en-US");

        // Links to other apps don't have this app extension
        if (!product.Contains("AppExtension-com.microsoft.windows.deskthemepack"))
            return [];

        var packageName = Regex.Match(product, "\"PackageFullName\":\"([^\"]+)\"").Groups[1].Value;
        var packageFolder = Path.Combine(new PackageManager().GetDefaultPackageVolume().PackageStorePath, packageName);
        if (!Directory.Exists(packageFolder))
            await InstallAsync(productId.Value);

        return await UnpackWallpapersAsync(packageFolder);
    }

    //  Install a theme, but keep the current background (picture, slideshow, ...) and colors
    private static async Task InstallAsync(string productId)
    {
        // Reading the current theme makes Windows save unsaved changes to Custom.theme
        await UseThemeManagerAsync(manager => _ = manager.CurrentTheme);
        var currentTheme = GetCurrentThemePath();
        var originalTheme = currentTheme;
        if (Path.GetFileName(currentTheme) == "Custom.theme")
        {
            // Windows overwrites this file when it applies another theme
            Directory.CreateDirectory(_saveFolder);
            originalTheme = Path.Combine(_saveFolder, "Original.theme");
            File.Copy(currentTheme, originalTheme, true);
        }

        var install = (await _installManager.StartProductInstallAsync(productId, "", "", "", new AppInstallOptions()))[0];
        while (install.GetCurrentStatus().InstallState is not (AppInstallState.Completed or AppInstallState.Canceled or AppInstallState.Error))
        {
            await Task.Delay(250);
        }
        if (install.GetCurrentStatus().ErrorCode is Exception error)
            throw error;

        // Windows applies the theme shortly after it is installed
        var timeout = Stopwatch.StartNew();
        while (GetCurrentThemePath() == currentTheme && timeout.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(250);
        }
        if (GetCurrentThemePath() == currentTheme)
            return;

        // Without this pause, Windows can still turn off Spotlight after it was restored
        await Task.Delay(2000);
        await UseThemeManagerAsync(manager => manager.ApplyTheme(originalTheme));
    }

    private static string GetCurrentThemePath() =>
        (string)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes", "CurrentTheme", null)!;

    private static Task UseThemeManagerAsync(Action<IThemeManager> action)
    {
        var result = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                action((IThemeManager)new ThemeManagerClass());
                result.SetResult();
            }
            catch (Exception ex)
            {
                result.SetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    //  Copy a wallpaper to the config folder
    public static string SaveWallpaper(string wallpaperPath)
    {
        Directory.CreateDirectory(_saveFolder);

        // Many themes use the same file names, but the service compares wallpapers by file name
        var savedPath = Path.Combine(_saveFolder, Path.GetRelativePath(_tempFolder, wallpaperPath).Replace(Path.DirectorySeparatorChar, '_'));
        File.Copy(wallpaperPath, savedPath, true);
        return savedPath;
    }

    private static async Task<List<string>> UnpackWallpapersAsync(string packageFolder)
    {
        // .themepack and .deskthemepack files are cabinet archives, which Windows can unpack
        var themePackPath = Directory.EnumerateFiles(packageFolder, "*themepack", SearchOption.AllDirectories).First();
        var themeFolder = Directory.CreateDirectory(Path.Combine(_tempFolder, Path.GetFileName(packageFolder))).FullName;
        var expandPath = Path.Combine(Environment.SystemDirectory, "expand.exe");
        using var process = Process.Start(new ProcessStartInfo(expandPath, [themePackPath, "-F:*", themeFolder]) { CreateNoWindow = true });
        await process!.WaitForExitAsync();

        return Directory.EnumerateFiles(Path.Combine(themeFolder, "DesktopBackground")).ToList();
    }

    [ComImport, Guid("0646EBBE-C1B7-4045-8FD0-FFD65D3FC792"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IThemeManager
    {
        object CurrentTheme { [return: MarshalAs(UnmanagedType.IUnknown)] get; }
        void ApplyTheme([MarshalAs(UnmanagedType.BStr)] string themePath);
    }

    [ComImport, Guid("C04B329E-5823-4415-9C93-BA44688947B0")]
    private class ThemeManagerClass { }
}
