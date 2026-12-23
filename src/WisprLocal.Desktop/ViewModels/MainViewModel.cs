using System.Collections.ObjectModel;
using WpfApplication = System.Windows.Application;
using WpfClipboard = System.Windows.Clipboard;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WisprLocal.Core.Interfaces;
using WisprLocal.Core.Models;
using WisprLocal.Core.Processing;
using WisprLocal.Core.Storage;
using WisprLocal.Core.Transcription;
using WisprLocal.Desktop.Services;
using WisprLocal.Shared.Models;

namespace WisprLocal.Desktop.ViewModels;

public partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly WhisperModelManager _modelManager = new();
    private readonly ITranscriptionEngine _transcriptionEngine = new WhisperTranscriptionEngine();
    private readonly ITextPostProcessor _postProcessor = new RuleTextPostProcessor();
    private readonly HistoryStore _historyStore = new();
    private readonly SettingsStore _settingsStore = new();
    private readonly AudioRecorderService _audioRecorder = new();
    private readonly TextInjectorService _textInjector = new();
    private readonly AppUpdateService _updateService = new();

    private AppSettings _settings;
    private string? _lastForegroundProcess;
    private AppUpdateInfo? _availableUpdate;
    private CancellationTokenSource? _updateLoopCts;
    private bool _isRefreshingDevices;

    public event Action<string, string>? StatusPillRequested;
    public event Action<string, string>? StatusPillFlashRequested;
    public event Action? StatusPillHideRequested;
    public event Action<HotkeyOption>? HotkeyOptionChanged;
    public event Action? BeginCustomHotkeyCaptureRequested;
    public event Action? CancelCustomHotkeyCaptureRequested;

    public IReadOnlyList<WhisperModelInfo> AvailableModels => WhisperModelManager.AvailableModels;
    public ObservableCollection<HotkeyOption> HotkeyOptions { get; } = [];
    public ObservableCollection<AudioInputDevice> InputDevices { get; } = [];
    public ObservableCollection<TranscriptionEntry> History { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HotkeyButtonText))]
    private bool _isCapturingHotkey;

    public string HotkeyButtonText => IsCapturingHotkey ? "Press keys..." : "Custom";

    [ObservableProperty]
    private WhisperModelInfo _selectedModel;

    [ObservableProperty]
    private HotkeyOption _selectedHotkey;

    [ObservableProperty]
    private AudioInputDevice? _selectedDevice;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModelMissing))]
    private bool _isModelDownloaded;

    public bool IsModelMissing => !IsModelDownloaded;

    [ObservableProperty]
    private bool _isDownloadingModel;

    [ObservableProperty]
    private double _downloadProgress;

    [ObservableProperty]
    private bool _isRecording;

    [ObservableProperty]
    private bool _isTranscribing;

    [ObservableProperty]
    private bool _autoPaste;

    [ObservableProperty]
    private bool _restoreClipboard;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _statusText = "Initializing...";

    [ObservableProperty]
    private string _lastTranscript = string.Empty;

    [ObservableProperty]
    private bool _isUpdateAvailable;

    [ObservableProperty]
    private bool _isCheckingForUpdates;

    [ObservableProperty]
    private bool _isDownloadingUpdate;

    [ObservableProperty]
    private double _updateDownloadProgress;

    [ObservableProperty]
    private string _updateBannerText = string.Empty;

    public string CurrentVersionDisplay => AppUpdateService.CurrentVersionDisplay;
    public string UpdateButtonText => IsDownloadingUpdate ? "Downloading..." : "Update Now";
    public string RecordButtonText => IsRecording ? "Stop Dictation" : "Start Dictation";

    public MainViewModel()
    {
        _settings = _settingsStore.Load();
        _autoPaste = _settings.AutoPaste;
        _restoreClipboard = _settings.RestoreClipboard;
        _selectedModel = AvailableModels.FirstOrDefault(m => m.FileName == _settings.ModelFileName)
            ?? AvailableModels[1];
        foreach (var preset in HotkeyOption.Presets)
        {
            HotkeyOptions.Add(preset);
        }

        var loadedHotkey = HotkeyOption.FromId(_settings.Hotkey);
        if (!HotkeyOptions.Any(h => string.Equals(h.Id, loadedHotkey.Id, StringComparison.OrdinalIgnoreCase)))
        {
            HotkeyOptions.Add(loadedHotkey);
        }

        _selectedHotkey = loadedHotkey;
        _isModelDownloaded = _modelManager.IsModelDownloaded(_selectedModel.FileName);
    }

    [RelayCommand]
    private void ToggleCustomHotkeyCapture()
    {
        if (IsCapturingHotkey)
        {
            IsCapturingHotkey = false;
            CancelCustomHotkeyCaptureRequested?.Invoke();
            StatusText = "Custom hotkey capture cancelled.";
            return;
        }

        IsCapturingHotkey = true;
        StatusText = "Press and hold your desired key or combination (up to 3 keys), then release. Press Esc to cancel.";
        BeginCustomHotkeyCaptureRequested?.Invoke();
    }

    public void ApplyCapturedCustomHotkey(HotkeyOption customOption)
    {
        IsCapturingHotkey = false;

        // Replace any previous custom entry so the dropdown stays clean.
        var existingCustom = HotkeyOptions.FirstOrDefault(h => h.Id.StartsWith("Custom:", StringComparison.OrdinalIgnoreCase));
        if (existingCustom is not null && !string.Equals(existingCustom.Id, customOption.Id, StringComparison.OrdinalIgnoreCase))
        {
            HotkeyOptions.Remove(existingCustom);
        }

        var match = HotkeyOptions.FirstOrDefault(h => string.Equals(h.Id, customOption.Id, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            HotkeyOptions.Add(customOption);
            match = customOption;
        }

        SelectedHotkey = match;
        var keyName = match.DisplayName.Replace(" (Hold)", string.Empty);
        StatusText = $"Custom hotkey saved: hold {keyName} to talk, release to transcribe.";
    }

    public void OnCustomHotkeyCaptureCancelled()
    {
        IsCapturingHotkey = false;
        StatusText = "Custom hotkey capture cancelled.";
    }

    partial void OnSelectedHotkeyChanged(HotkeyOption value)
    {
        _settings.Hotkey = value.Id;
        _settingsStore.Save(_settings);
        HotkeyOptionChanged?.Invoke(value);

        if (IsModelDownloaded && !IsRecording && !IsTranscribing)
        {
            StatusText = $"Ready — hold {value.DisplayName.Replace(" (Hold)", string.Empty)} to talk, release to transcribe.";
        }
    }

    partial void OnSelectedModelChanged(WhisperModelInfo value)
    {
        IsModelDownloaded = _modelManager.IsModelDownloaded(value.FileName);
        _settings.ModelFileName = value.FileName;
        _settingsStore.Save(_settings);
    }

    partial void OnSelectedDeviceChanged(AudioInputDevice? value)
    {
        if (_isRefreshingDevices || value is null)
        {
            return;
        }

        _settings.MicrophoneDeviceId = value.DeviceId;
        _settings.MicrophoneDeviceName = value.Name;
        _settingsStore.Save(_settings);
    }

    partial void OnAutoPasteChanged(bool value)
    {
        _settings.AutoPaste = value;
        _settingsStore.Save(_settings);
    }

    partial void OnRestoreClipboardChanged(bool value)
    {
        _settings.RestoreClipboard = value;
        _settingsStore.Save(_settings);
    }

    partial void OnIsRecordingChanged(bool value) => OnPropertyChanged(nameof(RecordButtonText));

    partial void OnIsDownloadingUpdateChanged(bool value) => OnPropertyChanged(nameof(UpdateButtonText));

    partial void OnSearchQueryChanged(string value) => _ = RefreshHistoryAsync();

    public async Task InitializeAsync()
    {
        await _historyStore.InitializeAsync();
        RefreshDevices();
        await RefreshHistoryAsync();

        if (IsModelDownloaded)
        {
            await EnsureModelLoadedAsync();
        }
        else
        {
            StatusText = $"Download '{SelectedModel.FileName}' ({SelectedModel.SizeLabel}) to start dictating.";
        }

        // Check GitHub Releases in the background on startup and periodically every 2 hours.
        _ = CheckForUpdatesAsync(isManual: false);
        StartPeriodicUpdateChecks();
    }

    private void StartPeriodicUpdateChecks()
    {
        _updateLoopCts?.Cancel();
        _updateLoopCts?.Dispose();
        _updateLoopCts = new CancellationTokenSource();
        var token = _updateLoopCts.Token;

        _ = RunPeriodicUpdateLoopAsync(token);
    }

    private async Task RunPeriodicUpdateLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(12));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                if (!IsUpdateAvailable && !IsDownloadingUpdate)
                {
                    await CheckForUpdatesAsync(isManual: false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    [RelayCommand]
    private Task CheckForUpdatesManuallyAsync() => CheckForUpdatesAsync(isManual: true);

    private async Task CheckForUpdatesAsync(bool isManual)
    {
        if (IsCheckingForUpdates || IsDownloadingUpdate)
        {
            return;
        }

        IsCheckingForUpdates = true;
        if (isManual)
        {
            StatusText = "Checking for updates...";
        }

        try
        {
            var update = await _updateService.CheckForUpdateAsync();
            if (update is null)
            {
                if (isManual)
                {
                    StatusText = $"You're on the latest version ({CurrentVersionDisplay}).";
                }

                return;
            }

            _availableUpdate = update;
            UpdateBannerText = $"Speaklet {update.TagName} is available — your model, hotkey & history will be kept.";
            IsUpdateAvailable = true;
            if (isManual)
            {
                StatusText = $"Update {update.TagName} is available. Click 'Update Now' to install.";
            }
        }
        catch (Exception ex)
        {
            if (isManual)
            {
                StatusText = $"Could not check for updates: {ex.Message}";
            }
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        if (_availableUpdate is null || IsDownloadingUpdate)
        {
            return;
        }

        IsDownloadingUpdate = true;
        UpdateDownloadProgress = 0;
        StatusText = $"Downloading update {_availableUpdate.TagName}...";

        try
        {
            var progress = new Progress<double>(p => UpdateDownloadProgress = p);
            var installerPath = await _updateService.DownloadInstallerAsync(_availableUpdate, progress);
            StatusText = "Installing update and restarting...";
            AppUpdateService.LaunchInstallerAndExit(installerPath);
            if (WpfApplication.Current.MainWindow is MainWindow mainWindow)
            {
                mainWindow.PrepareForShutdown();
            }

            WpfApplication.Current.Shutdown();
        }
        catch (Exception ex)
        {
            StatusText = $"Update failed: {ex.Message}";
            IsDownloadingUpdate = false;
        }
    }

    public void RefreshDevices()
    {
        _isRefreshingDevices = true;
        try
        {
            InputDevices.Clear();
            foreach (var device in AudioRecorderService.GetInputDevices())
            {
                InputDevices.Add(device);
            }

            AudioInputDevice? restored = null;
            if (!string.IsNullOrWhiteSpace(_settings.MicrophoneDeviceId))
            {
                restored = InputDevices.FirstOrDefault(
                    d => string.Equals(d.DeviceId, _settings.MicrophoneDeviceId, StringComparison.OrdinalIgnoreCase));
            }

            if (restored is null && !string.IsNullOrWhiteSpace(_settings.MicrophoneDeviceName))
            {
                restored = InputDevices.FirstOrDefault(
                    d => string.Equals(d.Name, _settings.MicrophoneDeviceName, StringComparison.OrdinalIgnoreCase));
            }

            SelectedDevice = restored ?? InputDevices.FirstOrDefault();
        }
        finally
        {
            _isRefreshingDevices = false;
        }
    }

    [RelayCommand]
    private async Task DownloadModelAsync()
    {
        if (IsDownloadingModel)
        {
            return;
        }

        IsDownloadingModel = true;
        DownloadProgress = 0;
        StatusText = $"Downloading {SelectedModel.FileName}...";

        try
        {
            var progress = new Progress<double>(p => DownloadProgress = p);
            await _modelManager.DownloadModelAsync(SelectedModel.FileName, progress);
            IsModelDownloaded = true;
            await EnsureModelLoadedAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"Download failed: {ex.Message}";
        }
        finally
        {
            IsDownloadingModel = false;
        }
    }

    [RelayCommand]
    public async Task ToggleRecordingAsync()
    {
        if (IsRecording)
        {
            await StopRecordingAndTranscribeAsync();
        }
        else
        {
            await StartRecordingAsync();
        }
    }

    public async Task StartRecordingAsync()
    {
        if (IsRecording || IsTranscribing)
        {
            return;
        }

        if (!IsModelDownloaded)
        {
            StatusText = "Please download a Whisper model first.";
            StatusPillFlashRequested?.Invoke("No model downloaded", "#F59E0B");
            return;
        }

        try
        {
            await EnsureModelLoadedAsync();
            _lastForegroundProcess = _textInjector.GetForegroundProcessName();
            _audioRecorder.Start(SelectedDevice);
            IsRecording = true;
            var keyName = SelectedHotkey.DisplayName.Replace(" (Hold)", string.Empty);
            StatusText = $"Listening... Release {keyName} to stop and transcribe.";
            StatusPillRequested?.Invoke("Listening...", "#EF4444");
        }
        catch (Exception ex)
        {
            StatusText = $"Mic error: {ex.Message}";
            StatusPillFlashRequested?.Invoke("Mic error", "#EF4444");
        }
    }

    public async Task StopRecordingAndTranscribeAsync()
    {
        if (!IsRecording)
        {
            return;
        }

        await StopAndTranscribeAsync();
    }

    private async Task StopAndTranscribeAsync()
    {
        var (wavStream, durationMs, hasSpeech) = _audioRecorder.Stop();
        IsRecording = false;

        await using (wavStream)
        {
            if (!hasSpeech || durationMs < 250)
            {
                StatusText = "No speech detected.";
                StatusPillFlashRequested?.Invoke("No speech detected", "#64748B");
                return;
            }

            IsTranscribing = true;
            StatusText = "Transcribing locally...";
            StatusPillRequested?.Invoke("Transcribing...", "#3B82F6");

            try
            {
                var rawText = await _transcriptionEngine.TranscribeAsync(
                    wavStream,
                    SelectedModel.Language,
                    SelectedModel.InitialPrompt);
                var cleanedText = await _postProcessor.ProcessAsync(rawText, new PostProcessOptions());

                if (string.IsNullOrWhiteSpace(cleanedText))
                {
                    StatusText = "No speech recognized.";
                    StatusPillFlashRequested?.Invoke("Nothing recognized", "#64748B");
                    return;
                }

                LastTranscript = cleanedText;
                await _historyStore.AddAsync(rawText, cleanedText, _lastForegroundProcess, durationMs);
                await RefreshHistoryAsync();

                if (AutoPaste)
                {
                    var pasted = await _textInjector.PasteTextAsync(cleanedText, RestoreClipboard);
                    StatusText = pasted
                        ? "Transcribed and pasted."
                        : "Transcribed (copied to clipboard — auto-paste blocked).";
                    StatusPillFlashRequested?.Invoke(pasted ? "Pasted" : "Copied", "#10B981");
                }
                else
                {
                    WpfClipboard.SetText(cleanedText);
                    StatusText = "Transcribed and copied to clipboard.";
                    StatusPillFlashRequested?.Invoke("Copied", "#10B981");
                }
            }
            catch (Exception ex)
            {
                StatusText = $"Transcription error: {ex.Message}";
                StatusPillFlashRequested?.Invoke("Error", "#EF4444");
            }
            finally
            {
                IsTranscribing = false;
            }
        }
    }

    [RelayCommand]
    private async Task RefreshHistoryAsync()
    {
        var items = await _historyStore.GetRecentAsync(SearchQuery, 150);
        History.Clear();
        foreach (var item in items)
        {
            History.Add(item);
        }
    }

    [RelayCommand]
    private void CopyEntry(TranscriptionEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        try
        {
            WpfClipboard.SetText(entry.CleanedText);
            StatusText = "Copied transcript to clipboard.";
        }
        catch (Exception ex)
        {
            StatusText = $"Clipboard error: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DeleteEntryAsync(TranscriptionEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        await _historyStore.DeleteAsync(entry.Id);
        History.Remove(entry);
        StatusText = "Deleted history entry.";
    }

    private async Task EnsureModelLoadedAsync()
    {
        var modelPath = _modelManager.GetModelPath(SelectedModel.FileName);
        StatusText = $"Loading {SelectedModel.FileName}...";
        await _transcriptionEngine.LoadModelAsync(modelPath);
        var keyName = SelectedHotkey.DisplayName.Replace(" (Hold)", string.Empty);
        StatusText = $"Ready — hold {keyName} to talk, release to transcribe.";
        StatusPillHideRequested?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        if (_updateLoopCts is not null)
        {
            await _updateLoopCts.CancelAsync();
            _updateLoopCts.Dispose();
            _updateLoopCts = null;
        }

        _audioRecorder.Dispose();
        await _transcriptionEngine.DisposeAsync();
    }
}
