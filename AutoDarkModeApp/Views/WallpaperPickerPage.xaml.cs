using AutoDarkModeApp.Services;
using AutoDarkModeApp.UserControls;
using AutoDarkModeApp.ViewModels;
using AutoDarkModeLib.ComponentSettings.Base;
using CommunityToolkit.WinUI.Helpers;

namespace AutoDarkModeApp.Views;

public sealed partial class WallpaperPickerPage : Page
{
    private readonly IErrorService _errorService = App.GetService<IErrorService>();
    private readonly IThemeSwitchService _themeSwitchService = App.GetService<IThemeSwitchService>();
    private readonly AdmConfigBuilder _builder = AdmConfigBuilder.Instance();

    public WallpaperPickerViewModel ViewModel { get; }

    public WallpaperPickerPage()
    {
        ViewModel = App.GetService<WallpaperPickerViewModel>();
        InitializeComponent();
        Loaded += WallpaperPickerPage_Loaded;
    }

    private async void WallpaperPickerPage_Loaded(object sender, RoutedEventArgs e)
    {
        await DetectMonitorsAsync();
        LoadMonitors();
    }


    private async Task DetectMonitorsAsync()
    {
        try
        {
            string result = await MessageHandler.Client.SendMessageAndGetReplyAsync(Command.DetectMonitors);
            if (result != StatusCode.Ok)
            {
                throw new SwitchThemeException(result, "WallpaperPickerPage");
            }
            try
            {
                _builder.Load();
            }
            catch (Exception ex)
            {
                await _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "Constructor");
            }
        }
        catch (Exception ex)
        {
            await _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "Constructor");
        }
    }


    private void LoadMonitors()
    {
        // Generate a list with all installed Monitors, select the first one
        List<MonitorSettings> monitors = _builder.Config.WallpaperSwitch.Component.Monitors;
        var disconnected = new List<MonitorSettings>();
        var connected = monitors
            .Where(m =>
            {
                // Preload tostring to avoid dropdown opening lag
                m.ToString();
                // Return monitors connecte to system connected monitors
                if (m.Connected)
                {
                    return true;
                }
                disconnected.Add(m);
                return false;
            })
            .ToList();

        foreach (var monitor in disconnected)
        {
            monitor.MonitorString = $"{"Disconnected".GetLocalized()} - {monitor.MonitorString}";
        }

        monitors.Clear();
        monitors.AddRange(connected);
        monitors.AddRange(disconnected);

        MonitorsComboBox.ItemsSource = monitors;
        ViewModel.SelectMonitor = monitors.FirstOrDefault();
    }

    private async void RemoveDisconnectedMonitorsHyperlinkButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string result = await MessageHandler.Client.SendMessageAndGetReplyAsync(Command.CleanMonitors);
            if (result != StatusCode.Ok)
            {
                throw new SwitchThemeException($"Couldn't clean up monitor list, {result}", "WallpaperPickerPage");
            }
            try
            {
                _builder.Load();
                List<MonitorSettings> monitors = _builder.Config.WallpaperSwitch.Component.Monitors;
                MonitorsComboBox.ItemsSource = monitors;
                MonitorsComboBox.SelectedItem = monitors.FirstOrDefault();
            }
            catch (Exception ex)
            {
                await _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "CleanMonitors");
            }
        }
        catch (Exception ex)
        {
            await _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "CleanMonitors");
        }
    }

    private async void StoreThemeButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialogContent = new StoreThemeDialogContentControl();
            var storeThemeDialog = new ContentDialog()
            {
                FlowDirection = LanguageHelper.FlowDirection,
                XamlRoot = this.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = "StoreTheme".GetLocalized(),
                CloseButtonText = "Cancel".GetLocalized(),
                PrimaryButtonText = "Set".GetLocalized(),
                DefaultButton = ContentDialogButton.Primary,
                IsPrimaryButtonEnabled = false,
                Content = dialogContent,
            };
            dialogContent.InternalGridView.SelectionChanged += (_, _) => storeThemeDialog.IsPrimaryButtonEnabled = dialogContent.InternalGridView.SelectedItem != null;

            var result = await storeThemeDialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                ViewModel.SetWallpaper(StoreThemeHandler.SaveWallpaper((string)dialogContent.InternalGridView.SelectedItem));
            }
        }
        catch (Exception ex)
        {
            await _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "WallpaperPickerPage");
        }
    }

    private async void CheckColorButton_Click(object sender, RoutedEventArgs e)
    {
        var dialogContent = new ColorPickerDialogContentControl();
        dialogContent.InternalColorPicker.IsAlphaEnabled = false;
        dialogContent.InternalColorPicker.Color =
            ViewModel.SelectWallpaperThemeMode == ApplicationTheme.Light
                ? _builder.Config.WallpaperSwitch.Component.SolidColors.Light.ToColor()
                : _builder.Config.WallpaperSwitch.Component.SolidColors.Dark.ToColor();
        var colorPickerDialog = new ContentDialog()
        {
            FlowDirection = LanguageHelper.FlowDirection,
            XamlRoot = this.XamlRoot,
            Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
            Title = "SelectColor".GetLocalized(),
            CloseButtonText = "Cancel".GetLocalized(),
            PrimaryButtonText = "Set".GetLocalized(),
            DefaultButton = ContentDialogButton.Primary,
            Content = dialogContent,
        };
        var result = await colorPickerDialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            var color = dialogContent.InternalColorPicker.Color;
            var rgbColor = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            if (ViewModel.SelectWallpaperThemeMode == ApplicationTheme.Light)
                _builder.Config.WallpaperSwitch.Component.SolidColors.Light = rgbColor;
            else
                _builder.Config.WallpaperSwitch.Component.SolidColors.Dark = rgbColor;

            ViewModel.ColorPreviewBorderBackground = new Microsoft.UI.Xaml.Media.SolidColorBrush(dialogContent.InternalColorPicker.Color);
        }

        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            await _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "WallpaperPickerPage");
        }

        DispatcherQueue.TryEnqueue(() => _ = _themeSwitchService.RequestThemeSwitchAsync(GetType().Name, App.MainWindow.Content.XamlRoot));
    }

    private async void WindowsSpotlightHyperlinkButton_Click(object sender, RoutedEventArgs e)
    {
        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:personalization-background"));
    }
}
