using AutoDarkModeApp.ViewModels;

namespace AutoDarkModeApp.Views;

public sealed partial class SystemAreasPage : Page
{
    public SystemAreasViewModel ViewModel { get; }

    // Poll the High Contrast registry state every 2 s so changes made outside Auto Dark Mode
    // (Settings, Alt+Shift+Ctrl) show up live on the settings page.
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _hcStateTimer;

    public SystemAreasPage()
    {
        ViewModel = App.GetService<SystemAreasViewModel>();
        InitializeComponent();
        _hcStateTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _hcStateTimer.Interval = TimeSpan.FromSeconds(2);
        Loaded += (s, e) =>
        {
            _hcStateTimer.Tick += (s, e) => ViewModel.RefreshHighContrastState();
            _hcStateTimer.Start();
        };
        Unloaded += (s, e) => _hcStateTimer.Stop();
    }

    private async void DarkReaderWebBrowserHyperlinkButton_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/AutoDarkMode/Windows-Auto-Night-Mode/wiki/Dark-Mode-for-Webbrowser"));
    }

    private async void WindowsColorsSettingHyperlinkButton_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:colors"));
    }
}
