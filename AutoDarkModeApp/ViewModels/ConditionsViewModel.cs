using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.System.Power;

namespace AutoDarkModeApp.ViewModels;

public partial class ConditionsViewModel : ObservableRecipient
{
    private readonly AdmConfigBuilder _builder = AdmConfigBuilder.Instance();
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly IErrorService _errorService;
    private readonly IGeolocatorService _geolocatorService;
    private readonly DispatcherQueueTimer _debounceTimer;
    private bool _isInitializing;
    private int _weatherRefreshVersion;

    [ObservableProperty]
    public partial bool GPUMonitoringEnabled { get; set; }

    [ObservableProperty]
    public partial int GPUMonitoringThreshold { get; set; }

    [ObservableProperty]
    public partial int GPUMonitoringSamples { get; set; }

    [ObservableProperty]
    public partial bool ProcessBlockEnabled { get; set; }

    [ObservableProperty]
    public partial List<string>? ProcessListItemSource { get; set; }

    [ObservableProperty]
    public partial ObservableCollection<string>? ProcessBlockListItemSource { get; set; }

    [ObservableProperty]
    public partial bool IdleCheckerEnabled { get; set; }

    [ObservableProperty]
    public partial int IdleCheckerThreshold { get; set; }

    [ObservableProperty]
    public partial bool AutoSwitchNotifyEnabled { get; set; }

    [ObservableProperty]
    public partial int AutoSwitchNotifyGracePeriodMinutes { get; set; }

    /// <summary>
    /// False while the ambient light governor is active, as it switches without announcing a switch window
    /// </summary>
    [ObservableProperty]
    public partial bool AutoSwitchNotifyAvailable { get; set; }

    [ObservableProperty]
    public partial bool IsAutoSwitchNotifyUnavailableInfoBarOpen { get; set; }

    /// <summary>
    /// The grace period only applies to a notification that can actually be shown
    /// </summary>
    [ObservableProperty]
    public partial bool AutoSwitchNotifyGracePeriodAvailable { get; set; }

    [ObservableProperty]
    public partial bool BatterySettingsCardVisibility { get; set; }

    [ObservableProperty]
    public partial bool BatteryDarkModeEnabled { get; set; }

    [ObservableProperty]
    public partial bool EnergySaverDarkModeEnabled { get; set; }

    [ObservableProperty]
    public partial bool WeatherEnabled { get; set; }

    [ObservableProperty]
    public partial WeatherProvider SelectedWeatherProvider { get; set; }

    [ObservableProperty]
    public partial int WeatherInterval { get; set; }

    public int MinimumWeatherInterval => WeatherEstimator.MinimumIntervalMin;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WeatherDarkThresholdDescription))]
    public partial double WeatherDarkThreshold { get; set; }

    public string WeatherDarkThresholdDescription => string.Format("WeatherDarkThreshold_Description".GetLocalized(), (int)WeatherDarkThreshold + WeatherEstimator.ThresholdHysteresisPercent);

    [ObservableProperty]
    public partial string? WeatherDaylightDescription { get; set; }

    /// <summary>
    /// A location based switching mode owns the location settings, the weather condition then uses its location
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WeatherLocationSettingsVisible), nameof(WeatherCoordinatesVisible))]
    public partial bool WeatherUsesAutoSwitchLocation { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WeatherCoordinatesVisible))]
    public partial bool WeatherUseLocationService { get; set; }

    public bool WeatherLocationSettingsVisible => !WeatherUsesAutoSwitchLocation;

    public bool WeatherCoordinatesVisible => !WeatherUsesAutoSwitchLocation && !WeatherUseLocationService;

    [ObservableProperty]
    public partial string? WeatherLatValue { get; set; }

    [ObservableProperty]
    public partial string? WeatherLonValue { get; set; }

    [ObservableProperty]
    public partial bool IsWeatherNoLocationAccessInfoBarOpen { get; set; }

    public ConditionsViewModel(IErrorService errorService, IGeolocatorService geolocatorService)
    {
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _errorService = errorService;
        _geolocatorService = geolocatorService;

        try
        {
            _builder.Load();
            _builder.LoadLocationData();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SwitchModesViewModel");
        }

        LoadSettings();

        _debounceTimer = _dispatcherQueue.CreateTimer();
        _debounceTimer.Interval = TimeSpan.FromMilliseconds(500);
        _debounceTimer.Tick += (s, e) =>
        {
            try
            {
                _builder.Save();
            }
            catch (Exception ex)
            {
                _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SwitchModesViewModel");
            }
            _debounceTimer.Stop();
        };

        StateUpdateHandler.AddDebounceEventOnConfigUpdate(() => HandleConfigUpdate());
        StateUpdateHandler.StartConfigWatcher();

        // The service writes the location after the location settings changed, which moves the weather to check
        StateUpdateHandler.AddDebounceEventOnLocationDataUpdate(HandleLocationDataUpdate);
        StateUpdateHandler.StartLocationDataWatcher();
    }

    private void LoadSettings()
    {
        _isInitializing = true;

        GPUMonitoringEnabled = _builder.Config.GPUMonitoring.Enabled;
        GPUMonitoringThreshold = _builder.Config.GPUMonitoring.Threshold;
        GPUMonitoringSamples = _builder.Config.GPUMonitoring.Samples - 1;
        ProcessBlockEnabled = _builder.Config.ProcessBlockList.Enabled;
        ProcessBlockListItemSource ??= new ObservableCollection<string>(_builder.Config.ProcessBlockList.ProcessNames);
        IdleCheckerEnabled = _builder.Config.IdleChecker.Enabled;
        IdleCheckerThreshold = _builder.Config.IdleChecker.Threshold;
        AutoSwitchNotifyEnabled = _builder.Config.AutoSwitchNotify.Enabled;
        AutoSwitchNotifyGracePeriodMinutes = _builder.Config.AutoSwitchNotify.GracePeriodMinutes;
        AutoSwitchNotifyAvailable = _builder.Config.Governor != Governor.AmbientLight;
        IsAutoSwitchNotifyUnavailableInfoBarOpen = !AutoSwitchNotifyAvailable;
        AutoSwitchNotifyGracePeriodAvailable = AutoSwitchNotifyAvailable && AutoSwitchNotifyEnabled;
        BatterySettingsCardVisibility = PowerManager.BatteryStatus != BatteryStatus.NotPresent;
        BatteryDarkModeEnabled = _builder.Config.Events.DarkThemeOnBattery;
        EnergySaverDarkModeEnabled = _builder.Config.Events.DarkThemeOnEnergySaver;
        WeatherEnabled = _builder.Config.Weather.Enabled;
        SelectedWeatherProvider = _builder.Config.Weather.Provider;
        WeatherInterval = _builder.Config.Weather.IntervalMin;
        WeatherDarkThreshold = _builder.Config.Weather.DarkThreshold;
        WeatherUsesAutoSwitchLocation = _builder.Config.Location.Enabled;
        WeatherUseLocationService = _builder.Config.Location.UseGeolocatorService;
        WeatherLatValue = CoordinateInputHelper.Format(_builder.Config.Location.CustomLat);
        WeatherLonValue = CoordinateInputHelper.Format(_builder.Config.Location.CustomLon);

        _isInitializing = false;

        RefreshWeather();
    }

    private void RequestDebouncedSave()
    {
        if (_debounceTimer != null)
        {
            _debounceTimer.Stop();
            _debounceTimer.Start();
        }
    }

    private void HandleConfigUpdate()
    {
        StateUpdateHandler.StopConfigWatcher();
        _dispatcherQueue.TryEnqueue(() =>
        {
            _builder.Load();
            LoadSettings();
        });
        StateUpdateHandler.StartConfigWatcher();
    }

    partial void OnGPUMonitoringEnabledChanged(bool value)
    {
        if (_isInitializing)
            return;

        _builder.Config.GPUMonitoring.Enabled = value;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SwitchModesViewModel");
        }
    }

    partial void OnGPUMonitoringThresholdChanged(int value)
    {
        if (_isInitializing)
            return;

        _builder.Config.GPUMonitoring.Threshold = value;
        RequestDebouncedSave();
    }

    partial void OnGPUMonitoringSamplesChanged(int value)
    {
        if (_isInitializing)
            return;

        _builder.Config.GPUMonitoring.Samples = value + 1;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SwitchModesViewModel");
        }
    }

    partial void OnProcessBlockEnabledChanged(bool value)
    {
        if (_isInitializing)
            return;

        _builder.Config.ProcessBlockList.Enabled = value;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SwitchModesViewModel");
        }
    }

    partial void OnIdleCheckerEnabledChanged(bool value)
    {
        if (_isInitializing)
            return;

        _builder.Config.IdleChecker.Enabled = value;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SwitchModesViewModel");
        }
    }

    partial void OnIdleCheckerThresholdChanged(int value)
    {
        if (_isInitializing)
            return;

        _builder.Config.IdleChecker.Threshold = value;
        RequestDebouncedSave();
    }

    partial void OnAutoSwitchNotifyEnabledChanged(bool value)
    {
        if (_isInitializing)
            return;

        AutoSwitchNotifyGracePeriodAvailable = AutoSwitchNotifyAvailable && value;
        _builder.Config.AutoSwitchNotify.Enabled = value;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SwitchModesViewModel");
        }
    }

    partial void OnAutoSwitchNotifyGracePeriodMinutesChanged(int value)
    {
        if (_isInitializing)
            return;

        _builder.Config.AutoSwitchNotify.GracePeriodMinutes = value;
        RequestDebouncedSave();
    }

    partial void OnBatteryDarkModeEnabledChanged(bool value)
    {
        if (_isInitializing)
            return;

        _builder.Config.Events.DarkThemeOnBattery = value;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SwitchModesViewModel");
        }
    }

    partial void OnEnergySaverDarkModeEnabledChanged(bool value)
    {
        if (_isInitializing)
            return;

        _builder.Config.Events.DarkThemeOnEnergySaver = value;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SwitchModesViewModel");
        }
    }

    partial void OnWeatherEnabledChanged(bool value)
    {
        if (_isInitializing)
            return;

        _builder.Config.Weather.Enabled = value;
        SaveWeatherSettings();
    }

    partial void OnSelectedWeatherProviderChanged(WeatherProvider value)
    {
        if (_isInitializing)
            return;

        _builder.Config.Weather.Provider = value;
        SaveWeatherSettings();
    }

    partial void OnWeatherIntervalChanged(int value)
    {
        if (_isInitializing)
            return;

        _builder.Config.Weather.IntervalMin = value;
        RequestDebouncedSave();
    }

    partial void OnWeatherDarkThresholdChanged(double value)
    {
        if (_isInitializing)
            return;

        _builder.Config.Weather.DarkThreshold = (int)value;
        RequestDebouncedSave();
    }

    partial void OnWeatherUseLocationServiceChanged(bool value)
    {
        if (_isInitializing)
            return;

        _builder.Config.Location.UseGeolocatorService = value;
        SaveWeatherSettings();
    }

    [RelayCommand]
    private void SaveWeatherCoordinates()
    {
        _builder.Config.Location.CustomLat = CoordinateInputHelper.Parse(WeatherLatValue, CoordinateInputHelper.MaxLatitude, out string latText);
        _builder.Config.Location.CustomLon = CoordinateInputHelper.Parse(WeatherLonValue, CoordinateInputHelper.MaxLongitude, out string lonText);
        WeatherLatValue = latText;
        WeatherLonValue = lonText;
        SaveWeatherSettings();
    }

    private void SaveWeatherSettings()
    {
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SwitchModesViewModel");
        }
        RefreshWeather();
    }

    private void HandleLocationDataUpdate()
    {
        StateUpdateHandler.StopLocationDataWatcher();
        _dispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                _builder.LoadLocationData();
            }
            catch
            {
                // keep the previous location if the file is being written
            }
            RefreshWeather();
        });
        StateUpdateHandler.StartLocationDataWatcher();
    }

    public void StartLocationStatusMonitoring()
    {
        _geolocatorService.LocationStatusChanged += GeolocatorService_LocationStatusChanged;
        RefreshWeather();
    }

    public void StopLocationStatusMonitoring()
    {
        _geolocatorService.LocationStatusChanged -= GeolocatorService_LocationStatusChanged;
        // invalidate refreshes still waiting on the weather service or the pipe
        Interlocked.Increment(ref _weatherRefreshVersion);
    }

    private void GeolocatorService_LocationStatusChanged(object? sender, EventArgs e)
    {
        _dispatcherQueue.TryEnqueue(RefreshWeather);
    }

    /// <summary>
    /// Shows the current daylight and whether location access is missing. Every call supersedes the previous one,
    /// so a slow reply to an older request can't overwrite a newer one.
    /// </summary>
    private void RefreshWeather()
    {
        int version = Interlocked.Increment(ref _weatherRefreshVersion);
        _ = ShowWeatherDaylightAsync(version);
        _ = UpdateWeatherLocationAccessInfoBarAsync(version);
    }

    private bool IsWeatherRefreshCurrent(int version) => version == Volatile.Read(ref _weatherRefreshVersion);

    private async Task ShowWeatherDaylightAsync(int version)
    {
        // The weather service is only contacted while the condition is on
        if (!WeatherEnabled)
        {
            WeatherDaylightDescription = "WeatherDaylight_Off".GetLocalized();
            return;
        }

        // The service stores the location on its first update
        if (_builder.LocationData.LastUpdate == default)
        {
            WeatherDaylightDescription = "WeatherDaylight_NoLocation".GetLocalized();
            return;
        }

        string description;
        try
        {
            double? daylight = await WeatherEstimator.FetchDaylightAsync(_builder.LocationData.Lat, _builder.LocationData.Lon, SelectedWeatherProvider);
            description = daylight is double value
                ? string.Format("WeatherDaylight_Value".GetLocalized(), Math.Round(value * 100))
                : "WeatherDaylight_SunTooLow".GetLocalized();
        }
        catch (Exception)
        {
            // e.g. no internet connection
            description = "WeatherDaylight_Unavailable".GetLocalized();
        }
        if (IsWeatherRefreshCurrent(version)) WeatherDaylightDescription = description;
    }

    private async Task UpdateWeatherLocationAccessInfoBarAsync(int version)
    {
        // The auto switch page reports missing access for the location based modes
        bool usesOwnLocationService = WeatherEnabled && !WeatherUsesAutoSwitchLocation && WeatherUseLocationService;
        if (!usesOwnLocationService)
        {
            IsWeatherNoLocationAccessInfoBarOpen = false;
            return;
        }

        try
        {
            var access = ApiResponse.FromString(await MessageHandler.Client.SendMessageAndGetReplyAsync(Command.LocationAccess));
            if (IsWeatherRefreshCurrent(version)) IsWeatherNoLocationAccessInfoBarOpen = access.StatusCode == StatusCode.NoLocAccess;
        }
        catch (Exception)
        {
            // the service is not running, the info bar keeps its state
        }
    }
}
