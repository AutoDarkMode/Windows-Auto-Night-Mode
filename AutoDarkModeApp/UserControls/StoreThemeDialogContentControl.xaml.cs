namespace AutoDarkModeApp.UserControls;

public sealed partial class StoreThemeDialogContentControl : UserControl
{
    public GridView InternalGridView => WallpapersGridView;

    public StoreThemeDialogContentControl()
    {
        InitializeComponent();
    }

    private async void LinkBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        LinkBox.IsEnabled = false;
        LinkBox.Description = null;
        DownloadProgressBar.Visibility = Visibility.Visible;
        WallpapersGridView.ItemsSource = null;

        try
        {
            var wallpapers = await StoreThemeHandler.GetWallpapersAsync(args.QueryText);
            WallpapersGridView.ItemsSource = wallpapers;
            if (wallpapers.Count == 0)
                LinkBox.Description = "StoreThemeNotFound".GetLocalized();
        }
        catch (Exception ex)
        {
            LinkBox.Description = ex.Message;
        }

        DownloadProgressBar.Visibility = Visibility.Collapsed;
        LinkBox.IsEnabled = true;
    }
}
