using AutoDarkModeApp.Services;

namespace AutoDarkModeApp.ViewModels;

public partial class SystemAreasViewModel : ObservableRecipient
{
    private readonly AdmConfigBuilder _builder = AdmConfigBuilder.Instance();
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcherQueue;
    private readonly IErrorService _errorService;
    private readonly IThemeSwitchService _themeSwitchService;
    private bool _isInitializing;
    //private readonly bool windowsBuildAllowsTaskbarAccentDuringLightMode = (Environment.OSVersion.Version.Build >= (int)WindowsBuilds.Win11_24H2) && false;

    public enum AppSwitchMode
    {
        AdaptToSystem,
        AlwaysLight,
        AlwaysDark,
        Disabled,
    }

    public enum SystemSwitchMode
    {
        AdaptToSystem,
        AlwaysLight,
        AlwaysDark,
        Disabled,
    }

    public bool TouchKeyboardSwitchPermitted => (Environment.OSVersion.Version.Build >= (int)WindowsBuilds.Win11_22H2);

    [ObservableProperty]
    public partial AppSwitchMode AppsSwitchComponentMode { get; set; }

    [ObservableProperty]
    public partial SystemSwitchMode SystemSwitchComponentMode { get; set; }

    [ObservableProperty]
    public partial bool IsTaskbarColorSwitch { get; set; }

    [ObservableProperty]
    public partial bool IsAccentApplyTaskbarExpanded { get; set; }

    [ObservableProperty]
    public partial bool AllowTaskbarColorSwitch { get; set; }

    [ObservableProperty]
    public partial bool AllowAllTaskbarColorModes { get; set; }

    [ObservableProperty]
    public partial bool IsDWMPrevalenceSwitch { get; set; }

    [ObservableProperty]
    public partial int DWMPrevalenceMode { get; set; }

    [ObservableProperty]
    public partial int TaskbarColorMode { get; set; }

    [ObservableProperty]
    public partial bool TouchKeyboardSwitchCardVisibility { get; set; }

    [ObservableProperty]
    public partial bool IsTouchKeyboardSwitch { get; set; }

    [ObservableProperty]
    public partial bool IsColorFilterSwitch { get; set; }

    [ObservableProperty]
    public partial bool IsHighContrastSwitch { get; set; }

    [ObservableProperty]
    public partial int HighContrastLightSchemeIndex { get; set; }

    [ObservableProperty]
    public partial int HighContrastDarkSchemeIndex { get; set; }

    /// <summary>
    /// Live state of High Contrast on this machine ("on + scheme" or "off"), read from the registry.
    /// High Contrast is a Windows setting that the user controls; Auto Dark Mode only reads it and switches
    /// schemes while it is on, so the state is displayed here for reference. The page refreshes it periodically.
    /// </summary>
    [ObservableProperty]
    public partial string HighContrastStateText { get; set; } = "";

    /// <summary>
    /// Reads the High Contrast state from the registry and updates <see cref="HighContrastStateText"/>.
    /// </summary>
    public void RefreshHighContrastState()
    {
        var (enabled, scheme, _, _) = RegistryHandler.GetHighContrastState();
        HighContrastStateText = enabled
            ? string.Format("HighContrastStateOn".GetLocalized(), scheme)
            : "HighContrastStateOff".GetLocalized();
    }

    /// <summary>
    /// The display names of the High Contrast themes available on this machine, in the order of
    /// <see cref="_highContrastSchemes"/>. Used as the items of the scheme combo boxes.
    /// </summary>
    public List<string> HighContrastSchemeNames { get; private set; } = new();

    private List<HcScheme> _highContrastSchemes = new();

    public SystemAreasViewModel(IErrorService errorService, IThemeSwitchService themeSwitchService)
    {
        _errorService = errorService;
        _themeSwitchService = themeSwitchService;
        _dispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

        try
        {
            _builder.Load();
            _builder.LoadLocationData();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SystemAreasViewModel");
        }

        LoadSettings();
        RefreshHighContrastState();

        StateUpdateHandler.OnConfigUpdate += HandleConfigUpdate;
        StateUpdateHandler.StartConfigWatcher();
    }

    private void LoadSettings()
    {
        _isInitializing = true;

        if (_builder.Config.AppsSwitch.Enabled)
        {
            AppsSwitchComponentMode = _builder.Config.AppsSwitch.Component.Mode switch
            {
                Mode.Switch => AppSwitchMode.AdaptToSystem,
                Mode.LightOnly => AppSwitchMode.AlwaysLight,
                Mode.DarkOnly => AppSwitchMode.AlwaysDark,
                _ => AppSwitchMode.Disabled,
            };
        }
        else
        {
            AppsSwitchComponentMode = AppSwitchMode.Disabled;
        }

        if (_builder.Config.SystemSwitch.Enabled)
        {
            SystemSwitchComponentMode = _builder.Config.SystemSwitch.Component.Mode switch
            {
                Mode.Switch => SystemSwitchMode.AdaptToSystem,
                Mode.LightOnly => SystemSwitchMode.AlwaysLight,
                Mode.DarkOnly => SystemSwitchMode.AlwaysDark,
                _ => SystemSwitchMode.Disabled,
            };
        }
        else
        {
            SystemSwitchComponentMode = SystemSwitchMode.Disabled;
        }

        IsDWMPrevalenceSwitch = _builder.Config.SystemSwitch.Component.DWMPrevalenceSwitch;
        if (_builder.Config.SystemSwitch.Component.DWMPrevalenceEnableTheme == Theme.Light)
        {
            DWMPrevalenceMode = 0;
        }
        else
        {
            DWMPrevalenceMode = 1;
        }

        UpdateTaskbarColorModeSettings();
        IsTaskbarColorSwitch = _builder.Config.SystemSwitch.Component.TaskbarColorSwitch && AllowTaskbarColorSwitch;

        TouchKeyboardSwitchCardVisibility = TouchKeyboardSwitchPermitted;
        IsTouchKeyboardSwitch = _builder.Config.TouchKeyboardSwitch.Enabled;

        IsColorFilterSwitch = _builder.Config.ColorFilterSwitch.Enabled;

        LoadHighContrastSchemes();
        IsHighContrastSwitch = _builder.Config.HighContrastSwitch.Enabled;
        HighContrastLightSchemeIndex = SchemeIndex(_builder.Config.HighContrastSwitch.Component.LightScheme);
        HighContrastDarkSchemeIndex = SchemeIndex(_builder.Config.HighContrastSwitch.Component.DarkScheme);

        _isInitializing = false;
    }

    private void UpdateTaskbarColorModeSettings()
    {
        var isPermittedModes = _builder.Config.SystemSwitch.Component.Mode == Mode.DarkOnly;
        if (!isPermittedModes && _builder.Config.SystemSwitch.Component.TaskbarColorDuring == Theme.Light)
        {
            _builder.Config.SystemSwitch.Component.TaskbarColorDuring = Theme.Dark;
            try
            {
                _builder.Save();
            }
            catch (Exception ex)
            {
                _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SystemAreasViewModel");
            }
        }
        if (_builder.Config.SystemSwitch.Component.TaskbarColorDuring == Theme.Light)
        {
            TaskbarColorMode = 0;
        }
        else
        {
            TaskbarColorMode = 1;
        }
        AllowTaskbarColorSwitch = _builder.Config.SystemSwitch.Component.Mode != Mode.LightOnly && _builder.Config.SystemSwitch.Enabled;
        AllowAllTaskbarColorModes = isPermittedModes;
    }

    private void HandleConfigUpdate(object sender, FileSystemEventArgs e)
    {
        StateUpdateHandler.StopConfigWatcher();
        _dispatcherQueue.TryEnqueue(() =>
        {
            _builder.Load();
            LoadSettings();
        });
        StateUpdateHandler.StartConfigWatcher();
    }

    partial void OnAppsSwitchComponentModeChanged(AppSwitchMode value)
    {
        if (_isInitializing)
            return;

        if (value != AppSwitchMode.Disabled)
        {
            _builder.Config.AppsSwitch.Enabled = true;
            _builder.Config.AppsSwitch.Component.Mode = value switch
            {
                AppSwitchMode.AdaptToSystem => Mode.Switch,
                AppSwitchMode.AlwaysLight => Mode.LightOnly,
                AppSwitchMode.AlwaysDark => Mode.DarkOnly,
                _ => Mode.Switch,
            };
        }
        else
        {
            _builder.Config.AppsSwitch.Enabled = false;
        }

        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SystemAreasViewModel");
        }

        _ = _themeSwitchService.RequestThemeSwitchAsync(GetType().Name, App.MainWindow.Content.XamlRoot);
    }

    partial void OnSystemSwitchComponentModeChanged(SystemSwitchMode value)
    {
        if (_isInitializing)
            return;

        if (value != SystemSwitchMode.Disabled)
        {
            _builder.Config.SystemSwitch.Enabled = true;
            _builder.Config.SystemSwitch.Component.Mode = value switch
            {
                SystemSwitchMode.AdaptToSystem => Mode.Switch,
                SystemSwitchMode.AlwaysLight => Mode.LightOnly,
                SystemSwitchMode.AlwaysDark => Mode.DarkOnly,
                _ => Mode.Switch,
            };
        }
        else
        {
            _builder.Config.SystemSwitch.Enabled = false;
        }
        UpdateTaskbarColorModeSettings();

        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SystemAreasViewModel");
        }

        _ = _themeSwitchService.RequestThemeSwitchAsync(GetType().Name, App.MainWindow.Content.XamlRoot);
    }

    partial void OnAllowTaskbarColorSwitchChanged(bool value)
    {
        if (value == false)
        {
            IsAccentApplyTaskbarExpanded = false;
        }
    }

    partial void OnIsTaskbarColorSwitchChanged(bool value)
    {
        if (_isInitializing)
            return;

        _builder.Config.SystemSwitch.Component.TaskbarColorSwitch = value;

        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SystemAreasViewModel");
        }

        _ = _themeSwitchService.RequestThemeSwitchAsync(GetType().Name, App.MainWindow.Content.XamlRoot);
    }

    partial void OnIsDWMPrevalenceSwitchChanged(bool value)
    {
        if (_isInitializing)
            return;

        _builder.Config.SystemSwitch.Component.DWMPrevalenceSwitch = value;

        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SystemAreasViewModel");
        }

        _ = _themeSwitchService.RequestThemeSwitchAsync(GetType().Name, App.MainWindow.Content.XamlRoot);
    }

    partial void OnTaskbarColorModeChanged(int value)
    {
        if (_isInitializing | !AllowTaskbarColorSwitch)
        {
            return;
        }

        _builder.Config.SystemSwitch.Component.TaskbarColorDuring = (value == 0) ? Theme.Light : Theme.Dark;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SystemAreasViewModel");
        }
        _ = _themeSwitchService.RequestThemeSwitchAsync(GetType().Name, App.MainWindow.Content.XamlRoot);
    }

    partial void OnDWMPrevalenceModeChanged(int value)
    {
        if (_isInitializing)
        {
            return;
        }

        _builder.Config.SystemSwitch.Component.DWMPrevalenceEnableTheme = (value == 0) ? Theme.Light : Theme.Dark;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SystemAreasViewModel");
        }
        _ = _themeSwitchService.RequestThemeSwitchAsync(GetType().Name, App.MainWindow.Content.XamlRoot);
    }

    partial void OnIsTouchKeyboardSwitchChanged(bool value)
    {
        if (_isInitializing)
            return;

        _builder.Config.TouchKeyboardSwitch.Enabled = value;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SystemAreasViewModel");
        }
        _ = _themeSwitchService.RequestThemeSwitchAsync(GetType().Name, App.MainWindow.Content.XamlRoot);
    }

    partial void OnIsColorFilterSwitchChanged(bool value)
    {
        if (_isInitializing)
            return;

        _builder.Config.ColorFilterSwitch.Enabled = value;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SystemAreasViewModel");
        }
        _ = _themeSwitchService.RequestThemeSwitchAsync(GetType().Name, App.MainWindow.Content.XamlRoot);
    }

    partial void OnIsHighContrastSwitchChanged(bool value)
    {
        if (_isInitializing)
            return;

        _builder.Config.HighContrastSwitch.Enabled = value;
        SaveAndRequestSwitch();
    }

    partial void OnHighContrastLightSchemeIndexChanged(int value)
    {
        if (_isInitializing)
            return;

        if (value < 0 || value >= _highContrastSchemes.Count)
            return;

        _builder.Config.HighContrastSwitch.Component.LightScheme = _highContrastSchemes[value];
        SaveAndRequestSwitch();
    }

    partial void OnHighContrastDarkSchemeIndexChanged(int value)
    {
        if (_isInitializing)
            return;

        if (value < 0 || value >= _highContrastSchemes.Count)
            return;

        _builder.Config.HighContrastSwitch.Component.DarkScheme = _highContrastSchemes[value];
        SaveAndRequestSwitch();
    }

    /// <summary>
    /// Reads the High Contrast themes available in the IThemeManager2 theme list. Their display names follow the
    /// current UI language, so the list is built at runtime instead of using fixed strings.
    /// </summary>
    private void LoadHighContrastSchemes()
    {
        _highContrastSchemes = new();
        HighContrastSchemeNames = new();
        foreach ((HcScheme scheme, string displayName) in HighContrastHandler.GetHighContrastSchemes())
        {
            _highContrastSchemes.Add(scheme);
            HighContrastSchemeNames.Add(displayName);
        }
    }

    private int SchemeIndex(HcScheme scheme) => _highContrastSchemes.IndexOf(scheme);

    private void SaveAndRequestSwitch()
    {
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SystemAreasViewModel");
        }

        _ = _themeSwitchService.RequestThemeSwitchAsync(GetType().Name, App.MainWindow.Content.XamlRoot);
    }
}
