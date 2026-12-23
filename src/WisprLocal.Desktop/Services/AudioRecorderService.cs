using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace WisprLocal.Desktop.Services;

public sealed record AudioInputDevice(int DeviceNumber, string Name, string? DeviceId = null)
{
    public override string ToString() => Name;
}

public sealed class AudioRecorderService : IDisposable
{
    private const int TargetSampleRate = 16000;

    private readonly object _lock = new();
#pragma warning disable CS0618 // WasapiCapture remains the simplest cross-device shared-mode capture API.
    private WasapiCapture? _wasapiCapture;
#pragma warning restore CS0618
    private WaveIn? _waveInFallback;
    private MemoryStream? _rawStream;
    private WaveFormat? _captureFormat;
    private DateTimeOffset _startedAt;
    private bool _hasSpeech;

    public bool IsRecording { get; private set; }

    public static IReadOnlyList<AudioInputDevice> GetInputDevices()
    {
        var list = new List<AudioInputDevice>();

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string? defaultId = null;
            try
            {
                using var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
                defaultId = defaultDevice.ID;
            }
            catch
            {
                try
                {
                    using var defaultDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
                    defaultId = defaultDevice.ID;
                }
                catch
                {
                    // No default endpoint found.
                }
            }

            var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            var index = 0;
            foreach (var endpoint in endpoints)
            {
                using (endpoint)
                {
                    var label = string.Equals(endpoint.ID, defaultId, StringComparison.OrdinalIgnoreCase)
                        ? $"{endpoint.FriendlyName} (Default)"
                        : endpoint.FriendlyName;
                    list.Add(new AudioInputDevice(index++, label, endpoint.ID));
                }
            }

            // Put default device first so users get the working mic automatically.
            if (defaultId is not null)
            {
                var defaultIdx = list.FindIndex(d => string.Equals(d.DeviceId, defaultId, StringComparison.OrdinalIgnoreCase));
                if (defaultIdx > 0)
                {
                    var item = list[defaultIdx];
                    list.RemoveAt(defaultIdx);
                    list.Insert(0, item);
                }
            }
        }
        catch
        {
            // Fallback to WinMM enumeration if WASAPI enumeration fails.
            var count = WaveIn.DeviceCount;
            for (var i = 0; i < count; i++)
            {
                var caps = WaveIn.GetCapabilities(i);
                list.Add(new AudioInputDevice(i, caps.ProductName));
            }
        }

        return list;
    }

    public void Start(AudioInputDevice? selectedDevice)
    {
        lock (_lock)
        {
            if (IsRecording)
            {
                return;
            }

            _rawStream = new MemoryStream();
            _hasSpeech = false;
            _startedAt = DateTimeOffset.UtcNow;

            Exception? wasapiError = null;
            try
            {
                StartWasapi(selectedDevice);
                IsRecording = true;
                return;
            }
            catch (UnauthorizedAccessException ex)
            {
                CleanupCaptureObjects();
                throw new InvalidOperationException(
                    "Windows blocked microphone access. Enable 'Let desktop apps access your microphone' in Windows Settings → Privacy & security → Microphone.",
                    ex);
            }
            catch (COMException ex) when ((uint)ex.ErrorCode == 0x80070005) // E_ACCESSDENIED
            {
                CleanupCaptureObjects();
                throw new InvalidOperationException(
                    "Windows denied microphone access (E_ACCESSDENIED). Enable 'Let desktop apps access your microphone' in Windows Settings → Privacy & security → Microphone.",
                    ex);
            }
            catch (Exception ex)
            {
                wasapiError = ex;
                CleanupCaptureObjects();
            }

            // Fallback to legacy WinMM WaveIn using 44.1kHz or 16kHz.
            try
            {
                _rawStream = new MemoryStream();
                StartWaveInFallback(selectedDevice?.DeviceNumber ?? 0);
                IsRecording = true;
            }
            catch (Exception waveInError)
            {
                CleanupCaptureObjects();
                var detail = wasapiError is not null
                    ? $"{wasapiError.Message} | Fallback: {waveInError.Message}"
                    : waveInError.Message;
                throw new InvalidOperationException(detail, waveInError);
            }
        }
    }

    // Backwards-compatible overload if called by device index.
    public void Start(int deviceNumber = 0) => Start(new AudioInputDevice(deviceNumber, $"Device {deviceNumber}"));

    private void StartWasapi(AudioInputDevice? selectedDevice)
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDevice? device = null;

        if (!string.IsNullOrWhiteSpace(selectedDevice?.DeviceId))
        {
            try
            {
                device = enumerator.GetDevice(selectedDevice.DeviceId);
                if (device.State != DeviceState.Active)
                {
                    device.Dispose();
                    device = null;
                }
            }
            catch
            {
                device?.Dispose();
                device = null;
            }
        }

        device ??= TryGetDefaultDevice(enumerator, Role.Communications)
                   ?? TryGetDefaultDevice(enumerator, Role.Console)
                   ?? enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).FirstOrDefault()
                   ?? throw new InvalidOperationException("No active microphone device found.");

#pragma warning disable CS0618
        var capture = new WasapiCapture(device);
#pragma warning restore CS0618
        _captureFormat = capture.WaveFormat;
        capture.DataAvailable += OnDataAvailable;
        capture.RecordingStopped += OnCaptureStopped;
        _wasapiCapture = capture;
        capture.StartRecording();
    }

    private void StartWaveInFallback(int deviceNumber)
    {
        if (WaveIn.DeviceCount == 0)
        {
            throw new InvalidOperationException("No microphone input device found.");
        }

        var safeDevice = Math.Clamp(deviceNumber, 0, WaveIn.DeviceCount - 1);
        var format = new WaveFormat(TargetSampleRate, 16, 1);

        var waveIn = new WaveIn
        {
            DeviceNumber = safeDevice,
            WaveFormat = format,
            BufferMilliseconds = 50
        };

        _captureFormat = format;
        waveIn.DataAvailable += OnDataAvailable;
        _waveInFallback = waveIn;
        waveIn.StartRecording();
    }

    public (MemoryStream WavStream, int DurationMs, bool HasSpeech) Stop()
    {
#pragma warning disable CS0618
        WasapiCapture? wasapi;
#pragma warning restore CS0618
        WaveIn? waveIn;
        MemoryStream? rawStream;
        WaveFormat? captureFormat;
        DateTimeOffset startedAt;
        bool hasSpeech;

        lock (_lock)
        {
            if (!IsRecording)
            {
                return (new MemoryStream(), 0, false);
            }

            IsRecording = false;
            wasapi = _wasapiCapture;
            waveIn = _waveInFallback;
            rawStream = _rawStream;
            captureFormat = _captureFormat;
            startedAt = _startedAt;
            hasSpeech = _hasSpeech;

            _wasapiCapture = null;
            _waveInFallback = null;
            _rawStream = null;
            _captureFormat = null;
        }

        if (wasapi is not null)
        {
            wasapi.DataAvailable -= OnDataAvailable;
            wasapi.RecordingStopped -= OnCaptureStopped;
            try { wasapi.StopRecording(); } catch { /* ignore stop errors */ }
            wasapi.Dispose();
        }

        if (waveIn is not null)
        {
            waveIn.DataAvailable -= OnDataAvailable;
            try { waveIn.StopRecording(); } catch { /* ignore stop errors */ }
            waveIn.Dispose();
        }

        var durationMs = (int)Math.Max(0, (DateTimeOffset.UtcNow - startedAt).TotalMilliseconds);

        if (rawStream is null || captureFormat is null || rawStream.Length == 0)
        {
            rawStream?.Dispose();
            return (new MemoryStream(), durationMs, false);
        }

        using (rawStream)
        {
            rawStream.Position = 0;
            var wavStream = ConvertToWhisperWav(rawStream.ToArray(), captureFormat);
            return (wavStream, durationMs, hasSpeech);
        }
    }

    private static MemoryStream ConvertToWhisperWav(byte[] rawBytes, WaveFormat sourceFormat)
    {
        var output = new MemoryStream();
        var targetFormat = new WaveFormat(TargetSampleRate, 16, 1);

        // If already 16kHz 16-bit mono PCM, just wrap in a WAV header.
        if (sourceFormat.Encoding == WaveFormatEncoding.Pcm &&
            sourceFormat.SampleRate == TargetSampleRate &&
            sourceFormat.BitsPerSample == 16 &&
            sourceFormat.Channels == 1)
        {
            using (var writer = new WaveFileWriter(new NonClosingStream(output), targetFormat))
            {
                writer.Write(rawBytes, 0, rawBytes.Length);
                writer.Flush();
            }

            output.Position = 0;
            return output;
        }

        // Convert any WASAPI format (48kHz stereo float, 44.1kHz PCM, etc.) to 16kHz 16-bit mono PCM.
        using var sourceStream = new RawSourceWaveStream(rawBytes, 0, rawBytes.Length, sourceFormat);
        ISampleProvider sampleProvider = sourceStream.ToSampleProvider();

        if (sampleProvider.WaveFormat.Channels > 1)
        {
            sampleProvider = sampleProvider.ToMono();
        }

        if (sampleProvider.WaveFormat.SampleRate != TargetSampleRate)
        {
            sampleProvider = new WdlResamplingSampleProvider(sampleProvider, TargetSampleRate);
        }

        var pcm16Provider = new SampleToWaveProvider16(sampleProvider);
        using (var writer = new WaveFileWriter(new NonClosingStream(output), targetFormat))
        {
            var buffer = new byte[16384];
            int bytesRead;
            while ((bytesRead = pcm16Provider.Read(buffer.AsSpan())) > 0)
            {
                writer.Write(buffer, 0, bytesRead);
            }

            writer.Flush();
        }

        output.Position = 0;
        return output;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        lock (_lock)
        {
            if (!IsRecording || _rawStream is null || _captureFormat is null || e.BytesRecorded <= 0)
            {
                return;
            }

            _rawStream.Write(e.Buffer, 0, e.BytesRecorded);

            if (!_hasSpeech && ComputeRms(e.Buffer, e.BytesRecorded, _captureFormat) > 0.008)
            {
                _hasSpeech = true;
            }
        }
    }

    private void OnCaptureStopped(object? sender, StoppedEventArgs e)
    {
        // Handled cleanly in Stop().
    }

    private void CleanupCaptureObjects()
    {
        if (_wasapiCapture is not null)
        {
            _wasapiCapture.DataAvailable -= OnDataAvailable;
            _wasapiCapture.RecordingStopped -= OnCaptureStopped;
            try { _wasapiCapture.Dispose(); } catch { /* best-effort */ }
            _wasapiCapture = null;
        }

        if (_waveInFallback is not null)
        {
            _waveInFallback.DataAvailable -= OnDataAvailable;
            try { _waveInFallback.Dispose(); } catch { /* best-effort */ }
            _waveInFallback = null;
        }

        _rawStream?.Dispose();
        _rawStream = null;
        _captureFormat = null;
    }

    private static MMDevice? TryGetDefaultDevice(MMDeviceEnumerator enumerator, Role role)
    {
        try
        {
            return enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, role);
        }
        catch
        {
            return null;
        }
    }

    private static double ComputeRms(byte[] buffer, int bytesRecorded, WaveFormat format)
    {
        double sumSquares = 0;
        var sampleCount = 0;

        if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
        {
            for (var i = 0; i <= bytesRecorded - 4; i += 4)
            {
                var sample = BitConverter.ToSingle(buffer, i);
                sumSquares += sample * sample;
                sampleCount++;
            }
        }
        else if (format.BitsPerSample == 16)
        {
            for (var i = 0; i <= bytesRecorded - 2; i += 2)
            {
                var sample = BitConverter.ToInt16(buffer, i) / 32768.0;
                sumSquares += sample * sample;
                sampleCount++;
            }
        }

        return sampleCount == 0 ? 0 : Math.Sqrt(sumSquares / sampleCount);
    }

    public void Dispose()
    {
        var (stream, _, _) = Stop();
        stream.Dispose();
    }

    private sealed class NonClosingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            // Keep underlying MemoryStream open for Whisper.net.
        }
    }
}
