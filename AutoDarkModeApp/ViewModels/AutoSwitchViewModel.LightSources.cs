using System.Collections.ObjectModel;
using System.Globalization;
using Windows.Devices.Enumeration;
using Windows.Media.Capture.Frames;

namespace AutoDarkModeApp.ViewModels;

public partial class AutoSwitchViewModel : ObservableRecipient
{
    [ObservableProperty]
    public partial bool WebcamAvailable { get; set; }

    public ObservableCollection<WebcamOption> WebcamOptions { get; } = [];

    private bool _isLoadingWebcams;
    private DeviceWatcher? _webcamWatcher;
    private bool _isWebcamErrorShown;
    // When the preview measured the light level that is still shown
    private DateTime _previewReadingTime;

    [ObservableProperty]
    public partial string? SelectedWebcamId { get; set; }

    partial void OnSelectedWebcamIdChanged(string? value)
    {
        bool isNewUserSelection = !_isInitializing && !_isLoadingWebcams && value != null && value != _builder.Config.AmbientLight.WebcamId;
        if (!isNewUserSelection) return;

        _builder.Config.AmbientLight.WebcamId = value;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "AutoSwitchViewModel");
        }

        // Restart a running preview with the selected webcam
        if (IsWebcamPreviewEnabled)
        {
            StopWebcamPreview();
            _ = StartWebcamPreviewAsync();
        }
    }

    [ObservableProperty]
    public partial AmbientLightSource SelectedAmbientLightSource { get; set; }

    partial void OnSelectedAmbientLightSourceChanged(AmbientLightSource value)
    {
        if (_isInitializing) return;

        _builder.Config.AmbientLight.Source = value;
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "AutoSwitchViewModel");
        }
        ShowCurrentLux();
    }

    [ObservableProperty]
    public partial int WebcamInterval { get; set; }

    partial void OnWebcamIntervalChanged(int value)
    {
        if (!_isInitializing) RestartAmbientLightDebounce();
    }

    private bool _isNextCheckCountdown;
    private DateTime? _nextCheckTime;
    private bool _isNextCheckPaused;

    [ObservableProperty]
    public partial bool CanCheckNow { get; set; }

    [ObservableProperty]
    public partial string? NextCheckDescription { get; set; }

    [RelayCommand]
    private void ToggleNextCheckFormat()
    {
        _isNextCheckCountdown = !_isNextCheckCountdown;
        SetNextCheckDescription();
    }

    [RelayCommand]
    private async Task CheckNowAsync()
    {
        try
        {
            await MessageHandler.Client.SendMessageAndGetReplyAsync(Command.AmbientLightCheckNow);
            await ShowNextCheckAsync();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "AutoSwitchViewModel");
        }
    }

    private async Task ShowNextCheckAsync()
    {
        bool isWebcamSourceShown = SelectedTriggerMode == SwitchTriggerMode.AmbientLight && SelectedAmbientLightSource == AmbientLightSource.Webcam;
        if (!isWebcamSourceShown) return;
        try
        {
            var reply = ApiResponse.FromString(await MessageHandler.Client.SendMessageAndGetReplyAsync(Command.AmbientLightNextCheck));
            _nextCheckTime = reply.StatusCode == StatusCode.Ok
                ? DateTime.Parse(reply.Message, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
                : null;
            _isNextCheckPaused = reply.Details == bool.TrueString;
            CanCheckNow = _nextCheckTime != null && !_isNextCheckPaused;
            SetNextCheckDescription();
        }
        catch (Exception)
        {
            // the service is not reachable, keep showing the last value
        }
    }

    private void SetNextCheckDescription()
    {
        if (_isNextCheckPaused)
        {
            NextCheckDescription = "ChecksPaused".GetLocalized();
            return;
        }
        if (_nextCheckTime is not DateTime nextCheck)
        {
            NextCheckDescription = null;
            return;
        }
        if (!_isNextCheckCountdown)
        {
            NextCheckDescription = "NextCheckAt".GetLocalized() + ": " + nextCheck.ToLocalTime().ToString("T", CultureInfo.CurrentCulture);
            return;
        }
        TimeSpan remaining = TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling((nextCheck - DateTime.UtcNow).TotalSeconds)));
        NextCheckDescription = "NextCheckIn".GetLocalized() + ": " + remaining.ToString(@"mm\:ss", CultureInfo.CurrentCulture);
    }

    private WebcamSession? _webcamPreview;

    // Not persisted, the webcam is only kept on while the user watches the preview
    [ObservableProperty]
    public partial bool IsWebcamPreviewEnabled { get; set; }

    private async Task LoadWebcamsAsync()
    {
        string? previousWebcamId = SelectedWebcamId;
        MediaFrameSourceGroup[] webcams;
        try
        {
            webcams = await AmbientLightEstimator.FindWebcamsAsync();
        }
        catch (Exception)
        {
            // Lists no webcam if they can't be enumerated
            webcams = [];
        }
        WebcamAvailable = webcams.Length > 0;
        WebcamOptions.Clear();
        foreach (var webcam in webcams)
        {
            WebcamOptions.Add(new WebcamOption { DisplayName = webcam.DisplayName, Id = webcam.Id });
        }

        // Show the webcam the service uses, without saving the fallback to the first webcam
        var selectedWebcam = AmbientLightEstimator.SelectWebcam(webcams, _builder.Config.AmbientLight.WebcamId);
        _isLoadingWebcams = true;
        SelectedWebcamId = selectedWebcam?.Id;
        _isLoadingWebcams = false;

        // Ambient light mode would never switch with the missing light sensor
        bool canFallBackToWebcam = !AmbientLightSensorAvailable && WebcamAvailable && SelectedAmbientLightSource == AmbientLightSource.Sensor;
        if (canFallBackToWebcam)
        {
            SelectedAmbientLightSource = AmbientLightSource.Webcam;
        }

        // Move a running preview to the webcam that is used now, e.g. after the previewed one was unplugged
        bool previewWebcamChanged = IsWebcamPreviewEnabled && SelectedWebcamId != previousWebcamId;
        if (!WebcamAvailable)
        {
            IsWebcamPreviewEnabled = false;
        }
        else if (previewWebcamChanged)
        {
            StopWebcamPreview();
            _ = StartWebcamPreviewAsync();
        }
    }

    public void StartWebcamMonitoring()
    {
        _nextCheckTimer.Start();
        _ = ShowNextCheckAsync();
        try
        {
            _webcamWatcher = DeviceInformation.CreateWatcher(DeviceClass.VideoCapture);
            // Removed is only raised when Added and Updated are handled as well
            _webcamWatcher.Added += WebcamWatcher_Added;
            _webcamWatcher.Removed += WebcamWatcher_Removed;
            _webcamWatcher.Updated += WebcamWatcher_Updated;
            _webcamWatcher.Start();
        }
        catch (Exception)
        {
            // The webcam list then only updates when the page is opened again
            _webcamWatcher = null;
        }
    }

    public void StopWebcamMonitoring()
    {
        try
        {
            _webcamWatcher?.Stop();
        }
        catch (InvalidOperationException)
        {
            // The watcher already stopped or aborted
        }
        _webcamWatcher = null;
        _serviceLuxTimer.Stop();
        _nextCheckTimer.Stop();
    }

    private void WebcamWatcher_Added(DeviceWatcher sender, DeviceInformation args)
    {
        QueueWebcamsReload(sender);
    }

    private void WebcamWatcher_Removed(DeviceWatcher sender, DeviceInformationUpdate args)
    {
        QueueWebcamsReload(sender);
    }

    private void WebcamWatcher_Updated(DeviceWatcher sender, DeviceInformationUpdate args)
    {
        // property updates don't change the webcam list
    }

    private void QueueWebcamsReload(DeviceWatcher sender)
    {
        // The initial enumeration reports the webcams LoadSettings already listed
        bool isWebcamPluggedOrUnplugged = sender == _webcamWatcher && sender.Status == DeviceWatcherStatus.EnumerationCompleted;
        if (!isWebcamPluggedOrUnplugged) return;

        _dispatcherQueue.TryEnqueue(async () => await LoadWebcamsAsync());
    }

    partial void OnIsWebcamPreviewEnabledChanged(bool value)
    {
        if (value)
        {
            _isWebcamErrorShown = false;
            _serviceLuxTimer.Stop();
            _ = StartWebcamPreviewAsync();
        }
        else
        {
            StopWebcamPreview();
            StartServiceLux();
        }
    }

    // Shows the light level of the selected source, the webcam only while its preview is on
    private void ShowCurrentLux()
    {
        if (_isInitializing) return;

        _isWebcamErrorShown = false;
        _previewReadingTime = default;
        _serviceLuxTimer.Stop();
        bool isWebcamSourceShown = SelectedTriggerMode == SwitchTriggerMode.AmbientLight && SelectedAmbientLightSource == AmbientLightSource.Webcam;
        if (!isWebcamSourceShown)
        {
            IsWebcamPreviewEnabled = false;
        }
        if (SelectedTriggerMode != SwitchTriggerMode.AmbientLight) return;

        switch (SelectedAmbientLightSource)
        {
            case AmbientLightSource.Sensor:
                SetCurrentLux(_lightSensor?.GetCurrentReading()?.IlluminanceInLux, _lightSensor == null ? AmbientLightMessage.NoSensor : AmbientLightMessage.NoReading);
                break;
            case AmbientLightSource.Webcam:
                if (!IsWebcamPreviewEnabled)
                {
                    SetCurrentLux(null);
                    StartServiceLux();
                }
                break;
        }
    }

    private async Task StartWebcamPreviewAsync()
    {
        try
        {
            var group = await AmbientLightEstimator.FindWebcamAsync(_builder.Config.AmbientLight.WebcamId);
            if (group == null)
            {
                IsWebcamPreviewEnabled = false;
                return;
            }
            var webcam = await AmbientLightEstimator.OpenWebcamAsync(group);

            // The preview may have been turned off while the webcam was opening
            bool isPreviewStillWanted = IsWebcamPreviewEnabled && _webcamPreview == null;
            if (!isPreviewStillWanted)
            {
                webcam.Dispose();
                return;
            }
            _webcamPreview = webcam;
            MediaFrameReaderStartStatus status = await webcam.Reader.StartAsync();
            if (status != MediaFrameReaderStartStatus.Success)
            {
                StopWebcamPreviewWithError(AmbientLightMessage.WebcamUnavailable);
                return;
            }
            _webcamPreviewTimer.Start();
        }
        catch (UnauthorizedAccessException)
        {
            // camera access is denied in the windows privacy settings
            StopWebcamPreviewWithError(AmbientLightMessage.WebcamAccessDenied);
        }
        catch (Exception)
        {
            // e.g. another app uses the webcam exclusively
            StopWebcamPreviewWithError(AmbientLightMessage.WebcamUnavailable);
        }
    }

    // Turns the preview off and shows why in place of the light level
    private void StopWebcamPreviewWithError(AmbientLightMessage message)
    {
        // The user may have turned the preview off meanwhile
        if (!IsWebcamPreviewEnabled) return;
        IsWebcamPreviewEnabled = false;
        _isWebcamErrorShown = true;
        _serviceLuxTimer.Stop();
        SetCurrentLux(null, message);
    }

    private void StartServiceLux()
    {
        _serviceLuxTimer.Start();
        _ = ShowServiceLuxAsync();
    }

    // Shows what the service measured at its last check, unless the preview measured more recently
    private async Task ShowServiceLuxAsync()
    {
        try
        {
            var reply = ApiResponse.FromString(await MessageHandler.Client.SendMessageAndGetReplyAsync(Command.AmbientLightReading));
            bool isStillWanted = !IsWebcamPreviewEnabled && !_isWebcamErrorShown && _serviceLuxTimer.IsRunning;
            if (!isStillWanted) return;
            double? lux = null;
            if (reply.StatusCode == StatusCode.Ok && double.TryParse(reply.Message, NumberStyles.Float, CultureInfo.InvariantCulture, out double reading))
            {
                lux = reading;
            }
            bool isNewerThanPreview = _previewReadingTime == default
                || (lux != null && DateTime.Parse(reply.Details!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) > _previewReadingTime);
            if (!isNewerThanPreview) return;
            _previewReadingTime = default;
            SetCurrentLux(lux);
        }
        catch (Exception)
        {
            // the service is not reachable, keep showing the last value
        }
    }

    private void StopWebcamPreview()
    {
        _webcamPreviewTimer.Stop();
        _webcamPreview?.Dispose();
        _webcamPreview = null;
    }
}

public class WebcamOption
{
    public required string DisplayName { get; set; }
    public required string Id { get; set; }
}
