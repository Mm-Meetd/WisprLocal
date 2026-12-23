using System.IO;
using NAudio.Wave;

namespace WisprLocal.Desktop.Services;

public sealed record AudioInputDevice(int DeviceNumber, string Name);

public sealed class AudioRecorderService : IDisposable
{
    private readonly object _lock = new();
    private WaveIn? _waveIn;
    private MemoryStream? _wavStream;
    private WaveFileWriter? _writer;
    private DateTimeOffset _startedAt;
    private bool _hasSpeech;

    public bool IsRecording { get; private set; }

    public static IReadOnlyList<AudioInputDevice> GetInputDevices()
    {
        var list = new List<AudioInputDevice>();
        var count = WaveIn.DeviceCount;
        for (var i = 0; i < count; i++)
        {
            var caps = WaveIn.GetCapabilities(i);
            list.Add(new AudioInputDevice(i, caps.ProductName));
        }

        return list;
    }

    public void Start(int deviceNumber = 0)
    {
        lock (_lock)
        {
            if (IsRecording)
            {
                return;
            }

            if (WaveIn.DeviceCount == 0)
            {
                throw new InvalidOperationException("No microphone input device found.");
            }

            var safeDevice = Math.Clamp(deviceNumber, 0, WaveIn.DeviceCount - 1);
            var format = new WaveFormat(16000, 16, 1);

            _wavStream = new MemoryStream();
            _writer = new WaveFileWriter(new NonClosingStream(_wavStream), format);
            _hasSpeech = false;
            _startedAt = DateTimeOffset.UtcNow;

            _waveIn = new WaveIn
            {
                DeviceNumber = safeDevice,
                WaveFormat = format,
                BufferMilliseconds = 50
            };

            _waveIn.DataAvailable += OnDataAvailable;
            _waveIn.StartRecording();
            IsRecording = true;
        }
    }

    public (MemoryStream WavStream, int DurationMs, bool HasSpeech) Stop()
    {
        WaveIn? waveIn;
        WaveFileWriter? writer;
        MemoryStream? wavStream;
        DateTimeOffset startedAt;
        bool hasSpeech;

        lock (_lock)
        {
            if (!IsRecording)
            {
                return (new MemoryStream(), 0, false);
            }

            IsRecording = false;
            waveIn = _waveIn;
            writer = _writer;
            wavStream = _wavStream;
            startedAt = _startedAt;
            hasSpeech = _hasSpeech;

            _waveIn = null;
            _writer = null;
            _wavStream = null;
        }

        if (waveIn is not null)
        {
            waveIn.DataAvailable -= OnDataAvailable;
            waveIn.StopRecording();
            waveIn.Dispose();
        }

        writer?.Flush();
        writer?.Dispose();

        var stream = wavStream ?? new MemoryStream();
        stream.Position = 0;

        var durationMs = (int)Math.Max(0, (DateTimeOffset.UtcNow - startedAt).TotalMilliseconds);
        return (stream, durationMs, hasSpeech);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        lock (_lock)
        {
            if (!IsRecording || _writer is null || e.BytesRecorded <= 0)
            {
                return;
            }

            _writer.Write(e.Buffer, 0, e.BytesRecorded);

            if (!_hasSpeech && ComputeRms(e.Buffer, e.BytesRecorded) > 0.008)
            {
                _hasSpeech = true;
            }
        }
    }

    private static double ComputeRms(byte[] buffer, int bytesRecorded)
    {
        var sampleCount = bytesRecorded / 2;
        if (sampleCount == 0)
        {
            return 0;
        }

        double sumSquares = 0;
        for (var i = 0; i < bytesRecorded - 1; i += 2)
        {
            var sample = BitConverter.ToInt16(buffer, i) / 32768.0;
            sumSquares += sample * sample;
        }

        return Math.Sqrt(sumSquares / sampleCount);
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
            // Intentionally keep the underlying MemoryStream open for Whisper.net.
        }
    }
}
