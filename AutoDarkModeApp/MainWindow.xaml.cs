using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using Windows.UI.WindowManagement;

namespace AutoDarkModeApp;

public sealed partial class MainWindow : Window
{
    private readonly INavigationService _navigationService;
    private InputNonClientPointerSource? _nonClientPointerSource;
    private XamlRoot? _titleBarXamlRoot;
    private bool _regionUpdateQueued;
    private bool _windowClosed;
    private string? _regionWorkaroundError;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_LAYOUTRTL = 0x00400000;

    public MainWindow(INavigationService navigationService)
    {
        _navigationService = navigationService;
        InitializeComponent();

        if (Content is FrameworkElement rootElement)
        {
            rootElement.FlowDirection = LanguageHelper.FlowDirection;
        }

        Title = Debugger.IsAttached ? "Auto Dark Mode Debug" : "Auto Dark Mode";

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        TitleBar.Subtitle = Debugger.IsAttached ? "Debug" : "";

        // Listen for theme changes on the title bar and clean up when window closes
        TitleBar.ActualThemeChanged += ApplySystemThemeToCaptionButtons;
        Closed += (s, e) => TitleBar.ActualThemeChanged -= ApplySystemThemeToCaptionButtons;

        // Initial apply
        ApplySystemThemeToCaptionButtons(TitleBar, new object());

        // Set app icons only if present to avoid throwing on missing files
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AutoDarkModeIcon.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
            AppWindow.SetTaskbarIcon(iconPath);
            AppWindow.SetTitleBarIcon(iconPath);
        }

        IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        if (LanguageHelper.IsRightToLeft)
        {
            // Mirror the native window so the caption buttons (minimize, maximize, close) move to the left.
            var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle | WS_EX_LAYOUTRTL));
        }

        if ((GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_LAYOUTRTL) != 0)
        {
            InitializeMirroredTitleBarRegions();
        }

        // Set the missing property until https://github.com/microsoft/microsoft-ui-xaml/issues/12671 is fixed.
        TitleBar.Loaded += (_, _) => MirrorTitleBarBackIcon();

        uint dpi = GetDpiForWindow(hwnd);
        double scaleFactor = dpi / 96.0;

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(860 * scaleFactor);
            presenter.PreferredMinimumHeight = (int)(600 * scaleFactor);
        }

        _navigationService.Frame = NavigationFrame;
        _navigationService.InitializeNavigationView(NavigationViewControl);
        _navigationService.InitializeBreadcrumbBar(BreadcrumBarControl);
    }

    // Remove this workaround when the Windows App SDK includes
    // https://github.com/microsoft/microsoft-ui-xaml/pull/13830.
    private void InitializeMirroredTitleBarRegions()
    {
        _nonClientPointerSource = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        _nonClientPointerSource.RegionsChanged += NonClientRegionsChanged;
        TitleBar.Loaded += MirroredTitleBarLoaded;
        TitleBar.LayoutUpdated += MirroredTitleBarLayoutUpdated;
        Closed += MirroredTitleBarClosed;
    }

    private void MirroredTitleBarLoaded(object sender, RoutedEventArgs args)
    {
        if (_titleBarXamlRoot != TitleBar.XamlRoot)
        {
            if (_titleBarXamlRoot is not null)
            {
                _titleBarXamlRoot.Changed -= TitleBarXamlRootChanged;
            }

            _titleBarXamlRoot = TitleBar.XamlRoot;
            _titleBarXamlRoot.Changed += TitleBarXamlRootChanged;
        }

        QueueMirroredTitleBarRegionUpdate();
    }

    private void MirroredTitleBarLayoutUpdated(object? sender, object args) =>
        QueueMirroredTitleBarRegionUpdate();

    private void TitleBarXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) =>
        QueueMirroredTitleBarRegionUpdate();

    private void NonClientRegionsChanged(InputNonClientPointerSource sender, NonClientRegionsChangedEventArgs args) =>
        QueueMirroredTitleBarRegionUpdate();

    private void MirroredTitleBarClosed(object sender, WindowEventArgs args)
    {
        _windowClosed = true;
        TitleBar.Loaded -= MirroredTitleBarLoaded;
        TitleBar.LayoutUpdated -= MirroredTitleBarLayoutUpdated;
        if (_titleBarXamlRoot is not null)
        {
            _titleBarXamlRoot.Changed -= TitleBarXamlRootChanged;
        }
        if (_nonClientPointerSource is not null)
        {
            _nonClientPointerSource.RegionsChanged -= NonClientRegionsChanged;
        }
    }

    private void QueueMirroredTitleBarRegionUpdate()
    {
        if (_windowClosed || _regionUpdateQueued)
        {
            return;
        }

        _regionUpdateQueued = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            _regionUpdateQueued = false;
            if (!_windowClosed)
            {
                UpdateMirroredTitleBarRegions();
            }
        }))
        {
            _regionUpdateQueued = false;
            Debug.WriteLine("Could not schedule the mirrored title bar region update.");
        }
    }

    private void UpdateMirroredTitleBarRegions()
    {
        var root = TitleBar.XamlRoot;
        if (root is null || root.Size.Width <= 0 || _nonClientPointerSource is null)
        {
            return;
        }

        // This app has no custom TitleBar headers or content. Do not overwrite
        // their regions if they are added without updating this workaround.
        if (TitleBar.LeftHeader is not null || TitleBar.RightHeader is not null || TitleBar.Content is not null)
        {
            ReportRegionWorkaroundError("The mirrored title bar workaround does not support headers or content.");
            return;
        }

        var passthrough = new List<RectInt32>();
        if (TitleBar.IsBackButtonVisible && TitleBar.IsBackButtonEnabled &&
            !TryAddTitleBarRegion("PART_BackButton", passthrough, root))
        {
            return;
        }
        if (TitleBar.IsPaneToggleButtonVisible &&
            !TryAddTitleBarRegion("PART_PaneToggleButton", passthrough, root))
        {
            return;
        }

        var icon = new List<RectInt32>();
        if (TitleBar.IconSource is not null && !TryAddTitleBarRegion("PART_Icon", icon, root))
        {
            return;
        }

        _regionWorkaroundError = null;
        SetTitleBarRegions(NonClientRegionKind.Passthrough, passthrough);
        SetTitleBarRegions(NonClientRegionKind.Icon, icon);
    }

    private bool TryAddTitleBarRegion(string name, List<RectInt32> regions, XamlRoot root)
    {
        var element = FindDescendant<FrameworkElement>(TitleBar, element => element.Name == name);
        if (element is null)
        {
            ReportRegionWorkaroundError($"Could not find title bar template part {name} for the RTL workaround.");
            return false;
        }
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            return false;
        }

        var bounds = element.TransformToVisual(null).TransformBounds(
            new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
        var scale = root.RasterizationScale;
        var rect = new RectInt32(
            (int)(bounds.X * scale),
            (int)(bounds.Y * scale),
            (int)(bounds.Width * scale),
            (int)(bounds.Height * scale));
        var windowWidth = (int)Math.Round(root.Size.Width * scale, MidpointRounding.AwayFromZero);
        rect.X = windowWidth - rect.X - rect.Width;
        regions.Add(rect);
        return true;
    }

    private void SetTitleBarRegions(NonClientRegionKind kind, List<RectInt32> regions)
    {
        var desired = regions.ToArray();
        var current = _nonClientPointerSource!.GetRegionRects(kind);
        if (!current.SequenceEqual(desired))
        {
            _nonClientPointerSource.SetRegionRects(kind, desired);
        }
    }

    private void ReportRegionWorkaroundError(string message)
    {
        if (_regionWorkaroundError != message)
        {
            _regionWorkaroundError = message;
            Debug.WriteLine(message);
        }
    }

    private void MirrorTitleBarBackIcon()
    {
        var backButton = FindDescendant<Button>(TitleBar, b => b.Name.Contains("Back", StringComparison.OrdinalIgnoreCase));
        var icon = backButton is null ? null : FindDescendant<AnimatedIcon>(backButton, _ => true);
        if (icon is null)
        {
            Debug.WriteLine("Could not find the title bar back button icon for the RTL workaround.");
            return;
        }

        icon.MirroredWhenRightToLeft = true;
    }

    private static T? FindDescendant<T>(DependencyObject parent, Func<T, bool> predicate) where T : FrameworkElement
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match && predicate(match))
            {
                return match;
            }

            var result = FindDescendant(child, predicate);
            if (result is not null)
            {
                return result;
            }
        }

        return null;
    }

    private void NavViewTitleBar_BackRequested(Microsoft.UI.Xaml.Controls.TitleBar sender, object args)
    {
        if (NavigationFrame.CanGoBack)
        {
            NavigationFrame.GoBack();
        }
    }

    private void NavViewTitleBar_PaneToggleRequested(Microsoft.UI.Xaml.Controls.TitleBar sender, object args)
    {
        NavigationViewControl.IsPaneOpen = !NavigationViewControl.IsPaneOpen;
    }

    private void ApplySystemThemeToCaptionButtons(FrameworkElement sender, object args)
    {
        // Align title bar and caption button colors with WinUI / Windows 11 semantics
        // Follow issue https://github.com/microsoft/microsoft-ui-xaml/issues/9722
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = ThemeColorHelper.GetThemeColor("SystemControlPageTextBaseHighBrush");
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveForegroundColor = ThemeColorHelper.GetThemeColor("SystemControlForegroundChromeDisabledLowBrush");
        AppWindow.TitleBar.ButtonHoverBackgroundColor = ThemeColorHelper.GetThemeColor("SystemControlBackgroundListLowBrush");
        AppWindow.TitleBar.ButtonHoverForegroundColor = ThemeColorHelper.GetThemeColor("SystemControlForegroundBaseHighBrush");
        AppWindow.TitleBar.ButtonPressedBackgroundColor = ThemeColorHelper.GetThemeColor("SystemControlBackgroundListMediumBrush");
        AppWindow.TitleBar.ButtonPressedForegroundColor = ThemeColorHelper.GetThemeColor("SystemControlForegroundBaseHighBrush");
    }
}
