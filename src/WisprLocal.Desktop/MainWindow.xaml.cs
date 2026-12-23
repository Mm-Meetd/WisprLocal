using System.Windows;
using WisprLocal.Desktop.Services;
using WisprLocal.Desktop.ViewModels;
using WisprLocal.Desktop.Views;

namespace WisprLocal.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly GlobalHotkeyService _hotkeyService;
    private readonly RecordingPillWindow _pillWindow;

    public MainWindow()
    {
        InitializeComponent();

        _viewModel = new MainViewModel();
        _hotkeyService = new GlobalHotkeyService();
        _pillWindow = new RecordingPillWindow();

        DataContext = _viewModel;

        _viewModel.StatusPillRequested += (text, color) => _pillWindow.ShowStatus(text, color);
        _viewModel.StatusPillFlashRequested += (text, color) => _pillWindow.FlashAndHide(text, color);
        _viewModel.StatusPillHideRequested += () => _pillWindow.Hide();
        _viewModel.HotkeyOptionChanged += RegisterHotkey;

        _hotkeyService.HotkeyPressed += (_, _) =>
        {
            _ = Dispatcher.InvokeAsync(async () => await _viewModel.StartRecordingAsync());
        };

        _hotkeyService.HotkeyReleased += (_, _) =>
        {
            _ = Dispatcher.InvokeAsync(async () => await _viewModel.StopRecordingAndTranscribeAsync());
        };

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        RegisterHotkey(_viewModel.SelectedHotkey);
        await _viewModel.InitializeAsync();
    }

    private void RegisterHotkey(HotkeyOption option)
    {
        var registered = _hotkeyService.Register(option);
        if (!registered)
        {
            _viewModel.StatusText = $"Could not install keyboard hook for {option.DisplayName}. Use the Start Dictation button.";
        }
    }

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _hotkeyService.Dispose();
        _pillWindow.Close();
        await _viewModel.DisposeAsync();
    }
}
