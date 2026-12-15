using System.Collections.ObjectModel;
using System.Diagnostics;
using AutoDarkModeApp.ViewModels;

namespace AutoDarkModeApp.Views;

public sealed partial class ConditionsPage : Page
{
    private readonly IErrorService _errorService = App.GetService<IErrorService>();
    private readonly AdmConfigBuilder _builder = AdmConfigBuilder.Instance();

    public ConditionsViewModel ViewModel { get; }

    public ConditionsPage()
    {
        ViewModel = App.GetService<ConditionsViewModel>();
        InitializeComponent();
        Loaded += ConditionsPage_Loaded;
        Unloaded += ConditionsPage_Unloaded;

        _ = BuildProcessListAsync();
    }

    private void ConditionsPage_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.StartLocationStatusMonitoring();
    }

    private void ConditionsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.StopLocationStatusMonitoring();
    }

    private void CoordinatesTextBox_BeforeTextChanging(TextBox sender, TextBoxBeforeTextChangingEventArgs args)
    {
        args.Cancel = !CoordinateInputHelper.IsAllowedInput(args.NewText);
    }

    private async Task BuildProcessListAsync()
    {
        if (ViewModel.ProcessListItemSource == null)
            ViewModel.ProcessListItemSource = [];

        ViewModel.ProcessListItemSource.Clear();

        ViewModel.ProcessBlockListItemSource ??= new ObservableCollection<string>(_builder.Config.ProcessBlockList.ProcessNames);

        var processes = await Task.Run(() => Process.GetProcesses());

        var filteredProcesses = await Task.Run(() =>
        {
            var blockList = new HashSet<string>(_builder.Config.ProcessBlockList.ProcessNames);
            var uniqueProcesses = new SortedSet<string>();

            foreach (var process in processes)
            {
                if (process.MainWindowHandle == IntPtr.Zero || blockList.Contains(process.ProcessName))
                    continue;

                uniqueProcesses.Add(process.ProcessName);
            }

            return uniqueProcesses.ToList();
        });

        foreach (var process in filteredProcesses)
        {
            ViewModel.ProcessListItemSource.Add(process);
        }
    }

    private void ProcessTokenizingTextBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
            return;

        sender.ItemsSource = ViewModel.ProcessListItemSource?
            .Where(process => process.Contains(sender.Text, StringComparison.OrdinalIgnoreCase)
                && ViewModel.ProcessBlockListItemSource?.Contains(process, StringComparer.OrdinalIgnoreCase) != true)
            .ToList();
    }

    private void ProcessTokenizingTextBox_TokenItemChanged(CommunityToolkit.WinUI.Controls.TokenizingTextBox sender, object args)
    {
        if (ViewModel.ProcessBlockListItemSource == null)
            return;

        _builder.Config.ProcessBlockList.ProcessNames.Clear();
        foreach (var i in ViewModel.ProcessBlockListItemSource)
        {
            _builder.Config.ProcessBlockList.ProcessNames.Add(i);
        }
        try
        {
            _builder.Save();
        }
        catch (Exception ex)
        {
            _errorService.ShowErrorMessage(ex, App.MainWindow.Content.XamlRoot, "SwitchModesPage");
        }
    }

    private async void ProcessTokenizingTextBox_TokenItemRemoved(CommunityToolkit.WinUI.Controls.TokenizingTextBox sender, object args)
    {
        ProcessTokenizingTextBox_TokenItemChanged(sender, args);
        await BuildProcessListAsync();
    }
}
