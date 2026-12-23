using System.Windows;
using WisprLocal.Desktop.Services;
using WisprLocal.Desktop.ViewModels;
using WisprLocal.Desktop.Views;
using WpfApplication = System.Windows.Application;

namespace WisprLocal.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly GlobalHotkeyService _hotkeyService;
    private readonly RecordingPillWindow _pillWindow;
    private readonly TrayIconService _trayIcon;
    private bool _isExiting;

    public MainWindow()
    {
        InitializeComponent();

        _viewModel = new MainViewModel();
        _hotkeyService = new GlobalHotkeyService();
        _pillWindow = new RecordingPillWindow();
        _trayIcon = new TrayIconService();

        DataContext = _viewModel;

        _viewModel.StatusPillRequested += (text, color) => _pillWindow.ShowStatus(text, color);
        _viewModel.StatusPillFlashRequested += (text, color) => _pillWindow.FlashAndHide(text, color);
        _viewModel.StatusPillHideRequested += () => _pillWindow.Hide();
        _viewModel.HotkeyOptionChanged += RegisterHotkey;
        _viewModel.BeginCustomHotkeyCaptureRequested += () => _hotkeyService.BeginCapture();
        _viewModel.CancelCustomHotkeyCaptureRequested += () => _hotkeyService.CancelCapture();

        _hotkeyService.HotkeyPressed += (_, _) =>
        {
            _ = Dispatcher.InvokeAsync(async () => await _viewModel.StartRecordingAsync());
        };

        _hotkeyService.HotkeyReleased += (_, _) =>
        {
            _ = Dispatcher.InvokeAsync(async () => await _viewModel.StopRecordingAndTranscribeAsync());
        };

        _hotkeyService.CustomHotkeyCaptured += (_, option) =>
        {
            _ = Dispatcher.InvokeAsync(() => _viewModel.ApplyCapturedCustomHotkey(option));
        };

        _hotkeyService.CaptureCancelled += (_, _) =>
        {
            _ = Dispatcher.InvokeAsync(() => _viewModel.OnCustomHotkeyCaptureCancelled());
        };

        _trayIcon.OpenRequested += (_, _) => Dispatcher.Invoke(RestoreFromTray);
        _trayIcon.ToggleDictationRequested += (_, _) =>
        {
            _ = Dispatcher.InvokeAsync(async () => await _viewModel.ToggleRecordingCommand.ExecuteAsync(null));
        };
        _trayIcon.ExitRequested += (_, _) => Dispatcher.Invoke(ExitApplication);

        WpfApplication.Current.SessionEnding += (_, _) => _isExiting = true;

        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    public void PrepareForShutdown() => _isExiting = true;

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

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Focus();
    }

    private void ExitApplication()
    {
        _isExiting = true;
        Close();
        WpfApplication.Current.Shutdown();
    }

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Keep Speaklet running in the system tray when clicking the X button.
        if (!_isExiting)
        {
            e.Cancel = true;
            Hide();
            _trayIcon.ShowMinimizeHintOnce();
            return;
        }

        _trayIcon.Dispose();
        _hotkeyService.Dispose();
        _pillWindow.Close();
        await _viewModel.DisposeAsync();
    }
}
